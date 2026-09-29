using System.Text.Json;
using BuildJira.Api.Models;
using BuildJira.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

var root = Path.Combine(Path.GetTempPath(), "buildjira-regression", Guid.NewGuid().ToString("n"));
Directory.CreateDirectory(root);
var dataFile = Path.Combine(root, "fixture", "buildjira-data.json");
var options = Options.Create(new BuildJiraOptions { DataFile = dataFile });
var environment = new FixtureEnvironment(root);
var store = new BuildJiraStore(options, environment);
var actor = store.GetActor("usr_alex") ?? throw new InvalidOperationException("seed actor missing");
var viewer = store.GetActor("usr_sam") ?? throw new InvalidOperationException("seed viewer missing");

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static IssueDto Issue(BoardResponse board, string id) =>
    board.Issues.Single(issue => issue.Id == id);

var initialBoard = store.GetBoard("ATLAS") ?? throw new InvalidOperationException("seed board missing");
var initialIssue = Issue(initialBoard, "iss_atlas_101");
var initialAudit = store.GetAudit(actor, out var initialAuditError) ?? throw new InvalidOperationException(initialAuditError?.Error.Message);
var initialBytes = File.ReadAllBytes(dataFile);
var rejectedTitle = JsonDocument.Parse("{\"title\":\"Rejected replacement\",\"storyPoints\":101}").RootElement.Clone();
Assert(store.UpdateIssue(initialIssue.Id, rejectedTitle, actor, out var rejectedError) is null, "late invalid patch must return null");
Assert(rejectedError?.Error.Code == "VALIDATION_ERROR", "late invalid patch must be validation error");
var afterRejectedBoard = store.GetBoard("ATLAS")!;
Assert(Issue(afterRejectedBoard, initialIssue.Id) == initialIssue, "rejected patch changed same-instance issue");
Assert(afterRejectedBoard.Project.UpdatedAt == initialBoard.Project.UpdatedAt, "rejected patch changed project timestamp");
Assert(store.GetAudit(actor, out _)!.Count == initialAudit.Count, "rejected patch added audit");
Assert(File.ReadAllBytes(dataFile).SequenceEqual(initialBytes), "rejected patch wrote the JSON file");

var second = Issue(afterRejectedBoard, "iss_atlas_102");
var valid = JsonDocument.Parse("{\"description\":\"Unrelated durable update\"}").RootElement.Clone();
Assert(store.UpdateIssue(second.Id, valid, actor, out var validError) is not null && validError is null, "valid unrelated update failed");
var reopened = new BuildJiraStore(options, environment);
var reopenedBoard = reopened.GetBoard("ATLAS")!;
Assert(Issue(reopenedBoard, initialIssue.Id).Title == initialIssue.Title, "rejected title became durable after unrelated save");
Assert(Issue(reopenedBoard, second.Id).Description == "Unrelated durable update", "valid description did not persist");
var reopenedAudit = reopened.GetAudit(actor, out _)!;
Assert(reopenedAudit.Count == initialAudit.Count + 1, "exactly one audit should be added");

foreach (var body in new[]
{
    "{\"title\":\"Valid title\",\"priority\":\"NOPE\"}",
    "{\"title\":\"Valid title\",\"status\":7}",
    "{\"title\":\"Valid title\",\"rank\":-1}",
    "{\"title\":\"Valid title\",\"dueDate\":true}",
    "{\"title\":\"Valid title\",\"dueDate\":{}}",
    "{\"title\":42,\"description\":\"later\"}",
    "{\"title\":\"Valid title\",\"description\":12}",
    "{\"title\":\"Valid title\",\"assigneeId\":false}",
    "{\"title\":\"Valid title\",\"storyPoints\":\"5\"}"
})
{
    var before = Issue(reopened.GetBoard("ATLAS")!, initialIssue.Id);
    var bytes = File.ReadAllBytes(dataFile);
    using var document = JsonDocument.Parse(body);
    Assert(reopened.UpdateIssue(initialIssue.Id, document.RootElement.Clone(), actor, out var error) is null, $"invalid body accepted: {body}");
    Assert(error?.Error.Code == "VALIDATION_ERROR", $"invalid body did not return validation error: {body}");
    Assert(Issue(reopened.GetBoard("ATLAS")!, initialIssue.Id) == before, $"invalid body mutated live state: {body}");
    Assert(File.ReadAllBytes(dataFile).SequenceEqual(bytes), $"invalid body wrote file: {body}");
}

