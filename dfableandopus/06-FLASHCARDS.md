# Flashcards: BuildJira

Cover the right column. Paths are relative to the repository root.

| Question | Answer |
|---|---|
| Which project is the active runtime? | `apps/dotnet/BuildJira.Api`; the Node and Prisma code under `apps/api` is archived |
| How is the store registered? | As a singleton, `apps/dotnet/BuildJira.Api/Program.cs:16` |
| Where is all persistence done? | `Save()`, `BuildJiraStore.cs:497`, a `File.WriteAllText` of the whole serialized state |
| Route for updating an issue | `PATCH /api/issues/{id}`, `Program.cs:64` |
| What does the route pass into the store? | `document.RootElement.Clone()` from a parsed `JsonDocument`, `Program.cs:73` |
| How is the actor identified? | The `x-user-id` header, `Program.cs:99`; absent means the oldest seeded user, `BuildJiraStore.cs:89` |
| Is that authentication? | No. It is a role simulation; `astraupskill/VERIFICATION.md` states no production authentication was added |
| Which codes map to which statuses? | `VALIDATION_ERROR` 400, `FORBIDDEN` 403, `PROJECT_NOT_FOUND` or `ISSUE_NOT_FOUND` 404, anything else 500, `Program.cs:105` |
| Roles allowed to write issues | `ADMIN`, `PROJECT_MANAGER`, `ENGINEER`, via `CanWriteIssues`, `BuildJiraStore.cs:441` |
| Roles allowed to read the audit | `ADMIN` and `PROJECT_MANAGER` only, `BuildJiraStore.cs:259` |
| Which is checked first on a PATCH, role or existence? | Role, `BuildJiraStore.cs:181`, before the lookup at `:189`; a viewer patching a missing issue gets 403 |
| What was the original bug? | `ApplyPatch` mutated the live issue as it walked, so a later invalid field left a rejected change in the store |
| How did a rejected change become durable? | Any unrelated valid save calls `Save()`, which serializes the whole state including the leak |
| The three lines that fix it | `var candidate = Clone(issue);` (`:211`), `ApplyPatch(candidate, ...)` (`:212`), `state.Issues[index] = candidate;` (`:226`) |
| Why replace the object instead of copying fields back? | A copy-back helper has no compile-time tie to the walker, so a new patchable field is silently dropped behind a 200 |
| Which fields does `ApplyPatch` never touch? | `Id`, `Key`, `ProjectId`, `SprintId`, `Type`, `ReporterId`, `CreatedAt` |
| What is `Clone<T>`? | A `JsonSerializer` serialize-then-deserialize round trip, `BuildJiraStore.cs:643` |
| Two costs of that clone | Double allocation per update, and any `[JsonIgnore]` property is silently lost |
| Why does `GetActor` clone too? | So callers cannot mutate a stored `User` from outside the lock, `BuildJiraStore.cs:93` |
| First check inside `ApplyPatch` | The body must be a JSON object, else 400 "Request body must be a JSON object.", `BuildJiraStore.cs:286` |
| How are unknown body properties treated? | Ignored; only keys found by `TryGetProperty` are applied |
| How does PATCH tell "absent" from "clear"? | `TryGetProperty` answers absent; a `ValueKind.Null` branch answers clear |
| Which fields accept an explicit null? | `description`, `assigneeId`, `storyPoints`, `dueDate` |
| Story-points guard | `ValueKind == Number && TryGetInt32(out var value) && value is >= 0 and <= 100`, `BuildJiraStore.cs:378` |
| Why check `ValueKind` before an accessor? | `JsonElement` accessors throw on the wrong kind, which would become a 500 instead of a 400 |
| Title bounds on PATCH | 3 to 160 characters after the whitespace check, `BuildJiraStore.cs:301` |
| Description bound | 4000 characters, `BuildJiraStore.cs:325` |
| Rank rule | A non-negative integer, `BuildJiraStore.cs:391` |
| `dueDate` accepted forms | Null, or a string that `DateTimeOffset.TryParse` accepts; everything else shares one `else`, `BuildJiraStore.cs:408` |
| How are enums parsed? | `TryReadEnum<T>`, string only and case sensitive, `BuildJiraStore.cs:431` |
| How many audit events does an accepted update write? | Exactly one, `BuildJiraStore.cs:235` |
| What is in the audit metadata? | A `before` snapshot of eight fields captured at `:196`, and an `after` that is the deserialized request body, `:245` |
| Why is `after` not the resulting issue? | It records what was asked for; a sparse patch means state cannot be rebuilt from the trail alone |
| What else changes on an accepted update? | The parent project's `UpdatedAt`, `BuildJiraStore.cs:232` |
| How is an issue key generated? | The project key plus the highest existing number in that project plus one, `BuildJiraStore.cs:135` |
| Initial rank of a new issue | The project's highest rank plus 10, `BuildJiraStore.cs:154` |
| Board issue ordering | By `Status`, then `Rank`, `BuildJiraStore.cs:65` |
| Audit read cap | The 50 most recent by `CreatedAt` descending, `BuildJiraStore.cs:267` |
| Test command | `dotnet test tests/BuildJira.Api.Tests/BuildJira.Api.Tests.csproj -c Release` |
| Test count and framework | 20 cases, xUnit 2.9.2 on `net10.0` |
| What does `StoreFixture` give each test? | Its own GUID temp directory, data file and freshly seeded store, disposed afterwards |
| What does `Reopen()` prove? | What actually reached disk, by constructing a second store over the same file, `StoreFixture.cs:34` |
| Which test pins the copy-back regression? | `EveryPatchableField_SurvivesAValidPatch`, `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:178` |
| Which test asserts a rejection changes nothing? | `RejectedPatch_ChangesNothing_NotEvenInMemory`, `UpdateIssueTests.cs:19`, comparing board, timestamp, audit count and file bytes |
| How many malformed-body rows are in the `[Theory]`? | Ten, `UpdateIssueTests.cs:64` |
| How do the HTTP tests avoid the real data file? | `builder.UseSetting("BuildJira:DataFile", ...)` per factory, pointed at a unique temp path |
| What made `WebApplicationFactory<Program>` possible? | `public partial class Program { }` appended at `Program.cs:116` |
| Which status is still untested over HTTP? | 404 route mapping; it is covered only at the store level via `ISSUE_NOT_FOUND` |
| When is `DOTNET_ROLL_FORWARD=Major` needed? | Only for the `net8.0` console harness when no .NET 8 runtime is installed; the xUnit project targets `net10.0` |
| What the design does not provide | Transactions, atomic writes, multi-process coordination, optimistic concurrency, real authentication |
