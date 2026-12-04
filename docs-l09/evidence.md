# Concurrency control evidence

## 1. Reproduce the double booking

### Unsafe stale-write sequence (READ COMMITTED)

| Step | Session A | Session B |
|------|-----------|-----------|
| 1 | `BEGIN ISOLATION LEVEL READ COMMITTED;` | |
| 2 | `SELECT reserved_seats ...` → sees 0, can_book=true | |
| 3 | | `BEGIN ISOLATION LEVEL READ COMMITTED;` |
| 4 | | `SELECT reserved_seats ...` → sees 0, can_book=true |
| 5 | `UPDATE trips SET reserved_seats = 0 + 1 WHERE id = 'T-LAST';` | |
| 6 | `INSERT INTO bookings ...` ('unsafe-A') → id=1 | |
| 7 | `COMMIT;` | |
| 8 | | `UPDATE trips SET reserved_seats = 0 + 1 WHERE id = 'T-LAST';` |
| 9 | | `INSERT INTO bookings ...` ('unsafe-B') → id=2 |
| 10 | | `COMMIT;` |

**Result:** T-LAST has reserved_seats=1 but 2 bookings. counts_agree=false.

**Stale value:** B writes `reserved_seats = 0 + 1 = 1`, which is the same value A wrote. B's UPDATE overwrites A's value instead of incrementing it, because B captured reserved_seats=0 before A committed.

**Why BEGIN/COMMIT did not prevent this:** A transaction boundary guarantees atomicity (all-or-nothing) and isolation of the statements within it, but at READ COMMITTED each statement sees only rows committed before that statement began. The read and write are separate statements. B's read happened before A's commit, so B saw the old value. The transaction did not combine the read and write into one atomic operation — it only ensured that both would commit or both would roll back.

**Why the CHECK constraint accepted it:** The CHECK constraint `reserved_seats >= 0 AND reserved_seats <= capacity` only validates the value being written. B writes reserved_seats=1, which satisfies 0 ≤ 1 ≤ 1. The constraint does not compare the counter with the actual number of booking rows — it only checks the counter against capacity.

### Atomic increment variant (`reserved_seats + 1`)

| Step | Session A | Session B |
|------|-----------|-----------|
| 1 | `BEGIN;` | `BEGIN;` |
| 2 | Both read reserved_seats=0, can_book=true | |
| 3 | `UPDATE trips SET reserved_seats = reserved_seats + 1 WHERE id = 'T-LAST';` → succeeds | |
| 4 | `INSERT INTO bookings ...` ('inc-A') | |
| 5 | | `UPDATE trips SET reserved_seats = reserved_seats + 1 WHERE id = 'T-LAST';` → **blocks** (row lock) |
| 6 | `COMMIT;` | |
| 7 | | UPDATE re-evaluates: reserved_seats is now 1, +1 = 2. `CHECK(reserved_seats <= capacity)` → capacity=1 |
| 8 | | **ERROR:** `new row for relation "trips" violates check constraint "trips_check"` |
| 9 | | `ROLLBACK;` |

**Result:** T-LAST has reserved_seats=1, 1 booking (inc-A only). counts_agree=true.

**What the constraint protects:** It prevents the counter from exceeding capacity. Because `reserved_seats + 1` is evaluated at commit time (after acquiring the row lock), the CHECK sees the actual current value, not the stale snapshot.

**Does it prove booking count agrees with counter?** No. If the INSERT committed separately from the UPDATE, a crash between the two could leave a reserved seat without a booking, or a booking without a reserved seat. Only keeping both in the same transaction guarantees agreement.

## 2. Conditional update

### Implementation
```sql
UPDATE lab09.trips
SET reserved_seats = reserved_seats + 1
WHERE id = p_trip_id
  AND status = 'Scheduled'
  AND reserved_seats < capacity;
-- Check FOUND; raise if zero rows updated
-- Then INSERT booking
```

### A commits, B gets same trip (T-LAST)

| Step | Session A | Session B |
|------|-----------|-----------|
| 1 | `BEGIN;` SELECT lab09.book('cond-A', 'passenger-A', 'T-LAST') → id=1 | |
| 2 | (holds transaction open) | `BEGIN;` SELECT lab09.book('cond-B', 'passenger-B', 'T-LAST') → **blocks** on row lock |
| 3 | `COMMIT;` | UPDATE re-evaluates: reserved_seats=1, capacity=1 → 0 rows |
| 4 | | **ERROR:** No available seat on trip T-LAST |

