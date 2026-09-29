# Verification: rejected edits and real JSON persistence

The active API Release build passed with zero warnings and errors. One console assertion harness passed six scenario groups: rejected-edit isolation, unrelated save and reopen, malformed input kinds, a forbidden viewer update, a combined accepted update reopened with its audit, and a missing issue. That was **one executable harness**, not six separately discovered unit tests, and its malformed-input group contained nine bodies. A later fix pass converted it into a real xUnit project (`tests/BuildJira.Api.Tests`) with 20 independently reported cases, including three that exercise HTTP; the harness was kept and still passes. See the fix-pass section at the end of this file.

The API targets `net8.0`, and this machine has only the .NET 10 runtime, so the `net8.0` **console harness** needs the explicit local setting `DOTNET_ROLL_FORWARD=Major` to start at all. That override is only required when no .NET 8 runtime is installed - it is a fallback, not the happy path, and with .NET 8 present you should omit it. The xUnit project targets `net10.0` and needs no override. The evidence does not claim a native .NET 8 runtime run. The source target was preserved. A successful compile alone does not guarantee that an executable can start with the runtimes installed on a particular machine.

## Repeat from the project root

These commands use the actual .NET application and console project. The commented root Node manifest belongs to the archived predecessor and is not the active setup path.

```powershell
dotnet restore tests/BuildJira.Api.Regression/BuildJira.Api.Regression.csproj
if ($LASTEXITCODE -ne 0) { throw 'Restore failed' }
dotnet build apps/dotnet/BuildJira.Api/BuildJira.Api.csproj -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw 'API build failed' }
dotnet build tests/BuildJira.Api.Regression/BuildJira.Api.Regression.csproj -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw 'Harness build failed' }
$env:DOTNET_ROLL_FORWARD = 'Major'
dotnet run --project tests/BuildJira.Api.Regression/BuildJira.Api.Regression.csproj -c Release --no-build
if ($LASTEXITCODE -ne 0) { throw 'Regression harness failed' }
```

The roll-forward setting reproduces this machine's verification condition. A machine with the project's native runtime can verify that configuration separately. The harness creates a unique absolute directory below the system temporary directory and supplies its JSON file through `BuildJiraOptions.DataFile`. It leaves that disposable fixture available for inspection after exit. It does not use the original application's data file, PostgreSQL, archived Prisma packages, an external account or a production listener.

## Inspect actual outcomes

The [final harness record](evidence/regression-05.json) contains the command, working directory, runtime override, timestamps and exit code. Its [raw output](evidence/regression-05.log) contains the single success line naming six groups. The [API build record](evidence/build-release-02.json) and [raw build output](evidence/build-release-02.log) show successful compilation. The [harness source](../tests/BuildJira.Api.Regression/Program.cs) supplies the assertions behind the concise log; a printed success line is meaningful only after inspecting the conditions that must pass before it is emitted.

The decisive regression captures a board DTO, project timestamp, audit count and exact file bytes. It submits a valid title followed by invalid story points and verifies rejection leaves them unchanged. It then performs a valid edit to another issue and constructs a new store from the same file. The rejected title must still be absent. This catches the original bug where a later save made an earlier rejected edit durable.

The viewer case calls the real `UpdateIssue`, rather than only checking audit-list permissions, and verifies no board, audit or file effect. The combined accepted case clears nullable fields and is read again through a newly constructed store. Its audit is checked for the accepted action/entity and serialized before/after keys with the old and new titles. These assertions establish more than a response status or record count alone.

## Boundaries and earlier failures

The harness calls the real in-process store and real JSON save/reopen path. It does not execute HTTP routing, so 400/403/404 mappings remain source context rather than exercised HTTP assertions. The repair does not make file replacement crash-safe, coordinate multiple processes, add production authentication or validate every possible assignee relationship. A lock and candidate copy protect the tested in-process validation boundary; they are not a database transaction or durable write-ahead log.

Earlier runs exposed a framework launch mismatch and a numeric accessor called on the wrong JSON kind. Those failed records remain in the central history and are not counted as passes. Review then expanded the harness to cover actual viewer writes and accepted-state reopening. The final evidence above comes from that expanded harness. Use the exact [original store snapshot](snapshots/BuildJiraStore-before.cs.txt) and [original route snapshot](snapshots/Program-before.cs.txt) to compare the repair without compiling duplicate source files.

## Fix-pass re-run (2026-09-17)

Three changes, all described in chapters 02-05:

1. `UpdateIssue` no longer copies eight named fields back onto the live issue; it replaces the stored object with the validated candidate, removing the silent "a ninth patchable field is dropped behind a 200" failure mode. `CopyMutableIssueFields` was deleted.
2. `ApplyPatch`'s two identical `else` arms for `dueDate` were collapsed into one.
3. A new xUnit project, `tests/BuildJira.Api.Tests`, covers every scenario group of the console harness plus `EveryPatchableField_SurvivesAValidPatch` (the regression for change 1), a `{"dueDate":"not-a-date"}` row, and three `WebApplicationFactory<Program>` HTTP cases asserting 400/200/403 with the serialized envelope. `public partial class Program { }` was appended to the API's `Program.cs` so the factory can find the entry point.

Observed on 2026-09-17, SDK 10.0.302:

```
dotnet test tests/BuildJira.Api.Tests/BuildJira.Api.Tests.csproj -c Release
Passed!  - Failed:     0, Passed:    20, Skipped:     0, Total:    20, Duration: 16 s - BuildJira.Api.Tests.dll (net10.0)

DOTNET_ROLL_FORWARD=Major dotnet run --project tests/BuildJira.Api.Regression/BuildJira.Api.Regression.csproj -c Release
PASS BuildJira.Api.Regression scenarios=rejected-isolation,unrelated-save-reopen,malformed-kinds,viewer-update-forbidden,combined-reopen-audit,missing-issue
```

The harness still passing after the store change is itself evidence: the two suites agree.

The HTTP tests point the API at a unique temporary data file with `builder.UseSetting("BuildJira:DataFile", ...)`, so no test touches `apps/dotnet/BuildJira.Api/Data/buildjira-data.json`. The boundary note above - "it does not execute HTTP routing, so 400/403/404 mappings remain source context" - is no longer true for 400, 403 and 200; 404 route mapping is still only covered at the store level (`ISSUE_NOT_FOUND`).
