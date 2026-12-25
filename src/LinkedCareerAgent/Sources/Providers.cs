using System.Text.Json;
using LinkedCareerAgent.Models;

namespace LinkedCareerAgent.Sources;

public class RemotiveSource(int maxResults = 30) : IJobSource
{
    public string Name => "remotive";
    private const string Endpoint = "https://remotive.com/api/remote-jobs";

    public async Task<List<JobListing>> FetchAsync(HttpClient client, string query, CancellationToken ct = default)
    {
        var url = $"{Endpoint}?category=software-dev&search={Uri.EscapeDataString(query)}&limit={maxResults}";
        using var resp = await client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t.Length >= 2)
            .ToArray();

        var results = new List<JobListing>();
        if (!doc.RootElement.TryGetProperty("jobs", out var jobsEl) || jobsEl.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in jobsEl.EnumerateArray())
        {
            var title = GetStr(item, "title").Trim();
            var desc = HtmlHelper.StripHtml(GetStr(item, "description"));
            var tags = GetStrArray(item, "tags", 12);
            var haystack = $"{title} {desc} {string.Join(' ', tags)}".ToLowerInvariant();
            if (tokens.Length > 0 && !tokens.Any(haystack.Contains))
                continue;

            var jobUrl = GetStr(item, "url").Trim();
            var extId = GetStr(item, "id");
            if (string.IsNullOrEmpty(extId)) extId = jobUrl;

            results.Add(new JobListing
            {
                ExternalId = extId,
                Source = Name,
                Title = title,
                Company = NonEmpty(GetStr(item, "company_name"), "Unknown"),
                Location = NonEmpty(GetStr(item, "candidate_required_location"), "Remote"),
                Remote = true,
                Url = jobUrl,
                Description = HtmlHelper.Truncate(desc, 6000),
                Salary = NullIfEmpty(GetStr(item, "salary")),
                PostedAt = NullIfEmpty(GetStr(item, "publication_date")),
                Tags = tags,
            });

            if (results.Count >= maxResults)
                break;
        }

        return results;
    }

    internal static string GetStr(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var val))
            return string.Empty;
        return val.ValueKind switch
        {
            JsonValueKind.String => val.GetString() ?? string.Empty,
            JsonValueKind.Number => val.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => string.Empty,
        };
    }

    internal static bool GetBool(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.True;

    internal static List<string> GetStrArray(JsonElement el, string prop, int max)
    {
        var list = new List<string>();
        if (!el.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in arr.EnumerateArray())
        {
            var s = item.ValueKind == JsonValueKind.String ? item.GetString() : item.GetRawText();
            if (!string.IsNullOrWhiteSpace(s))
                list.Add(s.Trim());
            if (list.Count >= max)
                break;
        }
        return list;
    }

    internal static string NonEmpty(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    internal static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public class JobicySource(int maxResults = 30) : IJobSource
{
    public string Name => "jobicy";
    private const string Endpoint = "https://jobicy.com/api/v2/remote-jobs";

    public async Task<List<JobListing>> FetchAsync(HttpClient client, string query, CancellationToken ct = default)
    {
        var tag = query.Trim().ToLowerInvariant().Replace("c#", "csharp").Replace(".net", "dotnet");
        var url = $"{Endpoint}?count={Math.Min(maxResults, 50)}&tag={Uri.EscapeDataString(tag)}";
        using var resp = await client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

        var results = new List<JobListing>();
        if (!doc.RootElement.TryGetProperty("jobs", out var jobsEl) || jobsEl.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in jobsEl.EnumerateArray().Take(maxResults))
        {
            var jobUrl = RemotiveSource.GetStr(item, "url").Trim();
            var desc = HtmlHelper.StripHtml(
                RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "jobDescription"), RemotiveSource.GetStr(item, "jobExcerpt")));
            var salMin = RemotiveSource.GetStr(item, "salaryMin");
            var salMax = RemotiveSource.GetStr(item, "salaryMax");
            var curr = RemotiveSource.GetStr(item, "salaryCurrency");
            var salary = !string.IsNullOrEmpty(salMin) || !string.IsNullOrEmpty(salMax)
                ? $"{curr} {salMin}-{salMax}".Trim()
                : null;

            results.Add(new JobListing
            {
                ExternalId = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "id"), jobUrl),
                Source = Name,
                Title = HtmlHelper.StripHtml(RemotiveSource.GetStr(item, "jobTitle")),
                Company = RemotiveSource.NonEmpty(HtmlHelper.StripHtml(RemotiveSource.GetStr(item, "companyName")), "Unknown"),
                Location = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "jobGeo"), "Anywhere"),
                Remote = true,
                Url = jobUrl,
                Description = HtmlHelper.Truncate(desc, 6000),
                Salary = salary,
                PostedAt = RemotiveSource.NullIfEmpty(RemotiveSource.GetStr(item, "pubDate")),
                Tags = RemotiveSource.GetStrArray(item, "jobIndustry", 8),
            });
        }

        return results;
    }
}

