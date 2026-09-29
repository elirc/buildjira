using BuildJira.Api.Models;
using BuildJira.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace BuildJira.Api.Tests;

/// <summary>
/// Gives each test its own throwaway data directory and a freshly seeded store, so no test can
/// see another test's writes. The old console harness ran every scenario against one store in
/// one directory, in order; here the arrangement is rebuilt per test.
/// Implements IDisposable so xUnit deletes the directory when the test finishes.
/// </summary>
public sealed class StoreFixture : IDisposable
{
    public StoreFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "buildjira-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(Root);
        DataFile = Path.Combine(Root, "fixture", "buildjira-data.json");
        Options = Microsoft.Extensions.Options.Options.Create(new BuildJiraOptions { DataFile = DataFile });
        Environment = new FixtureEnvironment(Root);
        Store = new BuildJiraStore(Options, Environment);
    }

    public string Root { get; }
    public string DataFile { get; }
    public IOptions<BuildJiraOptions> Options { get; }
    public IWebHostEnvironment Environment { get; }
    public BuildJiraStore Store { get; }

    /// <summary>A second store over the same file: proves what actually reached disk.</summary>
    public BuildJiraStore Reopen() => new(Options, Environment);

    public User Actor => Store.GetActor("usr_alex") ?? throw new InvalidOperationException("seed actor missing");
    public User Viewer => Store.GetActor("usr_sam") ?? throw new InvalidOperationException("seed viewer missing");

    public BoardResponse Board() => Store.GetBoard("ATLAS") ?? throw new InvalidOperationException("seed board missing");

    public static IssueDto Issue(BoardResponse board, string id) => board.Issues.Single(issue => issue.Id == id);

    public byte[] FileBytes() => File.ReadAllBytes(DataFile);

    public int AuditCount() => (Store.GetAudit(Actor, out _) ?? throw new InvalidOperationException("audit unavailable")).Count;

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A locked file on Windows must not fail a green test run.
        }
    }

    private sealed class FixtureEnvironment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "BuildJira.Api.Tests";
        public string EnvironmentName { get; set; } = "Testing";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
