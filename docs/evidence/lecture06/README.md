# Lecture 06 — Redis: Caching Journey Search

## 1. Start Redis

```
docker compose up -d mongo redis
docker compose exec -T redis redis-cli PING
# → PONG
```

### SET / GET / TTL demo

```
SET stop:LAB06:STOP-NORREPORT "Norreport" EX 20
GET stop:LAB06:STOP-NORREPORT   → "Norreport"
TTL stop:LAB06:STOP-NORREPORT   → (seconds remaining)
# After 20s:
GET stop:LAB06:STOP-NORREPORT   → (nil)
TTL stop:LAB06:STOP-NORREPORT   → -2
```

Before expiry, `GET` returns the value and `TTL` shows the countdown.
After expiry, `GET` returns `nil` and `TTL` returns `-2` (key does not exist).

---

## 2. Cache key

### Incomplete key problem

Key used: `search:LAB06:CPH:STOP-NORREPORT:STOP-AIRPORT`

| Search | Result |
|--------|--------|
| Morning 06:00–07:00 (stored) | LAB05-T-OK |
| Evening 18:00–19:00 (uncached) | [] |
| GET incomplete key after evening search | Still returns morning result with LAB05-T-OK |

The incomplete key allowed the evening search to receive the morning result because
the key does not include the time window. Any search for the same route gets the same
cached value regardless of when the passenger wants to travel.

### Complete key

Format: `search:LAB06:v2:{city}:{from}:{to}:{start}:{end}`

All IDs are URI-escaped with `Uri.EscapeDataString()` and times are converted to UTC ISO 8601.

| Test | Keys match? | Why |
|------|-------------|-----|
| Morning vs evening | No | Different start/end times |
| Origin vs destination reversed | No | from and to are swapped |
| 06:00Z vs 08:00+02:00 | Yes | Both convert to the same UTC instant |
| Stop pairs A:B/C vs A/B:C | No | The colon inside the ID is escaped as `%3A` |

---

## 3. Cache-aside implementation

See `CachedJourneySearch.cs`:

1. **Validate** the request (empty IDs, end <= start)
2. **Build** the complete cache key
3. **GET** from Redis — if hit and valid JSON with schemaVersion=2, return without MongoDB
4. **On miss/invalid**: fetch from MongoDB, **SET** result with expiry
5. **On Redis failure**: proceed to MongoDB, return result even if cache write fails
6. **On MongoDB failure**: throw (do not disguise with `[]`)

Cache format:
```json
{
  "schemaVersion": 2,
  "cachedAtUtc": "2026-10-02T08:00:00.0000000Z",
  "items": [...]
}
```

---

## 4. Test results

### Test A: Repeat a search

| Request | Source | Trip IDs | MongoDB calls | Time |
|---------|--------|----------|---------------|------|
| Morning #1 | miss → MongoDB | LAB05-T-OK | 1 | ~ms |
| Morning #2 | hit → Redis | LAB05-T-OK | 1 (no new call) | ~ms |

### Test B: Cache an empty result

| Request | Source | Trip IDs | Note |
|---------|--------|----------|------|
| Evening #1 | miss → MongoDB | (none) | [] is cached |
| Evening #2 | hit → Redis | (none) | Returns cached [] |

### Test C: Expire a result

Set TTL to 1 second, waited for expiry (TTL → -2).
Next search is a cache miss, fetches from MongoDB and stores a new cached value.

### Test D: Invalid cached values

| Stored value | Behaviour |
|-------------|-----------|
| `not-json` | invalid → fetch from MongoDB |
| `{"schemaVersion":1,...}` | invalid (wrong version) → fetch from MongoDB |
| `{"schemaVersion":2,"cachedAtUtc":"..."}` (no items) | invalid (missing items) → fetch from MongoDB |

---

## 5. Cancel a cached departure

| Step | Search result |
|------|--------------|
| Cached morning search | LAB05-T-OK (from cache) |
| Cancel LAB05-T-OK in MongoDB | — |
| Uncached search after cancel | [] |
| Cached search before expiry/deletion | LAB05-T-OK (stale cache) |
| Delete morning key, then cached search | [] (fetches from MongoDB) |

### What the passenger saw

**Before deletion**: The passenger still sees LAB05-T-OK as available, even though it has been cancelled in MongoDB. They might try to book a cancelled trip.

**After deletion**: The cache entry is gone, so the next search goes to MongoDB and correctly returns no results.

### What if MongoDB had not received the cancellation yet?

