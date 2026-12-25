using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LinkedCareerAgent.Config;
using LinkedCareerAgent.Models;

namespace LinkedCareerAgent.AI;

public class CareerAnalyzer
{
    private readonly RuntimeConfig _config;
    private readonly HttpClient _httpClient;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    public string Provider { get; }
    public string GeminiApiKey { get; }
    public string GeminiModel { get; }
    public bool GeminiUseVertexAi { get; }
    public string AnthropicApiKey { get; }
    public string AnthropicModel { get; }
    public string AnthropicBaseUrl { get; }
    public string? LastError { get; private set; }

    public CareerAnalyzer(RuntimeConfig config, HttpClient? httpClient = null)
    {
        _config = config;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        GeminiApiKey = config.Env.GeminiApiKey.Trim();
        GeminiModel = config.Env.GeminiModel;
        GeminiUseVertexAi = config.Env.GeminiUseVertexAi;
        AnthropicApiKey = config.Env.AnthropicApiKey.Trim();
        AnthropicModel = config.Env.AnthropicModel;
        AnthropicBaseUrl = config.Env.AnthropicBaseUrl.TrimEnd('/');

        Provider = ResolveProvider(config.Env.LlmProvider);
    }

    private string ResolveProvider(string requested)
    {
        var choice = (requested ?? "auto").Trim().ToLowerInvariant();
        if (choice is "claude" or "anthropic")
            return !string.IsNullOrEmpty(AnthropicApiKey) ? "claude" : "heuristic";
        if (choice == "gemini")
            return !string.IsNullOrEmpty(GeminiApiKey) ? "gemini" : "heuristic";

        if (!string.IsNullOrEmpty(GeminiApiKey))
            return "gemini";
        if (!string.IsNullOrEmpty(AnthropicApiKey))
            return "claude";
        return "heuristic";
    }

    public bool IsAiEnabled => Provider is "gemini" or "claude" && LastError is null;

    public string ProviderLabel =>
        !IsAiEnabled
            ? "Heurística offline (configure GEMINI_API_KEY ou ANTHROPIC_API_KEY)"
            : Provider == "claude"
                ? $"Anthropic Claude ({AnthropicModel})"
                : $"Google Gemini ({GeminiModel})";

    public TimeSpan RecommendedDelay =>
        Provider == "gemini" ? TimeSpan.FromMilliseconds(4200) : TimeSpan.FromMilliseconds(500);

    public async Task<ProfileAuditResult> AuditProfileAsync(
        ProfileSnapshot profile,
        CandidatePreferences preferences,
        List<StoredJob>? recentJobs = null,
        CancellationToken ct = default)
    {
        if (!IsAiEnabled)
            return HeuristicAudit(profile, preferences);

        var marketContext = string.Empty;
        if (recentJobs is { Count: > 0 })
        {
            var topTitles = recentJobs.Take(12)
                .Select(j => $"- {j.Title} @ {j.Company} ({string.Join(", ", j.Tags.Take(5))})");
            marketContext = "\nVagas recentes monitoradas no mercado:\n" + string.Join("\n", topTitles);
        }

        var rawTrunc = profile.RawText.Length > 14000 ? profile.RawText[..14000] : profile.RawText;
        var prompt = $"""
            Você é um especialista sênior em recrutamento técnico, SEO de LinkedIn e sistemas ATS.
            Analise o perfil abaixo e produza um diagnóstico prático e reescritas prontas para aplicar no LinkedIn.
            Responda em {_config.Preferences.Profile.TargetLanguage}.

            Cargos-alvo do candidato: {string.Join(", ", preferences.TargetRoles)}
            Senioridade alvo: {string.Join(", ", preferences.Seniority)}
            Skills obrigatórias desejadas: {string.Join(", ", preferences.MustHaveSkills)}
            Skills desejáveis: {string.Join(", ", preferences.NiceToHaveSkills)}
            {marketContext}

            --- PERFIL ATUAL ---
            {rawTrunc}
            --- FIM DO PERFIL ---

            Gere:
            1. overall_score (0-100) refletindo força de SEO, clareza de impacto (métricas/resultados) e aderência aos cargos-alvo.
            2. executive_summary direto e objetivo.
            3. strengths e critical_gaps.
            4. recommended_keywords (palavras-chave de busca de recrutadores que faltam ou precisam de destaque).
            5. suggestions: pelo menos 4 sugestões concretas cobrindo seções como `headline`, `about`, `experience` e `skills`, com `suggested_text` pronto para colar no LinkedIn (sem placeholders genéricos vazios).
            """;

        try
        {
            return await GenerateStructuredAsync<ProfileAuditResult>(
                prompt, ProfileAuditSchema(), "emit_ProfileAuditResult", 0.3, 4096, ct);
        }
        catch (Exception ex)
        {
            LastError = Truncate(ex.Message, 300);
            Console.Error.WriteLine($"[{Provider}] audit falhou ({LastError}); usando fallback heurístico.");
            return HeuristicAudit(profile, preferences);
        }
    }

