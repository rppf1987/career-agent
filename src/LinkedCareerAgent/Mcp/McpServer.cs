using System.Text.Json;
using System.Text.Json.Nodes;
using LinkedCareerAgent.Config;
using LinkedCareerAgent.Engine;

namespace LinkedCareerAgent.Mcp;

/// <summary>
/// Stdio MCP (Model Context Protocol) JSON-RPC 2.0 server exposing the 9 career-agent tools
/// and 2 resources with full parity against the Python implementation.
/// </summary>
public class McpStdioServer
{
    private readonly Func<CareerAgentEngine> _engineFactory;

    public McpStdioServer(Func<CareerAgentEngine>? engineFactory = null)
    {
        _engineFactory = engineFactory ?? (() => new CareerAgentEngine(new RuntimeConfig()));
    }

    public static object[] GetToolDefinitions() =>
    [
        Tool("get_profile_summary", "Retorna o resumo do último perfil LinkedIn importado no banco local.", new { type = "object", properties = new { } }),
        Tool("import_profile_file", "Importa um arquivo de perfil do LinkedIn (.pdf exportado do LinkedIn ou .md/.txt).", new
        {
            type = "object",
            properties = new { file_path = new { type = "string" } },
            required = new[] { "file_path" },
        }),
        Tool("audit_linkedin_profile", "Executa uma auditoria completa de SEO/ATS no perfil e gera sugestões prontas + relatório Markdown.", new { type = "object", properties = new { } }),
        Tool("list_profile_suggestions", "Lista as sugestões de melhoria de perfil armazenadas no banco SQLite.", new
        {
            type = "object",
            properties = new { status = new { type = "string", @enum = new[] { "pending", "approved", "applied", "rejected", "all" }, @default = "pending" } },
        }),
        Tool("update_profile_suggestion_status", "Atualiza o status de uma sugestão de melhoria de perfil após sua revisão.", new
        {
            type = "object",
            properties = new
            {
                suggestion_id = new { type = "integer" },
                status = new { type = "string", @enum = new[] { "pending", "approved", "applied", "rejected" } },
            },
            required = new[] { "suggestion_id", "status" },
        }),
        Tool("search_jobs_now", "Busca novas vagas em APIs públicas seguras, avalia aderência com Gemini/Claude e gera relatório Markdown.", new
        {
            type = "object",
            properties = new
            {
                queries = new { type = "array", items = new { type = "string" } },
                max_to_score = new { type = "integer", @default = 25 },
            },
        }),
        Tool("list_top_jobs", "Lista as melhores vagas salvas no SQLite ordenadas por score de aderência.", new
        {
            type = "object",
            properties = new
            {
                min_score = new { type = "integer", @default = 0 },
                status = new { type = "string", @enum = new[] { "new", "saved", "applied", "ignored", "all" }, @default = "all" },
                limit = new { type = "integer", @default = 20 },
            },
        }),
        Tool("update_job_status", "Atualiza o status de uma vaga (new, saved, applied, ignored).", new
        {
            type = "object",
            properties = new
            {
                job_id = new { type = "integer" },
                status = new { type = "string", @enum = new[] { "new", "saved", "applied", "ignored" } },
            },
            required = new[] { "job_id", "status" },
        }),
        Tool("tailor_pitch_for_job", "Gera bullets de currículo, mensagem para recrutador e nota de apresentação sob medida para uma vaga.", new
        {
            type = "object",
            properties = new { job_id = new { type = "integer" } },
            required = new[] { "job_id" },
        }),
    ];

    public static object[] GetResourceDefinitions() =>
    [
        new
        {
            uri = "career://profile/latest",
            name = "Latest Profile",
            description = "Retorna o texto completo do perfil mais recente.",
            mimeType = "text/markdown",
        },
        new
        {
            uri = "career://reports/latest",
            name = "Latest Jobs Report",
            description = "Retorna o relatório Markdown de vagas mais recente.",
            mimeType = "text/markdown",
        },
    ];

