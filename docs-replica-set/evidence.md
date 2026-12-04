# Lecture 10 evidence

## Experiments

| Members | Action | Op ID | Settings | Prediction | Result |
| --- | --- | --- | --- | --- | --- |
| All healthy (1P+2S) | status | — | nearest | 1 PRIMARY, 2 SECONDARY | Correct — mongo1 P, mongo2+3 S |
| All healthy | write | W01 | w:majority | Acked | Acked |
| All healthy | read W01 | — | primary | Present | Present |
| All healthy | read W01 | — | secondary | Present (majority = replicated) | Present |
| All healthy | write | W02 | w:1 | Acked | Acked |
| All healthy | read W02 | — | secondary | Present | Present |
| All healthy | write | W03 | w:majority | Acked | Acked (baseline for failover) |
| mongo1 stopped | status | — | nearest | mongo2 elected PRIMARY | mongo2 P, mongo3 S |
| mongo1 stopped | write | W04 | w:majority | Acked (2 members = majority) | Acked |
| mongo1 stopped | write | W05 | w:3 | Timeout (only 2 alive) | writeConcernError wtimeout — but write DID reach primary |
| mongo1 stopped | read W05 | — | primary | Present | Present — data not lost despite timeout |
| mongo1 stopped | read W03 | — | secondary | Present | Present — survived failover |
| mongo1 restarted | status | — | nearest | mongo1 rejoins as SECONDARY | Correct |
| mongo2+3 stopped | write | W06 | w:1 | Fails (no primary) | ServerSelectionError — no primary to write to |
| Only mongo1 | read W01 | — | secondary | Present (stale read) | Present |
| Only mongo1 | read W06 | — | primary | Fails | ServerSelectionError |
| All restored | verify W01 | — | readConcern majority | PresentMatches | PresentMatches |
| All restored | verify W02 | — | readConcern majority | PresentMatches | PresentMatches |
| All restored | verify W03 | — | readConcern majority | PresentMatches | PresentMatches |
| All restored | verify W04 | — | readConcern majority | PresentMatches | PresentMatches |
| All restored | verify W05 | — | readConcern majority | PresentMatches | PresentMatches — timeout ≠ lost |
| All restored | verify W06 | — | readConcern majority | Absent | AbsentAtVerification — write was rejected |

## Verification summary

| Op ID | Write outcome | Verify result | Takeaway |
| --- | --- | --- | --- |
| W01 | Acked (w:majority) | PresentMatches | Majority writes survive failover + majority loss |
| W02 | Acked (w:1) | PresentMatches | w:1 survived here, but could be lost if primary crashes before replicating |
| W03 | Acked (w:majority) | PresentMatches | Pre-failover majority write is safe |
| W04 | Acked (w:majority) | PresentMatches | New primary's writes are durable too |
| W05 | Timeout (w:3) | PresentMatches | wtimeout means "unknown", not "failed" — data was actually there |
| W06 | Rejected (no primary) | Absent | No majority = no writes allowed, prevents split-brain |

## Application policy

| Operation | During outage | What user sees | Why |
| --- | --- | --- | --- |
| Journey search | readPref secondary, readConcern local — stale reads OK | Possibly outdated schedules but still works | Search is read-only, slight staleness is fine |
| Ticket purchase | writeConcern majority — fails if no majority | "Service unavailable, try again" | Can't risk losing a purchase (W06 shows writes get rejected properly) |
| Reporting | readPref secondary + readConcern majority | Delayed but correct data | Reports shouldn't include data that might roll back |

## AI second opinion

- Prompt: "Does a writeConcernError with wtimeout mean the data is lost? Can a w:1 write be lost during failover?"
- Model: Claude Opus 4.6
- Answer: wtimeout does NOT mean the write failed — it was applied to the primary but couldn't get enough acks in time. For w:1, if the primary crashes before replicating, the write is lost (rollback scenario). Our W02 survived because replication was fast enough, but it's not guaranteed.
- My prediction matched: W05 was present after recovery, w:1 could theoretically be lost.
- Conclusion: Use w:majority for critical writes. w:3 is too strict for a 3-member set because one outage blocks everything.
