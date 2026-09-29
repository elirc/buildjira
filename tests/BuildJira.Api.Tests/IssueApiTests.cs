using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;

namespace BuildJira.Api.Tests;

/// <summary>
/// The same contract over real HTTP. WebApplicationFactory boots the API's own Program.cs
/// in-process, so there is no port, no child process and no readiness polling; only here can you
/// assert the status code and the serialized error envelope that a client actually receives.
/// Each factory is pointed at its own temporary data file through configuration, so these tests
/// never touch the repository's checked-in data.
/// </summary>
public sealed class IssueApiTests : IDisposable
{
    private const string IssueId = "iss_atlas_101";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "buildjira-http-tests", Guid.NewGuid().ToString("n"));
    private readonly WebApplicationFactory<Program> _factory;

    public IssueApiTests()
    {
        Directory.CreateDirectory(_root);
        var dataFile = Path.Combine(_root, "buildjira-data.json");

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseSetting("BuildJira:DataFile", dataFile));
    }

    private HttpClient CreateClient(string userId = "usr_alex")
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-user-id", userId);
        return client;
    }

    private static HttpContent Json(string body) => new StringContent(body, Encoding.UTF8, "application/json");

    [Fact]
    public async Task InvalidStoryPoints_Returns400_WithTheValidationEnvelope()
    {
        using var client = CreateClient();

        using var response = await client.PatchAsync(
            $"/api/issues/{IssueId}",
            Json("{\"title\":\"Rejected replacement\",\"storyPoints\":101}"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("VALIDATION_ERROR", body.GetProperty("error").GetProperty("code").GetString());

        // And the rejected title is not visible on the board afterwards.
        var board = await client.GetFromJsonAsync<JsonElement>("/api/projects/ATLAS/board");
        var issue = board.GetProperty("issues").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == IssueId);
        Assert.NotEqual("Rejected replacement", issue.GetProperty("title").GetString());
    }

    [Fact]
    public async Task AValidPatch_Returns200_AndTheNewValueIsReadableOnTheBoard()
    {
        using var client = CreateClient();

        using var response = await client.PatchAsync(
            $"/api/issues/{IssueId}",
            Json("{\"title\":\"Accepted over HTTP\",\"rank\":42}"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var board = await client.GetFromJsonAsync<JsonElement>("/api/projects/ATLAS/board");
        var issue = board.GetProperty("issues").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == IssueId);
        Assert.Equal("Accepted over HTTP", issue.GetProperty("title").GetString());
        Assert.Equal(42, issue.GetProperty("rank").GetInt32());
    }

    [Fact]
    public async Task AViewerPatch_Returns403()
    {
        using var client = CreateClient("usr_sam");

        using var response = await client.PatchAsync($"/api/issues/{IssueId}", Json("{\"title\":\"Viewer attempt\"}"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("FORBIDDEN", body.GetProperty("error").GetProperty("code").GetString());
    }

    public void Dispose()
    {
        _factory.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