public class HimalayasSource(int maxResults = 30) : IJobSource
{
    public string Name => "himalayas";
    private const string Endpoint = "https://himalayas.app/jobs/api/search";

    public async Task<List<JobListing>> FetchAsync(HttpClient client, string query, CancellationToken ct = default)
    {
        var url = $"{Endpoint}?q={Uri.EscapeDataString(query)}&limit={Math.Min(maxResults, 20)}";
        using var resp = await client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

        var results = new List<JobListing>();
        if (!doc.RootElement.TryGetProperty("jobs", out var jobsEl) || jobsEl.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in jobsEl.EnumerateArray().Take(maxResults))
        {
            var jobUrl = RemotiveSource.NonEmpty(
                RemotiveSource.GetStr(item, "applicationLink"),
                RemotiveSource.GetStr(item, "guid"));
            if (string.IsNullOrWhiteSpace(jobUrl))
                continue;

            var locs = RemotiveSource.GetStrArray(item, "locationRestrictions", 200);
            var location = locs.Count > 0 ? string.Join(", ", locs) : "Worldwide";
            var desc = HtmlHelper.StripHtml(
                RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "description"), RemotiveSource.GetStr(item, "excerpt")));

            results.Add(new JobListing
            {
                ExternalId = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "guid"), jobUrl),
                Source = Name,
                Title = RemotiveSource.GetStr(item, "title").Trim(),
                Company = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "companyName"), "Unknown"),
                Location = location,
                Remote = true,
                Url = jobUrl,
                Description = HtmlHelper.Truncate(desc, 6000),
                PostedAt = RemotiveSource.NullIfEmpty(RemotiveSource.GetStr(item, "pubDate")),
                Tags = RemotiveSource.GetStrArray(item, "categories", 10),
            });
        }

        return results;
    }
}

public class ArbeitnowSource(int maxResults = 30) : IJobSource
{
    public string Name => "arbeitnow";
    private const string Endpoint = "https://www.arbeitnow.com/api/job-board-api";

    public async Task<List<JobListing>> FetchAsync(HttpClient client, string query, CancellationToken ct = default)
    {
        using var resp = await client.GetAsync(Endpoint, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t.Length >= 2)
            .ToArray();

        var results = new List<JobListing>();
        if (!doc.RootElement.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in dataEl.EnumerateArray())
        {
            var title = RemotiveSource.GetStr(item, "title").Trim();
            var desc = HtmlHelper.StripHtml(RemotiveSource.GetStr(item, "description"));
            var tags = RemotiveSource.GetStrArray(item, "tags", 12);
            var haystack = $"{title} {desc} {string.Join(' ', tags)}".ToLowerInvariant();
            if (tokens.Length > 0 && !tokens.Any(haystack.Contains))
                continue;

            var jobUrl = RemotiveSource.GetStr(item, "url").Trim();
            results.Add(new JobListing
            {
                ExternalId = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "slug"), jobUrl),
                Source = Name,
                Title = title,
                Company = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "company_name"), "Unknown"),
                Location = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "location"), "Remote"),
                Remote = RemotiveSource.GetBool(item, "remote"),
                Url = jobUrl,
                Description = HtmlHelper.Truncate(desc, 6000),
                PostedAt = RemotiveSource.NullIfEmpty(RemotiveSource.GetStr(item, "created_at")),
                Tags = tags,
            });

            if (results.Count >= maxResults)
                break;
        }

        return results;
    }
}

