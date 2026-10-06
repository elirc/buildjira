# 05. Practice: predict, implement, and verify

These exercises use the active `BuildJiraStore` and the seeded ATLAS board. Work in a scratch branch or copy. Keep the expected behavior visible: rejected PATCH bodies leave the live issue, project timestamp, audit list, and file bytes unchanged; accepted bodies create one audit and persist after reopen.

## Exercise 1: trace aliases

Given:

```csharp
var live = state.Issues.Single(i => i.Id == "iss_atlas_101");
ApplyPatch(live, body, out var error);
```

Draw the references after `live.Title = "candidate"`. Explain why a later `return false` does not restore the old title. Then write a two-line candidate setup using the existing `Clone` method.

## Exercise 2: complete the candidate commit

Write `CopyMutableIssueFields` for title, description, status, priority, assignee, story points, rank, and due date. Leave id, key, project id, sprint id, type, reporter id, created time, and updated time out of the helper. Explain why `UpdatedAt` belongs after validation. **Then** compare your helper with what the shipped code does now - it replaces the stored object instead of copying fields back - and say which of the two you would have to remember to edit when a ninth patchable field appears. Exercise 8 turns that into a running experiment.

## Exercise 3: malformed kinds

For each body, predict whether `GetString` or `TryGetInt32` would throw in an unguarded implementation: `{ "title": 7 }`, `{ "rank": "10" }`, `{ "dueDate": true }`, `{ "storyPoints": [] }`. Add a `ValueKind` guard and return the matching validation message. The observable requirement is a normal validation envelope, never an exception.

## Exercise 4: regression assertions

Implement assertions for same-instance title, exact file bytes, and reopened title after an unrelated description save. Add a counter for `GetAudit(actor, out _)`. Which counter values should appear after seed, rejection, unrelated save, and combined accepted update? Include a test for explicit null description so omission and clear are not confused.

## Exercise 5: review the boundary

Read `Program.cs` and state what direct store tests cannot prove about HTTP: JSON parsing failures, route binding, and status-code mapping. Then list why they are still the right first test for this defect: they see the singleton, real save, and reopen. Compare the answer with the matched review in [06-SOLUTIONS-AND-REVIEW.md](06-SOLUTIONS-AND-REVIEW.md).

## Exercise 6: write a complete fixture

Create a temporary directory, derive an absolute `dataFile` with `Path.Combine`, and construct `BuildJiraStore` through `Options.Create`. Do not point the option at `apps/dotnet/BuildJira.Api/Data/buildjira-data.json`. Capture the seed file bytes immediately after construction. Submit `{ "title": "Rejected replacement", "storyPoints": 101 }`, then compare both `IssueDto` records and bytes. Your fixture should fail loudly if the canonical path is used, because a regression test that edits demo data is unsafe and difficult to review.

## Exercise 7: count accepted side effects

After the rejection, update ATLAS-102’s description and reopen the store. Assert that the initial issue title is unchanged, the second description is present, and the audit count advanced by one. Then submit a combined accepted update to ATLAS-101 with explicit `storyPoints: null` and `dueDate: null`, reopen again, and assert one more audit plus durable fields. Record the before and after metadata keys; the accepted event’s `before` is the old issue snapshot and its `after` is the submitted JSON object. Also send a valid title body with `usr_sam` and assert `FORBIDDEN` with no change to board, audit, or bytes.


## Exercise 8: break the copy-back coupling on purpose

`UpdateIssue` now publishes the validated candidate by replacing the stored object. Put the old shape back for one run:

1. Restore the copy-back helper and call it instead of the replacement (the original is in `astraupskill/snapshots/BuildJiraStore-before.cs.txt`; the delivered intermediate version is quoted in chapter 03).
2. Now add a ninth patchable property. `Issue.SprintId` already exists and is not patchable - add a `sprintId` branch to `ApplyPatch` that accepts a string or null, and **do not** add it to the copy-back helper.
3. **Predict** what a `PATCH {"sprintId":"spr_atlas_7"}` returns and what the board shows afterwards. Write the status code down before running.
4. Run `dotnet test tests/BuildJira.Api.Tests/BuildJira.Api.Tests.csproj -c Release`. Which test catches it? Which do not, and why?
5. Restore the replacement version and run again.

The answer to "which tests do not catch it" is the important half: any test that only asserts a status code, and any test that patches only the eight fields the helper happens to list.

## Exercise 9: a field that must not change

Add a test asserting that a patch body containing `"id"`, `"key"` or `"createdAt"` cannot change those values. Predict first: does `ApplyPatch` reject them, ignore them, or apply them? Read the walker before running, then check your reading against the test.

## Lab: red-first from the snapshots

`snapshots/` holds the exact pre-change files.

1. Copy `astraupskill/snapshots/BuildJiraStore-before.cs.txt` (path from the repo root) over `apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs`.
2. **Predict** which tests go red, and for each, which assertion fires first: the in-memory DTO comparison, the project timestamp, the audit count, the file bytes, or the reopened title.
3. Run `dotnet test tests/BuildJira.Api.Tests/BuildJira.Api.Tests.csproj -c Release` and record every failing name and message.
4. Pay attention to `ARejectedTitle_DoesNotBecomeDurable_WhenAnUnrelatedIssueIsSaved`: this is the headline bug, and its failure message names a title that should never have reached disk.
5. Restore the delivered file, re-run to green, and write one sentence per failure naming the line of the repair that fixed it.

You can run the console harness against the same broken file (`dotnet run --project tests/BuildJira.Api.Regression/...`) to see the difference a test framework makes: it stops at the first failed assertion and tells you about exactly one of them.
