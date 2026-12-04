# Lecture 10 evidence

## Experiments

Use a new ID for each independent trial. Keep the same ID when inspecting or
retrying the same logical request. Save the full JSON beside these notes.

| Member state | Action | Operation ID | Read/write settings | Prediction | Actual result / saved output |
| --- | --- | --- | --- | --- | --- |
| All healthy (1P + 2S) | status mongo1 | — | readPref nearest | StatusRead with 1 PRIMARY, 2 SECONDARY | StatusRead — mongo1 PRIMARY, mongo2 SECONDARY, mongo3 SECONDARY |
| All healthy | write | W01 | w:majority | Acknowledged (majority = 2 of 3 ack) | Acknowledged — `task1_write_W01.json` |
| All healthy | read | W01 | readPref primary | Present (written to primary) | Present — document matches expected |
| All healthy | read | W01 | readPref secondary | Present (w:majority ensures replication) | Present — document found on secondary |
| All healthy | write | W02 | w:1 | Acknowledged (primary acks immediately) | Acknowledged — `task1_write_W02.json` |
| All healthy | read | W02 | readPref secondary | Present (replication is fast enough in practice) | Present — replicated to secondary |
| All healthy | write | W03 | w:majority | Acknowledged | Acknowledged — baseline before failover |
| mongo1 stopped | status mongo2 | — | readPref nearest | StatusRead, mongo2 elected PRIMARY | StatusRead — mongo2 PRIMARY, mongo3 SECONDARY, mongo1 not reachable |
| mongo1 stopped | status mongo1 | — | readPref nearest | StatusReadFailed (connection refused) | StatusReadFailed — ECONNREFUSED mongo1:27017 |
| mongo1 stopped (failover done) | write | W04 | w:majority | Acknowledged (new primary + 1 secondary = majority) | Acknowledged — `task2_write_W04.json` |
| mongo1 stopped | write | W05 | w:3 | UnknownWriteOutcome (wtimeout, only 2 members) | UnknownWriteOutcome — writeConcernError wtimeout, write DID reach primary |
| mongo1 stopped | read | W05 | readPref primary | Present (write happened, just not acked by 3) | Present — document on new primary despite w:3 timeout |
| mongo1 stopped | read | W03 | readPref secondary | Present (written before failover with w:majority) | Present — survives failover |
| mongo1 restarted, all healthy | status mongo1 | — | readPref nearest | StatusRead, mongo2 still PRIMARY | StatusRead — mongo1 rejoined as SECONDARY |
| mongo2+mongo3 stopped | status mongo1 | — | readPref nearest | StatusRead, mongo1 SECONDARY (stepped down, no majority) | StatusRead — mongo1 SECONDARY, others not reachable |
| No majority (only mongo1) | write | W06 | w:1 | UnknownWriteOutcome (no primary exists) | UnknownWriteOutcome — ServerSelectionError, no primary |
| No majority (only mongo1) | read | W01 | readPref secondary | Present (stale reads from surviving secondary) | Present — secondary serves stale data |
| No majority (only mongo1) | read | W06 | readPref primary | UnknownReadFailure (no primary) | UnknownReadFailure — ServerSelectionError, no primary |
| All restored | status mongo2 | — | readPref nearest | StatusRead, election completes | StatusRead — mongo2 PRIMARY, mongo1+mongo3 SECONDARY |
| All restored | verify | W01 | readConcern majority | PresentMatches (w:majority write, survived everything) | PresentMatches |
| All restored | verify | W02 | readConcern majority | PresentMatches (w:1 write, replicated before any failures) | PresentMatches |
| All restored | verify | W03 | readConcern majority | PresentMatches (w:majority, survived failover) | PresentMatches |
| All restored | verify | W04 | readConcern majority | PresentMatches (w:majority on new primary) | PresentMatches |
| All restored | verify | W05 | readConcern majority | PresentMatches (write happened despite wtimeout) | PresentMatches — w:3 timeout does NOT mean data lost |
| All restored | verify | W06 | readConcern majority | AbsentAtVerification (write never reached any primary) | AbsentAtVerification — no primary existed, write rejected |

## Read-only verification

