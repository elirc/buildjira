# Interview questions on BuildJira

24 questions with model answers. Paths are relative to the repository root; the API lives under `apps/dotnet/BuildJira.Api/`.

## Screening

**S1 (junior). What is the data model?**
Five collections on one aggregate: projects, columns, issues, sprints, users and audit events, all held by `BuildJiraState` and serialized to a single JSON file. `Issue` is at `apps/dotnet/BuildJira.Api/Models/Domain.cs:85`: `Id`, `Key` (like `ATLAS-7`), `ProjectId`, an optional `SprintId`, `Title`, `Description`, `Status`, `Type`, `Priority`, `StoryPoints`, `Rank`, `DueDate`, `AssigneeId`, `ReporterId`, `CreatedAt` and `UpdatedAt`. The board response joins issues, columns, the team and the current sprint, built in `GetBoard` at `apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs:47`.

**S2 (junior). Walk a PATCH from the wire to disk.**
`Program.cs:64` maps `PATCH /api/issues/{id}`, resolves the actor from the `x-user-id` header at line 99, parses the body into a `JsonDocument` at line 72 and passes `document.RootElement.Clone()` into `store.UpdateIssue`. The store checks the role, takes `lock (sync)` (`BuildJiraStore.cs:187`), finds the issue, clones it, validates the patch against the clone, publishes the clone into the list, bumps the project timestamp, appends one audit event and calls `Save()`, which rewrites the whole file (`BuildJiraStore.cs:497`). Back in `Program.cs:74` an error envelope becomes a status code and anything else is a 200.

**S3 (junior). How does the API decide a status code?**
Not by throwing. Every store method has an `out ErrorEnvelope? error`, and `ToProblemResult` at `Program.cs:103` maps the code string: `VALIDATION_ERROR` to 400, `FORBIDDEN` to 403, `PROJECT_NOT_FOUND` or `ISSUE_NOT_FOUND` to 404, anything else to 500. The envelope shape comes from three helpers at `BuildJiraStore.cs:635`, `:637` and `:639`.

**S4 (junior). Where is the validation boundary?**
`ApplyPatch` at `BuildJiraStore.cs:282`. It first refuses a body that is not a JSON object (line 286), then walks each known property with `TryGetProperty`. Unknown properties are ignored, which is the PATCH-shaped choice: only present keys are touched. Each branch checks `ValueKind` before calling an accessor, because `GetString()` or `TryGetInt32` on the wrong kind throws rather than returning a nice error.

**S5 (mid). How is authorization done?**
Two role checks, in different places. Writes need `CanWriteIssues` at `BuildJiraStore.cs:441`, which admits `ADMIN`, `PROJECT_MANAGER` and `ENGINEER`, so a `VIEWER` gets `FORBIDDEN` before anything is read. Reading the audit log is narrower: `GetAudit` at `BuildJiraStore.cs:259` admits only `ADMIN` and `PROJECT_MANAGER`, so an engineer can change issues but cannot read the trail. Both checks run before the lock is taken and before any body is parsed.

**S6 (mid). Is the actor authenticated?**
No, and that is worth saying plainly. `ResolveActor` at `Program.cs:97` reads the `x-user-id` header and looks the user up; with no header, `GetActor` at `BuildJiraStore.cs:89` returns the oldest seeded user. Anyone can claim any identity. It exists so role behavior can be exercised, and `astraupskill/VERIFICATION.md` says the repair does not add production authentication.

**S7 (junior). How is concurrency handled?**
A single `private readonly object sync` (`BuildJiraStore.cs:20`) guarding every read and write, on a store registered as a singleton at `Program.cs:16`. That serializes requests within one process. It is not a transaction and it does nothing across processes, which matters because `Save()` rewrites the whole file non-atomically.

## Deep dive

