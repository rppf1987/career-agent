# Linked Career Agent (.NET 10)

Port completo em **C# .NET 10** do `linkedin-career-agent`, com paridade total de funcionalidades:

1. **Busca segura de vagas (zero risco de ban):** Remotive, Jobicy, Himalayas, Arbeitnow, Greenhouse, Lever, Adzuna e JSearch v2 (RapidAPI) com filtro geográfico *allowlist* e deduplicação em SQLite.
2. **Análise multi-provedor de IA (Google Gemini & Anthropic Claude):** auditoria de perfil, score de aderência de vagas (0–100) e geração de pitch/mensagens personalizadas com fallback heurístico offline.
3. **Leitor de perfil:** importa `.pdf` (via PdfPig), `.md` e `.txt`.
4. **Revisão assistida no navegador (Vivaldi / Chromium / Clipboard):** modo `--clipboard-only` no navegador já logado e modo Playwright com preenchimento assistido (`f`) de Headline/Sobre sem clicar em *Salvar* automaticamente.
5. **Servidor MCP próprio (`stdio` JSON-RPC 2.0):** expõe as mesmas 9 tools e 2 resources (`career://profile/latest`, `career://reports/latest`).
6. **Persistência SQLite + Relatórios Markdown + Agendador Cron** (`Cronos`).

---

## Pré-requisitos

- **.NET 10 SDK** (`dotnet --version`)

## Build & Testes

```bash
cd /home/roberto/.gemini/antigravity/scratch/linked-career-agent-net10
dotnet restore
dotnet build
dotnet test
```

## Configuração

```bash
dotnet run --project src/LinkedCareerAgent -- init
```

1. Edite `.env` e configure `GEMINI_API_KEY` ou `ANTHROPIC_API_KEY` (`LLM_PROVIDER=auto|gemini|claude`).
   - Opcionalmente, adicione `ADZUNA_APP_ID` / `ADZUNA_APP_KEY` ou `JSEARCH_RAPIDAPI_KEY`.
2. Personalize `config/preferences.yaml` com seus cargos, skills, regiões permitidas e cron.
3. Importe seu perfil do LinkedIn (PDF ou Markdown):
   ```bash
   dotnet run --project src/LinkedCareerAgent -- import-profile caminho/para/Profile.pdf
   ```

## Comandos Principais

```bash
# Auditar perfil
dotnet run --project src/LinkedCareerAgent -- audit-profile

# Sincronizar profile.md / profile_en.md no Vivaldi (clipboard automático)
dotnet run --project src/LinkedCareerAgent -- sync-profile --lang pt --clipboard-only
dotnet run --project src/LinkedCareerAgent -- sync-profile --lang en --clipboard-only

# Revisar sugestões pendentes ou uma vaga específica no navegador assistido
dotnet run --project src/LinkedCareerAgent -- review-profile
dotnet run --project src/LinkedCareerAgent -- review-job 1

# Buscar e pontuar vagas agora
dotnet run --project src/LinkedCareerAgent -- search-jobs

# Listar top vagas
dotnet run --project src/LinkedCareerAgent -- jobs --min-score 60

# Gerar pitch sob medida para uma vaga
dotnet run --project src/LinkedCareerAgent -- pitch 1

# Executar agendador cron local
dotnet run --project src/LinkedCareerAgent -- schedule

# Iniciar servidor MCP (stdio)
dotnet run --project src/LinkedCareerAgent -- mcp
```

## Conectando o Servidor MCP

Após compilar em Release (`dotnet build -c Release`):

```json
{
  "mcpServers": {
    "linked-career-agent-net10": {
      "command": "/home/roberto/.gemini/antigravity/scratch/linked-career-agent-net10/src/LinkedCareerAgent/bin/Release/net10.0/career-agent",
      "args": ["mcp"],
      "env": {
        "CAREER_AGENT_HOME": "/home/roberto/.gemini/antigravity/scratch/linked-career-agent-net10"
      }
    }
  }
}
```
