# Query optimization notes

Use the `Execution Time` from each of the five measured plans. Sort the five values to find the median. Record the smallest and largest as the range.

| Route | Query / active index | Median ms | Range ms | Scan / filter / sort observation | Top-node shared hit / read buffers | Check passes? |
| --- | --- | --- | --- | --- | --- | --- |
| R-7 | Baseline / primary key only | 6.584 | 6.494–10.622 | Seq Scan reads all 120,008 rows, filters 119,970 out; quicksort on 38 rows | 1007 hit / 0 read | Yes |
| R-7 | Rewrite / primary key only | 6.193 | 5.988–9.188 | Same Seq Scan, but predicate is a range comparison instead of `::date` cast; still filters 119,970 rows; quicksort on 38 | 1007 hit / 0 read | Yes |
| R-7 | Rewrite / route-only index | 1.403 | 1.260–1.771 | Bitmap Index Scan on `idx_trips_route` fetches 3,337 R-7 rows; Bitmap Heap Scan filters 3,299 by date+status; quicksort on 38 | 1011 hit / 0 read | Yes |
| R-7 | Rewrite / chosen index | 0.115 | 0.100–0.139 | Index Scan on `idx_trips_route_dep` uses route_id + departure range as Index Cond; no filter, no sort (index order matches ORDER BY); LIMIT stops after 20 | 23 hit / 0 read | Yes |
| R-0 | Baseline / primary key only | 11.919 | 11.795–11.941 | Seq Scan reads all 120,008 rows, filters 119,017 out; top-N heapsort picks 20 from 991 | 1007 hit / 0 read | Yes |
| R-0 | Rewrite / primary key only | 11.483 | 9.616–11.936 | Same Seq Scan with range predicate; still filters 119,017 rows; top-N heapsort on 991 | 1007 hit / 0 read | Yes |
| R-0 | Rewrite / route-only index | 10.471 | 8.974–14.447 | Planner chose Seq Scan (R-0 has ~90,000 rows, too many for a bitmap to help); filters 119,017; top-N heapsort | 1007 hit / 0 read | Yes |
| R-0 | Rewrite / chosen index | 0.105 | 0.098–0.114 | Index Scan on `idx_trips_route_dep`; uses route_id + departure range; no filter, no sort; LIMIT stops after 20 | 24 hit / 0 read | Yes |

## Keep or remove?

- Index sizes: route-only 832 kB; chosen index 4,408 kB
- Index to keep: `idx_trips_route_dep (route_id, scheduled_departure_utc, id) WHERE status = 'Scheduled'`
- One result that supports the decision: R-0 drops from 11.9 ms (Seq Scan, 1007 buffers) to 0.1 ms (Index Scan, 24 buffers). The route-only index cannot help R-0 at all because 75% of trips belong to that route, so the planner ignores it. The composite partial index helps both routes equally.
- One alternative rejected, and why: The route-only index (`route_id`) helps R-7 (from 6.6 ms to 1.4 ms) but does nothing for R-0 because the planner falls back to Seq Scan when the selectivity is too low. It also still requires a sort step because the index order does not match `ORDER BY scheduled_departure_utc, id`.
- What changes when a scheduled departure is inserted, rescheduled or cancelled? An INSERT of a Scheduled trip adds one entry to the index. A reschedule (UPDATE of `scheduled_departure_utc`) moves the entry within the index. A cancellation (UPDATE of `status` from `Scheduled` to `Cancelled`) removes the entry from the partial index because the row no longer satisfies `WHERE status = 'Scheduled'`. The index is 4.4 MB, about 1.7x the size of the route-only index, so each write touches a slightly larger B-tree, but the partial condition keeps it smaller than a full three-column index would be.
- Your AI prompt: "I have a PostgreSQL 17 table `lab08.trips (id bigint PK, route_id text, scheduled_departure_utc timestamptz, status text CHECK ('Scheduled','Cancelled'))` with 120,008 rows. The query finds the first 20 scheduled departures for a given route on a given UTC day: `SELECT id, route_id, scheduled_departure_utc, status FROM lab08.trips WHERE route_id = :route_id AND status = 'Scheduled' AND scheduled_departure_utc >= :day::timestamptz AND scheduled_departure_utc < (:day + 1)::timestamptz ORDER BY scheduled_departure_utc, id LIMIT 20`. The only existing index is the primary key on `id`. Suggest one candidate index. Explain how it eliminates the sort and reduces buffer access."
- One AI suggestion accepted, changed or rejected, and the check that decided it: The AI suggested `CREATE INDEX ON lab08.trips (route_id, scheduled_departure_utc, id) WHERE status = 'Scheduled'`. I accepted this suggestion. The partial condition was the key insight: it excludes cancelled trips from the index, keeping it smaller and matching the query's `status = 'Scheduled'` filter. The `check` command confirmed all four route/limit combinations return the same rows in the same order. The plan confirms Index Scan with no Filter and no Sort nodes, and buffers dropped from 1007 to 23-24.

## Partitioning

| Read | Plain-table plan | Partitions actually accessed | Same result? |
| --- | --- | --- | --- |
| October count | Index Only Scan on `validations_plain_pkey` (198 buffers, 4.9 ms) | Partitioned: Seq Scan on `validations_oct` only (261 buffers, 4.5 ms) | Yes (40,889) |
| Ticket 100 history | Seq Scan on `validations_plain` filtering 119,988 rows (765 buffers, 4.3 ms) | Append -> Seq Scan on all three partitions: `validations_sep` (253 buf), `validations_oct` (261 buf), `validations_nov` (252 buf) = 766 total buffers, 3.4 ms | Yes (12 events, 0 differences) |

Would you choose monthly partitions for reporting, ticket support, or monthly retention? Refer to the plans.

**Monthly reporting:** Partitioning helps modestly. The plain table already benefits from an Index Only Scan on its `(validated_utc, id)` primary key, reading only 198 buffers. The partitioned layout uses a Seq Scan on `validations_oct` alone (261 buffers) because partition pruning eliminates September and November entirely. The October partition has fewer rows to scan than the full table, so no index is needed. Both are fast, but partitioning lets the planner skip irrelevant months without an index lookup.

**Ticket support (ticket 100 lookup):** Partitioning does not help. Because the query filters on `ticket_id` without a date range, PostgreSQL must scan all three partitions (`validations_sep`, `validations_oct`, `validations_nov`) with Seq Scans that together touch 766 buffers -- essentially the same as the plain table's 765 buffers. The partitioned layout adds an Append node and three sequential scans instead of one. Neither layout has an index on `ticket_id`, so both do a full scan.

**Monthly retention (dropping old data):** This is where partitioning shines. To remove September data, the operator can run `DROP TABLE lab08.validations_sep` or `ALTER TABLE lab08.validations_by_month DETACH PARTITION lab08.validations_sep`, which is instantaneous regardless of the number of rows. On the plain table, `DELETE FROM validations_plain WHERE validated_utc < '2026-10-01'` must scan and delete ~39,570 rows individually, generate WAL, and leave dead tuples for VACUUM. Partitioning is worth adopting if the operator regularly removes old months.
