# Take-home: issue comments with role-aware deletion

Time box: 3 to 4 hours. Work in `apps/dotnet/BuildJira.Api` and `tests/BuildJira.Api.Tests`. The acceptance criteria are the specification.

## Brief

Issues have an audit trail but no discussion. Add comments.

- `POST /api/issues/{id}/comments` with `{"body": "..."}` creates a comment authored by the resolved actor.
- `GET /api/issues/{id}/comments` returns the comments for that issue, oldest first.
- `DELETE /api/comments/{commentId}` removes one. An author may delete their own comment; an `ADMIN` or `PROJECT_MANAGER` may delete anyone's; nobody else may delete.
- A comment body is 1 to 4000 characters after trimming. Creating or deleting writes one audit event, the way `UpdateIssue` does at `apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs:235`.

## Acceptance criteria

1. A `Comment` type is added to `apps/dotnet/BuildJira.Api/Models/Domain.cs` and a `Comments` collection to `BuildJiraState`, with a DTO in `Models/Contracts.cs` that exposes the author as a `UserDto`, the way `ToIssueDto` does at `BuildJiraStore.cs:471`.
2. Store methods follow the existing signature style: a nullable return plus `out ErrorEnvelope? error`, with the error codes mapped in `ToProblemResult` at `apps/dotnet/BuildJira.Api/Program.cs:103`. A new code needs a new arm there, or it becomes a 500.
3. Every read and write of `state` happens inside `lock (sync)`, and role checks run before the lock, matching `UpdateIssue` at `BuildJiraStore.cs:181` and `:187`.
4. Validation refuses a non-object body, a missing `body` property, a non-string `body`, and a body outside 1 to 4000 characters after trimming, each as a 400 `VALIDATION_ERROR`. Guard every `JsonElement` accessor with a `ValueKind` check first, the way `BuildJiraStore.cs:378` does.
5. Deleting someone else's comment as an `ENGINEER` is 403 `FORBIDDEN`. Deleting a comment that does not exist is 404 with a new code. Decide and justify the order of those two checks when both apply.
6. Deleting an issue is out of scope, but say in your notes what should happen to its comments and why.
7. No regression: the existing 20 cases still pass with `dotnet test tests/BuildJira.Api.Tests/BuildJira.Api.Tests.csproj -c Release`, and the console harness in `tests/BuildJira.Api.Regression` still passes.

## What to submit

- A branch or patch with the model, store, route and test changes.
- New tests in `tests/BuildJira.Api.Tests`, using `StoreFixture` for store-level cases and `WebApplicationFactory<Program>` for at least one HTTP case, following `tests/BuildJira.Api.Tests/IssueApiTests.cs`. Every HTTP test must point at a unique temp data file with `builder.UseSetting("BuildJira:DataFile", ...)` so the checked-in data file is untouched.
- `NOTES.md` at the repository root, one page: your check ordering for criterion 5, what happens to comments when an issue is deleted, and what you left undone.

## Grading rubric

| Criterion | Strong submission | Weak submission |
|---|---|---|
| Mutation discipline | Nothing reachable from `state` is changed until the request is fully validated, matching the candidate-then-publish shape at `BuildJiraStore.cs:211` and `:226` | A comment object is added to the list and then validated, or a partially built comment is left behind on a rejected request |
| JSON handling | Every accessor guarded by `ValueKind` first, so a malformed body is a 400 with an envelope | `GetString()` called directly, turning `{"body":42}` into an unhandled exception and a 500 |
| Authorization | Role and ownership decided before the lock where possible, with a stated reason for whether a non-author sees 403 or 404 | Ownership checked in the route, or the same 403 returned for a nonexistent comment with no reasoning given |
| Locking | Every `state` access inside `lock (sync)`, including the read path, matching `GetBoard` at `BuildJiraStore.cs:49` | A LINQ query over `state.Comments` outside the lock, racing with a concurrent add |
| Audit | Exactly one event per accepted mutation, with a `before`/`after` shape consistent with `BuildJiraStore.cs:242` | No audit, several events per request, or an event written on a rejected request |
| Tests | Per-test `StoreFixture`, at least one `Reopen()` assertion proving the comment reached disk, plus a `[Theory]` of malformed bodies and one HTTP case | Happy path only, shared state between tests, or an HTTP test pointed at the checked-in data file |

## Reviewer's notes

The first thing read is the order of operations in the create and delete methods. This codebase exists because a rejected request once mutated shared state, so a submission that builds a `Comment`, adds it to `state.Comments`, and then validates has reproduced the bug the repository is a case study in. The comment in the source at `BuildJiraStore.cs:208` says this out loud, so missing it is not a matter of taste.

Second, the `JsonElement` handling. `POST /api/issues/{id}/comments` can be modelled with a typed input record, the way `CreateIssue` takes a `CreateIssueInput` at `BuildJiraStore.cs:97`, or with raw `JsonElement` walking, the way `UpdateIssue` does. Both are defensible and the choice is worth a sentence in the notes; what is not defensible is raw walking with unguarded accessors. A candidate who picks the typed record and explains that a create has no absent-versus-null distinction to preserve, unlike a PATCH, is showing they understood why the two paths differ in the existing code.

Third, the 403-versus-404 decision in criterion 5. There is a real argument each way and the existing code already picks a side in a comparable place: `UpdateIssue` checks the role first at `BuildJiraStore.cs:181` and the existence second at `:189`, so a viewer patching a nonexistent issue gets 403. Consistency with that is the easiest defence. A candidate who instead argues that a non-author should see 404 to avoid confirming a comment exists is also right, and should say what it costs, which is that an author who mistypes an id cannot tell the two cases apart.

Fourth, the audit. One event per accepted mutation, and none on rejection. The existing suite counts audit entries as part of its rejection assertions, for example `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:38`, so a submission that writes an audit event before validation completes fails a test it did not write.

Finally, the notes. The issue-deletion question in criterion 6 has no code to write and is the part that separates candidates: cascade, orphan, or refuse to delete an issue that has comments, each with a consequence for the whole-file rewrite at `BuildJiraStore.cs:497`. An answer that also notices there is no delete endpoint for issues today, so the question is about a future design rather than existing behavior, is reading the codebase rather than the brief.
