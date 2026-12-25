using Cronos;
using LinkedCareerAgent.Config;
using LinkedCareerAgent.Engine;
using Spectre.Console;

namespace LinkedCareerAgent.Scheduler;

public static class CronScheduler
{
    public static async Task RunForeverAsync(RuntimeConfig config, bool runImmediately = false, CancellationToken ct = default)
    {
        var engine = new CareerAgentEngine(config);
        var sched = config.Preferences.Scheduler;

        if (runImmediately)
            await RunCycleAsync(engine, ct);

        var cron = CronExpression.Parse(sched.Cron, CronFormat.Standard);
        var tz = ResolveTimeZone(sched.Timezone);

        AnsiConsole.MarkupLine(
            $"[bold green]Agendador ativo![/] Cron: [cyan]{Markup.Escape(sched.Cron)}[/] " +
            $"({Markup.Escape(sched.Timezone)}). Pressione Ctrl+C para encerrar.");

        while (!ct.IsCancellationRequested)
        {
            var next = cron.GetNextOccurrence(DateTimeOffset.UtcNow, tz);
            if (!next.HasValue)
                break;

            var delay = next.Value - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero)
            {
                AnsiConsole.MarkupLine($"[dim]Próxima execução: {next.Value.ToOffset(tz.BaseUtcOffset):yyyy-MM-dd HH:mm:ss zzz}[/]");
                try
                {
                    await Task.Delay(delay, ct);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }

            if (!ct.IsCancellationRequested)
                await RunCycleAsync(engine, ct);
        }

        AnsiConsole.MarkupLine("\n[yellow]Agendador encerrado.[/]");
    }

    private static async Task RunCycleAsync(CareerAgentEngine engine, CancellationToken ct)
    {
        AnsiConsole.MarkupLine("[cyan]Executando ciclo autônomo de busca e avaliação de vagas...[/]");
        var summary = await engine.DiscoverAndScoreJobsAsync(ct: ct);
        AnsiConsole.MarkupLine(
            $"[green]Ciclo concluído:[/] {summary.Fetched} coletadas, {summary.NewJobs} novas, " +
            $"{summary.Scored} avaliadas. Relatório: {Markup.Escape(summary.ReportPath)}");
    }

    private static TimeZoneInfo ResolveTimeZone(string tzId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(tzId);
        }
        catch
        {
            return TimeZoneInfo.Local;
        }
    }
}
