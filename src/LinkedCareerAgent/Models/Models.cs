using System.Text.Json.Serialization;

namespace LinkedCareerAgent.Models;

public static class TimeHelper
{
    public static string UtcNowIso() => DateTimeOffset.UtcNow.ToString("O");
}

public class JobListing
{
    [JsonPropertyName("external_id")]
    public string ExternalId { get; set; } = string.Empty;

    [JsonPropertyName("source")]
    public string Source { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("company")]
    public string Company { get; set; } = string.Empty;

    [JsonPropertyName("location")]
    public string Location { get; set; } = "Remote";

    [JsonPropertyName("remote")]
    public bool Remote { get; set; }

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("salary")]
    public string? Salary { get; set; }

    [JsonPropertyName("posted_at")]
    public string? PostedAt { get; set; }

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = [];
}

public class JobEvaluation
{
    [JsonPropertyName("match_score")]
    public int MatchScore { get; set; }

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("matched_skills")]
    public List<string> MatchedSkills { get; set; } = [];

    [JsonPropertyName("missing_skills")]
    public List<string> MissingSkills { get; set; } = [];

    [JsonPropertyName("recommended_action")]
    public string RecommendedAction { get; set; } = "watch"; // apply | tailor_and_apply | watch | skip

    [JsonPropertyName("tailoring_tip")]
    public string TailoringTip { get; set; } = string.Empty;
}

public class StoredJob : JobListing
{
    [JsonPropertyName("id")]
    public long? Id { get; set; }

    [JsonPropertyName("match_score")]
    public int? MatchScore { get; set; }

    [JsonPropertyName("evaluation_summary")]
    public string? EvaluationSummary { get; set; }

    [JsonPropertyName("matched_skills")]
    public List<string> MatchedSkills { get; set; } = [];

    [JsonPropertyName("missing_skills")]
    public List<string> MissingSkills { get; set; } = [];

    [JsonPropertyName("recommended_action")]
    public string? RecommendedAction { get; set; }

    [JsonPropertyName("tailoring_tip")]
    public string? TailoringTip { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "new"; // new | saved | applied | ignored

    [JsonPropertyName("discovered_at")]
    public string DiscoveredAt { get; set; } = TimeHelper.UtcNowIso();

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = TimeHelper.UtcNowIso();
}

public class ProfileSuggestion
{
    [JsonPropertyName("id")]
    public long? Id { get; set; }

    [JsonPropertyName("section")]
    public string Section { get; set; } = string.Empty; // headline, about, experience, skills, featured

    [JsonPropertyName("priority")]
    public string Priority { get; set; } = "medium"; // high | medium | low

    [JsonPropertyName("current_excerpt")]
    public string CurrentExcerpt { get; set; } = string.Empty;

    [JsonPropertyName("suggested_text")]
    public string SuggestedText { get; set; } = string.Empty;

    [JsonPropertyName("rationale")]
    public string Rationale { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = "pending"; // pending | approved | applied | rejected

    [JsonPropertyName("created_at")]
    public string CreatedAt { get; set; } = TimeHelper.UtcNowIso();
}

public class ProfileAuditResult
{
    [JsonPropertyName("overall_score")]
    public int OverallScore { get; set; }

    [JsonPropertyName("executive_summary")]
    public string ExecutiveSummary { get; set; } = string.Empty;

    [JsonPropertyName("strengths")]
    public List<string> Strengths { get; set; } = [];

    [JsonPropertyName("critical_gaps")]
    public List<string> CriticalGaps { get; set; } = [];

    [JsonPropertyName("recommended_keywords")]
    public List<string> RecommendedKeywords { get; set; } = [];

    [JsonPropertyName("suggestions")]
    public List<ProfileSuggestion> Suggestions { get; set; } = [];
}

public class ProfileSnapshot
{
    [JsonPropertyName("id")]
    public long? Id { get; set; }

    [JsonPropertyName("source_type")]
    public string SourceType { get; set; } = "markdown"; // pdf | markdown | text

    [JsonPropertyName("source_path")]
    public string SourcePath { get; set; } = string.Empty;

    [JsonPropertyName("raw_text")]
    public string RawText { get; set; } = string.Empty;

    [JsonPropertyName("headline")]
    public string Headline { get; set; } = string.Empty;

    [JsonPropertyName("extracted_skills")]
    public List<string> ExtractedSkills { get; set; } = [];

    [JsonPropertyName("created_at")]
    public string CreatedAt { get; set; } = TimeHelper.UtcNowIso();
}

public class JobPitch
{
    [JsonPropertyName("job_title")]
    public string JobTitle { get; set; } = string.Empty;

    [JsonPropertyName("company")]
    public string Company { get; set; } = string.Empty;

    [JsonPropertyName("resume_highlights")]
    public List<string> ResumeHighlights { get; set; } = [];

    [JsonPropertyName("recruiter_message")]
    public string RecruiterMessage { get; set; } = string.Empty;

    [JsonPropertyName("cover_note")]
    public string CoverNote { get; set; } = string.Empty;

    [JsonPropertyName("keywords_to_emphasize")]
    public List<string> KeywordsToEmphasize { get; set; } = [];
}

public record JobRunSummary(
    int Fetched,
    int NewJobs,
    int Scored,
    string ReportPath,
    List<string> Errors,
    List<StoredJob> TopJobs
);
