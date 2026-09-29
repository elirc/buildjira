using BuildJira.Api.Models;
using System.Text.Json;
using Xunit;

namespace BuildJira.Api.Tests;

/// <summary>
/// The scenario groups of tests/BuildJira.Api.Regression/Program.cs, one [Fact] per group and a
/// [Theory] for the malformed bodies. Each test owns its own store and data file.
/// </summary>
public sealed class UpdateIssueTests
{
    private const string IssueId = "iss_atlas_101";
    private const string OtherIssueId = "iss_atlas_102";

    private static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void RejectedPatch_ChangesNothing_NotEvenInMemory()
    {
        using var fixture = new StoreFixture();
        var board = fixture.Board();
        var issue = StoreFixture.Issue(board, IssueId);
        var auditCount = fixture.AuditCount();
        var bytes = fixture.FileBytes();

        // Valid title, then an invalid storyPoints: the walker assigns as it goes, so this is the
        // request that used to leak the new title into the live singleton.
        var result = fixture.Store.UpdateIssue(
            IssueId, Body("{\"title\":\"Rejected replacement\",\"storyPoints\":101}"), fixture.Actor, out var error);

        Assert.Null(result);
        Assert.Equal("VALIDATION_ERROR", error?.Error.Code);

        var after = fixture.Board();
        Assert.Equal(issue, StoreFixture.Issue(after, IssueId));
        Assert.Equal(board.Project.UpdatedAt, after.Project.UpdatedAt);
        Assert.Equal(auditCount, fixture.AuditCount());
        Assert.Equal(bytes, fixture.FileBytes());
    }

    [Fact]
    public void ARejectedTitle_DoesNotBecomeDurable_WhenAnUnrelatedIssueIsSaved()
    {
        using var fixture = new StoreFixture();
        var originalTitle = StoreFixture.Issue(fixture.Board(), IssueId).Title;
        var auditCount = fixture.AuditCount();

        Assert.Null(fixture.Store.UpdateIssue(
            IssueId, Body("{\"title\":\"Rejected replacement\",\"storyPoints\":101}"), fixture.Actor, out _));

        // A completely unrelated valid save writes the whole file to disk.
        Assert.NotNull(fixture.Store.UpdateIssue(
            OtherIssueId, Body("{\"description\":\"Unrelated durable update\"}"), fixture.Actor, out var validError));
        Assert.Null(validError);

        var reopened = fixture.Reopen();
        var board = reopened.GetBoard("ATLAS")!;
        Assert.Equal(originalTitle, StoreFixture.Issue(board, IssueId).Title);
        Assert.Equal("Unrelated durable update", StoreFixture.Issue(board, OtherIssueId).Description);
        Assert.Equal(auditCount + 1, reopened.GetAudit(fixture.Actor, out _)!.Count);
    }

    [Theory]
    [InlineData("{\"title\":\"Valid title\",\"priority\":\"NOPE\"}")]
    [InlineData("{\"title\":\"Valid title\",\"status\":7}")]
    [InlineData("{\"title\":\"Valid title\",\"rank\":-1}")]
    [InlineData("{\"title\":\"Valid title\",\"dueDate\":true}")]
    [InlineData("{\"title\":\"Valid title\",\"dueDate\":{}}")]
    [InlineData("{\"title\":\"Valid title\",\"dueDate\":\"not-a-date\"}")]
    [InlineData("{\"title\":42,\"description\":\"later\"}")]
    [InlineData("{\"title\":\"Valid title\",\"description\":12}")]
    [InlineData("{\"title\":\"Valid title\",\"assigneeId\":false}")]
    [InlineData("{\"title\":\"Valid title\",\"storyPoints\":\"5\"}")]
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

    [Fact]
    public void AViewerCannotUpdateAnIssue()
    {
        using var fixture = new StoreFixture();
        var before = StoreFixture.Issue(fixture.Board(), IssueId);
        var projectUpdatedAt = fixture.Board().Project.UpdatedAt;
        var auditCount = fixture.AuditCount();
        var bytes = fixture.FileBytes();

        var result = fixture.Store.UpdateIssue(IssueId, Body("{\"title\":\"Viewer attempt\"}"), fixture.Viewer, out var error);

        Assert.Null(result);
        Assert.Equal("FORBIDDEN", error?.Error.Code);
        Assert.Equal(before, StoreFixture.Issue(fixture.Board(), IssueId));
        Assert.Equal(projectUpdatedAt, fixture.Board().Project.UpdatedAt);
        Assert.Equal(auditCount, fixture.AuditCount());
        Assert.Equal(bytes, fixture.FileBytes());
    }

