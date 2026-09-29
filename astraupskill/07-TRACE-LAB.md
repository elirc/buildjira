# 07. Trace lab: the `iss_atlas_101` ledger

Use this ledger while stepping through `UpdateIssue`. Values below describe the seeded issue and the bounded harness; timestamps are compared for equality rather than guessed.

| Event | Issue title | Project timestamp | Audit count | File outcome |
| --- | --- | --- | --- | --- |
| Seed/load | Add portfolio health indicators | `T0` | 1 (`project.seeded`) | Seed JSON exists |
| Rejected `{title, storyPoints:101}` | Add portfolio health indicators | `T0` | 1 | Exact bytes unchanged |
| Valid description on ATLAS-102 | Add portfolio health indicators | advances | 2 | Whole state saved |
| Reopen | Add portfolio health indicators | saved value | 2 | Rejected title absent |
| Nine malformed-kind bodies | unchanged each time | unchanged each time | 2 | Bytes unchanged each time |
| Accepted combined body | Accepted combined update | advances once | 3 | All fields saved |

The old implementation would show `Rejected replacement` immediately after the rejected row, then preserve that value in the valid-save row and after reopen. That is the exact leak the candidate removes. Notice that “no audit” alone is not enough: the title could still escape through the full-state save. The row must include board, timestamp, audit, and bytes.

For the accepted combined row, `description` and `assigneeId` are explicit null clears, story points are 8, rank is 77, status is `IN_PROGRESS`, priority is `CRITICAL`, and due date is `2026-06-15T12:00:00Z`. Omitted properties in a separate PATCH would preserve their old values because the candidate begins as a clone. Viewer `usr_sam` cannot read audit (`FORBIDDEN`), and an unknown issue id returns `ISSUE_NOT_FOUND`; neither path mutates state.

Lab prompt: change only the invalid late field from 101 to 100. Predict the new ledger: title acceptance, one timestamp advance, one audit, and a durable combined operation. Then make the invalid field a string `"100"`; the numeric-kind guard should keep the operation rejected and the ledger unchanged.

To make the ledger executable, serialize each observed DTO with the same indentation-independent comparison used by a test:

```csharp
static string Fingerprint(IssueDto issue) =>
    JsonSerializer.Serialize(issue, new JsonSerializerOptions { WriteIndented = false });

var before = Fingerprint(Issue(store.GetBoard("ATLAS")!, "iss_atlas_101"));
// call UpdateIssue here
var after = Fingerprint(Issue(store.GetBoard("ATLAS")!, "iss_atlas_101"));
Console.WriteLine(before == after ? "unchanged" : "changed");
```

For a rejected body the output must be `unchanged`, while an accepted combined body must be `changed`. The fingerprint is only a convenient observation; the real harness also compares records, timestamps, audit counts, and raw file bytes. Together those observations distinguish a harmless DTO formatting difference from a state mutation.
