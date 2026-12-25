using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LinkedCareerAgent.AI;
using LinkedCareerAgent.Config;
using LinkedCareerAgent.Engine;
using LinkedCareerAgent.Mcp;
using LinkedCareerAgent.Models;
using LinkedCareerAgent.Profile;
using LinkedCareerAgent.Sources;
using Xunit;

namespace LinkedCareerAgent.Tests;

public class AgentTests : IDisposable
{
    private readonly string _tempDir;

    public AgentTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"career-agent-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Theory]
    [InlineData("Remote, Brazil", true, true)]
    [InlineData("Remote - LATAM", true, true)]
    [InlineData("Worldwide", true, true)]
    [InlineData("Remote", true, true)]
    [InlineData("Remote, United States", true, false)]
    [InlineData("Remote Canada", true, false)]
    [InlineData("Remote, Poland; Remote, United Kingdom", true, false)]
    [InlineData("Remote, United States; Remote, Brazil", true, true)]
    public void GeographicLocationFilter_WorksCorrectly(string location, bool isRemote, bool expected)
    {
        var config = new RuntimeConfig(_tempDir);
        var job = new JobListing
        {
            ExternalId = location,
            Source = "test",
            Title = "Senior .NET Engineer",
            Company = "TestCo",
            Location = location,
            Remote = isRemote,
            Url = $"https://example.com/{Uri.EscapeDataString(location)}",
        };

        Assert.Equal(expected, JobAggregator.IsLocationEligible(job, config));
    }

    [Fact]
    public async Task ProfileImportAndAuditOffline_Works()
    {
        var profileMd = Path.Combine(_tempDir, "profile.md");
        File.WriteAllText(profileMd,
            "# Ana Silva\n" +
            "Headline: Backend Software Engineer | Python | FastAPI\n\n" +
            "## Sobre\n" +
            "Engenheira focada em APIs escaláveis com Python, PostgreSQL e Docker.\n\n" +
            "## Experiência\n" +
            "- Reduzi latência em 40% em APIs Python.\n");

        var config = new RuntimeConfig(_tempDir);
        var engine = new CareerAgentEngine(config);

        var snapshot = engine.ImportProfile(profileMd);
        Assert.NotNull(snapshot.Id);
        Assert.Contains("Python", snapshot.ExtractedSkills);
        Assert.Contains("FastAPI", snapshot.ExtractedSkills);

        var (audit, reportPath) = await engine.AuditProfileAsync();
        Assert.InRange(audit.OverallScore, 0, 100);
        Assert.True(audit.Suggestions.Count >= 3);
        Assert.True(File.Exists(reportPath));
        Assert.Contains("Auditoria do Perfil LinkedIn", File.ReadAllText(reportPath));

        var pending = engine.Db.ListSuggestions("pending");
        Assert.Equal(audit.Suggestions.Count, pending.Count);
    }

    [Fact]
    public async Task JobPersistenceDeduplicationAndPitch_Works()
    {
        var profileMd = Path.Combine(_tempDir, "profile.md");
        File.WriteAllText(profileMd, "Headline: Senior Python Engineer\nSkills: Python, FastAPI, Docker, PostgreSQL");

        var config = new RuntimeConfig(_tempDir);
        var engine = new CareerAgentEngine(config);
        engine.ImportProfile(profileMd);

        var listings = new List<JobListing>
        {
            new()
            {
                ExternalId = "job-1",
                Source = "remotive",
                Title = "Senior Python Backend Engineer",
                Company = "Acme AI",
                Location = "Remote",
                Remote = true,
                Url = "https://example.com/jobs/1",
                Description = "We are looking for a Senior Software Engineer with Python, FastAPI, Docker and PostgreSQL.",
                Tags = ["Python", "FastAPI"],
            },
            new()
            {
                ExternalId = "job-2",
                Source = "remotive",
                Title = "Intern Marketing Assistant",
                Company = "OtherCo",
                Location = "Remote",
                Remote = true,
                Url = "https://example.com/jobs/2",
                Description = "Internship role.",
            },
        };

        var filtered = JobAggregator.FilterListings(listings, config);
        Assert.Single(filtered);
        Assert.Equal("job-1", filtered[0].ExternalId);

        var (newCount, inserted) = engine.Db.UpsertJobs(filtered);
        Assert.Equal(1, newCount);
        Assert.Single(inserted);

        var (dupCount, _) = engine.Db.UpsertJobs(filtered);
        Assert.Equal(0, dupCount);

        var job = engine.Db.GetUnscoredJobs()[0];
        var eval = await engine.Analyzer.EvaluateJobAsync(engine.EnsureProfile(), config.Preferences.Candidate, job);
        Assert.NotNull(job.Id);
        engine.Db.SaveJobEvaluation(job.Id.Value, eval);

        var stored = engine.Db.GetJob(job.Id.Value);
        Assert.NotNull(stored);
        Assert.NotNull(stored.MatchScore);
        Assert.True(stored.MatchScore >= 50);

        var pitch = await engine.TailorPitchAsync(job.Id.Value);
        Assert.Equal("Acme AI", pitch.Company);
        Assert.True(pitch.RecruiterMessage.Length > 20);
    }

