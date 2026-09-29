# 01. Codebase map: browser to durable JSON

The browser starts in `apps/dotnet/BuildJira.Api/wwwroot/app.js`. It loads the project list and an ATLAS board with `fetch`, renders issues, and sends a `PATCH /api/issues/{id}` when an editor saves. The static files are served by the same ASP.NET Core process, so this is one deployable application rather than a separate React development server.

`Program.cs` defines the minimal API route. The PATCH handler resolves the demo actor from `x-user-id`, parses the request body with `JsonDocument.ParseAsync`, clones the root element, and calls `BuildJiraStore.UpdateIssue`. `ToProblemResult` maps `VALIDATION_ERROR` to 400, `FORBIDDEN` to 403, and missing projects or issues to 404. The actor resolver is intentionally local teaching infrastructure: it is not authentication.

`BuildJiraStore` owns a singleton `BuildJiraState`. Its lists contain users, projects, columns, sprints, issues, and audit events. `GetBoard` projects that mutable state into immutable record DTOs. `UpdateIssue` locks `sync`, finds the issue, captures the audit “before” values, validates the JSON PATCH, and on success changes the issue, its project timestamp, one audit event, and the JSON file. `BuildJiraOptions.DataFile` can be absolute, which is the seam used by the regression harness.

The data path matters. `LoadOrSeed` reads an existing file, or seeds and saves one. `Save` serializes the entire state. Therefore a rejected mutation that remains in the singleton can become durable during an unrelated later save. A unit assertion against only the error response misses this risk. The course harness uses a new temporary absolute file, performs a rejected update, performs a valid update on another issue, constructs a new store, and checks the reopened board and audit list.

Try this small route map exercise. Starting at the UI save button, write the next calls in order: `fetch`, minimal API handler, actor resolution, store lock, candidate validation, accepted copy, audit, `Save`. Then locate each call with `rg -n "fetch|MapPatch|UpdateIssue|Save" wwwroot apps`. The useful boundary is the store: the HTTP test can prove 400, but only the store plus disposable file can prove that the failed title never reaches disk.

Here is a complete miniature client request that mirrors the browser’s responsibility:

```javascript
const response = await fetch('/api/issues/iss_atlas_101', {
  method: 'PATCH',
  headers: { 'content-type': 'application/json', 'x-user-id': 'usr_alex' },
  body: JSON.stringify({ title: 'Plan indicators' })
});
const payload = await response.json();
console.log(response.status, payload.title ?? payload.error?.code);
```

The client cannot decide whether a save is durable; it only sees the route result. That is why tracing must continue across the HTTP boundary. A learner can run this against the local app, then inspect the board and audit route as a second observation. Keep the browser path separate from archived `apps/web`: the latter is historical context and does not participate in this repair.
