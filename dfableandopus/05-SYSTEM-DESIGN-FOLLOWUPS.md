# Now scale it: system-design follow-ups on BuildJira

Seven questions asked after a walkthrough of the PATCH path. Each answer starts from the code as it is.

## Today's shape

```
  browser (static files served by the API)
      |  x-user-id: usr_alex          <- identity claim, not authentication
      v
  ASP.NET Core minimal API   apps/dotnet/BuildJira.Api/Program.cs
      MapGet  /api/projects            MapGet /api/projects/{key}/board
      MapPost /api/issues              MapPatch /api/issues/{id}   (Program.cs:64)
      MapGet  /api/audit
      |
      +-- ResolveActor (Program.cs:97) -> store.GetActor -> Clone(actor)
      |
      v
  BuildJiraStore   (singleton, Program.cs:16)
      lock (sync)                          <- one process only
        candidate = Clone(issue)           BuildJiraStore.cs:211
        ApplyPatch(candidate, body)        BuildJiraStore.cs:212  -> 400 on failure
        state.Issues[index] = candidate    BuildJiraStore.cs:226
        project.UpdatedAt = ...            BuildJiraStore.cs:232
        state.AuditEvents.Add(...)         BuildJiraStore.cs:235
        Save()                             BuildJiraStore.cs:497  <- whole file rewritten
      |
      v
  Data/buildjira-data.json    one document: projects, columns, issues, sprints, users, audit
```

## 1. Replace the JSON file with a database. What changes line by line?

`astraupskill/02-CONCEPTS.md` carries this as a table and it is the single most useful thing to have memorised. `lock (sync)` becomes a transaction closed by `SaveChangesAsync`. The whole-file rewrite at `BuildJiraStore.cs:497` becomes an `UPDATE` of one row, which removes the mechanism that made the original bug durable, since an unrelated save can no longer serialize a leaked change. The three mutations currently made inside the lock, the issue, the project timestamp and the audit row, become one `SaveChangesAsync`. `FindIndex` plus replace at `BuildJiraStore.cs:225` becomes `FirstOrDefaultAsync` and an `ExecuteUpdateAsync` whose affected-row count is the answer. The non-atomic file replacement becomes the database's own durability.

The interesting consequence is that `Clone` stops being necessary. It exists to isolate validation from the tracked object; in EF Core you validate into a DTO and never touch the entity, which is the third option `02-CONCEPTS.md` lists and the one I would take. The trade-off is that the clone-and-publish pattern is explicit and readable, while the DTO approach spreads the same guarantee across a mapping layer.

## 2. Concurrent writers. What is missing?

Everything that makes concurrency safe across processes. The `lock` at `BuildJiraStore.cs:20` serializes within one process only, and the store is a singleton so that is coherent, but two instances behind a load balancer each hold their own `state` and each rewrites the whole file from it, so the later save silently discards the other's work entirely, not just for the conflicting field.

Even within one process there is no conflict detection. Two PATCHes from stale boards both succeed and the second wins. `UpdateIssue` has no expected-version parameter and `Issue` has no version column (`apps/dotnet/BuildJira.Api/Models/Domain.cs:85`). The fix is optimistic concurrency: a `RowVersion` on the issue, an `If-Match` header carrying the ETag the board handed out, and `DbUpdateConcurrencyException` mapped to 409 or 412 in `ToProblemResult` at `Program.cs:103`. The trade-off is a new failure mode the client must handle, refetch and retry, against the current behavior of silently losing an edit. For a board where two people drag the same card, silently losing is worse.

## 3. A million issues. What degrades first?

Reads, because everything is a scan. `GetBoard` at `BuildJiraStore.cs:47` filters columns, issues and sprints out of in-memory lists with LINQ, and `GetProjects` at `:36` calls `ToProjectSummary` per project, which at line 445 walks all issues again to count them. That is quadratic in issue count across projects. Startup is worse: `LoadOrSeed` at `BuildJiraStore.cs:478` reads and deserializes the entire file into memory before serving a request, and every write serializes all of it back.

