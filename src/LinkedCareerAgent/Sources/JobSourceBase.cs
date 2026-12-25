using System.Net;
using System.Text.RegularExpressions;
using LinkedCareerAgent.Models;

namespace LinkedCareerAgent.Sources;

public interface IJobSource
{
    string Name { get; }
    Task<List<JobListing>> FetchAsync(HttpClient client, string query, CancellationToken ct = default);
}

public static class HtmlHelper
{
    public static string StripHtml(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var text = Regex.Replace(raw, @"<(br|p|div|li|h[1-6])[^>]*>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"[ \t]+", " ");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Trim();
    }

    public static string Truncate(string text, int maxLen) =>
        text.Length <= maxLen ? text : text[..maxLen];
}
