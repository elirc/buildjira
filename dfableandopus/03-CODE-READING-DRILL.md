# Code reading drill: BuildJira on a shared screen

Six drills, timed like a live screen-share round. Answer out loud first.

## Drill 1: explain this code (4 minutes)

From `apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs:208`:

```csharp
            // Validate against an isolated candidate. ApplyPatch is deliberately allowed to
            // assign as it walks the body, so a later invalid property cannot leave the live
            // singleton partially changed.
            var candidate = Clone(issue);
            if (!ApplyPatch(candidate, body, out error))
            {
                return null;
            }

            candidate.UpdatedAt = DateTimeOffset.UtcNow;
            var index = state.Issues.FindIndex(item => item.Id == issueId);
            state.Issues[index] = candidate;
            issue = candidate;
```

Explain each line, then say what would go wrong if `Clone` were removed.

<details>
<summary>Answer</summary>

`Clone` is a JSON serialize-parse round trip (`BuildJiraStore.cs:643`), so `candidate` shares no references with the stored issue. `ApplyPatch` then mutates the candidate freely; because it assigns field by field as it walks, a body whose third property is invalid leaves the candidate half-changed, and that is fine precisely because the candidate is unreachable from `state`. The early `return null` with `error` set is the whole rejection path: no timestamp, no project update, no audit, no `Save`.

On success the timestamp is set on the candidate, the index is found, and line 226 publishes by replacement. `issue = candidate` re-points the local so the audit and DTO code below read the published object.

Without `Clone`, `issue` is the live object inside `state.Issues`, so the walker's partial assignments are immediately visible to `GetBoard`, and the next `Save()` from any request makes them durable. That is the original bug, preserved in `astraupskill/snapshots/BuildJiraStore-before.cs.txt`, and it is caught by `RejectedPatch_ChangesNothing_NotEvenInMemory` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:19`.

Worth naming as a cost: the clone is the most expensive line in the write path, and it silently drops any `[JsonIgnore]` property. A `record` with `with` expressions would give the same safety through the type system, at the price of collecting validated values before constructing.
</details>

## Drill 2: spot the bug (3 minutes)

A mutated copy of the story-points branch. The real code is `BuildJiraStore.cs:372`.

```csharp
        if (body.TryGetProperty("storyPoints", out var storyPoints))
        {
            if (storyPoints.ValueKind == JsonValueKind.Null)
            {
                issue.StoryPoints = null;
            }
            else
            {
                var value = storyPoints.GetInt32();
                if (value is < 0 or > 100)
                {
                    error = Validation("Story points must be an integer between 0 and 100.");
                    return false;
                }

                issue.StoryPoints = value;
            }
        }
```

<details>
<summary>Answer</summary>

`GetInt32()` is called without checking `ValueKind`. `JsonElement`'s typed accessors throw `InvalidOperationException` when the element is not a number and `FormatException` when it cannot be represented, so a body of `{"storyPoints":"5"}` no longer produces a 400 with `VALIDATION_ERROR`; it throws out of the store, past the `lock`, and becomes an unhandled exception in the pipeline, which the client sees as a 500 with no useful envelope.

The real branch at line 378 puts all three conditions in one guard: `storyPoints.ValueKind == JsonValueKind.Number && storyPoints.TryGetInt32(out var value) && value is >= 0 and <= 100`, with a single `else` producing the message. `TryGetInt32` rather than `GetInt32` also covers a JSON number that is a valid number but not an int, such as `5.5` or a value beyond `Int32`.

The `[Theory]` row `{"title":"Valid title","storyPoints":"5"}` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:74` fails on this mutation, and it fails by throwing rather than by asserting, which is itself the diagnostic.
</details>

## Drill 3: spot the bug (3 minutes)

A mutated copy of the audit and publish section. The real code is `BuildJiraStore.cs:224`.

```csharp
            candidate.UpdatedAt = DateTimeOffset.UtcNow;
            var index = state.Issues.FindIndex(item => item.Id == issueId);
            state.Issues[index] = candidate;
            issue = candidate;

            state.AuditEvents.Add(new AuditEvent
            {
                Id = NewId(),
                ActorId = actor.Id,
                Action = "issue.updated",
                Entity = "Issue",
                EntityId = issue.Id,
                Metadata = new Dictionary<string, object?>
                {
                    ["before"] = new { issue.Title, issue.Description, issue.Status },
                    ["after"] = JsonSerializer.Deserialize<Dictionary<string, object?>>(body.GetRawText(), JsonOptions)
                },
                CreatedAt = issue.UpdatedAt
            });
