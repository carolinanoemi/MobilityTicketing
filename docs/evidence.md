# Query optimization notes

| Route | Query / index | Median ms | Range ms | Scan type | Buffers | Check? |
| --- | --- | --- | --- | --- | --- | --- |
| R-7 | Baseline / PK only | 6.584 | 6.494–10.622 | Seq Scan, filters 119,970 rows, quicksort | 1007 | Yes |
| R-7 | Rewrite / PK only | 6.193 | 5.988–9.188 | Seq Scan, range predicate instead of ::date cast | 1007 | Yes |
| R-7 | Rewrite / route-only index | 1.403 | 1.260–1.771 | Bitmap Index Scan, filters 3,299 by date+status | 1011 | Yes |
| R-7 | Rewrite / chosen index | 0.115 | 0.100–0.139 | Index Scan, no filter, no sort, LIMIT stops at 20 | 23 | Yes |
| R-0 | Baseline / PK only | 11.919 | 11.795–11.941 | Seq Scan, filters 119,017, top-N heapsort | 1007 | Yes |
| R-0 | Rewrite / PK only | 11.483 | 9.616–11.936 | Seq Scan with range predicate | 1007 | Yes |
| R-0 | Rewrite / route-only index | 10.471 | 8.974–14.447 | Planner chose Seq Scan anyway (R-0 has ~90k rows) | 1007 | Yes |
| R-0 | Rewrite / chosen index | 0.105 | 0.098–0.114 | Index Scan, no filter/sort, LIMIT at 20 | 24 | Yes |

## Keep or remove?

Index sizes: route-only 832 kB, chosen 4,408 kB.

Keeping: `idx_trips_route_dep (route_id, scheduled_departure_utc, id) WHERE status = 'Scheduled'`

R-0 drops from 11.9 ms to 0.1 ms. The route-only index can't help R-0 because 75% of rows match that route, so the planner ignores it. The composite partial index works for both routes.

Rejected alternative: route-only index helps R-7 (6.6 ms to 1.4 ms) but doesn't help R-0 and still needs a sort step.

Write impact: INSERT adds one entry, reschedule moves it, cancellation removes it from the partial index (row no longer matches `WHERE status = 'Scheduled'`). Index is 4.4 MB — slightly bigger B-tree per write, but partial condition keeps it smaller than a full index.

AI prompt: Asked for a candidate index on the trips table. AI suggested the partial composite index. Accepted — the `WHERE status = 'Scheduled'` was the key insight. Check confirmed same rows in same order, plan shows no Filter/Sort nodes, buffers dropped from 1007 to 23-24.

## Partitioning

| Read | Plain table | Partitioned | Same result? |
| --- | --- | --- | --- |
| October count | Index Only Scan, 198 buf, 4.9 ms | Seq Scan on oct only, 261 buf, 4.5 ms | Yes (40,889) |
| Ticket 100 history | Seq Scan, 765 buf, 4.3 ms | Append over all 3 partitions, 766 buf, 3.4 ms | Yes (12 events) |

**Reporting:** Partitioning helps a bit — pruning skips irrelevant months without needing an index.

**Ticket support:** Doesn't help — no date filter means all partitions get scanned anyway. Same total buffers.

**Retention:** This is where it shines — `DROP TABLE validations_sep` is instant vs deleting ~40k rows with WAL + vacuum on the plain table.
