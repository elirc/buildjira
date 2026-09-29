# 04. Testing and debugging the rejected PATCH

The decisive test uses the real `BuildJiraStore`, not a mock. It creates an absolute path below a unique temporary directory. Construction seeds the file, so the test can capture a board DTO, project timestamp, audit entries, and exact bytes. It submits a body with an early valid title and late invalid story points. The expected result is a null issue and `VALIDATION_ERROR`. The same store must still report the original title, timestamp, audit count, and bytes.

The second step explains why bytes matter. The test updates `iss_atlas_102` with a valid description. That operation is allowed to save the whole state. A new `BuildJiraStore` is opened against the same temporary path. `iss_atlas_101` must still have its original title, while the second issue has its new description. The reopened audit count is the seed count plus exactly one. This catches the original bug even if an in-memory assertion were accidentally removed.

Malformed kinds are a separate debugging class. `GetString()` throws for numbers, booleans, arrays, and objects. `TryGetInt32()` throws for strings. The harness sends wrong kinds for title, description, assignee, due date, story points, and rank and asserts controlled `VALIDATION_ERROR`, unchanged DTO, and unchanged bytes for each. A debugger breakpoint inside `ApplyPatch` should show assignments happening only on the candidate.

The success test combines every supported field, including `description: null`, `assigneeId: null`, `storyPoints: null`, and `dueDate: null`, then reopens the file and checks title, status, priority, points, rank, due date, and cleared nullable values. It inspects the durable `issue.updated` audit action and serialized before/after metadata. The same harness sends a valid update as viewer `usr_sam` and checks `FORBIDDEN`, unchanged board, audit count, and bytes, plus missing-issue behavior. HTTP tests would additionally prove route status codes; direct store tests prove the core state and persistence contract.

When diagnosing a failure, classify it by layer: parse/accessor exception, validation envelope, live DTO mutation, project timestamp, audit count, file bytes, or reopened state. That classification prevents a green status-code assertion from hiding a durable state defect. The exact command and raw output are recorded in [VERIFICATION.md](VERIFICATION.md).

A compact assertion sequence is useful when adapting the harness:

```csharp
var before = store.GetBoard("ATLAS")!;
var bytes = File.ReadAllBytes(dataFile);
var result = store.UpdateIssue(id, invalidBody, actor, out var error);
Assert(result is null && error!.Error.Code == "VALIDATION_ERROR", "reject");
Assert(store.GetBoard("ATLAS")!.Issues.Single(i => i.Id == id) == before.Issues.Single(i => i.Id == id), "state");
Assert(File.ReadAllBytes(dataFile).SequenceEqual(bytes), "disk");
```

Run the assertions against a unique path per test so a stale file cannot make a broken implementation appear correct. If the assertion fails, print the old and new records as JSON; the first differing field usually identifies whether candidate isolation or persistence ordering is at fault.


## The xUnit suite (`dotnet test`)

Everything described above is now also an xUnit project, `tests/BuildJira.Api.Tests`, so the delivery has a real test count instead of one harness:

```powershell
dotnet test tests/BuildJira.Api.Tests/BuildJira.Api.Tests.csproj -c Release
```

Observed: `Passed!  - Failed:     0, Passed:    20, Skipped:     0, Total:    20`. The console harness at `tests/BuildJira.Api.Regression/Program.cs` is still there and still passes; keep it for the "one script, no framework" shape, but read the xUnit project first.

What the conversion changes, beyond the count:

- **No fail-fast masking.** The harness threw on the first failed `Assert(...)`, so one broken behaviour hid every check after it. Each `[Fact]` is reported independently.
- **No shared state.** `StoreFixture` gives every test its own temporary directory, its own JSON file and its own freshly seeded store, and deletes the directory in `Dispose()`. In the harness, scenario 5 ran against whatever scenario 4 left behind.
- **The malformed bodies are data, not a loop.** They were already parameterised in the harness; as a `[Theory]` with one `[InlineData]` per body, a failure names the body that failed.

```csharp
[Theory]
[InlineData("{\"title\":\"Valid title\",\"priority\":\"NOPE\"}")]
[InlineData("{\"title\":\"Valid title\",\"status\":7}")]
[InlineData("{\"title\":\"Valid title\",\"storyPoints\":\"5\"}")]
// ...ten rows in total
public void MalformedFieldKind_IsAValidationError_AndMutatesNothing(string json)
{
    using var fixture = new StoreFixture();
    var before = StoreFixture.Issue(fixture.Board(), IssueId);
    var bytes = fixture.FileBytes();

    var result = fixture.Store.UpdateIssue(IssueId, Body(json), fixture.Actor, out var error);

    Assert.Null(result);
    Assert.Equal("VALIDATION_ERROR", error?.Error.Code);
    Assert.Equal(before, StoreFixture.Issue(fixture.Board(), IssueId));
    Assert.Equal(bytes, fixture.FileBytes());
}
```

## HTTP status codes are now exercised

The paragraph above used to end "HTTP tests would additionally prove route status codes". They now exist. `IssueApiTests` uses `WebApplicationFactory<Program>`, which boots the API's own `Program.cs` in-process - no port, no `dotnet run`, no readiness loop - and points it at a temporary data file through configuration so the checked-in data is never touched:

```csharp
_factory = new WebApplicationFactory<Program>()
    .WithWebHostBuilder(builder => builder.UseSetting("BuildJira:DataFile", dataFile));
```

Three cases: `storyPoints: 101` returns **400** with `error.code == "VALIDATION_ERROR"` and the rejected title is absent from a following board read; a valid patch returns **200** and the new value is readable on the board; a patch sent as viewer `usr_sam` returns **403** with `FORBIDDEN`. Two things this needs that are easy to forget: `public partial class Program { }` at the end of the API's `Program.cs` (a top-level-statements program has no otherwise-accessible entry-point type), and a `PackageReference` to `Microsoft.AspNetCore.Mvc.Testing`.

The store tests and the HTTP tests answer different questions. The store tests prove what happened to state and to the bytes on disk; the HTTP tests prove what the client was told. A repair that fixes the state but reports 500 passes one and fails the other, which is exactly why both exist.
