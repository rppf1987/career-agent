using System.CommandLine;
using LinkedCareerAgent.Browser;
using LinkedCareerAgent.Config;
using LinkedCareerAgent.Engine;
using LinkedCareerAgent.Mcp;
using LinkedCareerAgent.Models;
using LinkedCareerAgent.Scheduler;
using Spectre.Console;

var root = new RootCommand("Agente híbrido de carreira e LinkedIn em C# .NET 10 (MCP próprio + busca segura + Gemini/Claude + revisão assistida).");

// --- init ---
var initCmd = new Command("init", "Inicializa arquivos locais (.env, config/preferences.yaml e data/profile.md).");
initCmd.SetHandler(() =>
{
    var baseDir = Directory.GetCurrentDirectory();
    var copies = new[]
    {
        (Path.Combine(baseDir, ".env.example"), Path.Combine(baseDir, ".env")),
        (Path.Combine(baseDir, "config", "preferences.example.yaml"), Path.Combine(baseDir, "config", "preferences.yaml")),
        (Path.Combine(baseDir, "data", "sample_profile.md"), Path.Combine(baseDir, "data", "profile.md")),
    };

    foreach (var (src, dst) in copies)
    {
        if (!File.Exists(src)) continue;
        if (File.Exists(dst))
        {
            AnsiConsole.MarkupLine($"[dim]Já existe:[/] {Markup.Escape(dst)}");
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst);
            AnsiConsole.MarkupLine($"[green]Criado:[/] {Markup.Escape(dst)}");
        }
    }

    Directory.CreateDirectory(Path.Combine(baseDir, "reports"));
    AnsiConsole.MarkupLine(
        "\n[bold]Próximos passos:[/]\n" +
        "1. Configure `GEMINI_API_KEY` ou `ANTHROPIC_API_KEY` em `.env`.\n" +
        "2. Ajuste seus cargos e skills em `config/preferences.yaml`.\n" +
        "3. Exporte seu perfil do LinkedIn em PDF e rode:\n" +
        "   [cyan]career-agent import-profile caminho/para/Profile.pdf[/]");
});
root.AddCommand(initCmd);

// --- import-profile ---
var profileFileArg = new Argument<string>("file-path", "Caminho para PDF do LinkedIn ou arquivo Markdown.");
var importCmd = new Command("import-profile", "Importa seu perfil do LinkedIn (PDF ou Markdown) para o banco SQLite.") { profileFileArg };
importCmd.SetHandler((string filePath) =>
{
    var engine = new CareerAgentEngine(new RuntimeConfig());
    var expanded = filePath.StartsWith("~/")
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), filePath[2..])
        : filePath;
    var snapshot = engine.ImportProfile(expanded);

    AnsiConsole.Write(new Panel(
        $"ID do snapshot: {snapshot.Id}\n" +
        $"Tipo: {Markup.Escape(snapshot.SourceType)}\n" +
        $"Headline detectada: {Markup.Escape(string.IsNullOrEmpty(snapshot.Headline) ? "(não detectada)" : snapshot.Headline)}\n" +
        $"Skills extraídas ({snapshot.ExtractedSkills.Count}): {Markup.Escape(string.Join(", ", snapshot.ExtractedSkills.Take(15)))}")
    {
        Header = new PanelHeader("Perfil Importado"),
        BorderStyle = new Style(Color.Green),
    });
}, profileFileArg);
root.AddCommand(importCmd);

// --- audit-profile ---
var auditCmd = new Command("audit-profile", "Audita seu perfil com IA (Gemini ou Claude), salva sugestões pendentes e gera relatório Markdown.");
auditCmd.SetHandler(async () =>
{
    var engine = new CareerAgentEngine(new RuntimeConfig());
    var (audit, reportPath) = await engine.AuditProfileAsync();
    AnsiConsole.Write(new Panel(
        $"[bold]Score geral:[/] {audit.OverallScore}/100\n" +
        $"[bold]Motor:[/] {Markup.Escape(engine.Analyzer.ProviderLabel)}\n\n" +
        $"{Markup.Escape(audit.ExecutiveSummary)}\n\n" +
        $"[bold]Relatório salvo em:[/] {Markup.Escape(reportPath)}\n" +
        $"[bold]Sugestões pendentes geradas:[/] {audit.Suggestions.Count}")
    {
        Header = new PanelHeader("Auditoria de Perfil Concluída"),
        BorderStyle = new Style(Color.Cyan1),
    });
    AnsiConsole.MarkupLine("Para aplicar com auxílio visual no navegador, rode: [cyan]career-agent review-profile[/]");
});
root.AddCommand(auditCmd);

