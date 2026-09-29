# 03. Worked change: validate before committing

The exact pre-change implementation is preserved in [BuildJiraStore-before.cs.txt](snapshots/BuildJiraStore-before.cs.txt). The critical old path was conceptually:

```csharp
var issue = state.Issues.First(item => item.Id == issueId);
if (!ApplyPatch(issue, body, out error)) return null;
issue.UpdatedAt = DateTimeOffset.UtcNow;
Save();
```

Because `ApplyPatch` assigned as it walked, `{ "title": "Rejected replacement", "storyPoints": 101 }` changed `issue.Title` and then failed the story-points range check. No audit was appended, but `GetBoard` read the changed singleton. A subsequent valid description update on another issue called `Save`, serializing the leaked title. The [Program-before snapshot](snapshots/Program-before.cs.txt) shows the unchanged HTTP mapping around this store call.

The delivered implementation made the transaction boundary visible like this (the `CopyMutableIssueFields` line has since been replaced - see "Publishing the candidate instead of copying fields back" at the end of this chapter):

```csharp
var candidate = Clone(issue);
if (!ApplyPatch(candidate, body, out error)) return null;
CopyMutableIssueFields(candidate, issue);   // now: state.Issues[index] = candidate;
issue.UpdatedAt = DateTimeOffset.UtcNow;
project.UpdatedAt = issue.UpdatedAt;
state.AuditEvents.Add(...);
Save();
```

The candidate is a complete issue copy, so omitted properties retain their existing values and explicit nulls remain clears. The copy helper names every mutable PATCH field. This is safer to review than replacing the whole object because it makes identity preservation explicit. `ApplyPatch` now rejects non-string title, description, assignee, and due-date tokens before accessors, and guards numeric accessors with `ValueKind.Number`.

Review the change with three questions. Can any line before `CopyMutableIssueFields` reach `state`? Does every return from `ApplyPatch` happen before project timestamp, audit, and `Save`? Does the success path append one audit only after the accepted copy? These questions are more useful than checking that a 400 response exists. The harness answers them at the board, file, reopened store, and audit levels.

The smallest ordering sketch for the commit looks like this. It is intentionally pseudocode: `CreateUpdateAudit` is a placeholder for the real inline audit construction in `BuildJiraStore`, so copy the ordering rather than compiling this excerpt.

```csharp
var candidate = Clone(issue);
if (!ApplyPatch(candidate, body, out var error))
    return null;
CopyMutableIssueFields(candidate, issue);
issue.UpdatedAt = DateTimeOffset.UtcNow;
state.AuditEvents.Add(CreateUpdateAudit(issue, body));
Save();
return ToIssueDto(issue);
```

This is a teaching excerpt rather than a second implementation. Its value is the order: candidate work, accepted copy, timestamp, audit, save. A reviewer can compare the excerpt with the real method and identify any new side effect added before validation. If a future field needs asynchronous lookup, keep that lookup outside the live mutation and decide whether its result belongs in candidate validation or in a separate transaction boundary.


## Follow-up: publishing the candidate instead of copying fields back

The delivered repair validated against `Clone(issue)` and then called a helper that copied eight named fields back onto the live object:

```csharp
private static void CopyMutableIssueFields(Issue source, Issue target)
{
    target.Title = source.Title;
    target.Description = source.Description;
    // ...six more, by hand
}
```

That is the fragile option, and it is worth understanding exactly why, because the failure is silent. `ApplyPatch` and `CopyMutableIssueFields` are tied together only by the discipline of whoever edits them. Add a ninth patchable property - say `sprintId` - to the walker and forget the helper, and the API validates it, reports **200 OK**, writes an audit event saying it changed, and drops it. Nothing throws, no test that checks status codes fails, and the client believes the save succeeded. A bug that lies about success costs far more than one that crashes.

`UpdateIssue` now publishes the validated candidate by replacing the stored object:

```csharp
var candidate = Clone(issue);
if (!ApplyPatch(candidate, body, out error))
{
    return null;                       // nothing was published; the live object never changed
}

candidate.UpdatedAt = DateTimeOffset.UtcNow;
var index = state.Issues.FindIndex(item => item.Id == issueId);
state.Issues[index] = candidate;       // one statement, no field list to forget
issue = candidate;
```

The candidate is a full clone, so `Id`, `Key`, `ProjectId`, `SprintId`, `Type`, `ReporterId` and `CreatedAt` already carry the stored values and `ApplyPatch` never touches them - there is nothing to restore. If `ApplyPatch` could overwrite an identity field, you would restore those explicitly onto the candidate before publishing it; that is still a list, but a list of things that must *not* change, which is shorter and far more stable than a list of things that must.

`UpdateIssueTests.EveryPatchableField_SurvivesAValidPatch` pins the behaviour: it sets all eight patchable fields in one body and asserts each one both in the returned DTO and after reopening the store from disk, then asserts `Id`, `Key`, `Type` and `Reporter` are unchanged while `UpdatedAt` is not.

**What a `record` would give you.** If `Issue` were a `record` with `init`-only properties, this class of bug disappears into the type system:

```csharp
public sealed record Issue(string Id, string Key, string Title, string? Description, /* ... */);

var candidate = issue with { Title = newTitle, StoryPoints = newPoints };
```

`with` copies every property and overrides only the ones you name, so there is no hand-written list to drift and no mutable object for a half-finished patch to corrupt. The cost is that a `with`-based patch walker cannot assign as it goes: you collect the validated values first (into locals or an options object) and build the record once at the end - which is arguably the clearer design anyway, and the same "materialise before you mutate" rule the other courses in this collection keep arriving at.

## Follow-up: one branch for an invalid due date

`ApplyPatch` had two `else` arms for `dueDate` with byte-identical bodies (one for "not a string", one for "a string that did not parse"). They are now a single `else`. Duplicated branches with the same body are worth collapsing not for brevity but because the duplication implies a distinction that does not exist - the next reader will look for the difference and find none.
