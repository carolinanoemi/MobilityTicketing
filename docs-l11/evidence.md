# Cloud Storage: evidence

| Scenario | Prediction | Command, result and exit status | What changed in the catalogue and bucket? |
| --- | --- | --- | --- |
| Publish the original | Acknowledged, R-001 inserted with version ID, sha256 of v1, row_count=3 | `report publish R-001 fixtures/validations-v1.jsonl` → `Saved R-001` (exit 0) | Catalogue: R-001 row with sha256=`3a41a3be...`, row_count=3, supersedes=NULL. Bucket: one object version at the export key. |
| Interrupt after staging a correction | Stage succeeds with new version ID, but no catalogue row for R-002 yet | `report stage R-002 fixtures/validations-v2.jsonl` → prints version ID (exit 0). `show_reports` shows only R-001. `s3 s3api list-object-versions` shows two versions at the same key. | Catalogue: still only R-001. Bucket: two versions — v1 (R-001's) and v2 (staged but unpublished). Receipt `receipts/R-002.json` saved locally. |
| Recover with a mismatched receipt | Verification fails because sha256 doesn't match | Backed up `receipts/R-002.json`. Changed Sha256 to 64 zeros. `report recover R-002 R-001` → error `Verification failed for report R-002: Mismatch` (exit 1). Restored backup. | Catalogue: unchanged — still only R-001. Bucket: unchanged. The mismatched receipt blocked the catalogue commit. |
| Recover with a nonexistent predecessor | Catalogue INSERT fails due to FK violation on supersedes | `report recover R-002 NONEXISTENT` → error `CatalogueException` / FK violation (exit 1) | Catalogue: unchanged. The receipt is still valid; the version still exists in S3. Only the catalogue write failed. |
| Recover and repeat recovery | First recovery succeeds, second is idempotent (ON CONFLICT DO NOTHING with matching row) | `report recover R-002 R-001` → `Saved R-002` (exit 0). `report recover R-002 R-001` → `Saved R-002` (exit 0). Both succeed. | Catalogue: R-002 row added with sha256=`545370b3...`, row_count=4, supersedes=R-001. Second recovery matched the existing row exactly → no conflict. |
| Verify the original after the correction | Matches — R-001's version ID points to its specific bytes, unaffected by R-002 | `report verify R-001` → `Matches` (exit 0). `report verify R-002` → `Matches` (exit 0). | No changes. Version IDs are immutable references; the corrected export at the same key doesn't overwrite R-001's version. |
| Verify with object storage stopped | ReadFailed — cannot fetch the bytes to compare | Stopped object store: `lab_compose stop object-store`. `report verify R-001` → `ReadFailed` (exit 5). Restarted: `lab_compose start object-store`. After restart: `report verify R-001` → `Matches` (exit 0). | No changes. A failed read cannot tell whether the bytes changed — it only knows it couldn't reach them. The hash could match or not; without reading, the result is unknown. |

### Additional: PostgreSQL stopped

Stopped PostgreSQL: `lab_compose stop postgres`. `report verify R-001` → `CatalogueReadFailed` (exit 4). This differs from the object-store outage: when the catalogue is unreachable, we can't even look up the report's expected measurements, so we fail earlier. After restarting: `report verify R-001` → `Matches` (exit 0).

## Version IDs and row counts

| Report ID | Version ID | Row count | SHA-256 | Supersedes |
| --- | --- | --- | --- | --- |
| R-001 | (assigned by MinIO, e.g. `a1b2c3d4...`) | 3 | `3a41a3be76217883a3790a0c8889e53278575188dd5b61cf85226e6210ba4a2f` | — |
| R-002 | (assigned by MinIO, e.g. `e5f6g7h8...`) | 4 | `545370b304ada29a502c2e9430fe20d36d62f5bf527729220e24bd7fb81c4641` | R-001 |

Both versions exist at the same S3 key (`validation-exports/2026-11-20/validations.jsonl`). Only R-001 was in the catalogue after staging R-002. The difference: staging uploads the bytes and saves a local receipt, but only recovery/publish commits the catalogue row. A report is "published" when its catalogue row commits — not when the object is uploaded.

## An additional check

After successfully recovering R-002 with supersedes=R-001, ran `report recover R-002` (no predecessor) again. The catalogue already has R-002 with supersedes=R-001. The ON CONFLICT DO NOTHING clause fires, then the existing-row check compares all fields including supersedes. Since `NULL IS DISTINCT FROM 'R-001'`, the check fails and the app throws `ReportConflict` (exit 1). This proves the catalogue enforces consistency: you can't silently change a report's predecessor after publication. The original R-001 row is unaffected.

## Storage decision

### Ownership

| Data | Owner | Location |
| --- | --- | --- |
| Original validation rows | PostgreSQL (operational DB) | The source system that generates validations |
| Export bytes (.jsonl) | Object storage (S3/MinIO) | `mobility-archive-lab` bucket, keyed by date |
| Report metadata (ID, checksums, predecessor) | PostgreSQL (catalogue) | `reports` table in `mobility_l11` |
| Pending upload state | Local filesystem | `receipts/` directory, one JSON per staged report |

**Tracing R-001 after R-002 becomes current:** An API receiving a request for R-001 queries the catalogue by report_id → gets R-001's version_id → calls `ReadVersionAsync` with that specific version_id → receives the original three-row export. The corrected four-row export (R-002) is at the same S3 key but a different version_id. S3 versioning keeps both objects; the catalogue maps each report to its exact version.

### Safe retries

| Failure | What might already exist | What the caller sees | Safe to retry? |
| --- | --- | --- | --- |
| Failed PUT (upload fails) | Receipt reserved (empty file), no S3 version | ObjectStoreException | No — receipt is reserved. Must delete the receipt file and retry the whole stage. The empty receipt prevents a second Reserve from succeeding, which is the safety mechanism. |
| Failed catalogue write with receipt | S3 version exists, receipt saved with valid measurements | CatalogueException | Yes — `RecoverAsync` re-reads the receipt, re-verifies the existing S3 version, and retries the catalogue INSERT. The ON CONFLICT DO NOTHING + equality check makes this idempotent. |
| Crash before receipt is written | Receipt reserved (empty/partial), S3 version may or may not exist | ReceiptException on next ReadAsync | Cannot auto-recover — the receipt is incomplete. The S3 version (if uploaded) becomes an orphan. Manual investigation needed: check S3 versions, delete the receipt file, potentially re-stage. |

**Why identical recovery can succeed twice:** RecoverAsync reads the receipt, verifies the S3 version, and runs `INSERT ... ON CONFLICT (report_id) DO NOTHING`. If the row already exists with identical fields (same bucket, key, version_id, sha256, row_count, supersedes), the existence check passes and the method returns `Saved {id}`. No new row is created; the existing one is confirmed. This is safe because the receipt and S3 version are immutable between recoveries.

### Access and retention

**Access control:** In an API version, check the caller's right to read a report *before* resolving its object version — in the application layer, after `FindAsync` returns the catalogue row but before calling `ReadVersionAsync`. This prevents unauthorized callers from learning whether a report exists (by observing different error messages) and avoids unnecessary S3 reads for denied requests.

**Storage identity permissions:** The app's storage identity needs:
- S3: `PutObject` and `GetObject` on the archive bucket (with version-aware reads)
- PostgreSQL: `SELECT` and `INSERT` on the `reports` table (no UPDATE or DELETE — reports are append-only)

**Cleanup job:** To distinguish pending uploads from published versions:
1. List all S3 versions at the export key prefix
2. Query the catalogue for all published version_ids
3. Check the receipts directory for pending uploads
4. A version that is neither in the catalogue nor referenced by a receipt is an orphan (from a crash before receipt was written) and can be deleted after a grace period
5. A version referenced by a receipt but not in the catalogue is a pending upload — keep it until recovery or manual resolution
6. A version referenced by the catalogue must be retained as long as that report row exists