public class GreenhouseBoardSource(List<string> companies, int maxPerCompany = 15) : IJobSource
{
    public string Name => "greenhouse";

    public async Task<List<JobListing>> FetchAsync(HttpClient client, string query, CancellationToken ct = default)
    {
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t.Length >= 2)
            .ToArray();

        var results = new List<JobListing>();
        foreach (var company in companies)
        {
            var slug = company.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(slug))
                continue;

            try
            {
                using var resp = await client.GetAsync(
                    $"https://boards-api.greenhouse.io/v1/boards/{slug}/jobs?content=true", ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                    continue;
                resp.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

                if (!doc.RootElement.TryGetProperty("jobs", out var jobsEl) || jobsEl.ValueKind != JsonValueKind.Array)
                    continue;

                var matched = 0;
                foreach (var item in jobsEl.EnumerateArray())
                {
                    var title = RemotiveSource.GetStr(item, "title").Trim();
                    var location = item.TryGetProperty("location", out var locEl) && locEl.ValueKind == JsonValueKind.Object
                        ? RemotiveSource.GetStr(locEl, "name").Trim()
                        : string.Empty;
                    var content = HtmlHelper.StripHtml(RemotiveSource.GetStr(item, "content"));
                    var haystack = $"{title} {content}".ToLowerInvariant();
                    if (tokens.Length > 0 && !tokens.Any(haystack.Contains))
                        continue;

                    var isRemote = location.Contains("remote", StringComparison.OrdinalIgnoreCase)
                                   || location.Contains("remoto", StringComparison.OrdinalIgnoreCase);

                    results.Add(new JobListing
                    {
                        ExternalId = $"{slug}:{RemotiveSource.GetStr(item, "id")}",
                        Source = Name,
                        Title = title,
                        Company = char.ToUpperInvariant(slug[0]) + slug[1..],
                        Location = RemotiveSource.NonEmpty(location, "N/A"),
                        Remote = isRemote,
                        Url = RemotiveSource.GetStr(item, "absolute_url").Trim(),
                        Description = HtmlHelper.Truncate(content, 6000),
                        PostedAt = RemotiveSource.NullIfEmpty(RemotiveSource.GetStr(item, "updated_at")),
                        Tags = [slug],
                    });

                    matched++;
                    if (matched >= maxPerCompany)
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[greenhouse] board '{slug}' falhou: {ex.Message}");
            }
        }

        return results;
    }
}

public class LeverBoardSource(List<string> companies, int maxPerCompany = 15) : IJobSource
{
    public string Name => "lever";

    public async Task<List<JobListing>> FetchAsync(HttpClient client, string query, CancellationToken ct = default)
    {
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t.Length >= 2)
            .ToArray();

        var results = new List<JobListing>();
        foreach (var company in companies)
        {
            var slug = company.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(slug))
                continue;

            try
            {
                using var resp = await client.GetAsync($"https://api.lever.co/v0/postings/{slug}?mode=json", ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                    continue;
                resp.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    continue;

                var matched = 0;
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var title = RemotiveSource.GetStr(item, "text").Trim();
                    var location = string.Empty;
                    var team = string.Empty;
                    if (item.TryGetProperty("categories", out var catEl) && catEl.ValueKind == JsonValueKind.Object)
                    {
                        location = RemotiveSource.GetStr(catEl, "location").Trim();
                        team = RemotiveSource.GetStr(catEl, "team").Trim();
                    }
                    var desc = HtmlHelper.StripHtml(
                        RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "descriptionPlain"), RemotiveSource.GetStr(item, "description")));
                    var haystack = $"{title} {desc}".ToLowerInvariant();
                    if (tokens.Length > 0 && !tokens.Any(haystack.Contains))
                        continue;

