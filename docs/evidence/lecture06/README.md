# Lecture 06 — Redis: Caching Journey Search

## 1. Start Redis

```
docker compose up -d mongo redis
docker compose exec -T redis redis-cli PING   # PONG
```

SET/GET/TTL demo: `SET stop:LAB06:STOP-NORREPORT "Norreport" EX 20`. Before expiry GET returns the value, TTL counts down. After 20s: GET returns nil, TTL returns -2.

## 2. Cache key

**Incomplete key:** `search:LAB06:CPH:STOP-NORREPORT:STOP-AIRPORT` — doesn't include the time window. Morning search gets cached, evening search returns the morning result. Wrong.

**Complete key:** `search:LAB06:v2:{city}:{from}:{to}:{start}:{end}` — all IDs URI-escaped, times in UTC ISO 8601.

| Test | Same key? | Why |
|------|-----------|-----|
| Morning vs evening | No | Different times |
| Origin/destination swapped | No | from/to reversed |
| 06:00Z vs 08:00+02:00 | Yes | Same UTC instant |
| Stop pairs A:B/C vs A/B:C | No | Colon escaped as %3A |

## 3. Cache-aside implementation

See `CachedJourneySearch.cs`: validate request, build key, GET from Redis. Hit with valid schema = return. Miss = fetch MongoDB, SET with TTL. Redis failure = fallback to MongoDB. MongoDB failure = throw (don't disguise as empty).

## 4. Test results

| Test | What happened |
|------|--------------|
| Repeat search | First = miss (MongoDB), second = hit (Redis), same result |
| Cache empty result | [] gets cached, second search returns cached [] |
| Expire result | TTL=1s, waited, next search is a miss again |
| Invalid cached values | Bad JSON, wrong schemaVersion, missing items all treated as miss |

## 5. Cancel a cached departure

Cancelled LAB05-T-OK in MongoDB. Cached search still returns it (stale). After deleting the cache key, search goes to MongoDB and returns [].

**Race condition:** Request A starts (miss), fetches from MongoDB (before cancel), admin cancels + deletes cache key, request A writes stale result back to Redis. Key is alive again with old data.

## 6. Stop Redis

Redis down: search falls back to MongoDB (with ~500ms timeout overhead). Both Redis and MongoDB down: throws error — returning [] would disguise a failure as "no departures".

## 7. Concurrent searches

| Batch | Cache | MongoDB calls |
|-------|-------|---------------|
| Batch 1 (10 reqs, cold cache) | All miss at the same time | >1 — thundering herd |
| Batch 2 (10 reqs, warm cache) | All hit | 0 |

Thundering herd: all 10 requests see a miss before any writes back to cache, so they all query MongoDB.

## 8. Seat counter

Two trips with different availability need separate keys. `0` means "sold out", `nil` means "unknown" — returning sold out for a missing key would be wrong.

Lua script: atomic check-and-decrement. First run on value=1 returns 0. Second run sees 0, rejects. No race condition because the script is atomic.

The Lua script only changes a Redis counter — it doesn't insert a booking row or process payment. It's a reservation signal, not a transaction.

## 9. What belongs in Redis

| Data | Key example | Expiry | Why |
|------|------------|--------|-----|
| Search results | `search:LAB06:v2:CPH:...` | 60s | Absorbs repeated searches, short enough for cancellations to appear |
| Trip availability | `availability:LAB06:TRIP-ONE` | 5 min | Quick sold-out check without DB hit |
| Route/stop info | `route:LAB06:LINE-M2` | 24h | Rarely changes |

60s TTL for search: short enough that cancellations show within a minute, long enough to cache popular routes during peak. Two passengers searching a minute apart share the same cache entry if they have the same search parameters.