    public async Task<JobEvaluation> EvaluateJobAsync(
        ProfileSnapshot? profile,
        CandidatePreferences preferences,
        StoredJob job,
        CancellationToken ct = default)
    {
        if (!IsAiEnabled)
            return HeuristicJobEval(profile, preferences, job);

        var profileText = profile is not null
            ? Truncate(profile.RawText, 8000)
            : "Perfil ainda não importado; use apenas as preferências.";

        var prompt = $"""
            Avalie a aderência desta vaga ao perfil e preferências do candidato.
            Responda em {_config.Preferences.Profile.TargetLanguage}.

            Preferências:
            - Cargos-alvo: {string.Join(", ", preferences.TargetRoles)}
            - Senioridade: {string.Join(", ", preferences.Seniority)}
            - Remoto obrigatório: {preferences.RemoteOnly}
            - Skills obrigatórias: {string.Join(", ", preferences.MustHaveSkills)}
            - Skills desejáveis: {string.Join(", ", preferences.NiceToHaveSkills)}

            Perfil do candidato:
            {profileText}

            Vaga:
            - Título: {job.Title}
            - Empresa: {job.Company}
            - Local: {job.Location} (remoto={job.Remote})
            - Tags: {string.Join(", ", job.Tags)}
            - Descrição:
            {Truncate(job.Description, 6000)}

            Retorne match_score (0-100), summary curto (2 frases), matched_skills, missing_skills, recommended_action (`apply`, `tailor_and_apply`, `watch` ou `skip`) e tailoring_tip (1 dica prática de ajuste de perfil/CV para essa vaga).
            """;

        try
        {
            return await GenerateStructuredAsync<JobEvaluation>(
                prompt, JobEvaluationSchema(), "emit_JobEvaluation", 0.2, 1536, ct);
        }
        catch (Exception ex)
        {
            LastError = Truncate(ex.Message, 300);
            Console.Error.WriteLine($"[{Provider}] evaluation falhou ({LastError}); usando fallback heurístico.");
            return HeuristicJobEval(profile, preferences, job);
        }
    }

    public async Task<JobPitch> TailorPitchForJobAsync(
        ProfileSnapshot profile,
        StoredJob job,
        CancellationToken ct = default)
    {
        if (!IsAiEnabled)
            return HeuristicPitch(profile, job);

        var prompt = $"""
            Crie materiais sob medida para o candidato se destacar nesta vaga, em {_config.Preferences.Profile.TargetLanguage}.
            Não invente experiências que não estejam no perfil.

            --- PERFIL ---
            {Truncate(profile.RawText, 10000)}

            --- VAGA ---
            Título: {job.Title}
            Empresa: {job.Company}
            Descrição:
            {Truncate(job.Description, 6000)}

            Gere:
            - resume_highlights: 3 a 5 bullets de experiência reescritos com foco nessa vaga.
            - recruiter_message: mensagem curta e natural para enviar a um recrutador no LinkedIn (máx 450 caracteres).
            - cover_note: nota de apresentação concisa (1-2 parágrafos).
            - keywords_to_emphasize: palavras-chave críticas da vaga presentes no perfil do candidato.
            """;

        try
        {
            return await GenerateStructuredAsync<JobPitch>(
                prompt, JobPitchSchema(), "emit_JobPitch", 0.35, 2048, ct);
        }
        catch (Exception ex)
        {
            LastError = Truncate(ex.Message, 300);
            Console.Error.WriteLine($"[{Provider}] pitch falhou ({LastError}); usando fallback heurístico.");
            return HeuristicPitch(profile, job, LastError);
        }
    }