The search would return LAB05-T-OK from either source. The inconsistency would exist in the source data, not just the cache.

### Why an in-progress search could write an old result back after deletion

This is a race condition:

1. Request A starts, checks Redis → miss
2. Request A fetches from MongoDB → gets LAB05-T-OK (before cancel)
3. Admin cancels LAB05-T-OK in MongoDB
4. Admin deletes the cache key
5. Request A writes its (now stale) result back to Redis

The key is alive again with old data because step 5 happened after step 4.
This is the classic **delete-then-write race** in cache invalidation.

---

## 6. Stop Redis

### Test A: Redis unavailable

```
docker compose stop redis
```

| Behaviour | Detail |
|-----------|--------|
| Cache read | Fails → prints "cache unavailable" |
| Search result | Returns from MongoDB |
| Elapsed time | Includes Redis timeout (~500ms) + MongoDB query |

### Test B: Redis and MongoDB unavailable

```
docker compose stop mongo
```

The search fails visibly with an error instead of returning `[]`.
An empty list would disguise a service failure as "no departures found".

### Restore

```
docker compose start mongo redis
```

Search works normally again.

---

## 7. Concurrent searches

| Batch | Cache state | MongoDB calls | Expected |
|-------|-------------|---------------|----------|
| Batch 1 (10 requests) | Cold | >1 | Multiple requests check Redis before any writes back |
| Batch 2 (10 requests) | Warm | 0 | All served from cache |

The first batch calls MongoDB more than once because all 10 requests check Redis
at nearly the same time, all see a miss, and all call MongoDB before any of them
has written the result to Redis. This is the **thundering herd** / **cache stampede** problem.

---

## 8. Seat counter

### Two counts

```
SET availability:LAB06:TRIP-ONE 0 EX 60
SET availability:LAB06:TRIP-TWO 10 EX 60
```

One key per route+date cannot describe both trips because the two trips have different
seat counts. Each trip needs its own key.

After deleting a key, `GET` returns `nil`. This is different from a stored `0`:
- `0` means "we know there are no seats"
- `nil` means "we don't know" (availability unknown)

The distinction matters: returning "sold out" for a missing key would be wrong if
the data simply hasn't been loaded yet.

### Lua script results

| Initial value | First run | Second run | Stored value |
|---------------|-----------|------------|--------------|
| 1 | 0 (decremented) | -1 (rejected: already 0) | 0 |
| (deleted key) | error: "availability unknown" | — | — |

The script is **atomic**: no other request can read or change the counter between the
check and the decrement. This prevents overselling.

### Did the script complete a purchase?

No. The Lua script only changed a Redis counter. It did not:
- Insert a row in PostgreSQL
- Create a ticket record
- Process a payment

The counter is a **reservation signal**, not a transaction. A complete ticket purchase
requires a database write and payment confirmation. If the purchase fails, the counter
must be restored. Redis alone cannot guarantee consistency with the booking system.

---

## 9. What belongs in Redis

| Data | Example key | Example value | Source DB | Chosen expiry | Updated by | Invalidation |
|------|-------------|---------------|-----------|---------------|------------|-------------|
| Search results | `search:LAB06:v2:CPH:...` | `{"schemaVersion":2,"items":[...]}` | MongoDB | 60 seconds | Cache-aside on search | Delete on trip cancel/schedule change |
| Trip availability | `availability:LAB06:TRIP-ONE` | `10` (integer) | PostgreSQL | 5 minutes | Lua decrement on booking, SET on sync | Re-sync from PostgreSQL periodically |
| Route information | `route:LAB06:LINE-M2` | `{"name":"M2","stops":[...]}` | PostgreSQL | 24 hours | Background job | Delete on route change |
| Stop information | `stop:LAB06:STOP-NORREPORT` | `{"name":"Norreport","lat":55.68}` | PostgreSQL | 24 hours | Background job | Delete on stop update |

### Chosen expiry for journey search outside the lab

**60 seconds.** Short enough that cancellations and schedule changes appear within a
minute, long enough to absorb repeated searches for popular routes. During peak hours,
most passengers search within the same minute, so they share a cache entry.

A result can still be outdated if a trip is cancelled in the seconds after caching.
The 60-second window is acceptable because booking validation should check MongoDB
anyway — the cache saves read load, not consistency guarantees.

### Will two passengers searching a minute apart share a cache entry?

Yes, if they search for the same city, origin, destination and time window, and the
first passenger's cached result hasn't expired yet. The cache key is deterministic:
same inputs produce the same key, so the second passenger gets a cache hit.