    [Fact]
    public void AMissingIssueIsNotFound()
    {
        using var fixture = new StoreFixture();

        var result = fixture.Store.UpdateIssue(
            "missing", Body("{\"title\":\"Anything at all\"}"), fixture.Actor, out var error);

        Assert.Null(result);
        Assert.Equal("ISSUE_NOT_FOUND", error?.Error.Code);
    }

    [Fact]
    public void AViewerCannotReadTheAudit()
    {
        using var fixture = new StoreFixture();

        var audit = fixture.Store.GetAudit(fixture.Viewer, out var error);

        Assert.Null(audit);
        Assert.Equal("FORBIDDEN", error?.Error.Code);
    }

    [Fact]
    public void AnAcceptedCombinedUpdate_PersistsAndWritesExactlyOneAuditEvent()
    {
        using var fixture = new StoreFixture();
        var originalTitle = StoreFixture.Issue(fixture.Board(), IssueId).Title;
        var auditCount = fixture.AuditCount();

        var updated = fixture.Store.UpdateIssue(
            IssueId,
            Body("{\"title\":\"Accepted combined update\",\"description\":null,\"status\":\"IN_PROGRESS\",\"priority\":\"CRITICAL\",\"assigneeId\":null,\"storyPoints\":null,\"rank\":77,\"dueDate\":null}"),
            fixture.Actor,
            out var error);

        Assert.NotNull(updated);
        Assert.Null(error);

        var reopened = fixture.Reopen();
        var after = StoreFixture.Issue(reopened.GetBoard("ATLAS")!, IssueId);
        Assert.Equal("Accepted combined update", after.Title);
        Assert.Null(after.Description);
        Assert.Equal(IssueStatus.IN_PROGRESS, after.Status);
        Assert.Equal(IssuePriority.CRITICAL, after.Priority);
        Assert.Null(after.Assignee);
        Assert.Null(after.StoryPoints);
        Assert.Equal(77, after.Rank);
        Assert.Null(after.DueDate);

        var audit = reopened.GetAudit(fixture.Actor, out _)!;
        Assert.Equal(auditCount + 1, audit.Count);
        var latest = audit.First();
        Assert.Equal("issue.updated", latest.Action);
        Assert.Equal(IssueId, latest.EntityId);
        var metadata = JsonSerializer.Serialize(latest.Metadata);
        Assert.Contains("before", metadata, StringComparison.Ordinal);
        Assert.Contains("after", metadata, StringComparison.Ordinal);
        Assert.Contains("Accepted combined update", metadata, StringComparison.Ordinal);
        Assert.Contains(originalTitle, metadata, StringComparison.Ordinal);
    }

    /// <summary>
    /// Regression for the ApplyPatch / copy-back coupling. UpdateIssue used to copy eight named
    /// fields from the validated candidate back onto the live issue; a patchable field missing
    /// from that list would be silently dropped behind a 200. UpdateIssue now replaces the stored
    /// object with the candidate, and this test sets every patchable field at once and asserts
    /// each one survived, both in memory and after a reopen.
    /// </summary>
    [Fact]
    public void EveryPatchableField_SurvivesAValidPatch()
    {
        using var fixture = new StoreFixture();
        var before = StoreFixture.Issue(fixture.Board(), IssueId);
        var due = DateTimeOffset.Parse("2027-03-04T05:06:07Z");

        var updated = fixture.Store.UpdateIssue(
            IssueId,
            Body("{\"title\":\"Every field set\",\"description\":\"A new description\",\"status\":\"DONE\",\"priority\":\"LOW\",\"assigneeId\":\"usr_sam\",\"storyPoints\":8,\"rank\":123,\"dueDate\":\"2027-03-04T05:06:07Z\"}"),
            fixture.Actor,
            out var error);

        Assert.NotNull(updated);
        Assert.Null(error);

        foreach (var issue in new[] { updated!, StoreFixture.Issue(fixture.Reopen().GetBoard("ATLAS")!, IssueId) })
        {
            Assert.Equal("Every field set", issue.Title);
            Assert.Equal("A new description", issue.Description);
            Assert.Equal(IssueStatus.DONE, issue.Status);
            Assert.Equal(IssuePriority.LOW, issue.Priority);
            Assert.Equal("usr_sam", issue.Assignee?.Id);
            Assert.Equal(8, issue.StoryPoints);
            Assert.Equal(123, issue.Rank);
            Assert.Equal(due, issue.DueDate);
        }

        // Identity and non-patchable fields must survive the object replacement untouched.
        var stored = StoreFixture.Issue(fixture.Board(), IssueId);
        Assert.Equal(before.Id, stored.Id);
        Assert.Equal(before.Key, stored.Key);
        Assert.Equal(before.Type, stored.Type);
        Assert.Equal(before.Reporter.Id, stored.Reporter.Id);
        Assert.NotEqual(before.UpdatedAt, stored.UpdatedAt);
    }
}