**D1 (mid). Describe the bug the worked change fixed.**
`UpdateIssue` used to pass the live issue object into `ApplyPatch`. The walker assigns as it goes, so a body like `{"title":"Rejected replacement","storyPoints":101}` set `issue.Title` and then failed the story-points range check and returned a 400. The caller saw a rejection, no audit event was written, but the singleton had already changed, so `GetBoard` served the rejected title. The failure became durable later: any unrelated valid save calls `Save()`, which serializes the whole state, so the rejected title reached the file. `astraupskill/03-WORKED-CHANGE.md` preserves the exact pre-change code in `astraupskill/snapshots/BuildJiraStore-before.cs.txt`.

**D2 (mid). What is the fix, precisely?**
Validate against an isolated copy and publish only on success. `BuildJiraStore.cs:211` is `var candidate = Clone(issue);`, line 212 runs `ApplyPatch(candidate, body, out error)` and returns on failure, and line 226 is `state.Issues[index] = candidate;` after the index lookup on line 225. Nothing the walker touches is reachable from `state` until that line. The comment above it, at lines 217 to 223, records why the object is replaced rather than field-copied.

**D3 (mid). Why was the copy-back helper removed?**
`CopyMutableIssueFields` copied eight named fields from the candidate onto the live issue. It was correct on the day it was written and had no compile-time tie to `ApplyPatch`: add a ninth patchable property to the walker, forget the helper, and the API answers 200 while silently dropping that field, which is a bug that lies about success. Replacing the whole object cannot drift, because the candidate is a full `Clone`. The identity argument is written into the comment: `ApplyPatch` never touches `Id`, `Key`, `ProjectId`, `SprintId`, `Type`, `ReporterId` or `CreatedAt`, so the clone already carries the stored values. The regression is `EveryPatchableField_SurvivesAValidPatch` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:178`.

**D4 (mid). What does `Clone<T>` actually do, and what does it cost?**
`BuildJiraStore.cs:643`: `JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, JsonOptions), JsonOptions)!`. A full serialize-plus-parse round trip per update, which allocates twice the object and is the most expensive line in the write path. It also inherits the serializer's rules, so a `[JsonIgnore]` property is silently lost by the clone, which for `Issue` is currently harmless because nothing is ignored. `astraupskill/02-CONCEPTS.md` sets out the alternatives: a copy constructor, a `record` with `with` expressions, `MemberwiseClone` with its shallow-copy trap, or the approach a real EF Core codebase takes, which is to validate into a DTO and never touch the entity at all, removing the need to clone.

**D5 (mid). Why is `Clone` used in `GetActor` too?**
`BuildJiraStore.cs:93` returns `Clone(actor)` rather than the stored `User`. Handing out a reference to an object inside `state` would let a caller mutate the store without a lock, from outside the store. It is the same aliasing concern as the patch bug, in the read direction.

**D6 (mid). Walk the audit event. What can go wrong with it?**
`BuildJiraStore.cs:235` appends one `AuditEvent` per accepted update, with the actor, the action string `issue.updated`, the entity id, and metadata holding a `before` anonymous object captured at line 196 and an `after` produced by deserializing the raw request body at line 245. Two properties follow. The `before` snapshot is taken before the clone, so it is genuinely the prior state. The `after` is the request body, not the resulting issue, so it records what was asked for rather than what the issue now is, which differs whenever the body omits fields. That is a reasonable choice for a change log and a bad one if you ever want to reconstruct state from the trail.

**D7 (mid). What breaks if line 211 is deleted and `issue` is passed to `ApplyPatch` instead?**
The original bug returns. The immediate symptom is a rejected patch changing the in-memory board; the durable symptom needs a second unrelated save. Two tests catch it: `RejectedPatch_ChangesNothing_NotEvenInMemory` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:19`, which compares the board DTO, the project timestamp, the audit count and the exact file bytes before and after, and `ARejectedTitle_DoesNotBecomeDurable_WhenAnUnrelatedIssueIsSaved` at line 43, which patches a different issue and then reopens the store from disk.

**D8 (mid). Why does the store check `ValueKind` before every accessor?**
Because `JsonElement`'s accessors throw on the wrong kind rather than returning a failure. `storyPoints` is the clearest example, at `BuildJiraStore.cs:378`: the condition is `ValueKind == Number && TryGetInt32(out var value) && value is >= 0 and <= 100`, so a string `"5"` never reaches `TryGetInt32`. Without the kind check, a malformed body becomes an unhandled exception and a 500, which tells the client nothing and puts a stack trace in the log. The `[Theory]` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:64` has ten rows of malformed bodies, each asserting a `VALIDATION_ERROR` and no mutation.

