# MobilityTicketing — Final Review Guide

## Submitted commit and setup

- **Repository:** `https://github.com/carolinanoemi/MobilityTicketing`
- **Commit:** _(fill in after pushing)_

### Setup instructions

```bash
# Clone and start the base services (PostgreSQL + MongoDB + Redis)
git clone https://github.com/carolinanoemi/MobilityTicketing.git
cd MobilityTicketing
docker compose up -d

# For lecture 9 (concurrency control):
docker compose -f compose-lecture09.yaml up -d

# For lecture 10 (MongoDB replica set):
docker compose -f compose-lecture10.yaml up -d

# For lecture 11 (S3 + PostgreSQL report workflow):
docker compose -f compose-lecture11.yaml up -d
```

Reset any lab by running `docker compose -f <compose-file> down` then `up -d` again.

---

## Topic links

### 1. NoSQL databases — Journey-search document model

| Item | Location |
|------|----------|
| Document model & setup | [`database/mongodb/lecture05/setup.js`](database/mongodb/lecture05/setup.js) |
| Search queries | [`database/mongodb/lecture05/search.js`](database/mongodb/lecture05/search.js) |
| Update handling | [`database/mongodb/lecture05/updates.js`](database/mongodb/lecture05/updates.js) |
| Growth / boundary test | [`database/mongodb/lecture05/growth.js`](database/mongodb/lecture05/growth.js) |
| Alternative model | [`database/mongodb/lecture05/alternative.js`](database/mongodb/lecture05/alternative.js) |
| Validation rules | [`database/mongodb/lecture05/validation.js`](database/mongodb/lecture05/validation.js) |

**Document boundary:** Journeys embed their stops and trips inline. This matches the read pattern (one query returns a complete journey) and avoids joins. A route change (new stop added) updates one document; the trade-off is that a stop name change must fan out to every journey containing that stop.

### 2. Key-value stores — Redis cache

| Item | Location |
|------|----------|
| Cached journey search | [`database/redis/lecture06/CacheLab/CachedJourneySearch.cs`](database/redis/lecture06/CacheLab/CachedJourneySearch.cs) |
| Mongo source search | [`database/redis/lecture06/CacheLab/MongoJourneySearch.cs`](database/redis/lecture06/CacheLab/MongoJourneySearch.cs) |
| Lua script (atomic decrement) | [`database/redis/lecture06/decrement_if_positive.lua`](database/redis/lecture06/decrement_if_positive.lua) |
| Evidence & experiments | [`docs/evidence/lecture06/README.md`](docs/evidence/lecture06/README.md) |

**Freshness and failure:** Cache entries use a TTL so stale data expires automatically. On a cache miss or Redis failure, the app falls back to MongoDB — availability over consistency for read-only search.

### 3. Database design optimization — Route overview (CQRS read models)

| Item | Location |
|------|----------|
| Eager read model | [`src/MobilityTicketing.Lecture07/Queries/EagerRouteOverviewQuery.cs`](src/MobilityTicketing.Lecture07/Queries/EagerRouteOverviewQuery.cs) |
| Lazy read model | [`src/MobilityTicketing.Lecture07/Queries/LazyRouteOverviewQuery.cs`](src/MobilityTicketing.Lecture07/Queries/LazyRouteOverviewQuery.cs) |
| Snapshot query | [`src/MobilityTicketing.Lecture07/Queries/SnapshotQuery.cs`](src/MobilityTicketing.Lecture07/Queries/SnapshotQuery.cs) |
| DB context & read models | [`src/MobilityTicketing.Lecture07/Data/`](src/MobilityTicketing.Lecture07/Data/) |
| Tests | [`tests/MobilityTicketing.Lecture07.Tests/`](tests/MobilityTicketing.Lecture07.Tests/) |

**Access pattern → design:** The route overview is read far more than written. The eager read model pre-computes the view on each write, trading write-time cost for instant reads. The lazy model recomputes on demand. The choice depends on read/write ratio — for a schedule that changes daily but is queried thousands of times, eager wins.

### 4. Query optimization — Departure search

