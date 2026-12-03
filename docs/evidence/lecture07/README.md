# Lecture 07 — CQRS Read Models: Evidence

## Baseline (lazy loading) — 4 routes, 9 trips

| Metric | Value |
|--------|-------|
| Executed read commands | 5 |
| Materialized routes | 4 |
| Materialized trips | 9 |

The lazy-loading baseline issues one query to load all routes, then one query per route to load its trips (1 + 4 = 5 reads). Every route and trip entity is materialized.

## Live board (eager query) — 4 routes, 9 trips

| Metric | Value |
|--------|-------|
| Executed read commands | 1 |
| Materialized routes | 0 |
| Materialized trips | 0 |

The eager implementation uses a single `GroupJoin` query that counts scheduled trips and finds the minimum departure in SQL. No `Route` or `Trip` entities are materialized because the projection creates `RouteOverviewDto` records directly.

## Live board (eager query) — 200 routes, 100,000 trips

| Metric | Value |
|--------|-------|
| Executed read commands | 1 |
| Materialized routes | 0 |
| Materialized trips | 0 |

The same single query handles the larger dataset. EF Core translates the LINQ `GroupJoin` into a SQL `LEFT JOIN … GROUP BY` with `COUNT` and `MIN` aggregates, so PostgreSQL does the counting and filtering server-side. The number of executed reads stays at 1 regardless of data size.

## Baseline (lazy loading) — 200 routes, 100,000 trips

| Metric | Value |
|--------|-------|
| Executed read commands | 201 |
| Materialized routes | 200 |
| Materialized trips | 100,000 |

Lazy loading issues 1 + 200 = 201 reads and materializes every entity. The overhead scales linearly with the number of routes, and each trip is deserialized into a C# object even though only its status and departure time are needed.

## Comparison

| | Lazy (small) | Eager (small) | Lazy (large) | Eager (large) |
|---|---:|---:|---:|---:|
| Read commands | 5 | 1 | 201 | 1 |
| Materialized routes | 4 | 0 | 200 | 0 |
| Materialized trips | 9 | 0 | 100,000 | 0 |

Lazy loading exhibits the N+1 query problem: one query per route to fetch its trips. At 200 routes this means 201 database round-trips and 100,200 materialized entities. The eager GroupJoin approach pushes counting and filtering into a single SQL query, reducing both network round-trips and memory allocation. The difference is negligible at 4 routes but significant at 200, where the eager approach avoids materializing 100,000 trip objects.

## Snapshot read — published plan

| Metric | Value |
|--------|-------|
| Executed read commands | 1 |
| Materialized routes | 0 |
| Materialized trips | 0 |

The snapshot query uses raw SQL to join `published_plans` with `published_plan_routes` in a single read. It projects directly into DTOs without materializing any `Route` or `Trip` entities, satisfying the contract requirement.