| Operation ID | Earlier write outcome | Verification result | What this establishes / leaves uncertain |
| --- | --- | --- | --- |
| W01 | Acknowledged (w:majority) | PresentMatches | Majority-ack writes survive primary failover and majority loss. Establishes: w:majority is durable across all tested failure modes. |
| W02 | Acknowledged (w:1) | PresentMatches | w:1 write replicated before failure. Establishes: replication lag was short enough here, but leaves uncertain whether w:1 always survives — a faster failure could lose it. |
| W03 | Acknowledged (w:majority) | PresentMatches | Pre-failover majority write survives. Establishes: data committed to majority is safe even when the original primary goes down. |
| W04 | Acknowledged (w:majority) | PresentMatches | Write on new primary after failover survives. Establishes: the new primary's writes are durable once majority-acked. |
| W05 | UnknownWriteOutcome (w:3 timeout) | PresentMatches | Write concern timeout ≠ data loss. The document was written to the primary and surviving secondary; it just couldn't get 3 acks. Leaves uncertain: if the primary had crashed before replication, the write could have been lost — wtimeout means "unknown", not "failed". |
| W06 | UnknownWriteOutcome (no primary) | AbsentAtVerification | Without a primary, writes are rejected entirely. Establishes: when majority is lost, the system refuses writes to prevent split-brain data corruption. No data was written at all. |

## Application policy

| Operation | Freshness/consistency needed | During an outage | What the user sees | After recovery | Reason / evidence |
| --- | --- | --- | --- | --- | --- |
| Journey search | Low — users tolerate slightly stale schedules | Use readPreference: secondary, readConcern: local — stale reads still work (experiment: W01 readable from secondary even during majority loss) | Possibly outdated schedules but service stays available | No action needed — reads were always consistent enough for browsing | Search is read-only and stale data (a few seconds old) is acceptable; availability matters more than perfect consistency. |
| Ticket purchase | High — double-selling is unacceptable | Use writeConcern: majority — if the cluster has no majority, the write fails and the user sees an error asking them to retry later (experiment: W06 rejected when no primary) | "Service temporarily unavailable, please try again" — better than a silent lost purchase | Verify with readConcern: majority that the ticket was actually persisted (experiment: W05 shows w:3 timeout doesn't mean lost, but "unknown" needs re-check) | Ticket purchases are financial transactions. w:majority ensures the booking survives failover (W01–W04 all survived). Rejecting writes during outage prevents inconsistency. |
| Reporting | Medium — reports should reflect committed data only | Use readPreference: secondary + readConcern: majority — only reads data confirmed by majority; during outage, reports may be delayed but never show uncommitted data | "Report data as of [timestamp]" — clearly dated, possibly delayed | Re-run reports to include data from recovered period | Reports feed business decisions. readConcern: majority prevents reading data that might roll back (a w:1 write on a primary that crashes before replication could be lost). Stale but correct > fresh but possibly wrong. |

## AI second opinion

- Prompt and model: "In a MongoDB replica set with 3 members, if I write with w:3 and only 2 members are available, the write times out with a writeConcernError. Does this mean the data is lost? What exactly does the wtimeout flag in the error mean? Also, is it possible for a w:1 write to be lost during a failover, and under what conditions?" — Claude Opus 4.6
- Suggested claim or experiment: The AI confirmed that writeConcernError with wtimeout:true does NOT mean the write failed — it means the write was applied to the primary but could not be confirmed on enough members within the timeout. The data is likely on the primary and possibly some secondaries. It suggested verifying with a read after recovery (which we did — W05 was PresentMatches). For w:1 writes, the AI noted that if the primary crashes after acknowledging but before replicating to any secondary, the write is lost — a "rollback" scenario. Our W02 survived because replication happened fast enough, but this is not guaranteed.
- My prediction: I predicted that W05 (w:3 timeout) would still be present after recovery, and that w:1 writes could theoretically be lost but would likely survive in our test. Both predictions matched.
- Actual output: AI confirmed both points. Additionally noted that in production, w:majority (not w:1 or w:3) is the correct balance — it guarantees durability across failover without requiring all members, and naturally adapts to cluster size. w:3 is too strict for a 3-member set because any single-member outage blocks all writes.
- Decision and remaining uncertainty: Use w:majority for all critical writes (ticket purchases, payment records). Remaining uncertainty: how long the replication lag window is for w:1 writes — our test showed near-instant replication, but under heavy load the window could be longer, making w:1 writes more vulnerable to rollback.