**Result:** 1 booking (cond-A), reserved_seats=1.

### A rolls back, B gets same trip

| Step | Session A | Session B |
|------|-----------|-----------|
| 1 | `BEGIN;` book('cond-A', ..., 'T-LAST') → id=1 | |
| 2 | (holds open) | book('cond-B', ..., 'T-LAST') → **blocks** |
| 3 | `ROLLBACK;` | UPDATE re-evaluates: reserved_seats=0, capacity=1 → succeeds |
| 4 | | → id=2, `COMMIT;` |

**Result:** 1 booking (cond-B), reserved_seats=1.

**Which statement makes the capacity decision?** The UPDATE's WHERE clause. It atomically checks `reserved_seats < capacity` at the moment it acquires the row lock, using the current committed value.

**Why is reading availability first insufficient?** The read returns a snapshot that may be stale by the time the write executes. Another transaction can commit between the read and the write.

**Does a conditional update avoid waiting?** No. If another transaction holds a lock on the same row (from its own UPDATE), the conditional update blocks until that transaction finishes. The difference from a pessimistic lock is that the wait happens at the write, not at a separate lock-acquisition step.

**What can a zero-row result tell you?** That the update condition was not met when the row was evaluated. It cannot distinguish whether the trip is full, cancelled, or missing — all three produce zero rows. If you need to tell the user why, query the trip separately after the failed update.

## 3. Explicit locks

### 3a. Row lock (SELECT ... FOR UPDATE)

**A books T-LAST, B books T-OTHER:**
B acquires its lock immediately (different row). Time: 2.6 ms. Both bookings succeed. The row lock serialises only writers to the same row.

**A books T-LAST, B books T-LAST:**
B blocks on `SELECT ... FOR UPDATE` until A commits. After A commits, B reads reserved_seats=1 ≥ capacity=1 and raises an error. Result: 1 booking.

**How lock duration affects others:** The time between acquiring the FOR UPDATE lock and committing is the window during which every other booking for the same trip is blocked. A long-running transaction (e.g., one that calls an external payment API while holding the lock) delays all concurrent passengers for that trip.

### 3b. Table lock (LOCK TABLE ... IN EXCLUSIVE MODE)