| Item | Location |
|------|----------|
| Baseline query | [`queries/baseline.sql`](queries/baseline.sql) |
| Rewritten query | [`queries/candidate.sql`](queries/candidate.sql) |
| Index definitions | [`queries/indexes.sql`](queries/indexes.sql) |
| Partitioning experiment | [`queries/partitioning.sql`](queries/partitioning.sql) |
| Measurements & analysis | [`docs/evidence.md`](docs/evidence.md) |
| EXPLAIN plans | [`docs/baseline-r0.txt`](docs/baseline-r0.txt), [`docs/baseline-r7.txt`](docs/baseline-r7.txt), etc. |

**Key result:** A partial composite index `(route_id, scheduled_departure_utc, id) WHERE status = 'Scheduled'` reduced R-0 from 11.9 ms (Seq Scan, 1007 buffers) to 0.1 ms (Index Scan, 24 buffers). The route-only index cannot help R-0 because 75% of rows match, so the planner falls back to Seq Scan.

### 5. Transactions — Last-seat booking and concurrency

| Item | Location |
|------|----------|
| Final booking function | [`sql/book.sql`](sql/book.sql) |
| Unsafe variants | [`sql/unsafe-read.sql`](sql/unsafe-read.sql), [`sql/unsafe-write.sql`](sql/unsafe-write.sql) |
| Locking variants | [`sql/variants/`](sql/variants/) (conditional, row-lock, table-lock, advisory-lock, optimistic) |
| Check script | [`sql/check.sql`](sql/check.sql) |
| Schema | [`database-l09/setup.sql`](database-l09/setup.sql) |
| Evidence & experiments | [`docs-l09/evidence.md`](docs-l09/evidence.md) |

**Invariant protection:** The final `book()` function uses a conditional UPDATE (`WHERE reserved_seats < capacity AND status = 'Scheduled'`) combined with a unique request_id constraint for idempotency. This prevents double bookings without explicit locks, while handling repeated requests safely.

---

## Two decisions worth discussing

### 1. Conditional UPDATE vs. explicit row lock for the last-seat booking

**Choice:** Conditional UPDATE (`UPDATE trips SET reserved_seats = reserved_seats + 1 WHERE reserved_seats < capacity`).

**Alternative:** `SELECT FOR UPDATE` row lock — read the row, check capacity, then update.

**Why conditional UPDATE fits MobilityTicketing:** It is a single atomic statement. The database evaluates the WHERE clause on the current row state, so two concurrent transactions cannot both see `reserved_seats < capacity` and both succeed. It also avoids the deadlock risk of holding locks across multiple statements. The row-lock approach requires two round trips and can deadlock if transactions lock rows in different orders.

**Evidence:** [`docs-l09/evidence.md`](docs-l09/evidence.md), Task 2 (conditional update) and Task 3 (row/table/advisory locks). The conditional variant passes all concurrency checks without deadlock risk. The row-lock variant works but adds complexity and latency.

### 2. Partial composite index over route-only index for departure search

**Choice:** `(route_id, scheduled_departure_utc, id) WHERE status = 'Scheduled'` — a partial, composite, covering index.

**Alternative:** A simple `(route_id)` index.

**Why the composite index fits MobilityTicketing:** Route R-0 carries 75% of all trips. A route-only index doesn't help because the planner ignores it when selectivity is too low. The composite index includes the departure time, eliminating both the filter and the sort. The `WHERE status = 'Scheduled'` partial condition excludes cancelled trips, keeping the index 4.4 MB instead of larger.

**Evidence:** [`docs/evidence.md`](docs/evidence.md), measurements table. R-0 with route-only index: 10.5 ms (Seq Scan, planner ignores index). R-0 with composite index: 0.1 ms (Index Scan, 24 buffers). The check script confirms identical results.

---

## One limitation or open question

**Cache invalidation lag in the Redis journey search.** The TTL-based approach means users can see stale journey results for up to the TTL duration after a schedule change (e.g. a cancelled trip still showing as available). For MobilityTicketing, this is acceptable for browsing but problematic if the user then tries to book a cancelled trip — the booking will fail at the transaction layer (the conditional UPDATE rejects it), but the user experience is poor.

**What we would check:** Whether an event-driven invalidation (publish a Redis `DEL` when a trip status changes) reduces the staleness window without overloading Redis. The trade-off is coupling the write path to the cache, which adds a failure point. We would measure the invalidation latency vs. TTL-based expiry and check whether the booking rejection rate drops.
