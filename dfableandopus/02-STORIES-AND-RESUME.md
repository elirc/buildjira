# Stories and resume material from BuildJira

## Story 1: the rejected edit that changed the board anyway

**Situation.** BuildJira's board sometimes displayed an issue title that had been rejected. The client had received a 400, no audit event existed for the change, and yet the title was there, and after a restart it was still there.

**Task.** Find why a refused request had a visible and then a durable effect, and remove the class of bug rather than the instance.

**Action.** `UpdateIssue` handed the live `Issue` object to `ApplyPatch`, which assigns as it walks the JSON body. A body of `{"title":"Rejected replacement","storyPoints":101}` set the title on the singleton and then failed the range check at `apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs:378`. Durability came from a second step: `Save()` at `BuildJiraStore.cs:497` rewrites the entire state, so a valid edit to an unrelated issue serialized the leaked title. I made the transaction boundary explicit. `BuildJiraStore.cs:211` clones the issue, line 212 validates the patch against that clone and returns on failure, and line 226 publishes it with `state.Issues[index] = candidate;`. Nothing the walker touches is reachable from `state` until the patch has been accepted whole.

**Result.** `RejectedPatch_ChangesNothing_NotEvenInMemory` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:19` captures the board DTO, the project timestamp, the audit count and the exact file bytes, submits the failing body, and asserts all four are unchanged. `ARejectedTitle_DoesNotBecomeDurable_WhenAnUnrelatedIssueIsSaved` at line 43 then patches a different issue, reopens the store from the same file and asserts the rejected title is absent and the audit grew by exactly one.

## Story 2: deleting a helper that worked

**Situation.** The first version of the fix validated a clone and then copied eight named fields back onto the live issue. It passed every test and was easy to review, because identity preservation was explicit rather than implied.

**Task.** Decide whether "correct today" was good enough for the code path every future issue field would pass through.

**Action.** I argued the failure mode out and wrote it into the code at `BuildJiraStore.cs:217`: a copy-back helper has no compile-time tie to `ApplyPatch`, so the next person who adds a patchable property to the walker and forgets the helper ships an API that answers 200 while silently dropping that field. That is worse than a 500, because it lies about success. I deleted `CopyMutableIssueFields` and replaced the stored object with the validated candidate, and I justified identity preservation explicitly rather than by habit: the candidate is a full `Clone`, and the walker never touches `Id`, `Key`, `ProjectId`, `SprintId`, `Type`, `ReporterId` or `CreatedAt`.

**Result.** `EveryPatchableField_SurvivesAValidPatch` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:178` sets all eight patchable fields in one body and asserts each survives both in the returned DTO and after reopening the store from disk, while the identity fields are unchanged and `UpdatedAt` is not. The full suite runs 20 passing cases, and the older console harness still passes against the changed store, so the two suites agree.

## Story 3: replacing a pass/fail harness with a real suite

**Situation.** All coverage came from one console program that ran six scenario groups in order against a single shared store and one data directory, printing a single success line. A failure in group two meant groups three to six were never reported, and no scenario could be run alone.

**Task.** Make failures independently visible without losing the assertions that had caught the original bug.

**Action.** I ported the harness to xUnit as `tests/BuildJira.Api.Tests`, one `[Fact]` per scenario group and a `[Theory]` for the malformed bodies, which grew from nine rows to ten with `{"dueDate":"not-a-date"}`. `StoreFixture` gives every test its own temp directory, data file and freshly seeded store, and disposes the directory afterwards, tolerating a Windows file lock rather than failing a green run (`tests/BuildJira.Api.Tests/StoreFixture.cs:47`). Its `Reopen()` helper constructs a second store over the same file, which is how the durability assertions are made. I added three HTTP cases through `WebApplicationFactory<Program>`, each pointed at a unique temp data file via `builder.UseSetting("BuildJira:DataFile", ...)` so the checked-in data is never touched, and appended `public partial class Program { }` to `apps/dotnet/BuildJira.Api/Program.cs:116` so the factory can find the entry point. I kept the console harness rather than deleting it.

**Result.** 20 independently reported cases, including 400, 200 and 403 asserted over real HTTP at `tests/BuildJira.Api.Tests/IssueApiTests.cs:43`, `:63` and `:81`, and a verification record that states what is still not covered: 404 route mapping remains asserted only at the store level.

## Resume bullets

- Fixed a data-integrity bug where a rejected PATCH mutated a shared in-memory store and became durable on the next unrelated save, by validating against an isolated clone and publishing it only after the whole patch was accepted.
- Removed a hand-maintained field copy-back from the update path because it had no compile-time tie to the validator, closing a failure mode where a new patchable field would be silently dropped behind a 200 response.
- Hardened a `JsonElement` patch walker so every accessor is guarded by a `ValueKind` check, turning what had been unhandled exceptions on malformed bodies into 400 responses with a typed error envelope.
- Ported a sequential console assertion harness to a 20-case xUnit suite with per-test temporary stores, adding three `WebApplicationFactory` HTTP cases covering 400, 403 and 200, and kept the old harness passing so the suites cross-check.
- Documented the persistence limits of the design, whole-file rewrite, no transaction, no multi-process coordination, no crash-safe write, alongside the EF Core equivalent of each mechanism.

## 60-second spoken summary

BuildJira is a Jira-style board on ASP.NET Core minimal APIs, with a singleton store that keeps everything in memory and persists to a single JSON file. The interesting work was a bug. PATCH validation walked the JSON body and assigned each field as it went, but it walked the live issue object, so a body with a good title and a bad story-points value set the title and then returned 400. The client saw a rejection while the board showed the change, and the next valid save of any issue rewrote the whole file and made it permanent. I changed the update to clone the issue, validate the patch against the clone, and publish it by replacing the stored object only once the whole patch is accepted. Then I went further and deleted the copy-back helper we had first used, because it needed a human to remember it every time a new field became patchable. The regression asserts the board, the project timestamp, the audit count and the file bytes are all unchanged after a rejection. I also ported the test harness to xUnit, twenty cases with per-test stores, three of them over real HTTP. The caveat I lead with: this is a file, not a database, so there is no transaction, no atomic write and no story for two processes.

## What I would do next

1. Make `Save()` crash-safe: serialize to a temp file in the same directory and `File.Move` over the target. Today a crash inside `File.WriteAllText` at `BuildJiraStore.cs:497` leaves a truncated file that `LoadOrSeed` at line 478 cannot deserialize.
2. Add optimistic concurrency to the issue. Two sequential PATCHes from stale boards both succeed today, and `astraupskill/02-CONCEPTS.md` already maps the target shape: a version column, a conditional update, and a 409 or 412 from the affected-row count.
3. The red-first lab from `astraupskill/05-PRACTICE.md`: restore `astraupskill/snapshots/BuildJiraStore-before.cs.txt`, predict which of the 20 tests go red and which assertion fires first in each, then run and compare. It is the fastest way to learn which tests actually hold the invariant.
4. Cover 404 route mapping over HTTP. `astraupskill/VERIFICATION.md` records it as the one status still asserted only at the store level, through `ISSUE_NOT_FOUND`.
5. Replace the `Clone<T>` JSON round trip at `BuildJiraStore.cs:643` with a validated DTO that never touches the entity, which is what an EF Core version would do and removes the clone entirely.
