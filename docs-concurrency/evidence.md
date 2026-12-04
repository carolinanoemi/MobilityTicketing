# Concurrency control evidence

## 1. Reproduce the double booking

**Unsafe stale-write (READ COMMITTED):**

| Step | A | B |
|------|---|---|
| 1 | BEGIN; reads reserved_seats=0 | |
| 2 | | BEGIN; reads reserved_seats=0 |
| 3 | UPDATE reserved_seats = 0+1; INSERT; COMMIT | |
| 4 | | UPDATE reserved_seats = 0+1; INSERT; COMMIT |

Result: reserved_seats=1 but 2 bookings. counts_agree=false.

B used the stale value (0) it read before A committed. BEGIN/COMMIT doesn't help here — each statement in READ COMMITTED sees rows committed before that statement, so B's read happened before A's commit.

The CHECK constraint didn't catch it either — it only checks `reserved_seats <= capacity`, not whether the counter matches the actual booking count.

**Atomic increment (`reserved_seats + 1`):**

A commits first. B's UPDATE blocks on row lock, then re-evaluates: reserved_seats is now 1, +1 = 2 which violates CHECK. B gets rolled back. Result: 1 booking, counts agree.

The key difference: `reserved_seats + 1` is evaluated after acquiring the row lock, so it uses the actual current value.

## 2. Conditional update

```sql
UPDATE trips SET reserved_seats = reserved_seats + 1
WHERE id = p_trip_id AND status = 'Scheduled' AND reserved_seats < capacity;
```

**A commits, B tries same trip (T-LAST):** B blocks on row lock. After A commits, B's WHERE sees reserved_seats=1 = capacity, 0 rows updated. B gets "No available seat". Result: 1 booking.

**A rolls back, B tries same trip:** B blocks, A rolls back, B re-evaluates with reserved_seats=0 and succeeds.

The WHERE clause makes the capacity decision atomically — no stale read possible. But it can't tell you *why* the update failed (full vs cancelled vs missing trip). You'd need a separate query for that.

## 3. Explicit locks

**Row lock (SELECT FOR UPDATE):**
- Different trips: no blocking, both succeed immediately.
- Same trip (T-LAST): B blocks on the FOR UPDATE until A commits. Then B reads reserved_seats=1 >= capacity and raises error. Works, but lock duration = how long other passengers wait.

**Table lock (LOCK TABLE EXCLUSIVE):**
- Even different trips block each other. B waited ~2005 ms for A's sleep. All concurrency lost.

**Advisory lock (pg_advisory_xact_lock):**
- Different lock keys: no blocking.
- If B skips the advisory lock and does a direct UPDATE, the advisory lock doesn't protect anything — B is only blocked by the regular row lock from A's UPDATE. Advisory locks are cooperative: they only work if everyone uses them.

**Deadlock:**

| Step | A | B |
|------|---|---|
| 1 | FOR UPDATE T-LAST (locked) | |
| 2 | | FOR UPDATE T-OTHER (locked) |
| 3 | FOR UPDATE T-OTHER (blocks) | |
| 4 | | FOR UPDATE T-LAST — deadlock! (40P01) |

Prevention: always lock rows in the same order. Retry: the whole transaction with random jitter.

## 4. Optimistic check

```sql
SELECT reserved_seats INTO v_observed FROM trips WHERE id = p_trip_id;
-- ...
UPDATE trips SET reserved_seats = reserved_seats + 1
WHERE id = p_trip_id AND reserved_seats = v_observed AND reserved_seats < capacity;
```

**T-TWO (capacity=2):** A commits, B's UPDATE re-evaluates: reserved_seats=1 ≠ 0 (observed), 0 rows. B fails with "stale read". But the trip isn't full! B retries, reads reserved_seats=1, succeeds. Result: 2 bookings.

A failed optimistic check doesn't mean the trip is full — just that the value changed.

**ABA problem:** If count goes 0 to 1 to 0 (book then cancel), the check sees 0=0 and passes, missing the intermediate changes. A version column would catch this.

## 5. Isolation levels

**REPEATABLE READ:** B's UPDATE fails with `could not serialize access due to concurrent update` (40001). B must restart the whole transaction — re-reading within the same transaction still sees the stale snapshot.

**SERIALIZABLE:** Same error, same SQLSTATE. In this single-counter example they behave the same. The difference shows up with write skew across multiple rows (e.g., two doctors each checking "at least one on call" then removing themselves — REPEATABLE READ allows it, SERIALIZABLE catches it).

**Handling 40001:** Catch it, rollback, wait with jitter, retry the entire transaction. Never put a payment call inside the retry loop.

## 6. Repeated requests

**Same request_id concurrently (A commits):** B's INSERT hits UNIQUE violation. Handler decrements reserved_seats, looks up existing booking, returns A's id. Result: 1 booking.

**Same request_id (A rolls back):** B succeeds normally since A's insert was rolled back.

**Reuse request_id with different passenger or trip:** Function finds existing booking with mismatched data, raises error.

The unique request_id prevents duplicate processing of the same request. It does NOT limit how many *different* requests can book the same trip — that's the conditional UPDATE's job.

## 7. AI review

**Prompt:** Asked Claude to find a case our tests didn't cover in the unique_violation handler.

**AI found:** The handler returns the existing booking's ID without checking if passenger_id and trip_id match. If two different passengers race with the same request_id, passenger-B silently gets passenger-A's booking ID back.

**Confirmed:** Ran the exact schedule. B got id=1 (A's booking) without error, even though B is a different passenger.

**Fix:** Added passenger/trip verification in the handler:
```sql
IF v_existing.passenger_id = p_passenger_id AND v_existing.trip_id = p_trip_id THEN
    RETURN v_existing.id;
END IF;
RAISE EXCEPTION 'Request ID % already used for a different booking', p_request_id;
```

After fix: B correctly gets an error. All checks still pass.
