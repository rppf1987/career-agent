using System.Text.RegularExpressions;
using LinkedCareerAgent.Models;
using UglyToad.PdfPig;

namespace LinkedCareerAgent.Profile;

public static class ProfileParser
{
    private static readonly string[] CommonTechSkills =
    [
        "Python", "TypeScript", "JavaScript", "Java", "Go", "Golang", "Rust", "C#", "C++", "SQL",
        "PostgreSQL", "MySQL", "MongoDB", "Redis", "FastAPI", "Django", "Flask", "Node.js", "React",
        "Next.js", "Vue", "Angular", "Docker", "Kubernetes", "AWS", "GCP", "Azure", "Terraform",
        "Kafka", "RabbitMQ", "GraphQL", "REST", "gRPC", "Git", "CI/CD", "Linux", "Playwright",
        "LangChain", "LangGraph", "MCP", "LLM", "LLMs", "RAG", "PyTorch", "TensorFlow", "Spark",
        "Airflow", "dbt", "Snowflake", "BigQuery", "Power BI", "Machine Learning", "Data Science",
        ".NET", "SQL Server", "Entity Framework", "MSMQ", "WCF", "IIS", "Scrum", "Kanban"
    ];

    public static string ExtractTextFromPdf(string pdfPath)
    {
        using var document = PdfDocument.Open(pdfPath);
        var pages = document.GetPages()
            .Select(p => p.Text?.Trim() ?? string.Empty)
            .Where(t => !string.IsNullOrWhiteSpace(t));
        return string.Join("\n\n", pages).Trim();
    }

    public static string ExtractHeadline(string rawText)
    {
        foreach (var line in rawText.Split('\n'))
        {
            var cleaned = line.Trim();
            if (string.IsNullOrEmpty(cleaned))
                continue;

            if (cleaned.StartsWith("headline", StringComparison.OrdinalIgnoreCase))
            {
                var parts = cleaned.Split(':', 2);
                if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[1]))
                    return parts[1].Trim();
            }

            if (cleaned.Contains('|') && cleaned.Length <= 180 && !cleaned.StartsWith('#'))
                return cleaned;
        }
        return string.Empty;
    }

    public static List<string> ExtractSkills(string rawText)
    {
        var found = new List<string>();
        var lowerText = rawText.ToLowerInvariant();

        foreach (var skill in CommonTechSkills)
        {
            var pattern = $@"(?<!\w){Regex.Escape(skill.ToLowerInvariant())}(?!\w)";
            if (Regex.IsMatch(lowerText, pattern))
            {
                found.Add(skill);
            }
        }

        var skillsMatch = Regex.Match(
            rawText,
            @"(?:compet[êe]ncias|top skills|skills)\s*\r?\n([^\r\n#]+)",
            RegexOptions.IgnoreCase);

        if (skillsMatch.Success)
        {
            foreach (var token in Regex.Split(skillsMatch.Groups[1].Value, @"[,•|·]"))
            {
                var tok = token.Trim();
                if (tok.Length > 1 && tok.Length <= 40 && !found.Contains(tok))
                {
                    found.Add(tok);
                }
            }
        }

        return found;
    }

    public static ProfileSnapshot LoadProfileSnapshot(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Arquivo de perfil não encontrado: {filePath}");

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        string rawText;
        string sourceType;

        if (ext == ".pdf")
        {
            rawText = ExtractTextFromPdf(filePath);
            sourceType = "pdf";
        }
        else if (ext is ".md" or ".markdown")
        {
            rawText = File.ReadAllText(filePath);
            sourceType = "markdown";
        }
        else
        {
            rawText = File.ReadAllText(filePath);
            sourceType = "text";
        }

        return new ProfileSnapshot
        {
            SourceType = sourceType,
            SourcePath = filePath,
            RawText = rawText,
            Headline = ExtractHeadline(rawText),
            ExtractedSkills = ExtractSkills(rawText),
        };
    }

    public static List<(string Section, string Text)> ParseProfileMarkdownSections(string mdPath)
    {
        var raw = File.ReadAllText(mdPath).Trim();
        var lines = raw.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var sections = new List<(string, string)>();

        for (var i = 1; i < Math.Min(lines.Length, 5); i++)
        {
            var cleaned = lines[i].Trim();
            if (!string.IsNullOrEmpty(cleaned) && !cleaned.StartsWith('#'))
            {
                var headline = Regex.Replace(cleaned, @"^Headline(?: atual)?:\s*", "", RegexOptions.IgnoreCase);
                sections.Add(("headline", headline));
                break;
            }
        }

        string? currentTitle = null;
        var buffer = new List<string>();

        foreach (var line in lines)
        {
            if (line.StartsWith("## "))
            {
                if (currentTitle is not null && buffer.Count > 0)
                    sections.Add((currentTitle, string.Join("\n", buffer).Trim()));

                currentTitle = line[3..].Trim();
                buffer.Clear();
            }
            else if (currentTitle is not null)
            {
                var plain = line.Replace("`", "").Replace("*", "");
                buffer.Add(plain);
            }
        }

        if (currentTitle is not null && buffer.Count > 0)
            sections.Add((currentTitle, string.Join("\n", buffer).Trim()));

        return sections;
    }
}