    public async Task RunAsync(CancellationToken ct = default)
    {
        using var reader = new StreamReader(Console.OpenStandardInput());
        await using var writer = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
                break;
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var response = await HandleMessageAsync(line, ct);
            if (response is not null)
                await writer.WriteLineAsync(response);
        }
    }

    public async Task<string?> HandleMessageAsync(string rawJson, CancellationToken ct = default)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(rawJson);
        }
        catch (Exception ex)
        {
            return ErrorResponse(null, -32700, $"Parse error: {ex.Message}");
        }

        if (root is not JsonObject req)
            return ErrorResponse(null, -32600, "Invalid Request");

        var idNode = req["id"]?.DeepClone();
        var method = req["method"]?.GetValue<string>() ?? string.Empty;
        var @params = req["params"] as JsonObject;

        // Notifications have no id
        if (idNode is null && method.StartsWith("notifications/", StringComparison.Ordinal))
            return null;

        try
        {
            object result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new
                    {
                        tools = new { },
                        resources = new { },
                    },
                    serverInfo = new
                    {
                        name = "linked-career-agent-net10",
                        version = "0.1.0",
                    },
                    instructions =
                        "Servidor MCP pessoal de carreira e LinkedIn (.NET 10). Use estas tools para importar o perfil " +
                        "(PDF/Markdown), auditar e gerar melhorias de perfil com Gemini/Claude, buscar vagas em fontes " +
                        "públicas seguras, listar melhores vagas e preparar pitches sob medida.",
                },
                "ping" => new { },
                "tools/list" => new { tools = GetToolDefinitions() },
                "tools/call" => await CallToolAsync(@params, ct),
                "resources/list" => new { resources = GetResourceDefinitions() },
                "resources/read" => ReadResource(@params),
                _ => throw new InvalidOperationException($"Method not found: {method}"),
            };

            return JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = idNode,
                result,
            });
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Method not found:", StringComparison.Ordinal))
        {
            return ErrorResponse(idNode, -32601, ex.Message);
        }
        catch (Exception ex)
        {
            if (method == "tools/call")
            {
                return JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = idNode,
                    result = new
                    {
                        isError = true,
                        content = new[] { new { type = "text", text = $"Erro: {ex.Message}" } },
                    },
                });
            }
            return ErrorResponse(idNode, -32603, ex.Message);
        }
    }

    private async Task<object> CallToolAsync(JsonObject? @params, CancellationToken ct)
    {
        var name = @params?["name"]?.GetValue<string>() ?? throw new ArgumentException("Tool name is required.");
        var args = @params?["arguments"] as JsonObject ?? new JsonObject();
        var engine = _engineFactory();

        string jsonText;
        switch (name)
        {
            case "get_profile_summary":
            {
                var profile = engine.EnsureProfile();
                jsonText = profile is null
                    ? JsonSerializer.Serialize(new
                    {
                        status = "missing",
                        message = "Nenhum perfil importado. Use import_profile_file com o PDF exportado do LinkedIn ou um arquivo Markdown.",
                    })
                    : JsonSerializer.Serialize(new
                    {
                        id = profile.Id,
                        source_type = profile.SourceType,
                        source_path = profile.SourcePath,
                        headline = profile.Headline,
                        extracted_skills = profile.ExtractedSkills,
                        created_at = profile.CreatedAt,
                        preview = profile.RawText.Length > 1500 ? profile.RawText[..1500] : profile.RawText,
                    });
                break;
            }
            case "import_profile_file":
            {
                var filePath = args["file_path"]?.GetValue<string>() ?? throw new ArgumentException("file_path é obrigatório.");
                var expanded = filePath.StartsWith("~/")
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), filePath[2..])
                    : filePath;
                var snapshot = engine.ImportProfile(expanded);
                jsonText = JsonSerializer.Serialize(new
                {
                    status = "imported",
                    profile_id = snapshot.Id,
                    source_type = snapshot.SourceType,
                    headline = snapshot.Headline,
                    skills_count = snapshot.ExtractedSkills.Count,
                    extracted_skills = snapshot.ExtractedSkills,
                });
                break;
            }
            case "audit_linkedin_profile":
            {
                var (audit, reportPath) = await engine.AuditProfileAsync(ct);
                var node = JsonSerializer.SerializeToNode(audit)!.AsObject();
                node["report_path"] = reportPath;
                node["ai_enabled"] = engine.Analyzer.IsAiEnabled;
                node["ai_provider"] = engine.Analyzer.ProviderLabel;
                jsonText = node.ToJsonString();
                break;
            }
            case "list_profile_suggestions":
            {
                var status = args["status"]?.GetValue<string>() ?? "pending";
                var filterStatus = status == "all" ? null : status;
                jsonText = JsonSerializer.Serialize(engine.Db.ListSuggestions(filterStatus));
                break;
            }
            case "update_profile_suggestion_status":
            {
                var sugId = args["suggestion_id"]!.GetValue<long>();
                var status = args["status"]!.GetValue<string>();
                var updated = engine.Db.UpdateSuggestionStatus(sugId, status);
                jsonText = JsonSerializer.Serialize(new { updated, suggestion_id = sugId, status });
                break;
            }
            case "search_jobs_now":
            {
                List<string>? queries = null;
                if (args["queries"] is JsonArray qArr)
                    queries = qArr.Select(x => x?.GetValue<string>() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                var maxToScore = args["max_to_score"]?.GetValue<int>() ?? 25;
                var summary = await engine.DiscoverAndScoreJobsAsync(queries, maxToScore, ct);
                jsonText = JsonSerializer.Serialize(new
                {
                    fetched = summary.Fetched,
                    new_jobs = summary.NewJobs,
                    scored = summary.Scored,
                    report_path = summary.ReportPath,
                    ai_enabled = engine.Analyzer.IsAiEnabled,
                    ai_provider = engine.Analyzer.ProviderLabel,
                    errors = summary.Errors,
                    top_jobs = summary.TopJobs.Select(j => new
                    {
                        id = j.Id,
                        title = j.Title,
                        company = j.Company,
                        location = j.Location,
                        remote = j.Remote,
                        match_score = j.MatchScore,
                        recommended_action = j.RecommendedAction,
                        url = j.Url,
                        status = j.Status,
                    }),
                });
                break;
            }
            case "list_top_jobs":
            {
                var minScore = args["min_score"]?.GetValue<int>() ?? 0;
                var status = args["status"]?.GetValue<string>() ?? "all";
                var limit = args["limit"]?.GetValue<int>() ?? 20;
                var filterStatus = status == "all" ? null : status;
                var jobs = engine.Db.ListJobs(minScore, filterStatus, limit);
                jsonText = JsonSerializer.Serialize(jobs.Select(j => new
                {
                    id = j.Id,
                    title = j.Title,
                    company = j.Company,
                    location = j.Location,
                    remote = j.Remote,
                    source = j.Source,
                    match_score = j.MatchScore,
                    recommended_action = j.RecommendedAction,
                    summary = j.EvaluationSummary,
                    matched_skills = j.MatchedSkills,
                    missing_skills = j.MissingSkills,
                    tailoring_tip = j.TailoringTip,
                    status = j.Status,
                    url = j.Url,
                }));
                break;
            }
            case "update_job_status":
            {
                var jobId = args["job_id"]!.GetValue<long>();
                var status = args["status"]!.GetValue<string>();
                var updated = engine.Db.UpdateJobStatus(jobId, status);
                jsonText = JsonSerializer.Serialize(new { updated, job_id = jobId, status });
                break;
            }
            case "tailor_pitch_for_job":
            {
                var jobId = args["job_id"]!.GetValue<long>();
                var pitch = await engine.TailorPitchAsync(jobId, ct);
                jsonText = JsonSerializer.Serialize(pitch);
                break;
            }
            default:
                throw new ArgumentException($"Tool desconhecida: {name}");
        }

        return new
        {
            content = new[] { new { type = "text", text = jsonText } },
        };
    }

    private object ReadResource(JsonObject? @params)
    {
        var uri = @params?["uri"]?.GetValue<string>() ?? throw new ArgumentException("uri is required.");
        var engine = _engineFactory();
        string text = uri switch
        {
            "career://profile/latest" => engine.EnsureProfile()?.RawText ?? "Nenhum perfil importado ainda.",
            "career://reports/latest" => ReadLatestReport(engine.Config.ReportsDir),
            _ => throw new ArgumentException($"Resource desconhecido: {uri}"),
        };

        return new
        {
            contents = new[]
            {
                new { uri, mimeType = "text/markdown", text },
            },
        };
    }

    private static string ReadLatestReport(string reportsDir)
    {
        if (!Directory.Exists(reportsDir))
            return "Nenhum relatório de vagas gerado ainda.";
        var latest = Directory.GetFiles(reportsDir, "*_jobs_report.md")
            .OrderByDescending(f => f)
            .FirstOrDefault();
        return latest is null ? "Nenhum relatório de vagas gerado ainda." : File.ReadAllText(latest);
    }

    private static object Tool(string name, string description, object inputSchema) =>
        new { name, description, inputSchema };

    private static string ErrorResponse(JsonNode? id, int code, string message) =>
        JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id,
            error = new { code, message },
        });
}