On a real store, the issue counts become a grouped aggregate or a denormalised counter on the project row, and the board query becomes an index on `(ProjectId, Status, Rank)` matching the ordering at `BuildJiraStore.cs:65`. The interesting trade is the counter: maintaining `IssueCount` and `DoneCount` on the project makes the board list cheap and introduces a value that can drift, which needs either the same transaction or a periodic reconciliation.

## 4. Paginate the board and the audit.

The audit is the urgent one and it is already capped rather than paginated: `GetAudit` at `BuildJiraStore.cs:267` orders by `CreatedAt` descending and calls `Take(50)`, so older events are unreachable through the API even though every one of them is in the file and is loaded into memory at startup. A cap is not pagination; it is a bounded response with no way to see past it.

The right shape is a cursor on `(CreatedAt, Id)`, descending, because the audit list is append-only and constantly prepended to, so an offset page shifts under the reader between requests. `CreatedAt` is a `DateTimeOffset` and needs the id as a tiebreaker because several events can share a timestamp: `UpdateIssue` sets the audit's `CreatedAt` to the issue's `UpdatedAt` at `BuildJiraStore.cs:247`, so a burst of writes in the same tick collides. The board is different: issues are ordered by status then rank (`BuildJiraStore.cs:65`), which is a UI ordering, so the honest answer is that a board is not paginated, it is filtered, by sprint or by assignee, and the column is capped by a WIP limit that already exists on the column model.

## 5. Where do background jobs enter?

Nowhere today; every code path completes inside the request, which is why the design is easy to reason about. The first realistic jobs are audit retention, since events accumulate forever in a document that is fully rewritten on every change, and any notification when an issue changes assignee or status.

The notification is the one with a design question. Today the only durable act is `Save()`, so a notification sent inside `UpdateIssue` would fire for a change that a later failure could still lose, and one sent after `Save()` returns is lost entirely if the process dies in between. The pattern that preserves the current all-or-nothing property is an outbox row written in the same transaction as the issue change, drained by a worker with at-least-once delivery, which means the consumer needs to tolerate duplicates. That is a real cost and it is the right one to pay, because the alternative, at-most-once delivery, silently drops the events people actually care about.

## 6. Authentication and authorization, properly.

`ResolveActor` at `Program.cs:97` reads `x-user-id` and trusts it, falling back to the oldest seeded user when the header is absent (`BuildJiraStore.cs:89`). Anyone can be an admin by editing a header. `astraupskill/VERIFICATION.md` states the repair did not add production authentication, and an answer that glosses over that is worse than no answer.

The replacement is the boring one: real tokens, with the role as a claim, and ASP.NET Core authorization policies replacing the two hand-written role checks at `BuildJiraStore.cs:441` and `:259`. The part worth thinking about is what does not move. `CanWriteIssues` is a coarse role check and belongs in a policy; but "may this user delete this comment" or "may this user move a card out of a column at its WIP limit" is a decision about a specific row, which a policy cannot make without loading data. Those belong in the store, next to the data, inside the same lock or transaction. Splitting authorization badly, some in the pipeline and some in the service with no rule for which, is how systems end up with a check that is enforced on one route and forgotten on another.

## 7. Observability before the first incident.

There is none: no logging beyond the framework defaults, no metrics, no correlation id. The audit trail is the closest thing, and it is a product feature rather than an operational one, capped at 50 entries on read and readable only by two roles.

First three additions. A correlation id per request, echoed in the response, so a user's report is findable. Structured logging of the error code rather than the message, so `VALIDATION_ERROR`, `FORBIDDEN` and `ISSUE_NOT_FOUND` become countable dimensions, which matters because `ToProblemResult` at `Program.cs:105` already collapses everything unrecognised into a 500, and a rising 500 rate is the signal that a store method invented a code nobody mapped. Third, the duration of `Save()`, because it is O(total data) and its degradation is gradual: the request that eventually times out will do so long after the write path stopped being cheap.

The one thing instrumentation cannot see is the data file being edited or corrupted out of band. `LoadOrSeed` at `BuildJiraStore.cs:478` deserializes whatever is there at startup and throws on malformed JSON, and there is no atomic-write path, so a crash inside `File.WriteAllText` produces exactly that state. A health check that deserializes the file, or simply making the write atomic through a temp file and rename, is worth more here than any dashboard.