```

<details>
<summary>Answer</summary>

The `before` snapshot is built after the candidate has been published, and from `issue`, which line 227 has just re-pointed at the candidate. So `before` and `after` describe the same post-change state, and the audit trail records no change at all while looking perfectly well formed.

The real code captures `before` at `BuildJiraStore.cs:196`, before the clone on line 211, and it captures eight fields rather than three: `Title`, `Description`, `Status`, `Priority`, `AssigneeId`, `StoryPoints`, `Rank` and `DueDate`. The narrowing to three is the second defect: a patch that only changes the assignee produces an audit entry whose `before` cannot show what the assignee was.

This is the sort of bug a status-code test cannot see. The case that catches it is `AnAcceptedCombinedUpdate_PersistsAndWritesExactlyOneAuditEvent` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:132`, which checks the serialized before and after keys carry the old and the new title.
</details>

## Drill 4: predict the status code (5 minutes)

The API is running. `x-user-id` selects the actor from the seed: `usr_alex` is a `PROJECT_MANAGER`, `usr_priya` an `ENGINEER`, `usr_sam` a `VIEWER`. Give the status and one sentence of reasoning.

1. `PATCH /api/issues/{valid id}` as `usr_sam` with body `{"title":"New title"}`.
2. `PATCH /api/issues/{valid id}` as `usr_priya` with body `{"storyPoints":101}`.
3. `PATCH /api/issues/does-not-exist` as `usr_alex` with body `{"title":"New title"}`.
4. `PATCH /api/issues/{valid id}` as `usr_alex` with body `{"nickname":"x"}`.
5. `PATCH /api/issues/{valid id}` as `usr_alex` with body `[1,2,3]`.
6. `GET /api/audit` as `usr_priya`.
7. `GET /api/projects/ATLAS/board` with no `x-user-id` header at all.

<details>
<summary>Answers</summary>