    private async Task<T> GenerateStructuredAsync<T>(
        string prompt,
        object jsonSchema,
        string toolName,
        double temperature,
        int maxTokens,
        CancellationToken ct)
    {
        if (Provider == "claude")
            return await CallClaudeStructuredAsync<T>(prompt, jsonSchema, toolName, temperature, maxTokens, ct);
        if (Provider == "gemini")
            return await CallGeminiStructuredAsync<T>(prompt, temperature, ct);
        throw new InvalidOperationException("Nenhum provedor de IA configurado.");
    }

    private async Task<T> CallClaudeStructuredAsync<T>(
        string prompt,
        object jsonSchema,
        string toolName,
        double temperature,
        int maxTokens,
        CancellationToken ct)
    {
        var payload = new
        {
            model = AnthropicModel,
            max_tokens = maxTokens,
            temperature,
            tools = new[]
            {
                new
                {
                    name = toolName,
                    description = $"Retorne o resultado estruturado no formato {typeof(T).Name}.",
                    input_schema = jsonSchema,
                }
            },
            tool_choice = new { type = "tool", name = toolName },
            messages = new[] { new { role = "user", content = prompt } },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{AnthropicBaseUrl}/v1/messages");
        req.Headers.Add("x-api-key", AnthropicApiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await _httpClient.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if ((int)resp.StatusCode >= 400)
            throw new HttpRequestException($"Anthropic HTTP {(int)resp.StatusCode}: {Truncate(body, 300)}");

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("content", out var contentArr))
        {
            foreach (var block in contentArr.EnumerateArray())
            {
                if (block.TryGetProperty("type", out var t) && t.GetString() == "tool_use" &&
                    block.TryGetProperty("name", out var n) && n.GetString() == toolName &&
                    block.TryGetProperty("input", out var inputEl))
                {
                    var result = JsonSerializer.Deserialize<T>(inputEl.GetRawText(), _jsonOptions);
                    if (result is not null)
                        return result;
                }
            }
        }

        throw new InvalidOperationException("Resposta do Claude não continha bloco tool_use estruturado.");
    }

    private async Task<T> CallGeminiStructuredAsync<T>(string prompt, double temperature, CancellationToken ct)
    {
        var baseUrl = GeminiUseVertexAi
            ? $"https://aiplatform.googleapis.com/v1/publishers/google/models/{GeminiModel}:generateContent"
            : $"https://generativelanguage.googleapis.com/v1/models/{GeminiModel}:generateContent";

        var instruction = $"\n\nResponda APENAS com um JSON válido seguindo exatamente as chaves em snake_case do tipo {typeof(T).Name}.";
        var payload = new
        {
            contents = new[]
            {
                new { parts = new[] { new { text = prompt + instruction } } }
            },
            generationConfig = new
            {
                temperature,
                responseMimeType = "application/json",
            },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}?key={Uri.EscapeDataString(GeminiApiKey)}");
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await _httpClient.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if ((int)resp.StatusCode >= 400)
            throw new HttpRequestException($"Gemini HTTP {(int)resp.StatusCode}: {Truncate(body, 300)}");

        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString() ?? "{}";

        text = StripCodeFences(text);
        return JsonSerializer.Deserialize<T>(text, _jsonOptions)
               ?? throw new InvalidOperationException("JSON retornado pelo Gemini estava vazio.");
    }

    private static string StripCodeFences(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```"))
        {
            var firstNl = trimmed.IndexOf('\n');
            if (firstNl > 0)
                trimmed = trimmed[(firstNl + 1)..];
            if (trimmed.EndsWith("```"))
                trimmed = trimmed[..^3];
        }
        return trimmed.Trim();
    }

    // --- Heuristic fallbacks ---

