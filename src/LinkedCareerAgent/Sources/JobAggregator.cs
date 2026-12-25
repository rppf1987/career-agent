using LinkedCareerAgent.Config;
using LinkedCareerAgent.Models;

namespace LinkedCareerAgent.Sources;

public static class JobAggregator
{
    public static List<IJobSource> BuildEnabledSources(RuntimeConfig config)
    {
        var s = config.Preferences.Sources;
        var sources = new List<IJobSource>();

        if (s.Remotive.Enabled)
            sources.Add(new RemotiveSource(s.Remotive.MaxResults));
        if (s.Jobicy.Enabled)
            sources.Add(new JobicySource(s.Jobicy.MaxResults));
        if (s.Himalayas.Enabled)
            sources.Add(new HimalayasSource(s.Himalayas.MaxResults));
        if (s.Arbeitnow.Enabled)
            sources.Add(new ArbeitnowSource(s.Arbeitnow.MaxResults));
        if (s.GreenhouseBoards.Enabled && s.GreenhouseBoards.Companies.Count > 0)
            sources.Add(new GreenhouseBoardSource(s.GreenhouseBoards.Companies));
        if (s.LeverBoards.Enabled && s.LeverBoards.Companies.Count > 0)
            sources.Add(new LeverBoardSource(s.LeverBoards.Companies));
        if (s.Adzuna.Enabled && !string.IsNullOrWhiteSpace(config.Env.AdzunaAppId) && !string.IsNullOrWhiteSpace(config.Env.AdzunaAppKey))
        {
            sources.Add(new AdzunaSource(
                config.Env.AdzunaAppId,
                config.Env.AdzunaAppKey,
                string.IsNullOrWhiteSpace(s.Adzuna.Country) ? config.Env.AdzunaCountry : s.Adzuna.Country,
                s.Adzuna.MaxResults));
        }
        if (s.Jsearch.Enabled && !string.IsNullOrWhiteSpace(config.Env.JsearchRapidApiKey))
        {
            sources.Add(new JSearchSource(
                config.Env.JsearchRapidApiKey,
                s.Jsearch.MaxResults,
                string.IsNullOrWhiteSpace(config.Env.AdzunaCountry) ? "br" : config.Env.AdzunaCountry,
                config.Preferences.Candidate.RemoteOnly));
        }

        return sources;
    }

    public static bool IsLocationEligible(JobListing job, RuntimeConfig config)
    {
        var prefs = config.Preferences.Candidate;
        var loc = (job.Location ?? string.Empty).Trim().ToLowerInvariant();

        if (prefs.RemoteOnly && !job.Remote)
        {
            if (loc is not { Length: > 0 } ||
                !(loc.Contains("remote") || loc.Contains("remoto") || loc.Contains("anywhere") ||
                  loc.Contains("worldwide") || loc.Contains("global")))
            {
                return false;
            }
        }

        if (string.IsNullOrEmpty(loc) ||
            loc is "remote" or "remoto" or "n/a" or "remote / worldwide" or "100% remote")
        {
            return true;
        }

        return prefs.AllowedRegions
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Any(r => loc.Contains(r.ToLowerInvariant()));
    }

    public static List<JobListing> FilterListings(IEnumerable<JobListing> listings, RuntimeConfig config)
    {
        var prefs = config.Preferences.Candidate;
        var excludes = prefs.ExcludeKeywords
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.ToLowerInvariant())
            .ToArray();

        var stopWords = new HashSet<string> { "de", "do", "da", "em", "of", "and", "the", "for" };
        var relevanceTerms = prefs.MustHaveSkills
            .Concat(prefs.NiceToHaveSkills)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.ToLowerInvariant())
            .ToHashSet();

        foreach (var role in prefs.TargetRoles)
        {
            foreach (var tok in role.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (tok.Length >= 2 && !stopWords.Contains(tok))
                    relevanceTerms.Add(tok);
            }
        }

        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filtered = new List<JobListing>();

        foreach (var job in listings)
        {
            if (string.IsNullOrWhiteSpace(job.Url) || !seenUrls.Add(job.Url))
                continue;

            var titleLower = job.Title.ToLowerInvariant();
            if (excludes.Any(titleLower.Contains))
                continue;

            if (!IsLocationEligible(job, config))
                continue;

            if (relevanceTerms.Count > 0)
            {
                var descPreview = job.Description.Length > 2000 ? job.Description[..2000] : job.Description;
                var haystack = $"{job.Title} {string.Join(' ', job.Tags)} {descPreview}".ToLowerInvariant();
                if (!relevanceTerms.Any(haystack.Contains))
                    continue;
            }

            filtered.Add(job);
        }

        return filtered;
    }

    public static async Task<(List<JobListing> Listings, List<string> Errors)> FetchJobsAcrossSourcesAsync(
        RuntimeConfig config,
        List<string>? queries = null,
        List<IJobSource>? sources = null,
        CancellationToken ct = default)
    {
        var activeSources = sources ?? BuildEnabledSources(config);
        var activeQueries = queries is { Count: > 0 }
            ? queries
            : config.Preferences.Candidate.SearchQueries is { Count: > 0 }
                ? config.Preferences.Candidate.SearchQueries
                : config.Preferences.Candidate.TargetRoles is { Count: > 0 }
                    ? config.Preferences.Candidate.TargetRoles
                    : ["Software Engineer"];

        var collected = new List<JobListing>();
        var errors = new List<string>();
        var lockObj = new object();

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("linked-career-agent-net10/0.1 (+https://local)");

        var tasks = new List<Task>();
        foreach (var source in activeSources)
        {
            foreach (var query in activeQueries)
            {
                var s = source;
                var q = query;
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        var items = await s.FetchAsync(client, q, ct);
                        lock (lockObj)
                            collected.AddRange(items);
                    }
                    catch (Exception ex)
                    {
                        lock (lockObj)
                            errors.Add($"[{s.Name}] query='{q}': {ex.Message}");
                    }
                }, ct));
            }
        }

        await Task.WhenAll(tasks);
        return (FilterListings(collected, config), errors);
    }
}