// --- search-jobs ---
var queryOpt = new Option<string[]>(["--query", "-q"], "Termo de busca (pode repetir a flag).") { AllowMultipleArgumentsPerToken = true };
var maxScoreOpt = new Option<int>("--max-to-score", () => 30, "Máximo de vagas novas avaliadas nesta rodada.");
var searchCmd = new Command("search-jobs", "Busca vagas em APIs públicas seguras, pontua aderência e gera relatório Markdown.") { queryOpt, maxScoreOpt };
searchCmd.SetHandler(async (string[] queries, int maxToScore) =>
{
    var engine = new CareerAgentEngine(new RuntimeConfig());
    var qList = queries.Length > 0 ? queries.ToList() : null;
    var summary = await engine.DiscoverAndScoreJobsAsync(qList, maxToScore);

    AnsiConsole.MarkupLine(
        $"[bold green]Busca concluída![/] Coletadas: {summary.Fetched} | Novas: {summary.NewJobs} | Avaliadas: {summary.Scored}\n" +
        $"Motor: [cyan]{Markup.Escape(engine.Analyzer.ProviderLabel)}[/]\n" +
        $"Relatório Markdown: [cyan]{Markup.Escape(summary.ReportPath)}[/]");
    if (summary.Errors.Count > 0)
        AnsiConsole.MarkupLine($"[yellow]Avisos de fonte ({summary.Errors.Count}):[/] {Markup.Escape(summary.Errors[0])}");

    RenderJobsTable(summary.TopJobs.Take(10).ToList());
}, queryOpt, maxScoreOpt);
root.AddCommand(searchCmd);

// --- jobs ---
var minScoreOpt = new Option<int>("--min-score", () => 0, "Pontuação mínima.");
var statusOpt = new Option<string?>("--status", () => null, "Filtrar por status: new, saved, applied, ignored.");
var limitOpt = new Option<int>("--limit", () => 20, "Limite de linhas.");
var jobsCmd = new Command("jobs", "Lista vagas salvas no banco local ordenadas por score.") { minScoreOpt, statusOpt, limitOpt };
jobsCmd.SetHandler((int minScore, string? status, int limit) =>
{
    var engine = new CareerAgentEngine(new RuntimeConfig());
    RenderJobsTable(engine.Db.ListJobs(minScore, status, limit));
}, minScoreOpt, statusOpt, limitOpt);
root.AddCommand(jobsCmd);

// --- pitch ---
var jobIdArg = new Argument<long>("job-id", "ID da vaga no banco local.");
var pitchCmd = new Command("pitch", "Gera highlights de CV, mensagem para recrutador e nota de apresentação para uma vaga.") { jobIdArg };
pitchCmd.SetHandler(async (long jobId) =>
{
    var engine = new CareerAgentEngine(new RuntimeConfig());
    var result = await engine.TailorPitchAsync(jobId);
    var highlights = string.Join("\n", result.ResumeHighlights.Select(h => $"• {Markup.Escape(h)}"));
    AnsiConsole.Write(new Panel(
        $"[bold cyan]Destaques sugeridos:[/]\n{highlights}\n\n" +
        $"[bold cyan]Mensagem para recrutador (LinkedIn):[/]\n{Markup.Escape(result.RecruiterMessage)}\n\n" +
        $"[bold cyan]Nota de apresentação:[/]\n{Markup.Escape(result.CoverNote)}\n\n" +
        $"[bold cyan]Palavras-chave:[/] {Markup.Escape(string.Join(", ", result.KeywordsToEmphasize))}")
    {
        Header = new PanelHeader($"Pitch — {Markup.Escape(result.JobTitle)} @ {Markup.Escape(result.Company)}"),
        BorderStyle = new Style(Color.Green),
    });
}, jobIdArg);
root.AddCommand(pitchCmd);

// --- sync-profile ---
var langOpt = new Option<string>(["--lang", "-l"], () => "pt", "Idioma: pt (data/profile.md) ou en (data/profile_en.md).");
var cdpOpt = new Option<string?>("--cdp", () => null, "URL CDP de um navegador Chromium já aberto.");
var browserOpt = new Option<string?>("--browser", () => null, "Caminho do executável do Vivaldi/Chromium.");
var clipOnlyOpt = new Option<bool>("--clipboard-only", () => false, "Abre no Vivaldi padrão sem CDP e copia cada seção para o clipboard.");
var syncCmd = new Command("sync-profile", "Abre o LinkedIn e guia o preenchimento de data/profile.md ou data/profile_en.md.")
{
    langOpt, cdpOpt, browserOpt, clipOnlyOpt
};
syncCmd.SetHandler(async (string lang, string? cdp, string? browser, bool clipOnly) =>
{
    var engine = new CareerAgentEngine(new RuntimeConfig());
    var filename = lang.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "data/profile_en.md" : "data/profile.md";
    var target = engine.Config.ResolvePath(filename);
    var processed = await BrowserAssistant.RunAssistedProfileSyncAsync(engine.Config, target, cdp, browser, clipOnly);
    AnsiConsole.MarkupLine($"[green]Sincronização assistida concluída:[/] {processed} seções processadas.");
}, langOpt, cdpOpt, browserOpt, clipOnlyOpt);
root.AddCommand(syncCmd);

