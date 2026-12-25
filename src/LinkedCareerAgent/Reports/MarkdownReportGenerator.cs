using LinkedCareerAgent.Models;

namespace LinkedCareerAgent.Reports;

public static class MarkdownReportGenerator
{
    public static string FormatLocation(string location, bool remote)
    {
        var parts = location.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        string baseLoc;
        if (parts.Count > 4)
        {
            var hasBr = parts.Any(p => p.Equals("brazil", StringComparison.OrdinalIgnoreCase) || p.Equals("brasil", StringComparison.OrdinalIgnoreCase));
            baseLoc = hasBr
                ? $"Global / LATAM (incl. Brazil, {parts.Count} países)"
                : $"Multi-região ({parts.Count} países)";
        }
        else
        {
            baseLoc = string.IsNullOrWhiteSpace(location) ? "Remote" : location;
        }

        return remote && !baseLoc.Contains("remote", StringComparison.OrdinalIgnoreCase) && !baseLoc.Contains("remoto", StringComparison.OrdinalIgnoreCase)
            ? $"{baseLoc} (Remoto)"
            : baseLoc;
    }

    public static string GenerateJobsReport(
        List<StoredJob> jobs,
        string reportsDir,
        int minScore = 0,
        List<string>? fetchErrors = null,
        bool aiEnabled = true,
        string? aiProvider = null)
    {
        Directory.CreateDirectory(reportsDir);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd");
        var reportPath = Path.Combine(reportsDir, $"{stamp}_jobs_report.md");

        var eligible = jobs.Where(j => (j.MatchScore ?? 0) >= minScore).ToList();
        var engineLabel = aiProvider ?? (aiEnabled
            ? "Google Gemini"
            : "Heurística offline (configure GEMINI_API_KEY ou ANTHROPIC_API_KEY)");

        var lines = new List<string>
        {
            $"# Relatório de Vagas — {stamp}",
            "",
            $"- **Total avaliadas listadas:** {jobs.Count}",
            $"- **Acima do corte (>= {minScore}):** {eligible.Count}",
            $"- **Motor de avaliação:** {engineLabel}",
            "",
        };

        if (eligible.Count == 0)
        {
            lines.Add("> Nenhuma vaga atingiu a pontuação mínima nesta execução.");
        }
        else
        {
            lines.AddRange(
            [
                "## Ranking de Oportunidades",
                "",
                "| ID | Score | Ação | Vaga | Empresa | Local | Fonte | Link |",
                "|---:|---:|---|---|---|---|---|---|",
            ]);

            foreach (var job in eligible)
            {
                var score = job.MatchScore?.ToString() ?? "-";
                var action = job.RecommendedAction ?? "-";
                var loc = FormatLocation(job.Location, job.Remote);
                lines.Add($"| #{job.Id} | **{score}** | `{action}` | {job.Title} | {job.Company} | {loc} | {job.Source} | [Abrir]({job.Url}) |");
            }

            lines.AddRange(["", "## Detalhes das Top Vagas", ""]);
            foreach (var job in eligible.Take(15))
            {
                lines.AddRange(
                [
                    $"### #{job.Id} — {job.Title} @ {job.Company} (Score: {job.MatchScore}/100)",
                    $"- **Link:** {job.Url}",
                    $"- **Local:** {FormatLocation(job.Location, job.Remote)} | **Status:** `{job.Status}` | **Ação sugerida:** `{job.RecommendedAction}`",
                    $"- **Resumo:** {job.EvaluationSummary ?? "Sem resumo"}",
                    $"- **Skills compatíveis:** {(job.MatchedSkills.Count > 0 ? string.Join(", ", job.MatchedSkills) : "—")}",
                    $"- **Gaps identificados:** {(job.MissingSkills.Count > 0 ? string.Join(", ", job.MissingSkills) : "—")}",
                    $"- **Dica de ajuste:** {job.TailoringTip ?? "—"}",
                    "",
                ]);
            }
        }

        if (fetchErrors is { Count: > 0 })
        {
            lines.AddRange(["## Avisos de Coleta", ""]);
            lines.AddRange(fetchErrors.Select(err => $"- `{err}`"));
            lines.Add("");
        }

        File.WriteAllText(reportPath, string.Join("\n", lines));
        return reportPath;
    }

    public static string GenerateProfileAuditReport(ProfileAuditResult audit, string reportsDir)
    {
        Directory.CreateDirectory(reportsDir);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd");
        var reportPath = Path.Combine(reportsDir, $"{stamp}_profile_audit.md");

        var lines = new List<string>
        {
            $"# Auditoria do Perfil LinkedIn — {stamp}",
            "",
            $"## Nota Geral: **{audit.OverallScore}/100**",
            "",
            audit.ExecutiveSummary,
            "",
            "### Pontos Fortes",
        };
        lines.AddRange(audit.Strengths.Count > 0 ? audit.Strengths.Select(s => $"- {s}") : ["- Nenhum registrado."]);
        lines.AddRange(["", "### Gaps Críticos"]);
        lines.AddRange(audit.CriticalGaps.Count > 0 ? audit.CriticalGaps.Select(g => $"- {g}") : ["- Nenhum gap crítico identificado."]);
        lines.AddRange(
        [
            "",
            "### Palavras-chave Recomendadas (SEO / ATS)",
            audit.RecommendedKeywords.Count > 0 ? string.Join(", ", audit.RecommendedKeywords.Select(k => $"`{k}`")) : "—",
            "",
            "## Sugestões Prontas para Aplicar",
            "",
        ]);

        for (var i = 0; i < audit.Suggestions.Count; i++)
        {
            var sug = audit.Suggestions[i];
            var sugId = sug.Id.HasValue ? $"#{sug.Id}" : $"#{i + 1}";
            lines.AddRange(
            [
                $"### {sugId} Seção `{sug.Section}` (Prioridade: `{sug.Priority}` | Status: `{sug.Status}`)",
                $"- **Motivo:** {sug.Rationale}",
                $"- **Trecho atual:** {(string.IsNullOrEmpty(sug.CurrentExcerpt) ? "—" : sug.CurrentExcerpt)}",
                "",
                "**Texto sugerido:**",
                "```text",
                sug.SuggestedText,
                "```",
                "",
            ]);
        }

        File.WriteAllText(reportPath, string.Join("\n", lines));
        return reportPath;
    }
}
