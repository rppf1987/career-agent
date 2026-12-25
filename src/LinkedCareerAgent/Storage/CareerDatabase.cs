using System.Text.Json;
using LinkedCareerAgent.Models;
using Microsoft.Data.Sqlite;

namespace LinkedCareerAgent.Storage;

public class CareerDatabase
{
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS profile_snapshots (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            source_type TEXT NOT NULL,
            source_path TEXT NOT NULL,
            raw_text TEXT NOT NULL,
            headline TEXT DEFAULT '',
            extracted_skills_json TEXT DEFAULT '[]',
            created_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS profile_suggestions (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            section TEXT NOT NULL,
            priority TEXT NOT NULL DEFAULT 'medium',
            current_excerpt TEXT DEFAULT '',
            suggested_text TEXT NOT NULL,
            rationale TEXT NOT NULL,
            status TEXT NOT NULL DEFAULT 'pending',
            created_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS jobs (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            external_id TEXT NOT NULL,
            source TEXT NOT NULL,
            title TEXT NOT NULL,
            company TEXT NOT NULL,
            location TEXT DEFAULT '',
            remote INTEGER DEFAULT 0,
            url TEXT NOT NULL,
            description TEXT DEFAULT '',
            salary TEXT,
            posted_at TEXT,
            tags_json TEXT DEFAULT '[]',
            match_score INTEGER,
            evaluation_summary TEXT,
            matched_skills_json TEXT DEFAULT '[]',
            missing_skills_json TEXT DEFAULT '[]',
            recommended_action TEXT,
            tailoring_tip TEXT,
            status TEXT NOT NULL DEFAULT 'new',
            discovered_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            UNIQUE(source, external_id)
        );

        CREATE TABLE IF NOT EXISTS agent_runs (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            run_type TEXT NOT NULL,
            started_at TEXT NOT NULL,
            finished_at TEXT,
            jobs_fetched INTEGER DEFAULT 0,
            jobs_new INTEGER DEFAULT 0,
            jobs_scored INTEGER DEFAULT 0,
            report_path TEXT,
            notes TEXT DEFAULT ''
        );
        """;

    public string DbPath { get; }
    private readonly string _connectionString;

    public CareerDatabase(string dbPath)
    {
        DbPath = dbPath;
        var parent = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath
        }.ToString();

        InitSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void InitSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = SchemaSql;
        cmd.ExecuteNonQuery();
    }

    // --- Profile Snapshots ---

    public ProfileSnapshot SaveProfileSnapshot(ProfileSnapshot snapshot)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO profile_snapshots (
                source_type, source_path, raw_text, headline, extracted_skills_json, created_at
            ) VALUES ($sourceType, $sourcePath, $rawText, $headline, $skills, $createdAt);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$sourceType", snapshot.SourceType);
        cmd.Parameters.AddWithValue("$sourcePath", snapshot.SourcePath);
        cmd.Parameters.AddWithValue("$rawText", snapshot.RawText);
        cmd.Parameters.AddWithValue("$headline", snapshot.Headline);
        cmd.Parameters.AddWithValue("$skills", JsonSerializer.Serialize(snapshot.ExtractedSkills));
        cmd.Parameters.AddWithValue("$createdAt", snapshot.CreatedAt);
        snapshot.Id = (long)(cmd.ExecuteScalar() ?? 0L);
        return snapshot;
    }

    public ProfileSnapshot? GetLatestProfile()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM profile_snapshots ORDER BY id DESC LIMIT 1";
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;

        return new ProfileSnapshot
        {
            Id = reader.GetInt64(reader.GetOrdinal("id")),
            SourceType = reader.GetString(reader.GetOrdinal("source_type")),
            SourcePath = reader.GetString(reader.GetOrdinal("source_path")),
            RawText = reader.GetString(reader.GetOrdinal("raw_text")),
            Headline = reader.IsDBNull(reader.GetOrdinal("headline")) ? "" : reader.GetString(reader.GetOrdinal("headline")),
            ExtractedSkills = DeserializeList(reader, "extracted_skills_json"),
            CreatedAt = reader.GetString(reader.GetOrdinal("created_at")),
        };
    }

    // --- Profile Suggestions ---

    public List<ProfileSuggestion> ReplacePendingSuggestions(List<ProfileSuggestion> suggestions)
    {
        var saved = new List<ProfileSuggestion>();
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM profile_suggestions WHERE status = 'pending'";
            del.ExecuteNonQuery();
        }

        foreach (var item in suggestions)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO profile_suggestions (
                    section, priority, current_excerpt, suggested_text, rationale, status, created_at
                ) VALUES ($section, $priority, $excerpt, $suggested, $rationale, $status, $createdAt);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$section", item.Section);
            cmd.Parameters.AddWithValue("$priority", item.Priority);
            cmd.Parameters.AddWithValue("$excerpt", item.CurrentExcerpt);
            cmd.Parameters.AddWithValue("$suggested", item.SuggestedText);
            cmd.Parameters.AddWithValue("$rationale", item.Rationale);
            cmd.Parameters.AddWithValue("$status", item.Status);
            cmd.Parameters.AddWithValue("$createdAt", item.CreatedAt);
            item.Id = (long)(cmd.ExecuteScalar() ?? 0L);
            saved.Add(item);
        }

        tx.Commit();
        return saved;
    }

    public List<ProfileSuggestion> ListSuggestions(string? status = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        var sql = "SELECT * FROM profile_suggestions";
        if (!string.IsNullOrWhiteSpace(status))
        {
            sql += " WHERE status = $status";
            cmd.Parameters.AddWithValue("$status", status);
        }
        sql += " ORDER BY CASE priority WHEN 'high' THEN 1 WHEN 'medium' THEN 2 ELSE 3 END, id ASC";
        cmd.CommandText = sql;

        var list = new List<ProfileSuggestion>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new ProfileSuggestion
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")),
                Section = reader.GetString(reader.GetOrdinal("section")),
                Priority = reader.GetString(reader.GetOrdinal("priority")),
                CurrentExcerpt = reader.IsDBNull(reader.GetOrdinal("current_excerpt")) ? "" : reader.GetString(reader.GetOrdinal("current_excerpt")),
                SuggestedText = reader.GetString(reader.GetOrdinal("suggested_text")),
                Rationale = reader.GetString(reader.GetOrdinal("rationale")),
                Status = reader.GetString(reader.GetOrdinal("status")),
                CreatedAt = reader.GetString(reader.GetOrdinal("created_at")),
            });
        }
        return list;
    }

    public bool UpdateSuggestionStatus(long suggestionId, string status)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE profile_suggestions SET status = $status WHERE id = $id";
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$id", suggestionId);
        return cmd.ExecuteNonQuery() > 0;
    }

    // --- Jobs ---

    public (int NewCount, List<StoredJob> NewJobs) UpsertJobs(IEnumerable<JobListing> listings)
    {
        var now = TimeHelper.UtcNowIso();
        var newJobs = new List<StoredJob>();

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        foreach (var job in listings)
        {
            using (var check = conn.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "SELECT id FROM jobs WHERE source = $source AND external_id = $extId";
                check.Parameters.AddWithValue("$source", job.Source);
                check.Parameters.AddWithValue("$extId", job.ExternalId);
                if (check.ExecuteScalar() is not null)
                    continue;
            }

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO jobs (
                    external_id, source, title, company, location, remote, url,
                    description, salary, posted_at, tags_json, status, discovered_at, updated_at
                ) VALUES (
                    $extId, $source, $title, $company, $location, $remote, $url,
                    $description, $salary, $postedAt, $tags, 'new', $now, $now
                );
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$extId", job.ExternalId);
            cmd.Parameters.AddWithValue("$source", job.Source);
            cmd.Parameters.AddWithValue("$title", job.Title);
            cmd.Parameters.AddWithValue("$company", job.Company);
            cmd.Parameters.AddWithValue("$location", job.Location);
            cmd.Parameters.AddWithValue("$remote", job.Remote ? 1 : 0);
            cmd.Parameters.AddWithValue("$url", job.Url);
            cmd.Parameters.AddWithValue("$description", job.Description);
            cmd.Parameters.AddWithValue("$salary", (object?)job.Salary ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$postedAt", (object?)job.PostedAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$tags", JsonSerializer.Serialize(job.Tags));
            cmd.Parameters.AddWithValue("$now", now);

            var id = (long)(cmd.ExecuteScalar() ?? 0L);
            newJobs.Add(new StoredJob
            {
                Id = id,
                ExternalId = job.ExternalId,
                Source = job.Source,
                Title = job.Title,
                Company = job.Company,
                Location = job.Location,
                Remote = job.Remote,
                Url = job.Url,
                Description = job.Description,
                Salary = job.Salary,
                PostedAt = job.PostedAt,
                Tags = [.. job.Tags],
                Status = "new",
                DiscoveredAt = now,
                UpdatedAt = now,
            });
        }

        tx.Commit();
        return (newJobs.Count, newJobs);
    }

    public void SaveJobEvaluation(long jobId, JobEvaluation evaluation)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE jobs
            SET match_score = $score,
                evaluation_summary = $summary,
                matched_skills_json = $matched,
                missing_skills_json = $missing,
                recommended_action = $action,
                tailoring_tip = $tip,
                updated_at = $now
            WHERE id = $id
            """;
        cmd.Parameters.AddWithValue("$score", evaluation.MatchScore);
        cmd.Parameters.AddWithValue("$summary", evaluation.Summary);
        cmd.Parameters.AddWithValue("$matched", JsonSerializer.Serialize(evaluation.MatchedSkills));
        cmd.Parameters.AddWithValue("$missing", JsonSerializer.Serialize(evaluation.MissingSkills));
        cmd.Parameters.AddWithValue("$action", evaluation.RecommendedAction);
        cmd.Parameters.AddWithValue("$tip", evaluation.TailoringTip);
        cmd.Parameters.AddWithValue("$now", TimeHelper.UtcNowIso());
        cmd.Parameters.AddWithValue("$id", jobId);
        cmd.ExecuteNonQuery();
    }

    public List<StoredJob> GetUnscoredJobs(int limit = 40)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT * FROM jobs
            WHERE match_score IS NULL AND status != 'ignored'
            ORDER BY id DESC
            LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        return ReadJobs(cmd);
    }

