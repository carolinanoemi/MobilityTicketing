# Lecture 07 — Snapshot Storage Design

## Chosen design: Header + detail rows

The snapshot is stored as two relational tables: `published_plans` holds the plan identity, time window and publication timestamp; `published_plan_routes` holds one row per route with the displayed values at the time of publication. The detail rows reference the header with a foreign key.

## Why not a JSON document?

A JSON column would store the entire snapshot in one row, making the write simpler (a single INSERT) and the read a single-row fetch. However, it pushes the route structure into an opaque blob that PostgreSQL cannot index or validate. Adding a constraint on the number of routes, or querying across snapshots for a specific route, would require JSON path expressions.

## Why header + detail rows?

The relational layout keeps each displayed value in its own column, so PostgreSQL enforces types and NOT NULL constraints at the storage level. The read query joins the two tables in a single round-trip and materializes only the snapshot entities, not `Route` or `Trip` objects, which satisfies the contract's requirement of one database read with zero source-entity materialization. The composite primary key `(plan_id, route_id)` prevents duplicate route entries within a plan. The foreign key to `published_plans` ensures detail rows cannot exist without a header, and a rolled-back transaction removes both atomically.

The trade-off is two INSERT statements per publish instead of one. At the scale of this lab (4–200 routes per plan), the extra writes are negligible compared to the read-side benefits.