    private JobPitch HeuristicPitch(ProfileSnapshot profile, StoredJob job, string? errorNote = null)
    {
        var reason = errorNote is not null
            ? $"Fallback heurístico — erro {Provider}: {errorNote}"
            : "Modo heurístico — configure GEMINI_API_KEY ou ANTHROPIC_API_KEY no .env para textos personalizados por IA";

        var topSkills = profile.ExtractedSkills.Count > 0
            ? string.Join(", ", profile.ExtractedSkills.Take(4))
            : "sua stack principal";
        var top3 = profile.ExtractedSkills.Count > 0
            ? string.Join(", ", profile.ExtractedSkills.Take(3))
            : "engenharia de software";

        return new JobPitch
        {
            JobTitle = job.Title,
            Company = job.Company,
            ResumeHighlights =
            [
                $"Destaque projetos com {topSkills}.",
                $"Alinhe resultados quantificáveis ao cargo de {job.Title}.",
            ],
            RecruiterMessage =
                $"Olá! Vi a vaga de {job.Title} na {job.Company} e notei forte alinhamento com minha " +
                $"experiência em {top3}. Fico à disposição para conversarmos!",
            CoverNote = $"[{reason}]\nCandidatura focada em {job.Title} na {job.Company}.",
            KeywordsToEmphasize = job.MatchedSkills.Count > 0
                ? [.. job.MatchedSkills]
                : [.. profile.ExtractedSkills.Take(5)],
        };
    }

    private static ProfileAuditResult HeuristicAudit(ProfileSnapshot profile, CandidatePreferences preferences)
    {
        var rawLower = profile.RawText.ToLowerInvariant();
        var targetSkills = preferences.MustHaveSkills.Concat(preferences.NiceToHaveSkills).Distinct().ToList();
        var present = targetSkills.Where(s => rawLower.Contains(s.ToLowerInvariant())).ToList();
        var missing = targetSkills.Where(s => !rawLower.Contains(s.ToLowerInvariant())).ToList();
        var hasMetrics = Regex.IsMatch(rawLower, @"\b\d+\s*(%|x|mil|k|ms|s)\b");

        var score = 55;
        if (present.Count > 0)
            score += Math.Min(25, (int)(25.0 * present.Count / Math.Max(1, targetSkills.Count)));
        if (hasMetrics)
            score += 10;
        if (profile.Headline.Length >= 35)
            score += 5;

        var rolesStr = string.Join(" | ", preferences.TargetRoles.Take(2));
        var skillsStr = string.Join(" | ", (present.Count > 0 ? present : targetSkills).Take(4));
        var suggestedHeadline = string.IsNullOrEmpty(skillsStr) ? rolesStr : $"{rolesStr} | {skillsStr}";

        var gaps = new List<string>();
        if (missing.Count > 0) gaps.Add($"Skills-alvo ausentes no texto: {string.Join(", ", missing)}");
        if (!hasMetrics) gaps.Add("Poucas métricas quantitativas nas experiências.");

        return new ProfileAuditResult
        {
            OverallScore = Math.Min(100, score),
            ExecutiveSummary =
                $"[Modo heurístico — configure GEMINI_API_KEY ou ANTHROPIC_API_KEY no .env para auditoria completa via IA] " +
                $"Foram identificadas {present.Count}/{targetSkills.Count} competências-alvo no perfil.",
            Strengths = present.Count > 0 ? [$"Presença de skills relevantes: {string.Join(", ", present)}"] : ["Estrutura base presente."],
            CriticalGaps = gaps,
            RecommendedKeywords = missing.Count > 0 ? missing : [.. targetSkills.Take(6)],
            Suggestions =
            [
                new ProfileSuggestion
                {
                    Section = "headline",
                    Priority = "high",
                    CurrentExcerpt = string.IsNullOrEmpty(profile.Headline) ? "(headline não identificada)" : profile.Headline,
                    SuggestedText = Truncate(suggestedHeadline, 220),
                    Rationale = "Inclui cargos-alvo e palavras-chave principais para aparecer melhor em buscas de recrutadores.",
                },
                new ProfileSuggestion
                {
                    Section = "experience",
                    Priority = "high",
                    CurrentExcerpt = "Descrições atuais de experiência",
                    SuggestedText = "Reescreva cada bullet no formato: [Ação] + [Tecnologia] + [Resultado mensurável, ex.: redução de 35% na latência].",
                    Rationale = "Perfis com métricas quantitativas convertem significativamente mais contatos de recrutadores.",
                },
                new ProfileSuggestion
                {
                    Section = "skills",
                    Priority = "medium",
                    CurrentExcerpt = string.Join(", ", profile.ExtractedSkills.Take(8)),
                    SuggestedText = Truncate(string.Join(", ", profile.ExtractedSkills.Concat(missing).Distinct()), 300),
                    Rationale = "Adiciona competências-chave alinhadas às vagas-alvo (mantenha apenas as que você domina).",
                },
            ],
        };
    }