var viewerBoard = reopened.GetBoard("ATLAS")!;
var viewerBytes = File.ReadAllBytes(dataFile);
var viewerAuditCount = reopened.GetAudit(actor, out _)!.Count;
var viewerBody = JsonDocument.Parse("{\"title\":\"Viewer attempt\"}").RootElement.Clone();
Assert(reopened.UpdateIssue(initialIssue.Id, viewerBody, viewer, out var viewerUpdateError) is null, "viewer update must be rejected");
Assert(viewerUpdateError?.Error.Code == "FORBIDDEN", "viewer update must return forbidden");
Assert(Issue(reopened.GetBoard("ATLAS")!, initialIssue.Id) == Issue(viewerBoard, initialIssue.Id), "viewer update changed issue");
Assert(reopened.GetBoard("ATLAS")!.Project.UpdatedAt == viewerBoard.Project.UpdatedAt, "viewer update changed project timestamp");
Assert(reopened.GetAudit(actor, out _)!.Count == viewerAuditCount, "viewer update added audit");
Assert(File.ReadAllBytes(dataFile).SequenceEqual(viewerBytes), "viewer update wrote file");

var combined = JsonDocument.Parse("{\"title\":\"Accepted combined update\",\"description\":null,\"status\":\"IN_PROGRESS\",\"priority\":\"CRITICAL\",\"assigneeId\":null,\"storyPoints\":null,\"rank\":77,\"dueDate\":null}").RootElement.Clone();
var beforeCombined = Issue(reopened.GetBoard("ATLAS")!, initialIssue.Id);
var auditBeforeCombined = reopened.GetAudit(actor, out _)!.Count;
Assert(reopened.UpdateIssue(initialIssue.Id, combined, actor, out var combinedError) is not null && combinedError is null, "combined valid update failed");
var afterCombined = Issue(reopened.GetBoard("ATLAS")!, initialIssue.Id);
Assert(afterCombined.Title == "Accepted combined update" && afterCombined.Description is null && afterCombined.Status == IssueStatus.IN_PROGRESS && afterCombined.Priority == IssuePriority.CRITICAL && afterCombined.Assignee is null && afterCombined.StoryPoints is null && afterCombined.Rank == 77 && afterCombined.DueDate is null, "combined update fields incorrect");
var auditAfterCombined = reopened.GetAudit(actor, out _)!;
Assert(auditAfterCombined.Count == auditBeforeCombined + 1, "combined update must add one audit");
Assert(reopened.GetAudit(viewer, out var viewerError) is null && viewerError?.Error.Code == "FORBIDDEN", "viewer audit must be forbidden");
Assert(reopened.UpdateIssue("missing", combined, actor, out var missingError) is null && missingError?.Error.Code == "ISSUE_NOT_FOUND", "missing issue behavior changed");

var finalStore = new BuildJiraStore(options, environment);
var finalBoard = finalStore.GetBoard("ATLAS")!;
var finalIssue = Issue(finalBoard, initialIssue.Id);
Assert(finalIssue == afterCombined, "accepted combined update did not persist after reopen");
var finalAudit = finalStore.GetAudit(actor, out _)!;
Assert(finalAudit.Count == auditAfterCombined.Count, "reopen changed audit count");
var acceptedAudit = finalAudit.First();
Assert(acceptedAudit.Action == "issue.updated" && acceptedAudit.EntityId == initialIssue.Id, "reopened accepted audit identity incorrect");
var acceptedMetadata = JsonSerializer.Serialize(acceptedAudit.Metadata);
Assert(acceptedMetadata.Contains("before", StringComparison.Ordinal) && acceptedMetadata.Contains("after", StringComparison.Ordinal) && acceptedMetadata.Contains("Accepted combined update", StringComparison.Ordinal) && acceptedMetadata.Contains("Add portfolio health indicators", StringComparison.Ordinal), "accepted audit before/after metadata missing");

Console.WriteLine("PASS BuildJira.Api.Regression scenarios=rejected-isolation,unrelated-save-reopen,malformed-kinds,viewer-update-forbidden,combined-reopen-audit,missing-issue");

sealed class FixtureEnvironment : IWebHostEnvironment
{
    public FixtureEnvironment(string root) => ContentRootPath = root;
    public string ApplicationName { get; set; } = "BuildJira.Api.Regression";
    public string EnvironmentName { get; set; } = "Testing";
    public string WebRootPath { get; set; } = "";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string ContentRootPath { get; set; }
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