**D9 (mid). Three fields accept explicit null. Which, and why does that matter for PATCH?**
`description` (`BuildJiraStore.cs:312`), `assigneeId` (`:357`) and `storyPoints` (`:374`), plus `dueDate` (`:404`). The distinction PATCH must make is between an absent key, meaning leave it alone, and a present null, meaning clear it. `TryGetProperty` answers the first; the `ValueKind.Null` branch answers the second. Collapse them and you cannot unassign an issue.

**D10 (mid). Why were the two `dueDate` branches collapsed into one?**
There used to be separate arms for a non-string kind and for an unparseable string, producing the same message. `BuildJiraStore.cs:408` now accepts only `ValueKind.String` with a successful `DateTimeOffset.TryParse`, and the single `else` at line 412 carries both failure modes with the comment explaining that identical bodies should not be two branches. The `[Theory]` keeps all three cases covered: `true`, `{}` and `"not-a-date"` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:68` to `:70`.

**D11 (mid). What do the tests prove now, and what did the old harness not?**
20 xUnit cases in `tests/BuildJira.Api.Tests`, with `StoreFixture` giving each test its own temp directory, data file and freshly seeded store, plus a `Reopen()` helper that constructs a second store over the same file to prove what actually reached disk (`tests/BuildJira.Api.Tests/StoreFixture.cs:34`). The predecessor was one console harness running six scenario groups sequentially against one shared store, so a failure stopped the run and later scenarios were never reported. Three cases now go over real HTTP through `WebApplicationFactory<Program>`, asserting 400, 200 and 403 (`tests/BuildJira.Api.Tests/IssueApiTests.cs:43`, `:63`, `:81`). `astraupskill/VERIFICATION.md` records that 404 route mapping is still only covered at the store level.

**D12 (mid). What is the honest limit of the persistence layer?**
`Save()` at `BuildJiraStore.cs:497` is `File.WriteAllText` of the entire state. There is no transaction, no atomic replace through a temp file and rename, no fsync and no multi-process coordination. A crash mid-write leaves a truncated JSON file that `LoadOrSeed` at line 478 will fail to deserialize. The whole-file rewrite is also exactly what made the original bug durable, since an unrelated save serialized a leaked change. `astraupskill/VERIFICATION.md` states that the lock and the candidate protect the tested in-process validation boundary and are not a database transaction or a write-ahead log.

## Behavioral

**B1. Tell me about a bug where the symptom and the cause were far apart.**
Situation: BuildJira's board occasionally showed an issue title that had been rejected with a 400. Task: find why a refused request had an effect. Action: I traced `UpdateIssue` and found the live object being handed to a walker that assigns as it goes, so the rejection happened after the title had already been written. The reason it survived a restart was one step further away: `Save()` writes the whole state, so a valid edit to an unrelated issue serialized the leak. I changed the write to validate an isolated `Clone` and publish it only on success (`apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs:211` and `:226`). Result: the regression test asserts the board DTO, the project timestamp, the audit count and the exact file bytes are unchanged after a rejection, and a second test patches a different issue, reopens the store from disk and proves the rejected title is absent.

**B2. Describe a time you deleted code that worked.**
Situation: the first fix copied eight named fields from the validated candidate back onto the live issue, which worked and was easy to review. Task: decide whether to keep it. Action: I argued it out in the code comment at `BuildJiraStore.cs:217`: the helper has no compile-time relationship to the walker, so the next person who adds a patchable field gets a 200 that silently drops it. I deleted the helper, replaced the stored object with the candidate, and wrote the argument for identity preservation down, that the walker never touches `Id`, `Key`, `ProjectId`, `SprintId`, `Type`, `ReporterId` or `CreatedAt`. Result: `EveryPatchableField_SurvivesAValidPatch` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:178` sets all eight patchable fields in one body and asserts each survives both in the returned DTO and after reopening the store from disk, and the full suite is 20 passing cases.