                    var workplace = RemotiveSource.GetStr(item, "workplaceType").ToLowerInvariant();
                    var isRemote = workplace == "remote" || location.Contains("remote", StringComparison.OrdinalIgnoreCase);

                    results.Add(new JobListing
                    {
                        ExternalId = $"{slug}:{RemotiveSource.GetStr(item, "id")}",
                        Source = Name,
                        Title = title,
                        Company = char.ToUpperInvariant(slug[0]) + slug[1..],
                        Location = RemotiveSource.NonEmpty(location, RemotiveSource.NonEmpty(workplace, "N/A")),
                        Remote = isRemote,
                        Url = RemotiveSource.GetStr(item, "hostedUrl").Trim(),
                        Description = HtmlHelper.Truncate(desc, 6000),
                        PostedAt = RemotiveSource.NullIfEmpty(RemotiveSource.GetStr(item, "createdAt")),
                        Tags = string.IsNullOrEmpty(team) ? [slug] : [slug, team],
                    });

                    matched++;
                    if (matched >= maxPerCompany)
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[lever] board '{slug}' falhou: {ex.Message}");
            }
        }

        return results;
    }
}

public class AdzunaSource(string appId, string appKey, string country = "br", int maxResults = 25) : IJobSource
{
    public string Name => "adzuna";

    public async Task<List<JobListing>> FetchAsync(HttpClient client, string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appKey))
            return [];

        var url =
            $"https://api.adzuna.com/v1/api/jobs/{country}/search/1" +
            $"?app_id={Uri.EscapeDataString(appId)}" +
            $"&app_key={Uri.EscapeDataString(appKey)}" +
            $"&what={Uri.EscapeDataString(query)}" +
            $"&results_per_page={maxResults}";

        using var resp = await client.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

        var results = new List<JobListing>();
        if (!doc.RootElement.TryGetProperty("results", out var resEl) || resEl.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in resEl.EnumerateArray())
        {
            var company = item.TryGetProperty("company", out var compEl) && compEl.ValueKind == JsonValueKind.Object
                ? RemotiveSource.NonEmpty(RemotiveSource.GetStr(compEl, "display_name"), "Unknown")
                : "Unknown";
            var location = item.TryGetProperty("location", out var locEl) && locEl.ValueKind == JsonValueKind.Object
                ? RemotiveSource.GetStr(locEl, "display_name").Trim()
                : string.Empty;
            var category = item.TryGetProperty("category", out var catEl) && catEl.ValueKind == JsonValueKind.Object
                ? RemotiveSource.GetStr(catEl, "label").Trim()
                : string.Empty;
            var desc = HtmlHelper.StripHtml(RemotiveSource.GetStr(item, "description"));
            var salMin = RemotiveSource.GetStr(item, "salary_min");
            var salMax = RemotiveSource.GetStr(item, "salary_max");
            var salary = !string.IsNullOrEmpty(salMin) || !string.IsNullOrEmpty(salMax) ? $"{salMin}-{salMax}" : null;
            var redirectUrl = RemotiveSource.GetStr(item, "redirect_url").Trim();
            var combined = $"{location} {desc}".ToLowerInvariant();

            results.Add(new JobListing
            {
                ExternalId = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "id"), redirectUrl),
                Source = Name,
                Title = RemotiveSource.GetStr(item, "title").Trim(),
                Company = company,
                Location = location,
                Remote = combined.Contains("remote") || combined.Contains("remoto"),
                Url = redirectUrl,
                Description = HtmlHelper.Truncate(desc, 6000),
                Salary = salary,
                PostedAt = RemotiveSource.NullIfEmpty(RemotiveSource.GetStr(item, "created")),
                Tags = string.IsNullOrEmpty(category) ? [] : [category],
            });
        }

        return results;
    }
}

