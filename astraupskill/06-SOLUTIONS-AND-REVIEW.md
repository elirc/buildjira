# 06. Solutions and review

Exercise 1 solution: `live` references the object inside `state.Issues`. A candidate is `var candidate = Clone(live);`. Mutating the candidate changes only its graph. A later validation failure can therefore discard it without restoring anything. A lock is still needed around the whole operation because another request could otherwise observe or overwrite state between validation and save.

Exercise 2 solution (the delivered helper; the shipped code now publishes the candidate by replacing the stored object instead - see chapter 03 and exercise 8):

```csharp
private static void CopyMutableIssueFields(Issue source, Issue target)
{
    target.Title = source.Title;
    target.Description = source.Description;
    target.Status = source.Status;
    target.Priority = source.Priority;
    target.AssigneeId = source.AssigneeId;
    target.StoryPoints = source.StoryPoints;
    target.Rank = source.Rank;
    target.DueDate = source.DueDate;
}
```

`UpdatedAt` is a commit marker, so it changes only after all validation passes. The identity and relationship fields are not PATCH-owned fields in this route and remain stable.

Exercise 3 solution: a string-only guard precedes `GetString`; a number-only guard precedes `TryGetInt32`; due date accepts only string or null. A concrete safe shape is:

```csharp
if (body.TryGetProperty("rank", out var rank) &&
    (rank.ValueKind != JsonValueKind.Number || !rank.TryGetInt32(out var value) || value < 0))
{
    error = Validation("Rank must be a non-negative integer.");
    return false;
}
if (body.TryGetProperty("dueDate", out var dueDate))
{
    if (dueDate.ValueKind == JsonValueKind.Null)
    {
        issue.DueDate = null;
    }
    else if (dueDate.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(dueDate.GetString(), out var value))
    {
        issue.DueDate = value;
    }
    else
    {
        // One branch for every remaining case: a wrong JSON kind, or a string that does not
        // parse as a date-time. Same message, same branch. (The shipped code once had these as
        // two separate `else` arms with identical bodies; a reviewer should collapse that.)
        error = Validation("Due date must be an ISO-8601 date-time string or null.");
        return false;
    }
}
```

The same pattern applies to title, description, assignee, and story points. Every failure sets `Validation(...)` and returns false. The candidate may have partial values, but the live issue cannot.

Exercise 4 solution: capture `File.ReadAllBytes`, call the rejected update, compare `SequenceEqual`, compare the DTO record, timestamp, and audit count, then perform the unrelated valid update and reopen. A runnable assertion shape is:

```csharp
var before = store.GetBoard("ATLAS")!;
var bytes = File.ReadAllBytes(dataFile);
Assert(store.UpdateIssue(id, invalid, actor, out var error) is null, "must reject");
Assert(error!.Error.Code == "VALIDATION_ERROR", "error code");
Assert(store.GetBoard("ATLAS")!.Issues.Single(i => i.Id == id) == before.Issues.Single(i => i.Id == id), "board");
Assert(File.ReadAllBytes(dataFile).SequenceEqual(bytes), "file");
```

Counts are seed 1, rejected still 1, unrelated 2, combined accepted 3. Explicit `storyPoints: null` and `dueDate: null` must remain null after reopening, while omission leaves the prior value. For Exercise 7, the viewer assertion reuses the actual `FixtureEnvironment` class defined at the bottom of the linked [regression harness](../tests/BuildJira.Api.Regression/Program.cs); it captures board, bytes, and audit count before calling `UpdateIssue` with `viewer` and expects `FORBIDDEN`.

Exercise 5 review: direct store tests do not prove `Program` maps validation to 400, viewer rejection to 403, or missing issue to 404. They do prove the risky state boundary and real JSON persistence. A small HTTP test can supplement them; replacing this regression with only an HTTP status test would miss the original durable leak.

A reviewer should ask whether each new field has a validation rule, whether malformed JSON kinds are safe, whether every rejected path avoids timestamp/audit/save, and whether one accepted request creates one audit. They should also read the limits: file-write crash atomicity and multi-process coordination remain future work.

For Exercise 6, the fixture’s essential setup is:

```csharp
var root = Path.Combine(Path.GetTempPath(), "buildjira", Guid.NewGuid().ToString("n"));
var dataFile = Path.Combine(root, "fixture", "data.json");
Directory.CreateDirectory(root);
var store = new BuildJiraStore(
    Options.Create(new BuildJiraOptions { DataFile = dataFile }),
    new FixtureEnvironment(root));
```

The important review point is not the temporary directory name. It is that `DataFile` is absolute and unique, making every byte assertion attributable to this process. For Exercise 7, expected audit counts are 1 after seed, 1 after rejection, 2 after the unrelated accepted description, and 3 after the combined accepted update. A count of 3 with the wrong title still fails the lesson: side-effect cardinality and state content are separate assertions.

If a reviewer proposes “restore the old title in the error branch,” ask what happens when a future field is added or an exception occurs between assignments. Candidate isolation keeps the rejected graph disposable and makes the invariant local to the method. That is easier to extend than a growing rollback list. The accepted audit review should inspect the reopened first event’s `Action`, `EntityId`, and serialized metadata, including both `before` and `after`; a count alone cannot prove the event describes the operation that was accepted.
