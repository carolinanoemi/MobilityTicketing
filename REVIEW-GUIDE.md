# MobilityTicketing — Final Review Guide

## Commit and setup

- **Repo:** `https://github.com/carolinanoemi/MobilityTicketing`
- **Commit:** _(fill in after pushing)_

```bash
git clone https://github.com/carolinanoemi/MobilityTicketing.git
cd MobilityTicketing
docker compose up -d

# Lecture 9 (concurrency):
docker compose -f compose-concurrency.yaml up -d

# Lecture 10 (replica set):
docker compose -f compose-replica-set.yaml up -d

# Lecture 11 (cloud storage):
docker compose -f compose-cloud-storage.yaml up -d
```

Reset any lab: `docker compose -f <file> down` then `up -d`.

---

## Topic links

### 1. NoSQL — Journey-search document model

| Item | Location |
|------|----------|
| Document model | [`database/mongodb/lecture05/setup.js`](database/mongodb/lecture05/setup.js) |
| Search queries | [`database/mongodb/lecture05/search.js`](database/mongodb/lecture05/search.js) |
| Updates | [`database/mongodb/lecture05/updates.js`](database/mongodb/lecture05/updates.js) |
| Growth test | [`database/mongodb/lecture05/growth.js`](database/mongodb/lecture05/growth.js) |
| Alternative model | [`database/mongodb/lecture05/alternative.js`](database/mongodb/lecture05/alternative.js) |
| Validation | [`database/mongodb/lecture05/validation.js`](database/mongodb/lecture05/validation.js) |

Journeys embed stops and trips inline — one query gets a full journey, no joins needed. Trade-off: updating a stop name means touching every journey that has it.

### 2. Key-value stores — Redis cache

| Item | Location |
|------|----------|
| Cached search | [`database/redis/lecture06/CacheLab/CachedJourneySearch.cs`](database/redis/lecture06/CacheLab/CachedJourneySearch.cs) |
| Mongo source | [`database/redis/lecture06/CacheLab/MongoJourneySearch.cs`](database/redis/lecture06/CacheLab/MongoJourneySearch.cs) |
| Lua script | [`database/redis/lecture06/decrement_if_positive.lua`](database/redis/lecture06/decrement_if_positive.lua) |
| Evidence | [`docs/evidence/lecture06/README.md`](docs/evidence/lecture06/README.md) |

TTL-based expiry. On cache miss or Redis failure, falls back to MongoDB.

### 3. CQRS — Route overview read models

| Item | Location |
|------|----------|
| Eager read model | [`src/MobilityTicketing.Lecture07/Queries/EagerRouteOverviewQuery.cs`](src/MobilityTicketing.Lecture07/Queries/EagerRouteOverviewQuery.cs) |
| Lazy read model | [`src/MobilityTicketing.Lecture07/Queries/LazyRouteOverviewQuery.cs`](src/MobilityTicketing.Lecture07/Queries/LazyRouteOverviewQuery.cs) |
| Snapshot query | [`src/MobilityTicketing.Lecture07/Queries/SnapshotQuery.cs`](src/MobilityTicketing.Lecture07/Queries/SnapshotQuery.cs) |
| DB context | [`src/MobilityTicketing.Lecture07/Data/`](src/MobilityTicketing.Lecture07/Data/) |
| Tests | [`tests/MobilityTicketing.Lecture07.Tests/`](tests/MobilityTicketing.Lecture07.Tests/) |

Eager pre-computes the view on each write (slower writes, instant reads). Lazy recomputes on demand. For schedules that change rarely but get queried a lot, eager wins.

### 4. Query optimization — Departure search

| Item | Location |
|------|----------|
| Baseline query | [`queries/baseline.sql`](queries/baseline.sql) |
| Rewritten query | [`queries/candidate.sql`](queries/candidate.sql) |
| Indexes | [`queries/indexes.sql`](queries/indexes.sql) |
| Partitioning | [`queries/partitioning.sql`](queries/partitioning.sql) |
| Measurements | [`docs/evidence.md`](docs/evidence.md) |
| EXPLAIN plans | [`docs/baseline-r0.txt`](docs/baseline-r0.txt), [`docs/baseline-r7.txt`](docs/baseline-r7.txt), etc. |

Partial composite index `(route_id, scheduled_departure_utc, id) WHERE status = 'Scheduled'` dropped R-0 from 11.9 ms to 0.1 ms. The simple route-only index didn't help R-0 because 75% of rows match, so Postgres just does a Seq Scan anyway.

### 5. Transactions — Last-seat booking

| Item | Location |
|------|----------|
| Final booking function | [`sql/book.sql`](sql/book.sql) |
| Unsafe variants | [`sql/unsafe-read.sql`](sql/unsafe-read.sql), [`sql/unsafe-write.sql`](sql/unsafe-write.sql) |
| Locking variants | [`sql/variants/`](sql/variants/) |
| Check script | [`sql/check.sql`](sql/check.sql) |
| Schema | [`database-concurrency/setup.sql`](database-concurrency/setup.sql) |
| Evidence | [`docs-concurrency/evidence.md`](docs-concurrency/evidence.md) |

`book()` uses a conditional UPDATE (`WHERE reserved_seats < capacity AND status = 'Scheduled'`) + unique request_id for idempotency. No explicit locks needed.

---

## Two decisions worth discussing

### 1. Conditional UPDATE vs row lock for booking

We went with the conditional UPDATE instead of `SELECT FOR UPDATE`. It's a single atomic statement — the DB checks the WHERE on the current row state, so two concurrent transactions can't both succeed. No deadlock risk either, unlike row locks which need two round trips and can deadlock if rows are locked in different order.

See [`docs-concurrency/evidence.md`](docs-concurrency/evidence.md), Tasks 2 and 3.

### 2. Partial composite index vs route-only index

We used `(route_id, scheduled_departure_utc, id) WHERE status = 'Scheduled'` instead of just `(route_id)`. Route R-0 has 75% of all trips, so the planner ignores a route-only index (too many matching rows). The composite index covers the time sort too, and the `WHERE` clause keeps it smaller by excluding cancelled trips.

See [`docs/evidence.md`](docs/evidence.md) — R-0 went from 10.5 ms (Seq Scan) to 0.1 ms (Index Scan).

---

## One limitation

**Redis cache can show stale data.** With TTL-based expiry, users might see a cancelled trip as still available. The booking layer catches it (conditional UPDATE rejects it), but the user experience isn't great. A possible fix would be event-driven invalidation — publish a Redis DEL when a trip changes — but that couples the write path to the cache, adding a failure point. We'd need to measure whether the reduced staleness is worth the added complexity.