    private static JobEvaluation HeuristicJobEval(
        ProfileSnapshot? profile,
        CandidatePreferences preferences,
        StoredJob job)
    {
        var haystack = $"{job.Title} {job.Description} {string.Join(' ', job.Tags)}".ToLowerInvariant();
        var skillPool = (profile?.ExtractedSkills ?? [])
            .Concat(preferences.MustHaveSkills)
            .Concat(preferences.NiceToHaveSkills)
            .Distinct()
            .ToList();

        var matched = skillPool.Where(s => haystack.Contains(s.ToLowerInvariant())).ToList();
        var missing = preferences.MustHaveSkills.Where(s => !haystack.Contains(s.ToLowerInvariant())).ToList();

        var roleHit = preferences.TargetRoles.Any(role =>
            role.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.Length > 3)
                .Any(job.Title.ToLowerInvariant().Contains));

        var score = 35;
        if (roleHit) score += 25;
        if (skillPool.Count > 0)
            score += Math.Min(30, (int)(30.0 * matched.Count / Math.Max(1, Math.Min(skillPool.Count, 8))));
        if (job.Remote || !preferences.RemoteOnly) score += 10;
        score = Math.Clamp(score, 0, 100);

        var action = score >= 75 ? "apply" : score >= 60 ? "tailor_and_apply" : score >= 45 ? "watch" : "skip";
        return new JobEvaluation
        {
            MatchScore = score,
            Summary = $"[Heurística] Aderência estimada de {score}/100 com base em título e {matched.Count} competências em comum.",
            MatchedSkills = [.. matched.Take(10)],
            MissingSkills = [.. missing.Take(10)],
            RecommendedAction = action,
            TailoringTip = matched.Count > 0
                ? $"Destaque {string.Join(", ", matched.Take(4))} no topo do currículo/perfil ao se candidatar."
                : "Revise os requisitos da descrição antes de aplicar.",
        };
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private static object JobEvaluationSchema() => new
    {
        type = "object",
        properties = new
        {
            match_score = new { type = "integer", minimum = 0, maximum = 100 },
            summary = new { type = "string" },
            matched_skills = new { type = "array", items = new { type = "string" } },
            missing_skills = new { type = "array", items = new { type = "string" } },
            recommended_action = new { type = "string", @enum = new[] { "apply", "tailor_and_apply", "watch", "skip" } },
            tailoring_tip = new { type = "string" },
        },
        required = new[] { "match_score", "summary", "matched_skills", "missing_skills", "recommended_action", "tailoring_tip" },
    };

    private static object ProfileAuditSchema() => new
    {
        type = "object",
        properties = new
        {
            overall_score = new { type = "integer", minimum = 0, maximum = 100 },
            executive_summary = new { type = "string" },
            strengths = new { type = "array", items = new { type = "string" } },
            critical_gaps = new { type = "array", items = new { type = "string" } },
            recommended_keywords = new { type = "array", items = new { type = "string" } },
            suggestions = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    properties = new
                    {
                        section = new { type = "string" },
                        priority = new { type = "string", @enum = new[] { "high", "medium", "low" } },
                        current_excerpt = new { type = "string" },
                        suggested_text = new { type = "string" },
                        rationale = new { type = "string" },
                    },
                    required = new[] { "section", "priority", "current_excerpt", "suggested_text", "rationale" },
                },
            },
        },
        required = new[] { "overall_score", "executive_summary", "strengths", "critical_gaps", "recommended_keywords", "suggestions" },
    };

    private static object JobPitchSchema() => new
    {
        type = "object",
        properties = new
        {
            job_title = new { type = "string" },
            company = new { type = "string" },
            resume_highlights = new { type = "array", items = new { type = "string" } },
            recruiter_message = new { type = "string" },
            cover_note = new { type = "string" },
            keywords_to_emphasize = new { type = "array", items = new { type = "string" } },
        },
        required = new[] { "job_title", "company", "resume_highlights", "recruiter_message", "cover_note", "keywords_to_emphasize" },
    };
}
