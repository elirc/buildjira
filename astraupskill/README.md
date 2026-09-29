# BuildJira active-runtime CRUD course

This short course teaches the current BuildJira implementation: ASP.NET Core on .NET 8, static browser JavaScript, and a singleton `BuildJiraStore` persisted to a JSON file. The capstone is a real rejected PATCH bug. Before the repair, `UpdateIssue` gave `ApplyPatch` the live `Issue`; a valid title assignment followed by invalid `storyPoints: 101` returned an error while leaving the title changed in memory. A later valid update serialized that accidental title. The repair applies the whole body to a clone, validates every property, and then publishes that validated clone by replacing the stored issue, before updating the project timestamp, audit event and file exactly once. (The first version of the repair copied eight named fields back onto the live issue; chapter 03 explains why that was replaced.)

## Prerequisites and glossary

**Prerequisites:** C# and `async`/`await`; the difference between a reference and a copy; HTTP verbs with 400, 403 and 404. No ASP.NET Core or xUnit assumed. The sibling `netgum` course is the natural follow-on.

| term | meaning | where in this project |
| --- | --- | --- |
| PATCH semantics | only named properties change; omitted ones must survive untouched | `ApplyPatch` in `apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs` |
| aliasing | two names for one object, so a temporary assignment is a stored change | the original `UpdateIssue` walked in `03-WORKED-CHANGE.md` |
| candidate | the isolated copy validated against, published only when everything passed | `var candidate = Clone(issue);` in `UpdateIssue` |
| publish | replacing the stored object with the candidate instead of copying fields back | `state.Issues[index] = candidate;` in `UpdateIssue` |
| deep clone | the serialize and deserialize copy that buys that isolation, and its cost | `Clone<T>` in `BuildJiraStore.cs` |
| ValueKind check | inspecting an untyped JSON value first, so a bad body is 400 not 500 | the `JsonValueKind` branches inside `ApplyPatch` |
| validation envelope | the error body whose code maps to the status | `ErrorEnvelope` in `apps/dotnet/BuildJira.Api/Models/Contracts.cs` |
| singleton store | one shared instance holding all state in memory behind a lock | `BuildJiraStore` and its `lock (sync)` blocks |
| durable | written to the JSON file and still there after reopening | `Save()` in `BuildJiraStore.cs` |
| audit event | who changed what; useless if it records a change that did not happen | `state.AuditEvents.Add(...)` in `UpdateIssue`, `AuditEvent` in `Models/Domain.cs` |
| actor | the user a request runs as, a stand-in for authentication | the `x-user-id` header in `apps/dotnet/BuildJira.Api/Program.cs` |
| in-process host | booting the real API inside the test process, with no port | `WebApplicationFactory<Program>` in `tests/BuildJira.Api.Tests/IssueApiTests.cs` |

## Before you start

**What you need installed.**

| Tool | Version used | Unlocks |
|---|---|---|
| .NET SDK 10.x (10.0.302 here) | the API targets `net8.0`; the xUnit project targets `net10.0` | `dotnet build`, and `dotnet test tests/BuildJira.Api.Tests/...` (20 cases, 3 of them over HTTP). No roll-forward override needed. |
| .NET 8 runtime, **or** `DOTNET_ROLL_FORWARD=Major` | only for the original console harness (`tests/BuildJira.Api.Regression`), which targets `net8.0` | the six-scenario harness |
| Node 20+ (optional) | | the archived Prisma/Express predecessor under `apps/api` and the Vite client under `apps/web`; neither is part of this course |

No database server and no Docker. The tests write only to unique directories under the system temp folder.

**Time estimate (about 3-5 hours, one or two sittings).**

| Chapter | Estimate |
|---|---|
| 01 Codebase map | 20 min |
| 02 Concepts (incl. `Clone<T>` costs and the database table) | 55 min |
| 03 Worked change | 45 min |
| 04 Testing and debugging | 45 min |
| 05 Practice (9 exercises + red-first lab) | 90 min |
| 06 Solutions and review | 30 min |
| 07 Trace lab | 25 min |
| VERIFICATION | 10 min |


Read in order:

1. [Codebase map](01-CODEBASE-MAP.md) traces browser to JSON.
2. [Concepts](02-CONCEPTS.md) explains aliasing, candidates, omission, null, locks, and persistence.
3. [Worked change](03-WORKED-CHANGE.md) compares the exact pre-change source snapshot with the implementation.
4. [Testing and debugging](04-TESTING-AND-DEBUGGING.md) explains the same-instance and reopen regression.
5. [Practice](05-PRACTICE.md) provides exercises with runnable starting examples.
6. [Solutions and review](06-SOLUTIONS-AND-REVIEW.md) gives matched solutions and reviewer questions.
7. [Trace lab](07-TRACE-LAB.md) records a state ledger for `iss_atlas_101`.
8. [Verification](VERIFICATION.md) records the actual release build and disposable-file command.

Historical material remains under [`docs/upskill`](../docs/upskill/README.md); it is useful context but teaches the archived TypeScript predecessor. The active source is [`BuildJiraStore.cs`](../apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs).

As you work, keep a small evidence table: request body, returned error, same-instance DTO, project timestamp, audit count, file bytes, and reopened DTO. That discipline turns a CRUD lesson into a state-transition lesson. The examples intentionally use seeded users and issue ids so a learner can compare a code review prediction with the actual harness output. All examples stay within the local demo actor and disposable-file boundary described in the verification guide.

The course has two complementary views. The code view asks which object each method can mutate. The evidence view asks which observations survive the next save and process restart. Read both before changing a line. In particular, do not infer that a missing audit means no state changed: `Save` serializes the entire state, so an un-audited title can still escape. A useful learner habit is to write the expected old and new values before running a test, then explain every difference afterward. That habit scales to database transactions, message outboxes, and browser caches even though this bounded project uses a local JSON file.

The intended learner outcome is practical judgment. You should be able to recognize an aliasing bug from a short method, choose a candidate or an explicit rollback strategy, preserve omission and null semantics, and design a test that checks memory and disk. You should also be able to explain which guarantee comes from the lock and which does not. The final verification is deliberately finite: it gives a reviewer a small executable proof with named limits, while leaving larger concerns such as atomic file replacement and real authentication visible for later work.
