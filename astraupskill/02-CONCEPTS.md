# 02. Concepts: reference mutation and candidate isolation

In C#, a class variable holds a reference. `var issue = state.Issues.First(...)` points at the object in the singleton list. Passing that variable to `ApplyPatch` does not copy it. The original implementation therefore made each assignment immediately visible: `issue.Title = value` changed the board even if a later property failed validation. A lock protects concurrent callers from interleaving, but it does not undo an already completed assignment. Rollback is possible, yet requires a complete and reliable before snapshot.

The repair chooses a candidate. `var candidate = Clone(issue)` serializes and deserializes the issue using the store’s JSON options. `ApplyPatch(candidate, body, out error)` can keep its simple sequential assignments. If any property is invalid, the candidate is discarded and the live reference has not changed. If every property is valid, the candidate is published. The delivered version did that with `CopyMutableIssueFields(candidate, issue)`, transferring only PATCH-owned fields; the current version replaces the stored object outright (`state.Issues[index] = candidate`), which has the same effect without a hand-maintained field list - chapter 03 explains why that matters. Either way, identity, key, project, sprint, type, reporter and creation time are untouched, and `UpdatedAt` is assigned once after acceptance.

PATCH has two states for nullable fields. An omitted property means preserve the old value because `TryGetProperty` is false. An explicit JSON `null` means clear it for `description`, `assigneeId`, `storyPoints`, or `dueDate`. A candidate naturally preserves omission and records null as a deliberate clear. The code also checks `ValueKind` before calling `GetString` or `TryGetInt32`; otherwise malformed JSON kinds can throw instead of returning the established validation envelope.

The lock still matters. It makes the read, candidate validation, accepted copy, audit append, and save one in-process critical section. It does not provide crash-safe file replacement or multi-process coordination; those are separate limits. The regression checks the guarantees this repair claims: no live mutation, timestamp, audit, or file write on rejection, then exactly one audit and durable accepted values on success.

Practice: explain the result of this example before running it: `var live = new Issue { Title = "old" }; var candidate = JsonSerializer.Deserialize<Issue>(JsonSerializer.Serialize(live))!; candidate.Title = "new";`. Which title changes? Now replace `candidate` with `live` and answer why the old bug appears. Finally list which fields `CopyMutableIssueFields` should copy and which it must preserve.

This complete console fragment demonstrates omission and null without any web framework:

```csharp
using System.Text.Json;
var issue = new Issue { Title = "old", Description = "keep", StoryPoints = 3 };
var candidate = JsonSerializer.Deserialize<Issue>(JsonSerializer.Serialize(issue))!;
using var document = JsonDocument.Parse("{\"title\":\"new\",\"description\":null}");
candidate.Title = document.RootElement.GetProperty("title").GetString()!;
candidate.Description = null;
Console.WriteLine($"live={issue.Title}/{issue.Description}; candidate={candidate.Title}/{candidate.Description}");
```

Expected output is `live=old/keep; candidate=new/`. The empty suffix represents a null description. If the body omitted `description`, the candidate would retain `keep`. This is the small mental model behind the full store: candidate construction gives validation a workspace, while the commit helper gives mutation a narrow, reviewable boundary.


## What `Clone<T>` costs, and the two alternatives

`BuildJiraStore` clones with a JSON round trip:

```csharp
private static T Clone<T>(T value) =>
    JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, JsonOptions), JsonOptions)!;
```

It is four lines, it is obviously correct, and it deep-copies anything the serializer can handle. It is also the most expensive way to copy an object in .NET: every update allocates a string (or byte buffer) the size of the serialized issue, runs the writer over every property, then runs the reader back over it, building a second object graph. For one issue on a demo it is invisible; on a hot endpoint it is measurable, and it quietly drags in every serializer quirk you own - a `JsonIgnore`d property is silently lost by the clone, a custom converter runs twice per request, and a cyclic reference throws.

Two alternatives, in increasing order of how a production codebase would actually do it:

**1. A copy constructor or `MemberwiseClone`.**

```csharp
public Issue(Issue other)
{
    Id = other.Id; Key = other.Key; /* ...every property... */
}
```

Cheap and explicit, and for a `record` you get it free as `with`. The catch is the same coupling the copy-back helper had: a new property must be added to the constructor by hand, or the copy silently drops it. Mitigate it with a test that round-trips an object with every property set to a non-default value and asserts equality - that is the compile-time tie you cannot otherwise get. (`MemberwiseClone` avoids the list but is a *shallow* copy: reference-typed members are shared, which for an object whose fields are all strings and value types is fine, and for one holding a `List<T>` is a bug waiting to happen.)

**2. Validate into a DTO, never touch the entity.** This is what an EF Core codebase does, and it makes cloning unnecessary:

```csharp
// 1. Bind and validate the request into its own type. The entity is not in scope yet.
if (!UpdateIssueInput.TryParse(body, out var input, out var error)) return Problem(error);

// 2. Load the entity and apply already-valid values. There is nothing to roll back,
//    because nothing invalid ever reached it.
var issue = await db.Issues.FirstAsync(i => i.Id == issueId, ct);
input.ApplyTo(issue);
await db.SaveChangesAsync(ct);
```

The candidate-clone pattern in this project exists because `ApplyPatch` validates *and* assigns in one pass over the JSON. Split those two responsibilities and the clone disappears: parsing produces a validated value object, and the entity is only touched with values that are already known good. That is also why the EF Core version is safer than it looks - inside `SaveChangesAsync` the change tracker writes only what you assigned, and a validation failure before the assignment leaves a clean tracker.

## From a JSON file to a database

The store keeps one `BuildJiraState` in memory behind a `lock`, and `Save()` rewrites the whole JSON file. Every guarantee it gives you has a database counterpart worth naming:

| Here | With EF Core and a real database |
|---|---|
| `lock (sync)` around read-modify-write | A transaction. `SaveChangesAsync` wraps all tracked changes in one; use `BeginTransactionAsync` when several saves must be atomic. A `lock` covers one process only. |
| Rewriting the whole file on every change | An `UPDATE` of the affected rows. The file rewrite is also the reason "an unrelated valid save made the rejected title durable" was possible at all: one write publishes *everything* in memory. |
| Issue + project timestamp + audit event written together by one `Save()` | The same three writes inside one `SaveChangesAsync`, so an audit row cannot exist without the change it records. |
| No protection against two concurrent editors | A concurrency token (`[Timestamp] byte[] RowVersion`, or `.IsConcurrencyToken()` on a version column): EF adds `WHERE RowVersion = @original` and raises `DbUpdateConcurrencyException`, which becomes a 409/412 instead of a silent last-write-wins. |
| `state.Issues.FindIndex(...)` then replace | `db.Issues.FirstOrDefaultAsync(i => i.Id == id, ct)` - and for a blind update, `ExecuteUpdateAsync` with the predicate, checking the affected-row count. |
| Non-atomic file replacement | A crash mid-`Save()` can truncate the file; a database write is atomic by construction. The limits section of `VERIFICATION.md` says so explicitly; do not read this store as durable. |