// --- review-profile ---
var revCdpOpt = new Option<string?>("--cdp", () => null, "URL CDP de um navegador Chromium já aberto.");
var revBrowserOpt = new Option<string?>("--browser", () => null, "Caminho do executável do Vivaldi/Chromium.");
var reviewProfileCmd = new Command("review-profile", "Abre navegador visível (human-in-the-loop) para revisar sugestões da auditoria.")
{
    revCdpOpt, revBrowserOpt
};
reviewProfileCmd.SetHandler(async (string? cdp, string? browser) =>
{
    var engine = new CareerAgentEngine(new RuntimeConfig());
    var pending = engine.Db.ListSuggestions("pending");
    var (applied, rejected, skipped) = await BrowserAssistant.RunAssistedProfileReviewAsync(engine.Config, engine.Db, pending, cdp, browser);
    AnsiConsole.MarkupLine($"[green]Sessão encerrada:[/] applied={applied}, rejected={rejected}, skipped={skipped}");
}, revCdpOpt, revBrowserOpt);
root.AddCommand(reviewProfileCmd);

// --- review-job ---
var revJobIdArg = new Argument<long>("job-id", "ID da vaga para abrir no navegador assistido.");
var noPitchOpt = new Option<bool>("--no-pitch", () => false, "Não gerar pitch antes de abrir.");
var revJobCdpOpt = new Option<string?>("--cdp", () => null, "URL CDP de um navegador Chromium já aberto.");
var revJobBrowserOpt = new Option<string?>("--browser", () => null, "Caminho do executável do Vivaldi/Chromium.");
var reviewJobCmd = new Command("review-job", "Abre uma vaga específica no navegador visível com pitch pronto para candidatura manual.")
{
    revJobIdArg, noPitchOpt, revJobCdpOpt, revJobBrowserOpt
};
reviewJobCmd.SetHandler(async (long jobId, bool noPitch, string? cdp, string? browser) =>
{
    var engine = new CareerAgentEngine(new RuntimeConfig());
    var job = engine.Db.GetJob(jobId);
    if (job is null)
    {
        AnsiConsole.MarkupLine($"[red]Vaga #{jobId} não encontrada.[/]");
        Environment.ExitCode = 1;
        return;
    }
    var generatedPitch = !noPitch && engine.EnsureProfile() is not null
        ? await engine.TailorPitchAsync(jobId)
        : null;
    var newStatus = await BrowserAssistant.RunAssistedJobReviewAsync(engine.Config, engine.Db, job, generatedPitch, cdp, browser);
    AnsiConsole.MarkupLine($"Vaga #{jobId} marcada como [bold]{Markup.Escape(newStatus)}[/].");
}, revJobIdArg, noPitchOpt, revJobCdpOpt, revJobBrowserOpt);
root.AddCommand(reviewJobCmd);

// --- schedule ---
var noRunNowOpt = new Option<bool>("--no-run-now", () => false, "Não executar uma busca imediata antes de aguardar o cron.");
var scheduleCmd = new Command("schedule", "Inicia o agendador autônomo local conforme `config/preferences.yaml`.") { noRunNowOpt };
scheduleCmd.SetHandler(async (bool noRunNow) =>
{
    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
    await CronScheduler.RunForeverAsync(new RuntimeConfig(), runImmediately: !noRunNow, cts.Token);
}, noRunNowOpt);
root.AddCommand(scheduleCmd);

// --- mcp ---
var mcpCmd = new Command("mcp", "Inicia o servidor MCP próprio (transporte stdio JSON-RPC 2.0).");
mcpCmd.SetHandler(async () =>
{
    var server = new McpStdioServer();
    await server.RunAsync();
});
root.AddCommand(mcpCmd);

return await root.InvokeAsync(args);

static void RenderJobsTable(List<StoredJob> items)
{
    var table = new Table().Title("Top Vagas");
    table.AddColumn(new TableColumn("ID").RightAligned());
    table.AddColumn(new TableColumn("Score").RightAligned());
    table.AddColumn("Ação");
    table.AddColumn("Vaga");
    table.AddColumn("Empresa");
    table.AddColumn("Fonte");
    table.AddColumn("Status");

    foreach (var j in items)
    {
        var scoreStr = (j.MatchScore ?? 0) >= 75
            ? $"[bold green]{j.MatchScore}[/]"
            : (j.MatchScore?.ToString() ?? "-");
        var title = j.Title.Length > 48 ? j.Title[..48] : j.Title;
        var company = j.Company.Length > 24 ? j.Company[..24] : j.Company;

        table.AddRow(
            j.Id?.ToString() ?? "-",
            scoreStr,
            Markup.Escape(j.RecommendedAction ?? "-"),
            Markup.Escape(title),
            Markup.Escape(company),
            Markup.Escape(j.Source),
            Markup.Escape(j.Status));
    }

    AnsiConsole.Write(table);
}
