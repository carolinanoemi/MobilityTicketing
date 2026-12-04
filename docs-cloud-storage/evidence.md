# Cloud Storage: evidence

## Experiments

| Scenario | Prediction | What happened | Catalogue / bucket state |
| --- | --- | --- | --- |
| Publish original | R-001 inserted, sha256 of v1, 3 rows | `report publish R-001 fixtures/validations-v1.jsonl` — `Saved R-001` (exit 0) | Catalogue: R-001 with sha256=`3a41a3be...`, row_count=3. Bucket: one version. |
| Stage a correction (don't publish) | New version uploaded, no catalogue row yet | `report stage R-002 fixtures/validations-v2.jsonl` — prints version ID (exit 0). `show_reports` still shows only R-001. | Catalogue: only R-001. Bucket: two versions at the same key. Receipt saved locally. |
| Recover with tampered receipt | Verification should fail | Changed sha256 to 64 zeros in receipt. `report recover R-002 R-001` — `Mismatch` (exit 1). Restored original receipt. | Nothing changed — the bad checksum blocked the commit. |
| Recover with nonexistent predecessor | FK violation | `report recover R-002 NONEXISTENT` — CatalogueException (exit 1) | Nothing changed. Receipt and S3 version still valid. |
| Recover (twice) | First succeeds, second is idempotent | Both `report recover R-002 R-001` calls returned `Saved R-002` (exit 0). | R-002 added with sha256=`545370b3...`, row_count=4, supersedes=R-001. Second call matched existing row, no conflict. |
| Verify both reports | Both match their versions | `report verify R-001` and `report verify R-002` both returned `Matches` (exit 0). | No changes. Version IDs are immutable — R-002 doesn't overwrite R-001's data. |
| Verify with S3 stopped | Can't fetch bytes | Stopped object-store. `report verify R-001` — `ReadFailed` (exit 5). After restart: `Matches` again. | No changes. |

**Extra test — PostgreSQL stopped:** `report verify R-001` returned `CatalogueReadFailed` (exit 4). Different from S3 outage because we can't even look up the expected hash without the catalogue. After restart: `Matches` (exit 0).

## Version IDs and row counts

| Report | Row count | SHA-256 | Supersedes |
| --- | --- | --- | --- |
| R-001 | 3 | `3a41a3be76217883a3790a0c8889e53278575188dd5b61cf85226e6210ba4a2f` | — |
| R-002 | 4 | `545370b304ada29a502c2e9430fe20d36d62f5bf527729220e24bd7fb81c4641` | R-001 |

Both versions live at the same S3 key. Staging uploads the bytes + saves a receipt, but only recovery/publish writes the catalogue row. So "published" = catalogue row committed.

## Additional check — ReportConflict

After R-002 was saved with supersedes=R-001, tried `report recover R-002` without a predecessor. ON CONFLICT DO NOTHING fires, then the equality check catches that `NULL != 'R-001'` for supersedes. App throws `ReportConflict` (exit 1). So you can't silently change a report's predecessor.

## Storage decision

**Who owns what:**
- Validation rows: PostgreSQL (source system)
- Export bytes (.jsonl): S3/MinIO bucket
- Report metadata: PostgreSQL catalogue (`reports` table)
- Pending uploads: local `receipts/` directory

**How to trace R-001 after R-002 is current:** Query catalogue by report_id, get R-001's version_id, call `ReadVersionAsync` with that version. S3 versioning keeps both objects; the catalogue maps each report to its exact version.

**Can you retry safely?**
- Upload failed: No auto-retry — receipt is reserved. Delete receipt, re-stage.
- Catalogue write failed: Yes — `RecoverAsync` re-reads receipt, re-verifies, retries INSERT. ON CONFLICT makes it idempotent.
- Crash before receipt written: Manual fix needed — check S3 versions, delete receipt, re-stage.

**Access control:** Check permissions after `FindAsync` but before `ReadVersionAsync`. This avoids leaking whether a report exists and skips unnecessary S3 reads.

**Permissions needed:** S3 PutObject + GetObject on the bucket. PostgreSQL SELECT + INSERT on `reports` (no UPDATE/DELETE — append-only).