    [Fact]
    public async Task McpToolsRegistered_AllNinePresent()
    {
        var server = new McpStdioServer(() => new CareerAgentEngine(new RuntimeConfig(_tempDir)));
        var raw = await server.HandleMessageAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        Assert.NotNull(raw);

        var doc = JsonNode.Parse(raw)!;
        var names = doc["result"]!["tools"]!.AsArray()
            .Select(t => t!["name"]!.GetValue<string>())
            .ToHashSet();

        var expected = new[]
        {
            "get_profile_summary",
            "import_profile_file",
            "audit_linkedin_profile",
            "list_profile_suggestions",
            "update_profile_suggestion_status",
            "search_jobs_now",
            "list_top_jobs",
            "update_job_status",
            "tailor_pitch_for_job",
        };

        foreach (var tool in expected)
            Assert.Contains(tool, names);
    }

    [Fact]
    public void ParseProfileMarkdownSections_ExtractsCleanText()
    {
        var p = Path.Combine(_tempDir, "profile.md");
        File.WriteAllText(p,
            "# Test User\n" +
            "Senior .NET Engineer | SQL Server\n\n" +
            "## About\n" +
            "Experienced `C#` engineer.\n\n" +
            "## Skills\n" +
            "C#, .NET, SQL Server\n");

        var sections = ProfileParser.ParseProfileMarkdownSections(p);
        Assert.Equal(("headline", "Senior .NET Engineer | SQL Server"), sections[0]);
        Assert.Equal(("About", "Experienced C# engineer."), sections[1]);
        Assert.Equal(("Skills", "C#, .NET, SQL Server"), sections[2]);
    }

    [Fact]
    public async Task ClaudeProviderSelectionAndStructuredEval_Works()
    {
        File.WriteAllText(Path.Combine(_tempDir, ".env"),
            "LLM_PROVIDER=claude\n" +
            "ANTHROPIC_API_KEY=sk-ant-test-key\n" +
            "ANTHROPIC_MODEL=claude-sonnet-5-5\n");

        string? capturedUrl = null;
        string? capturedKey = null;
        string? capturedBody = null;

        var handler = new FakeHttpMessageHandler(async req =>
        {
            capturedUrl = req.RequestUri?.ToString();
            capturedKey = req.Headers.GetValues("x-api-key").FirstOrDefault();
            capturedBody = req.Content is not null ? await req.Content.ReadAsStringAsync() : null;

            var payload = JsonSerializer.Serialize(new
            {
                content = new[]
                {
                    new
                    {
                        type = "tool_use",
                        name = "emit_JobEvaluation",
                        input = new
                        {
                            match_score = 91,
                            summary = "Forte aderência em C# .NET e SQL Server.",
                            matched_skills = new[] { "C#", ".NET", "SQL Server" },
                            missing_skills = new[] { "GraphQL" },
                            recommended_action = "apply",
                            tailoring_tip = "Destaque alta volumetria no SQL Server.",
                        },
                    },
                },
            });

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
        });

        var config = new RuntimeConfig(_tempDir);
        var analyzer = new CareerAnalyzer(config, new HttpClient(handler));

        Assert.Equal("claude", analyzer.Provider);
        Assert.True(analyzer.IsAiEnabled);
        Assert.Contains("Anthropic Claude", analyzer.ProviderLabel);

        var profile = new ProfileSnapshot
        {
            SourceType = "markdown",
            SourcePath = "profile.md",
            RawText = "Senior .NET Engineer | C# | SQL Server",
            Headline = "Senior .NET Engineer",
            ExtractedSkills = ["C#", "SQL"],
        };
        var job = new StoredJob
        {
            Id = 1,
            ExternalId = "j1",
            Source = "jsearch",
            Title = "Senior .NET Developer",
            Company = "Localiza",
            Location = "Brasil",
            Remote = true,
            Url = "https://example.com/j1",
            Description = "C#, .NET, SQL Server, RabbitMQ",
        };

        var result = await analyzer.EvaluateJobAsync(profile, config.Preferences.Candidate, job);
        Assert.Equal(91, result.MatchScore);
        Assert.Equal("apply", result.RecommendedAction);
        Assert.Equal("https://api.anthropic.com/v1/messages", capturedUrl);
        Assert.Equal("sk-ant-test-key", capturedKey);
        Assert.NotNull(capturedBody);
        Assert.Contains("claude-sonnet-5-5", capturedBody);
        Assert.Contains("emit_JobEvaluation", capturedBody);
    }

    private sealed class FakeHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request);
    }
}