**A books T-LAST, B books T-OTHER:**
B blocks for ~2005 ms (the duration of A's pg_sleep) even though the trips are different. Both succeed after A commits.

**Concurrency lost:** Every booking on every trip must wait for every other booking. Even passengers booking completely unrelated trips are serialised. This is the cost of table-level locking.

### 3c. Advisory lock (pg_advisory_xact_lock)

**A books T-LAST, B books T-OTHER:**
B acquires advisory lock (9009, 4) immediately — different key from A's (9009, 1). Time: 3.7 ms. No wait.

**B bypasses advisory lock (direct UPDATE without pg_advisory_xact_lock):**
The advisory lock does not protect B's path. B's UPDATE blocks on the row lock taken by A's UPDATE (inside the function), not on the advisory lock. After A commits, B's UPDATE tries reserved_seats + 1 = 2, which violates the CHECK constraint. The CHECK constraint (and the row lock) prevented the double booking, not the advisory lock.

**Can the advisory lock protect code that ignores it?** No. Advisory locks are cooperative: they protect only code that acquires the same lock before proceeding. Code that skips the advisory lock is still subject to ordinary row locks from UPDATEs, but the advisory lock itself has no effect.

**Advisory vs. row lock waiting:** A session waiting on `pg_advisory_xact_lock(9009, 1)` is blocked by the advisory lock. A session waiting on an UPDATE to the same row is blocked by the row lock. If the booking function uses both, the advisory lock serialises at the application level (before reading), while the row lock serialises at the storage level (during writing). The advisory lock prevents the stale read; the row lock prevents the concurrent write.

### Deadlock demonstration

| Step | Session A | Session B |
|------|-----------|-----------|
| 1 | `BEGIN;` SELECT ... FOR UPDATE WHERE id = 'T-LAST' → locked | |
| 2 | | `BEGIN;` SELECT ... FOR UPDATE WHERE id = 'T-OTHER' → locked |
| 3 | SELECT ... FOR UPDATE WHERE id = 'T-OTHER' → **blocks** | |
| 4 | | SELECT ... FOR UPDATE WHERE id = 'T-LAST' → **deadlock detected** |

**Error:** `deadlock detected` — Process B waits for A's lock on T-LAST; process A waits for B's lock on T-OTHER. PostgreSQL detects the cycle and aborts one transaction (B in this case).

**SQLSTATE:** 40P01

**Prevention:** Both sessions acquire rows in the same order (T-LAST before T-OTHER). B now blocks at step 2 waiting for A to release T-LAST, and no cycle forms.

**What to retry after a deadlock:** The entire transaction, not just the failed statement. The aborted transaction's changes are gone. The application should wait briefly (with jitter) and re-execute the full booking sequence. The retry should acquire locks in a consistent order.

## 4. Optimistic check

### Implementation
```sql
-- Read reserved_seats as v_observed
SELECT reserved_seats INTO v_observed FROM trips WHERE id = p_trip_id;
-- Check status and capacity
-- Update only if reserved_seats still equals v_observed
UPDATE trips SET reserved_seats = reserved_seats + 1
WHERE id = p_trip_id AND reserved_seats = v_observed AND reserved_seats < capacity;
-- If 0 rows: stale read → raise
```

### T-TWO: Both read, A commits, B fails and retries

| Step | Session A | Session B |
|------|-----------|-----------|
| 1 | `BEGIN;` book → reads reserved_seats=0 | |
| 2 | UPDATE succeeds (0=0), reserved_seats→1, INSERT → id=1 | |
| 3 | (holds open) | `BEGIN;` book → reads reserved_seats=0 |
| 4 | | UPDATE blocks (row lock from A's UPDATE) |
| 5 | `COMMIT;` | UPDATE re-evaluates: reserved_seats=1 ≠ 0 → 0 rows |
| 6 | | **ERROR:** Optimistic check failed (stale read) |
| 7 | | `ROLLBACK;` |
| 8 | | `BEGIN;` book → reads reserved_seats=1, 1 < 2 → UPDATE succeeds → id=2 |
| 9 | | `COMMIT;` |

**Result after retry:** 2 bookings, reserved_seats=2. B's first attempt failed but the trip was not full — the stale-read detection correctly identified that the state had changed, but it did not mean the trip was full.

**Why a failed optimistic check does not mean the trip is full:** It means the reserved_seats value changed since the read. Another passenger may have booked and then rolled back, or the counter may have changed for another reason. A retry with a fresh read may still find a seat.

### T-LAST: A rolls back

B blocks on row lock, A rolls back, B's UPDATE re-evaluates with reserved_seats=0 (unchanged), optimistic check passes. B succeeds.

### ABA problem

If the count changes from 0 → 1 → 0 (a booking followed by a cancellation), the optimistic check would see `reserved_seats = 0 = observed` and succeed, unaware that changes happened in between. In this lab the missed changes are benign (the seat is genuinely available), but in general the check cannot detect intermediate modifications that happen to restore the original value.

A version column, incremented on every change to the row, would detect the ABA case because the version would be 0 → 1 → 2, never returning to its original value.

## 5. Isolation levels

### REPEATABLE READ

| Step | Session A | Session B |
|------|-----------|-----------|
| 1 | `BEGIN ISOLATION LEVEL REPEATABLE READ;` | `BEGIN ISOLATION LEVEL REPEATABLE READ;` |
| 2 | SELECT → reserved_seats=0 | SELECT → reserved_seats=0 |
| 3 | UPDATE reserved_seats = 0 + 1 → succeeds | |
| 4 | INSERT ('rr-A') → id=1 | |
| 5 | `COMMIT;` | |
| 6 | | UPDATE reserved_seats = 0 + 1 → **ERROR** |

**Error:** `could not serialize access due to concurrent update`
**SQLSTATE:** 40001

B's UPDATE finds that the row was modified by a committed concurrent transaction after B's snapshot was taken. Under REPEATABLE READ, PostgreSQL aborts the transaction rather than allowing the write to proceed on stale data.

**Why retrying only the failed statement is insufficient:** Under REPEATABLE READ the transaction's snapshot is fixed at the first query. Even if B re-reads reserved_seats, it still sees the snapshot value (0), not A's committed value (1). The entire transaction must be restarted to get a fresh snapshot.

### SERIALIZABLE

Same result: `could not serialize access due to concurrent update`, SQLSTATE 40001. After B rolls back and starts a new transaction, it reads reserved_seats=1 and correctly sees the trip is full.

**Why both look alike:** In this single-counter example, the conflict is detected through the same mechanism: the row was modified by a concurrent committed transaction. REPEATABLE READ detects this at the UPDATE level; SERIALIZABLE adds predicate-level dependency tracking that can detect anomalies even without direct row conflicts.

**Anomaly still possible under REPEATABLE READ:** Write skew. Two transactions can each read a set of rows, check a condition across them, and write to different rows without violating each other's row locks. Example: two doctors each check that at least one doctor is on call, then each removes themselves. Under REPEATABLE READ both succeed, leaving zero doctors on call. SERIALIZABLE would detect this dependency cycle.

**Does protecting this counter prove all business rules are safe?** No. A single counter serialised by row locks happens to prevent the double-booking anomaly, but multi-row business rules (such as constraints spanning multiple tables or aggregate checks) may still suffer from write skew under REPEATABLE READ.

### Handling SQLSTATE 40001

The application must catch 40001 and retry the entire transaction:
1. Roll back the failed transaction.
2. Wait briefly with random jitter to avoid thundering herd.
3. Begin a new transaction, re-read all data, re-evaluate the booking decision, and re-execute the writes.
4. Limit retries (e.g., 3 attempts). If all fail, return a "try again later" message to the passenger.

**External payment inside the retry loop:** Never. If the booking transaction is retried, the payment would be charged again. Payment should be a separate step after the booking transaction commits successfully, or use an idempotent payment API with a request ID that survives retries.

## 6. Repeated requests

### Same request concurrently (A commits)

| Step | Session A | Session B |
|------|-----------|-----------|
| 1 | `BEGIN;` book('repeat-A', 'passenger-A', 'T-TWO') | |
| 2 | No existing booking for 'repeat-A' → UPDATE, INSERT → id=1 | |
| 3 | (holds open) | `BEGIN;` book('repeat-A', 'passenger-A', 'T-TWO') → **blocks** (row lock) |
| 4 | `COMMIT;` | |
| 5 | | UPDATE succeeds (capacity=2), INSERT hits UNIQUE violation on request_id |
| 6 | | Exception handler: decrement reserved_seats, look up existing → id=1 |
| 7 | | Returns id=1, `COMMIT;` |

**Result:** 1 booking (repeat-A, passenger-A), reserved_seats=1, counts agree.

### Same request concurrently (A rolls back)

B's UPDATE blocks, A rolls back, B's UPDATE re-evaluates and succeeds. B's INSERT succeeds (no conflict — A's insert was rolled back). Returns id=2. Result: 1 booking, reserved_seats=1.

### Reuse request_id with different passenger

A books ('reuse-1', 'passenger-A', 'T-TWO') → id=1. Then ('reuse-1', 'passenger-B', 'T-TWO') → function finds existing booking with different passenger → raises error. No change to tables.

### Reuse request_id with different trip

('reuse-1', 'passenger-A', 'T-OTHER') → function finds existing booking with different trip → raises error. No change.

### Checks passed

`Single-session checks passed. Existing experiment data was restored.`

**Why a unique request ID does not stop two different requests from booking the last seat:** Two different request IDs are two different bookings. The request_id uniqueness constraint only prevents the same request from being processed twice — it does not limit how many distinct requests can target the same trip. Capacity protection comes from the conditional UPDATE, not from the request_id.

**Why checking for an existing ID before inserting is insufficient:** Between the SELECT that checks for an existing request_id and the INSERT that creates the booking, another transaction can commit a booking with the same request_id. The SELECT returns no rows, both transactions proceed to INSERT, and only one will succeed (the other gets a unique_violation). Without the database UNIQUE constraint, both could succeed, creating duplicate bookings for the same request.

## 7. AI review

### Prompt

> Review this PostgreSQL 16 booking function for concurrency and repeated-request errors. Schema:
> ```sql
> CREATE TABLE lab09.trips (
>     id text PRIMARY KEY,
>     status text NOT NULL CHECK (status IN ('Scheduled', 'Cancelled')),
>     capacity integer NOT NULL CHECK (capacity > 0),
>     reserved_seats integer NOT NULL DEFAULT 0,
>     CHECK (reserved_seats >= 0 AND reserved_seats <= capacity)
> );
> CREATE TABLE lab09.bookings (
>     id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
>     request_id text NOT NULL UNIQUE,
>     passenger_id text NOT NULL,
>     trip_id text NOT NULL REFERENCES lab09.trips(id),
>     booked_at timestamptz NOT NULL DEFAULT now()
> );
> ```
> Function (before fix):
> ```sql
> CREATE OR REPLACE FUNCTION lab09.book(...) ...
> -- In the unique_violation handler:
> EXCEPTION WHEN unique_violation THEN
>     UPDATE lab09.trips SET reserved_seats = reserved_seats - 1 WHERE id = p_trip_id;
>     SELECT id INTO v_booking_id FROM lab09.bookings WHERE request_id = p_request_id;
>     IF FOUND THEN RETURN v_booking_id; END IF;
>     RAISE;
> ```
> Here is one two-session experiment: A calls book('race-req', 'passenger-A', 'T-TWO'), holds open. B calls book('race-req', 'passenger-B', 'T-TWO'). A commits. B gets unique_violation, handler returns A's booking id=1 to passenger-B.
>
> Find one case this test does not cover. Give an exact A/B schedule and predict the final bookings, counter and any SQLSTATE. State the assumption your suggestion tests.

**Model:** Claude Opus 4.6

### AI response (relevant extract)

The unique_violation exception handler returns the existing booking's ID without verifying that the passenger_id and trip_id match. When two different passengers race with the same request_id, the handler silently returns the wrong booking to the wrong passenger.

**Suggested A/B schedule:**

1. A: `BEGIN; SELECT lab09.book('race-req', 'passenger-A', 'T-TWO');` → id=1
2. B: `BEGIN; SELECT lab09.book('race-req', 'passenger-B', 'T-TWO');` → blocks on row lock
3. A: `COMMIT;`
4. B: UPDATE succeeds (T-TWO has capacity=2), INSERT hits unique_violation
5. B: Handler decrements reserved_seats, looks up request_id='race-req', returns id=1
6. B: `COMMIT;`

**Predicted result:** Passenger-B receives booking id=1, which belongs to passenger-A. reserved_seats=1, 1 booking. Passenger-B believes they have a confirmed booking, but the booking row says passenger-A.

**Assumption tested:** The unique_violation handler must verify that the existing booking matches the current request's passenger and trip before returning its ID.

### My prediction

I agreed with the AI's prediction. The handler should raise an error when the existing booking has a different passenger or trip, not silently return the wrong booking.

### Actual output (before fix)

```
 book
------
    1       ← B received A's booking ID despite being passenger-B

  id   | reserved_seats | bookings | agree
-------+----------------+----------+-------
 T-TWO |              1 |        1 | t

 id | request_id | passenger_id | trip_id
----+------------+--------------+---------
  1 | race-req   | passenger-A  | T-TWO
```

Confirmed: B got id=1 without error, even though the booking belongs to passenger-A.

### Fix applied

Added passenger_id and trip_id verification in the unique_violation handler:
```sql
EXCEPTION WHEN unique_violation THEN
    UPDATE lab09.trips SET reserved_seats = reserved_seats - 1 WHERE id = p_trip_id;
    SELECT id, passenger_id, trip_id INTO v_existing
    FROM lab09.bookings WHERE request_id = p_request_id;
    IF FOUND THEN
        IF v_existing.passenger_id = p_passenger_id
           AND v_existing.trip_id = p_trip_id THEN
            RETURN v_existing.id;
        END IF;
        RAISE EXCEPTION 'Request ID % already used for a different booking', p_request_id;
    END IF;
    RAISE;
```

### Actual output (after fix)

```
ERROR:  Request ID race-req already used for a different booking

  id   | reserved_seats | bookings | agree
-------+----------------+----------+-------
 T-TWO |              1 |        1 | t
```

B is now correctly rejected. All supplied checks still pass.

### Conclusion

The AI identified a real bug in the unique_violation handler: it returned a booking belonging to a different passenger without verification. The experiment confirmed the predicted behaviour. The fix adds a passenger/trip match check before returning the existing booking ID. What remains untested: the case where the concurrent inserter rolls back after the handler queries but before the handler returns. In that scenario, the SELECT in the handler would find no row, and the RAISE at the end would re-raise the unique_violation — which is correct behaviour, as the booking no longer exists and the caller should retry.
