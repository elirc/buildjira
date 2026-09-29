# Interview preparation from BuildJira

BuildJira is a Jira-style board: an ASP.NET Core minimal API over a singleton in-memory store that persists to one JSON file, with a small static client in front. The active runtime is `apps/dotnet/BuildJira.Api`; the Node and Prisma predecessor under `apps/api` is archived and not the running system. The `astraupskill/` course walks the store, the PATCH path and the bug it fixed. This folder turns the same project into interview material.

## The pitch

"I fixed a bug where a rejected edit changed the board anyway. `UpdateIssue` passed the live issue object straight to `ApplyPatch`, which assigns as it walks the JSON body, so `{"title":"Rejected replacement","storyPoints":101}` set the title and then failed the range check. No audit event was written and the HTTP response was a 400, but `GetBoard` read the mutated singleton, and the next unrelated valid save serialized the whole state to disk and made the rejected title durable. The fix validates against an isolated clone and publishes it by replacing the stored object: `apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs:211` clones, line 212 validates, line 226 publishes. I later removed a hand-written copy-back helper because it had no compile-time tie to the walker, so a new patchable field would be silently dropped behind a 200. The regression suite is 20 xUnit cases including three over real HTTP."

## Which stack this maps to

C# and .NET 10 with minimal APIs, `System.Text.Json` (including raw `JsonElement` walking), xUnit 2.9.2 and `WebApplicationFactory<Program>`. Questions are asked straight for a .NET backend role. Two facts to volunteer rather than hide: persistence is a whole-file rewrite under a `lock`, not a database, so there is no transaction, no row-level concurrency control and no crash-safe write; and authentication is an `x-user-id` header read at `apps/dotnet/BuildJira.Api/Program.cs:99`, which is a role simulation and not an auth system. `astraupskill/VERIFICATION.md` states both, and `astraupskill/02-CONCEPTS.md` carries a table mapping each file-based mechanism to its EF Core and PostgreSQL equivalent, which is the bridge most of the system-design answers use.

## Two weeks

- Days 1-3: [01-INTERVIEW-QUESTIONS.md](01-INTERVIEW-QUESTIONS.md) with `BuildJiraStore.cs` open.
- Days 4-5: [02-STORIES-AND-RESUME.md](02-STORIES-AND-RESUME.md).
- Days 6-8: [03-CODE-READING-DRILL.md](03-CODE-READING-DRILL.md), cold and timed.
- Days 9-11: [04-TAKE-HOME.md](04-TAKE-HOME.md), graded against its own rubric.
- Days 12-13: [05-SYSTEM-DESIGN-FOLLOWUPS.md](05-SYSTEM-DESIGN-FOLLOWUPS.md) at a whiteboard.
- Every day: [06-FLASHCARDS.md](06-FLASHCARDS.md).

Run the suite with `dotnet test tests/BuildJira.Api.Tests/BuildJira.Api.Tests.csproj -c Release` from the repository root. The older console harness in `tests/BuildJira.Api.Regression` still passes and needs `DOTNET_ROLL_FORWARD=Major` only when no .NET 8 runtime is installed.
