using System.Diagnostics;
using LinkedCareerAgent.Config;
using LinkedCareerAgent.Models;
using LinkedCareerAgent.Profile;
using LinkedCareerAgent.Storage;
using Microsoft.Playwright;
using Spectre.Console;

namespace LinkedCareerAgent.Browser;

public static class BrowserAssistant
{
    private static readonly string[] VivaldiCandidates =
    [
        "/usr/bin/vivaldi",
        "/usr/bin/vivaldi-stable",
        "/opt/vivaldi/vivaldi",
        "/snap/bin/vivaldi",
        "/snap/bin/vivaldi.vivaldi-stable",
        "/var/lib/flatpak/exports/bin/com.vivaldi.Vivaldi",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/flatpak/exports/bin/com.vivaldi.Vivaldi"),
    ];

    public static string? DetectBrowserExecutable(string? configuredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var expanded = ExpandTilde(configuredPath);
            if (File.Exists(expanded))
                return expanded;
        }

        foreach (var bin in new[] { "vivaldi", "vivaldi-stable", "google-chrome", "chromium", "chromium-browser" })
        {
            var found = FindInPath(bin);
            if (found is not null)
                return found;
        }

        return VivaldiCandidates.FirstOrDefault(File.Exists);
    }

    public static bool CopyToClipboard(string text)
    {
        var tools = new (string Cmd, string Args)[]
        {
            ("wl-copy", ""),
            ("xclip", "-selection clipboard"),
            ("xsel", "--clipboard --input"),
        };

        foreach (var (cmd, args) in tools)
        {
            if (FindInPath(cmd) is null)
                continue;

            try
            {
                var psi = new ProcessStartInfo(cmd, args)
                {
                    RedirectStandardInput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var proc = Process.Start(psi);
                if (proc is null) continue;
                proc.StandardInput.Write(text);
                proc.StandardInput.Close();
                if (proc.WaitForExit(3000) && proc.ExitCode == 0)
                    return true;
            }
            catch
            {
                continue;
            }
        }
        return false;
    }

    public static void OpenInDefaultBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false });
        }
        catch
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    private static async Task<T> WithAssistedPageAsync<T>(
        RuntimeConfig config,
        Func<IPage, Task<T>> action,
        string? cdpUrl = null,
        string? executablePath = null)
    {
        var effectiveCdp = (cdpUrl ?? config.Env.BrowserCdpUrl ?? string.Empty).Trim();
        var effectiveExe = DetectBrowserExecutable(executablePath ?? config.Env.BrowserExecutablePath);

        using var playwright = await Playwright.CreateAsync();

        if (!string.IsNullOrEmpty(effectiveCdp))
        {
            AnsiConsole.MarkupLine($"[cyan]Conectando ao navegador via CDP em {Markup.Escape(effectiveCdp)}...[/]");
            IBrowser browser;
            try
            {
                browser = await playwright.Chromium.ConnectOverCDPAsync(effectiveCdp, new BrowserTypeConnectOverCDPOptions
                {
                    Timeout = 15000,
                });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Falha ao conectar via CDP em {effectiveCdp} ({ex.Message}).\n" +
                    "No Vivaldi, a UI interna em HTML/React costuma travar o handshake CDP do Playwright.\n" +
                    "Use uma das duas alternativas:\n" +
                    "  1) Direto no seu Vivaldi já logado (clipboard automático): `career-agent sync-profile --lang pt --clipboard-only`\n" +
                    "  2) Com preenchimento automático via Playwright: limpe BROWSER_CDP_URL no .env e instale o Chromium.");
            }

            try
            {
                var context = browser.Contexts.Count > 0 ? browser.Contexts[0] : await browser.NewContextAsync();
                var page = await context.NewPageAsync();
                return await action(page);
            }
            finally
            {
                await browser.CloseAsync();
            }
        }

        var userDataDir = config.BrowserProfileDir;
        Directory.CreateDirectory(userDataDir);

        var options = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = false,
            ViewportSize = new ViewportSize { Width = 1360, Height = 900 },
        };

        if (effectiveExe is not null)
        {
            AnsiConsole.MarkupLine($"[cyan]Abrindo navegador detectado:[/] {Markup.Escape(effectiveExe)}");
            options.ExecutablePath = effectiveExe;
        }
        else
        {
            AnsiConsole.MarkupLine("[cyan]Abrindo Chromium do Playwright (Vivaldi não encontrado no PATH)...[/]");
        }

        await using var contextObj = await playwright.Chromium.LaunchPersistentContextAsync(userDataDir, options);
        var activePage = contextObj.Pages.Count > 0 ? contextObj.Pages[0] : await contextObj.NewPageAsync();
        return await action(activePage);
    }

    private static async Task<(bool Ok, string Message)> TryAutofillLinkedInFieldAsync(IPage page, string section, string text)
    {
        var sec = section.ToLowerInvariant();
        string[] selectors = sec switch
        {
            "headline" =>
            [
                "input[id*='headline']",
                "textarea[id*='headline']",
                "input[name*='headline']",
                "textarea[name*='headline']",
                "div[role='dialog'] input[id*='single-line-text']",
            ],
            "about" or "sobre" =>
            [
                "div[role='dialog'] textarea",
                "textarea[id*='summary']",
                "textarea[name*='summary']",
            ],
            _ => [],
        };

        if (selectors.Length == 0)
            return (false, "Preenchimento automático só é aplicado em modais abertos de Headline e Sobre/About (para segurança).");

        foreach (var sel in selectors)
        {
            try
            {
                var locator = page.Locator(sel).First;
                if (await locator.IsVisibleAsync(new LocatorIsVisibleOptions { Timeout = 1500 }))
                {
                    await locator.ClickAsync();
                    await locator.FillAsync(text);
                    return (true, $"Campo preenchido via seletor `{sel}` — revise na tela e clique em Salvar manualmente.");
                }
            }
            catch
            {
                continue;
            }
        }

        return (false, "Modal/campo não detectado aberto na tela. Abra o lápis de edição no LinkedIn e tente novamente (ou cole com Ctrl+V).");
    }

    public static async Task<int> RunAssistedProfileSyncAsync(
        RuntimeConfig config,
        string profilePath,
        string? cdpUrl = null,
        string? executablePath = null,
        bool clipboardOnly = false)
    {
        var sections = ProfileParser.ParseProfileMarkdownSections(profilePath);
        if (sections.Count == 0)
        {
            AnsiConsole.MarkupLine($"[red]Nenhuma seção encontrada em {Markup.Escape(profilePath)}[/]");
            return 0;
        }

        var profileUrl = config.Preferences.Profile.LinkedinProfileUrl;
        if (string.IsNullOrWhiteSpace(profileUrl) || profileUrl.Contains("seu-usuario"))
            profileUrl = "https://www.linkedin.com/in/me/";

        if (clipboardOnly)
        {
            AnsiConsole.Write(new Panel(
                $"Sincronização Assistida — Modo Vivaldi / Navegador Padrão ({Path.GetFileName(profilePath)})\n" +
                "• Abre seu perfil direto no seu navegador já logado (sem CDP).\n" +
                "• Cada seção é copiada automaticamente para o clipboard — basta colar com Ctrl+V e clicar em Salvar.")
            {
                Header = new PanelHeader("LinkedIn Assistido — Clipboard Automático"),
                BorderStyle = new Style(Color.Cyan1),
            });

            OpenInDefaultBrowser(profileUrl);
            AnsiConsole.MarkupLine($"\nAbrindo no navegador padrão: {Markup.Escape(profileUrl)}");
            AnsiConsole.Ask<string>("Pressione ENTER quando estiver vendo seu perfil no Vivaldi", "ok");

            var processed = 0;
            foreach (var (secName, secText) in sections)
            {
                var copied = CopyToClipboard(secText);
                var note = copied ? "[green]Copiado para o clipboard (Ctrl+V pronto!)[/]" : "[yellow]Instale xclip/wl-copy ou copie o texto abaixo[/]";
                AnsiConsole.Write(new Panel($"{note}\n\n{Markup.Escape(secText)}")
                {
                    Header = new PanelHeader($"Seção: {Markup.Escape(secName)}"),
                    BorderStyle = new Style(Color.Green),
                });

                var action = AnsiConsole.Prompt(
                    new TextPrompt<string>("Cole com Ctrl+V e salve no LinkedIn -> [[n]] próxima seção, [[q]] sair")
                        .AddChoice("n").AddChoice("q").DefaultValue("n"));
                if (action == "q")
                    break;
                processed++;
            }
            return processed;
        }

        AnsiConsole.Write(new Panel(
            $"Sincronização Assistida ({Path.GetFileName(profilePath)})\n" +
            "• O navegador abrirá de forma VISÍVEL no seu LinkedIn.\n" +
            "• Cada bloco é copiado automaticamente para o clipboard (Ctrl+V).\n" +
            "• Em Headline e Sobre/About, abra o lápis de edição no LinkedIn e digite `f` para preencher o campo automaticamente.\n" +
            "• O agente NUNCA clica em Salvar sozinho.")
        {
            Header = new PanelHeader("LinkedIn Assistido — Vivaldi / Chromium"),
            BorderStyle = new Style(Color.Cyan1),
        });

        return await WithAssistedPageAsync(config, async page =>
        {
            await page.GotoAsync(profileUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
            AnsiConsole.MarkupLine($"\nNavegador aberto em: {Markup.Escape(profileUrl)}");
            AnsiConsole.Ask<string>("Pressione ENTER quando estiver logado e vendo seu perfil do LinkedIn", "ok");

            var processed = 0;
            foreach (var (secName, secText) in sections)
            {
                var copied = CopyToClipboard(secText);
                var note = copied ? "[green]Copiado para o clipboard (Ctrl+V pronto!)[/]" : "[yellow]Copie o texto abaixo manualmente[/]";
                AnsiConsole.Write(new Panel($"{note}\n\n{Markup.Escape(secText)}")
                {
                    Header = new PanelHeader($"Seção: {Markup.Escape(secName)}"),
                    BorderStyle = new Style(Color.Green),
                });

                var canAutofill = secName.Equals("headline", StringComparison.OrdinalIgnoreCase)
                                  || secName.Equals("sobre", StringComparison.OrdinalIgnoreCase)
                                  || secName.Equals("about", StringComparison.OrdinalIgnoreCase);

                while (true)
                {
                    var prompt = new TextPrompt<string>(canAutofill
                        ? "Abra o modal de edição -> [[f]] preencher campo, [[n]] próxima seção, [[q]] sair"
                        : "Cole com Ctrl+V e salve -> [[n]] próxima seção, [[q]] sair")
                        .AddChoice("n").AddChoice("q").DefaultValue("n");
                    if (canAutofill) prompt.AddChoice("f");

                    var action = AnsiConsole.Prompt(prompt);
                    if (action == "f")
                    {
                        var (ok, msg) = await TryAutofillLinkedInFieldAsync(page, secName, secText);
                        AnsiConsole.MarkupLine($"[{(ok ? "green" : "yellow")}]{Markup.Escape(msg)}[/]");
                    }
                    else if (action == "q")
                    {
                        return processed;
                    }
                    else
                    {
                        processed++;
                        break;
                    }
                }
            }
            return processed;
        }, cdpUrl, executablePath);
    }

    public static async Task<(int Applied, int Rejected, int Skipped)> RunAssistedProfileReviewAsync(
        RuntimeConfig config,
        CareerDatabase db,
        List<ProfileSuggestion> suggestions,
        string? cdpUrl = null,
        string? executablePath = null)
    {
        if (suggestions.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]Nenhuma sugestão pendente para revisar. Rode `career-agent audit-profile` primeiro.[/]");
            return (0, 0, 0);
        }

        var profileUrl = config.Preferences.Profile.LinkedinProfileUrl;
        if (string.IsNullOrWhiteSpace(profileUrl) || profileUrl.Contains("seu-usuario"))
            profileUrl = "https://www.linkedin.com/in/me/";

        return await WithAssistedPageAsync(config, async page =>
        {
            await page.GotoAsync(profileUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
            AnsiConsole.MarkupLine($"\nNavegador aberto em: {Markup.Escape(profileUrl)}");
            AnsiConsole.Ask<string>("Pressione ENTER quando estiver logado e vendo seu perfil do LinkedIn", "ok");

            int applied = 0, rejected = 0, skipped = 0;
            foreach (var sug in suggestions)
            {
                var copied = CopyToClipboard(sug.SuggestedText);
                var clipNote = copied ? "[green]Copiado para o clipboard (Ctrl+V)[/]" : "";
                AnsiConsole.Write(new Panel(
                    $"[bold]Seção:[/] {Markup.Escape(sug.Section)} | [bold]Prioridade:[/] {Markup.Escape(sug.Priority)} {clipNote}\n" +
                    $"[bold]Motivo:[/] {Markup.Escape(sug.Rationale)}\n\n" +
                    $"[bold cyan]Texto sugerido:[/]\n{Markup.Escape(sug.SuggestedText)}")
                {
                    Header = new PanelHeader($"Sugestão #{sug.Id}"),
                    BorderStyle = new Style(Color.Green),
                });

                var canAutofill = sug.Section.Equals("headline", StringComparison.OrdinalIgnoreCase)
                                  || sug.Section.Equals("about", StringComparison.OrdinalIgnoreCase)
                                  || sug.Section.Equals("sobre", StringComparison.OrdinalIgnoreCase);

                while (true)
                {
                    var prompt = new TextPrompt<string>(canAutofill
                        ? "[[f]] preencher no modal aberto, [[a]] aplicada, [[r]] rejeitada, [[p]] pular, [[q]] sair"
                        : "[[a]] aplicada, [[r]] rejeitada, [[p]] pular, [[q]] sair")
                        .AddChoice("a").AddChoice("r").AddChoice("p").AddChoice("q").DefaultValue("p");
                    if (canAutofill) prompt.AddChoice("f");

                    var choice = AnsiConsole.Prompt(prompt);
                    if (choice == "f")
                    {
                        var (ok, msg) = await TryAutofillLinkedInFieldAsync(page, sug.Section, sug.SuggestedText);
                        AnsiConsole.MarkupLine($"[{(ok ? "green" : "yellow")}]{Markup.Escape(msg)}[/]");
                        continue;
                    }
                    if (choice == "a")
                    {
                        if (sug.Id.HasValue) db.UpdateSuggestionStatus(sug.Id.Value, "applied");
                        applied++;
                    }
                    else if (choice == "r")
                    {
                        if (sug.Id.HasValue) db.UpdateSuggestionStatus(sug.Id.Value, "rejected");
                        rejected++;
                    }
                    else if (choice == "q")
                    {
                        return (applied, rejected, skipped);
                    }
                    else
                    {
                        skipped++;
                    }
                    break;
                }
            }
            return (applied, rejected, skipped);
        }, cdpUrl, executablePath);
    }

    public static async Task<string> RunAssistedJobReviewAsync(
        RuntimeConfig config,
        CareerDatabase db,
        StoredJob job,
        JobPitch? pitch = null,
        string? cdpUrl = null,
        string? executablePath = null)
    {
        return await WithAssistedPageAsync(config, async page =>
        {
            await page.GotoAsync(job.Url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });

            var body = $"[bold]{Markup.Escape(job.Title)}[/] @ [bold]{Markup.Escape(job.Company)}[/] ({Markup.Escape(job.Location)})\n" +
                       $"Score: {job.MatchScore}/100 | Link: {Markup.Escape(job.Url)}\n";

            if (pitch is not null)
            {
                CopyToClipboard(pitch.RecruiterMessage);
                var highlights = string.Join("\n", pitch.ResumeHighlights.Select(h => $"• {Markup.Escape(h)}"));
                body += $"\n[bold cyan]Destaques sugeridos para o CV/perfil:[/]\n{highlights}\n\n" +
                        $"[bold cyan]Mensagem sugerida para recrutador (copiada no clipboard):[/]\n{Markup.Escape(pitch.RecruiterMessage)}\n\n" +
                        $"[bold cyan]Nota de apresentação:[/]\n{Markup.Escape(pitch.CoverNote)}";
            }

            AnsiConsole.Write(new Panel(body)
            {
                Header = new PanelHeader($"Revisão Assistida — Vaga #{job.Id}"),
                BorderStyle = new Style(Color.Blue),
            });

            var newStatus = AnsiConsole.Prompt(
                new TextPrompt<string>("Após revisar/aplicar manualmente no navegador, marque o status da vaga")
                    .AddChoice("applied").AddChoice("saved").AddChoice("ignored").AddChoice("new")
                    .DefaultValue("saved"));

            if (job.Id.HasValue)
                db.UpdateJobStatus(job.Id.Value, newStatus);

            return newStatus;
        }, cdpUrl, executablePath);
    }

    private static string? FindInPath(string binary)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, binary);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static string ExpandTilde(string path) =>
        path.StartsWith("~/")
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
            : path;
}