    public List<StoredJob> ListJobs(int? minScore = null, string? status = null, int limit = 30)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        var clauses = new List<string>();
        if (minScore.HasValue)
        {
            clauses.Add("COALESCE(match_score, 0) >= $minScore");
            cmd.Parameters.AddWithValue("$minScore", minScore.Value);
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            clauses.Add("status = $status");
            cmd.Parameters.AddWithValue("$status", status);
        }

        var where = clauses.Count > 0 ? $"WHERE {string.Join(" AND ", clauses)}" : "";
        cmd.CommandText = $"""
            SELECT * FROM jobs
            {where}
            ORDER BY COALESCE(match_score, -1) DESC, id DESC
            LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        return ReadJobs(cmd);
    }

    public StoredJob? GetJob(long jobId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM jobs WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", jobId);
        return ReadJobs(cmd).FirstOrDefault();
    }

    public bool UpdateJobStatus(long jobId, string status)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE jobs SET status = $status, updated_at = $now WHERE id = $id";
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$now", TimeHelper.UtcNowIso());
        cmd.Parameters.AddWithValue("$id", jobId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public long LogRun(
        string runType,
        int jobsFetched = 0,
        int jobsNew = 0,
        int jobsScored = 0,
        string? reportPath = null,
        string notes = "")
    {
        var now = TimeHelper.UtcNowIso();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agent_runs (
                run_type, started_at, finished_at, jobs_fetched, jobs_new, jobs_scored, report_path, notes
            ) VALUES ($runType, $now, $now, $fetched, $newJobs, $scored, $reportPath, $notes);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$runType", runType);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$fetched", jobsFetched);
        cmd.Parameters.AddWithValue("$newJobs", jobsNew);
        cmd.Parameters.AddWithValue("$scored", jobsScored);
        cmd.Parameters.AddWithValue("$reportPath", (object?)reportPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$notes", notes);
        return (long)(cmd.ExecuteScalar() ?? 0L);
    }

    private static List<StoredJob> ReadJobs(SqliteCommand cmd)
    {
        var list = new List<StoredJob>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new StoredJob
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")),
                ExternalId = reader.GetString(reader.GetOrdinal("external_id")),
                Source = reader.GetString(reader.GetOrdinal("source")),
                Title = reader.GetString(reader.GetOrdinal("title")),
                Company = reader.GetString(reader.GetOrdinal("company")),
                Location = reader.IsDBNull(reader.GetOrdinal("location")) ? "" : reader.GetString(reader.GetOrdinal("location")),
                Remote = reader.GetInt64(reader.GetOrdinal("remote")) != 0,
                Url = reader.GetString(reader.GetOrdinal("url")),
                Description = reader.IsDBNull(reader.GetOrdinal("description")) ? "" : reader.GetString(reader.GetOrdinal("description")),
                Salary = reader.IsDBNull(reader.GetOrdinal("salary")) ? null : reader.GetString(reader.GetOrdinal("salary")),
                PostedAt = reader.IsDBNull(reader.GetOrdinal("posted_at")) ? null : reader.GetString(reader.GetOrdinal("posted_at")),
                Tags = DeserializeList(reader, "tags_json"),
                MatchScore = reader.IsDBNull(reader.GetOrdinal("match_score")) ? null : reader.GetInt32(reader.GetOrdinal("match_score")),
                EvaluationSummary = reader.IsDBNull(reader.GetOrdinal("evaluation_summary")) ? null : reader.GetString(reader.GetOrdinal("evaluation_summary")),
                MatchedSkills = DeserializeList(reader, "matched_skills_json"),
                MissingSkills = DeserializeList(reader, "missing_skills_json"),
                RecommendedAction = reader.IsDBNull(reader.GetOrdinal("recommended_action")) ? null : reader.GetString(reader.GetOrdinal("recommended_action")),
                TailoringTip = reader.IsDBNull(reader.GetOrdinal("tailoring_tip")) ? null : reader.GetString(reader.GetOrdinal("tailoring_tip")),
                Status = reader.GetString(reader.GetOrdinal("status")),
                DiscoveredAt = reader.GetString(reader.GetOrdinal("discovered_at")),
                UpdatedAt = reader.GetString(reader.GetOrdinal("updated_at")),
            });
        }
        return list;
    }

    private static List<string> DeserializeList(SqliteDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);
        if (reader.IsDBNull(ordinal))
            return [];
        var json = reader.GetString(ordinal);
        if (string.IsNullOrWhiteSpace(json))
            return [];
        return JsonSerializer.Deserialize<List<string>>(json) ?? [];
    }
}