**B3. Tell me about improving a test suite rather than adding tests.**
Situation: coverage came from one console program that ran six scenario groups in order against a single shared store and printed one success line. Task: make failures independently visible. Action: I ported it to xUnit, one `[Fact]` per scenario group and a ten-row `[Theory]` for malformed bodies, and built `StoreFixture` so each test gets its own temp directory and seeded store, with `Reopen()` to assert what reached disk. I added three `WebApplicationFactory<Program>` cases, each pointed at a unique temp data file through `builder.UseSetting("BuildJira:DataFile", ...)` so the checked-in data file is never touched. Result: 20 independently reported cases, and I deliberately kept the old harness, which still passes, so the two suites agree with each other.

**B4. When did you write down something inconvenient?**
Situation: the fix pass made the API genuinely better and it would have been easy to leave the older claims standing. Task: keep the verification record true. Action: I updated `astraupskill/VERIFICATION.md` to reconcile the counts, one harness with six groups and nine bodies as delivered against 20 xUnit cases today, and narrowed the old boundary sentence: HTTP routing is now exercised for 400, 403 and 200, but 404 route mapping is still only covered at the store level. I also kept the note that the `net8.0` harness needs `DOTNET_ROLL_FORWARD=Major` only when no .NET 8 runtime is present, marking it as a fallback rather than the happy path. Result: anyone reading the record knows exactly which claims are exercised and which are inferred.

## Follow-ups an interviewer asks next

**F1. You said the lock is not a transaction. Show me where that bites.**
`UpdateIssue` mutates three things inside the lock: the issue list at `BuildJiraStore.cs:226`, the project timestamp at `:232` and the audit list at `:235`, then writes the file at `:250`. In-process those are atomic, because nothing else can enter the lock. Against the file they are not: if the process dies inside `File.WriteAllText`, you get a partial file and lose all three. On EF Core this collapses into one `SaveChangesAsync` and the durability question disappears into the database.

**F2. Two processes run this API against the same file. What happens?**
The last writer wins and silently discards the other's work, because each process holds its own `state` in memory and rewrites the whole document from it. The `lock` is per-process and cannot see the other. The minimum fix is a real store; the intermediate fix is a file lock plus reload-before-write, which is the same compare-and-set idea done badly. That is why the store is registered as a singleton (`Program.cs:16`) and the deployment assumption is one process.

**F3. Where would optimistic concurrency go?**
On the issue, as a `RowVersion` or a version integer, with the PATCH carrying an `If-Match` or an expected version and the update becoming conditional. Today two sequential PATCHes both succeed and the second wins field by field; nothing detects that the second caller was working from a stale board. `astraupskill/02-CONCEPTS.md` maps it directly: `DbUpdateConcurrencyException` becomes a 409 or 412, and `FindIndex` plus replace becomes `ExecuteUpdateAsync` with the affected row count as the answer.

**F4. Your audit records the request body as `after`. Would you keep that?**
For a change log, yes, because "what was asked for" is the thing a reviewer wants and the `before` anonymous object at `BuildJiraStore.cs:196` supplies the other half. For an event-sourced system, no, because you cannot rebuild state from a sparse patch without also knowing the prior state for every field the patch omitted. I would keep it and add the resulting DTO as a third key rather than replace it, so both questions are answerable.

**F5. The board endpoint does several LINQ passes over the whole issue list. Does that matter?**
`GetBoard` at `BuildJiraStore.cs:47` filters columns, issues, users and sprints from in-memory lists, and `ToProjectSummary` at `:443` walks all issues again per project, so `GetProjects` is quadratic in issue count. At seed size it is invisible. It matters the moment the store is real, where those become indexed queries and the per-project counts become a grouped aggregate rather than a scan per row.

**F6. If you had one day on this, what would you do?**
Make `Save()` atomic: write to a temp file in the same directory, flush, then `File.Move` with overwrite. It is a small change, it removes the truncated-file failure mode that `LoadOrSeed` cannot recover from, and it is honest about what it does not solve, which is multi-process coordination and the absence of a transaction.
