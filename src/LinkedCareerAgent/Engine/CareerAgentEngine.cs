using LinkedCareerAgent.AI;
using LinkedCareerAgent.Config;
using LinkedCareerAgent.Models;
using LinkedCareerAgent.Profile;
using LinkedCareerAgent.Reports;
using LinkedCareerAgent.Sources;
using LinkedCareerAgent.Storage;

namespace LinkedCareerAgent.Engine;

public class CareerAgentEngine
{
    public RuntimeConfig Config { get; }
    public CareerDatabase Db { get; }
    public CareerAnalyzer Analyzer { get; }

    public CareerAgentEngine(RuntimeConfig? config = null, HttpClient? aiHttpClient = null)
    {
        Config = config ?? new RuntimeConfig();
        Db = new CareerDatabase(Config.DbPath);
        Analyzer = new CareerAnalyzer(Config, aiHttpClient);
    }

    public ProfileSnapshot ImportProfile(string path)
    {
        var snapshot = ProfileParser.LoadProfileSnapshot(path);
        return Db.SaveProfileSnapshot(snapshot);
    }

    public ProfileSnapshot? EnsureProfile()
    {
        var latest = Db.GetLatestProfile();
        if (latest is not null)
            return latest;

        var configured = Config.ResolvePath(Config.Preferences.Profile.SourcePath);
        return File.Exists(configured) ? ImportProfile(configured) : null;
    }

    public async Task<(ProfileAuditResult Audit, string ReportPath)> AuditProfileAsync(CancellationToken ct = default)
    {
        var profile = EnsureProfile()
            ?? throw new InvalidOperationException(
                "Nenhum perfil encontrado. Exporte seu LinkedIn em PDF e rode `career-agent import-profile <arquivo.pdf>`.");

        var recentJobs = Db.ListJobs(limit: 15);
        var audit = await Analyzer.AuditProfileAsync(profile, Config.Preferences.Candidate, recentJobs, ct);
        audit.Suggestions = Db.ReplacePendingSuggestions(audit.Suggestions);
        var reportPath = MarkdownReportGenerator.GenerateProfileAuditReport(audit, Config.ReportsDir);
        Db.LogRun("profile_audit", reportPath: reportPath);
        return (audit, reportPath);
    }

    public async Task<JobRunSummary> DiscoverAndScoreJobsAsync(
        List<string>? queries = null,
        int? maxToScore = null,
        CancellationToken ct = default)
    {
        var (listings, errors) = await JobAggregator.FetchJobsAcrossSourcesAsync(Config, queries, ct: ct);
        var (newCount, _) = Db.UpsertJobs(listings);

        var profile = EnsureProfile();
        var limit = maxToScore ?? Config.Preferences.Scheduler.MaxJobsToScorePerRun;
        var unscored = Db.GetUnscoredJobs(limit * 3);

        var mustHaves = Config.Preferences.Candidate.MustHaveSkills
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.ToLowerInvariant())
            .ToArray();

        unscored = unscored
            .OrderByDescending(j =>
            {
                var descPreview = j.Description.Length > 1500 ? j.Description[..1500] : j.Description;
                var haystack = $"{j.Title} {descPreview}".ToLowerInvariant();
                return mustHaves.Count(haystack.Contains);
            })
            .Take(limit)
            .ToList();

        var scoredCount = 0;
        for (var i = 0; i < unscored.Count; i++)
        {
            var job = unscored[i];
            if (i > 0 && Analyzer.IsAiEnabled)
                await Task.Delay(Analyzer.RecommendedDelay, ct);

            var evaluation = await Analyzer.EvaluateJobAsync(profile, Config.Preferences.Candidate, job, ct);
            if (job.Id.HasValue)
            {
                Db.SaveJobEvaluation(job.Id.Value, evaluation);
                scoredCount++;
            }
        }

        if (Analyzer.LastError is not null)
            errors.Add($"[{Analyzer.Provider}] {Analyzer.LastError}");

        var topJobs = Db.ListJobs(limit: 50);
        var reportPath = MarkdownReportGenerator.GenerateJobsReport(
            topJobs,
            Config.ReportsDir,
            minScore: Config.Preferences.Candidate.MinMatchScore,
            fetchErrors: errors,
            aiEnabled: Analyzer.IsAiEnabled,
            aiProvider: Analyzer.ProviderLabel);

        Db.LogRun(
            "job_discovery",
            jobsFetched: listings.Count,
            jobsNew: newCount,
            jobsScored: scoredCount,
            reportPath: reportPath,
            notes: string.Join("; ", errors.Take(5)));

        return new JobRunSummary(
            listings.Count,
            newCount,
            scoredCount,
            reportPath,
            errors,
            topJobs.Take(15).ToList());
    }

    public async Task<JobPitch> TailorPitchAsync(long jobId, CancellationToken ct = default)
    {
        var profile = EnsureProfile()
            ?? throw new InvalidOperationException("Importe seu perfil antes de gerar um pitch sob medida.");

        var job = Db.GetJob(jobId)
            ?? throw new ArgumentException($"Vaga #{jobId} não encontrada no banco local.");

        return await Analyzer.TailorPitchForJobAsync(profile, job, ct);
    }
}