1. **403.** `CanWriteIssues` at `BuildJiraStore.cs:441` admits only `ADMIN`, `PROJECT_MANAGER` and `ENGINEER`, and the check runs before the lock and before the body is examined. `FORBIDDEN` maps to 403 at `Program.cs:108`. The test is `AViewerCannotUpdateAnIssue` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:90`, and the HTTP version at `IssueApiTests.cs:81`.
2. **400 with `VALIDATION_ERROR`.** The guard at `BuildJiraStore.cs:378` requires 0 through 100. Nothing is mutated, because the walker was operating on the candidate. `IssueApiTests.cs:43` asserts the envelope and that the rejected title is absent from a following board read.
3. **404 with `ISSUE_NOT_FOUND`.** The lookup at `BuildJiraStore.cs:189` fails, and note the ordering: the role check comes first, so a viewer patching a nonexistent issue gets 403, not 404.
4. **200, and nothing changes.** `ApplyPatch` only inspects the properties it knows through `TryGetProperty`; unknown keys are ignored. A stricter API would reject them, and the honest answer names that as a deliberate PATCH-shaped choice with a cost: a client typo is silently accepted.
5. **400.** The first check in `ApplyPatch` at `BuildJiraStore.cs:286` refuses a body whose `ValueKind` is not `Object`, with "Request body must be a JSON object."
6. **403.** `GetAudit` at `BuildJiraStore.cs:259` is narrower than write access: only `ADMIN` and `PROJECT_MANAGER`. An engineer can change issues but cannot read the trail. `AViewerCannotReadTheAudit` at `UpdateIssueTests.cs:121` covers the viewer case.
7. **200.** The board route at `Program.cs:42` never resolves an actor, and even on the routes that do, `GetActor` at `BuildJiraStore.cs:89` falls back to the oldest seeded user when the header is absent. Anonymous reads work, which is a deliberate simulation, not an auth design.
</details>

## Drill 5: review this diff (6 minutes)

```diff
--- a/apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs
+++ b/apps/dotnet/BuildJira.Api/Services/BuildJiraStore.cs
@@ public IssueDto? UpdateIssue(
-        lock (sync)
-        {
-            var issue = state.Issues.FirstOrDefault(item => item.Id == issueId);
+        var issue = state.Issues.FirstOrDefault(item => item.Id == issueId);
+        lock (sync)
+        {
@@
-            if (body.TryGetProperty("assigneeId", out var assigneeId))
-            {
-                if (assigneeId.ValueKind == JsonValueKind.Null) { issue.AssigneeId = null; }
-                else if (assigneeId.ValueKind == JsonValueKind.String) { issue.AssigneeId = assigneeId.GetString(); }
-                else { error = Validation("Assignee id must be a string or null."); return false; }
-            }
+            if (body.TryGetProperty("assigneeId", out var assigneeId))
+            {
+                issue.AssigneeId = assigneeId.ValueKind == JsonValueKind.Null ? null : assigneeId.ToString();
+            }
@@ private void Save()
-        File.WriteAllText(dataFile, JsonSerializer.Serialize(state, JsonOptions));
+        Task.Run(() => File.WriteAllText(dataFile, JsonSerializer.Serialize(state, JsonOptions)));
```

<details>
<summary>Answer: three defects</summary>

**1. The lookup escapes the lock.** Moving `FirstOrDefault` above `lock (sync)` means it now races with another request's `state.Issues[index] = candidate` at `BuildJiraStore.cs:226`. `List<T>` is not safe for concurrent read and write; at best you read a stale object, at worst the enumeration throws. Every other public method on this store takes the lock before touching `state`, for example `GetBoard` at line 49 and `GetProjects` at line 38, and the discipline only works if it is unbroken.

**2. `assigneeId` loses its type check.** `JsonElement.ToString()` never throws, so a body of `{"assigneeId": 42}` now stores the string `"42"` and `{"assigneeId": {"id":"x"}}` stores the raw JSON text of the object. What used to be a 400 with a clear message becomes a 200 that writes garbage into a field other code joins on, at `BuildJiraStore.cs:471`. The `[Theory]` row `{"assigneeId":false}` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:73` fails, and it fails for the right reason: the patch is accepted.

**3. `Save` becomes fire and forget.** Three problems at once. The serialize now runs on a thread-pool thread outside the lock, so it reads `state` while another request mutates it. Two overlapping saves can interleave their writes to the same file. And the method returns before anything is on disk, so `UpdateIssue` reports success for a write that may fail silently, with the exception swallowed into an unobserved task. Every durability assertion in the suite that reopens the store, such as `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:43`, becomes a race.
</details>

## Drill 6: explain the fixture (4 minutes)

From `tests/BuildJira.Api.Tests/StoreFixture.cs:17`:

```csharp
    public StoreFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "buildjira-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(Root);
        DataFile = Path.Combine(Root, "fixture", "buildjira-data.json");
        Options = Microsoft.Extensions.Options.Options.Create(new BuildJiraOptions { DataFile = DataFile });
        Environment = new FixtureEnvironment(Root);
        Store = new BuildJiraStore(Options, Environment);
    }

    public BuildJiraStore Reopen() => new(Options, Environment);
```

What problem does this solve, and what does `Reopen` prove that the store alone cannot?

<details>
<summary>Answer</summary>

It removes shared state. The predecessor ran six scenario groups in order against one store in one directory, so tests could see each other's writes, order mattered, and a failure stopped the run. Here each test constructs its own fixture, gets a unique GUID directory and its own seeded store, and disposes the directory afterwards, catching `IOException` so a locked file on Windows cannot fail an otherwise green run (`StoreFixture.cs:47`).

Note that the store creates its own data file rather than being handed one: the constructor at `BuildJiraStore.cs:24` resolves the configured path against the content root, creates the directory at line 30, and `LoadOrSeed` at line 478 seeds and saves when no file exists. That is why a fake `IWebHostEnvironment` is needed at all.

`Reopen()` builds a second store over the same file. In-memory assertions only prove the object graph changed; reopening proves what was actually serialized, which is exactly the distinction the original bug turned on, since the leaked title lived in memory long before it reached disk. `ARejectedTitle_DoesNotBecomeDurable_WhenAnUnrelatedIssueIsSaved` at `tests/BuildJira.Api.Tests/UpdateIssueTests.cs:43` uses it, and so does the all-fields regression at line 178, which checks each patched field both in the returned DTO and after a reopen.

The HTTP tests solve the same problem differently, by pointing each `WebApplicationFactory<Program>` at a unique temp data file with `builder.UseSetting("BuildJira:DataFile", ...)`, so the checked-in `apps/dotnet/BuildJira.Api/Data/buildjira-data.json` is never written.
</details>