public class JSearchSource(
    string apiKey,
    int maxResults = 20,
    string country = "br",
    bool remoteOnly = true,
    int minIntervalMs = 1500) : IJobSource
{
    public string Name => "jsearch";
    private const string Endpoint = "https://jsearch.p.rapidapi.com/search-v2";
    private readonly SemaphoreSlim _rateLock = new(1, 1);

    public async Task<List<JobListing>> FetchAsync(HttpClient client, string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return [];

        var effectiveQuery = remoteOnly && !query.Contains("remote", StringComparison.OrdinalIgnoreCase)
            ? $"{query} remote"
            : query;

        var url =
            $"{Endpoint}?query={Uri.EscapeDataString(effectiveQuery)}&num_pages=1&country={Uri.EscapeDataString(country)}&date_posted=month" +
            (remoteOnly ? "&remote_jobs_only=true" : "");

        HttpResponseMessage resp;
        await _rateLock.WaitAsync(ct);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Add("x-rapidapi-key", apiKey);
            req.Headers.Add("x-rapidapi-host", "jsearch.p.rapidapi.com");
            resp = await client.SendAsync(req, ct);
            await Task.Delay(minIntervalMs, ct);
        }
        finally
        {
            _rateLock.Release();
        }

        using (resp)
        {
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));

            var results = new List<JobListing>();
            if (!doc.RootElement.TryGetProperty("data", out var dataEl))
                return results;

            JsonElement itemsEl;
            if (dataEl.ValueKind == JsonValueKind.Object && dataEl.TryGetProperty("jobs", out var jobsProp))
                itemsEl = jobsProp;
            else if (dataEl.ValueKind == JsonValueKind.Array)
                itemsEl = dataEl;
            else
                return results;

            foreach (var item in itemsEl.EnumerateArray().Take(maxResults))
            {
                var jobLoc = RemotiveSource.GetStr(item, "job_location").Trim();
                var city = RemotiveSource.GetStr(item, "job_city");
                var jobCountry = RemotiveSource.GetStr(item, "job_country");
                var loc = !string.IsNullOrEmpty(jobLoc)
                    ? jobLoc
                    : RemotiveSource.NonEmpty(string.Join(", ", new[] { city, jobCountry }.Where(s => !string.IsNullOrEmpty(s))), "Remote");

                var title = RemotiveSource.GetStr(item, "job_title").Trim();
                var combined = $"{title} {loc}".ToLowerInvariant();
                var isRemote = RemotiveSource.GetBool(item, "job_is_remote")
                               || remoteOnly
                               || combined.Contains("remote")
                               || combined.Contains("remoto")
                               || combined.Contains("qualquer lugar");

                var publisher = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "job_publisher"), "web").ToLowerInvariant();
                var applyLink = RemotiveSource.NonEmpty(
                    RemotiveSource.GetStr(item, "job_apply_link"),
                    RemotiveSource.GetStr(item, "job_google_link"));
                var empType = RemotiveSource.GetStr(item, "job_employment_type");

                results.Add(new JobListing
                {
                    ExternalId = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "job_id"), applyLink),
                    Source = $"jsearch:{publisher}",
                    Title = title,
                    Company = RemotiveSource.NonEmpty(RemotiveSource.GetStr(item, "employer_name"), "Unknown"),
                    Location = loc,
                    Remote = isRemote,
                    Url = applyLink,
                    Description = HtmlHelper.Truncate(HtmlHelper.StripHtml(RemotiveSource.GetStr(item, "job_description")), 6000),
                    Salary = RemotiveSource.NullIfEmpty(RemotiveSource.GetStr(item, "job_salary_string")),
                    PostedAt = RemotiveSource.NullIfEmpty(RemotiveSource.GetStr(item, "job_posted_at_datetime_utc")),
                    Tags = string.IsNullOrEmpty(empType) ? [] : [empType],
                });
            }

            return results;
        }
    }
}
