using DotNetEnv;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace LinkedCareerAgent.Config;

public class CandidatePreferences
{
    public List<string> TargetRoles { get; set; } = ["Software Engineer"];
    public List<string> SearchQueries { get; set; } = [];
    public List<string> Seniority { get; set; } = ["Senior"];
    public List<string> Locations { get; set; } = ["Remote", "Brazil"];
    public bool RemoteOnly { get; set; } = true;
    public List<string> AllowedRegions { get; set; } =
    [
        "brazil", "brasil", "latam", "latin america", "south america",
        "americas", "worldwide", "global", "anywhere", "qualquer lugar",
        "são paulo", "sao paulo"
    ];
    public List<string> Languages { get; set; } = ["Portuguese", "English"];
    public List<string> MustHaveSkills { get; set; } = [];
    public List<string> NiceToHaveSkills { get; set; } = [];
    public List<string> ExcludeKeywords { get; set; } = ["Intern", "Estágio"];
    public int MinMatchScore { get; set; } = 60;
}

public class SimpleSourceConfig
{
    public bool Enabled { get; set; } = true;
    public int MaxResults { get; set; } = 25;
}

public class CompanyBoardsConfig
{
    public bool Enabled { get; set; } = false;
    public List<string> Companies { get; set; } = [];
}

public class AdzunaSourceConfig
{
    public bool Enabled { get; set; } = true;
    public string Country { get; set; } = "br";
    public int MaxResults { get; set; } = 25;
}

public class SourcesConfig
{
    public SimpleSourceConfig Remotive { get; set; } = new();
    public SimpleSourceConfig Jobicy { get; set; } = new();
    public SimpleSourceConfig Himalayas { get; set; } = new();
    public SimpleSourceConfig Arbeitnow { get; set; } = new();
    public CompanyBoardsConfig GreenhouseBoards { get; set; } = new();
    public CompanyBoardsConfig LeverBoards { get; set; } = new();
    public AdzunaSourceConfig Adzuna { get; set; } = new();
    public SimpleSourceConfig Jsearch { get; set; } = new();
}

public class SchedulerConfig
{
    public string Cron { get; set; } = "30 8 * * *";
    public string Timezone { get; set; } = "America/Sao_Paulo";
    public int MaxJobsToScorePerRun { get; set; } = 40;
}

public class ProfileConfig
{
    public string SourcePath { get; set; } = "data/profile.md";
    public string LinkedinProfileUrl { get; set; } = "https://www.linkedin.com/in/";
    public string TargetLanguage { get; set; } = "pt-BR";
}

public class AppPreferences
{
    public CandidatePreferences Candidate { get; set; } = new();
    public SourcesConfig Sources { get; set; } = new();
    public SchedulerConfig Scheduler { get; set; } = new();
    public ProfileConfig Profile { get; set; } = new();
}

public class EnvSettings
{
    public string LlmProvider { get; set; } = "auto";

    public string GeminiApiKey { get; set; } = string.Empty;
    public string GeminiModel { get; set; } = "gemini-3.5-flash-lite";
    public bool GeminiUseVertexAi { get; set; } = false;

    public string AnthropicApiKey { get; set; } = string.Empty;
    public string AnthropicModel { get; set; } = "claude-sonnet-5-5";
    public string AnthropicBaseUrl { get; set; } = "https://api.anthropic.com";

    public string AdzunaAppId { get; set; } = string.Empty;
    public string AdzunaAppKey { get; set; } = string.Empty;
    public string AdzunaCountry { get; set; } = "br";

    public string JsearchRapidApiKey { get; set; } = string.Empty;

    public string DataDir { get; set; } = "data";
    public string ReportsDir { get; set; } = "reports";
    public string ConfigPath { get; set; } = "config/preferences.yaml";
    public string DbPath { get; set; } = "data/career_agent.db";
    public string BrowserProfileDir { get; set; } = "data/browser_profile";
    public string BrowserExecutablePath { get; set; } = string.Empty;
    public string BrowserCdpUrl { get; set; } = string.Empty;

    public static EnvSettings Load(string envFilePath)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (File.Exists(envFilePath))
        {
            foreach (var (key, value) in Env.NoEnvVars().Load(envFilePath))
            {
                values[key] = value;
            }
        }

        string Get(string key, string fallback = "")
        {
            var envVal = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrEmpty(envVal))
                return envVal;
            return values.TryGetValue(key, out var fileVal) ? fileVal : fallback;
        }

        bool GetBool(string key, bool fallback = false)
        {
            var raw = Get(key);
            return bool.TryParse(raw, out var b) ? b : fallback;
        }

        return new EnvSettings
        {
            LlmProvider = Get("LLM_PROVIDER", "auto"),
            GeminiApiKey = Get("GEMINI_API_KEY"),
            GeminiModel = Get("GEMINI_MODEL", "gemini-3.5-flash-lite"),
            GeminiUseVertexAi = GetBool("GEMINI_USE_VERTEXAI", false),
            AnthropicApiKey = Get("ANTHROPIC_API_KEY"),
            AnthropicModel = Get("ANTHROPIC_MODEL", "claude-sonnet-5-5"),
            AnthropicBaseUrl = Get("ANTHROPIC_BASE_URL", "https://api.anthropic.com"),
            AdzunaAppId = Get("ADZUNA_APP_ID"),
            AdzunaAppKey = Get("ADZUNA_APP_KEY"),
            AdzunaCountry = Get("ADZUNA_COUNTRY", "br"),
            JsearchRapidApiKey = Get("JSEARCH_RAPIDAPI_KEY"),
            DataDir = Get("DATA_DIR", "data"),
            ReportsDir = Get("REPORTS_DIR", "reports"),
            ConfigPath = Get("CONFIG_PATH", "config/preferences.yaml"),
            DbPath = Get("DB_PATH", "data/career_agent.db"),
            BrowserProfileDir = Get("BROWSER_PROFILE_DIR", "data/browser_profile"),
            BrowserExecutablePath = Get("BROWSER_EXECUTABLE_PATH"),
            BrowserCdpUrl = Get("BROWSER_CDP_URL"),
        };
    }
}

public class RuntimeConfig
{
    public string BaseDir { get; }
    public EnvSettings Env { get; }
    public AppPreferences Preferences { get; }

    public RuntimeConfig(string? baseDir = null)
    {
        BaseDir = Path.GetFullPath(baseDir ?? ResolveDefaultBaseDir());
        Env = EnvSettings.Load(Path.Combine(BaseDir, ".env"));
        Preferences = LoadPreferences();
    }

    public static string ResolveDefaultBaseDir()
    {
        var envHome = Environment.GetEnvironmentVariable("CAREER_AGENT_HOME")?.Trim();
        if (!string.IsNullOrEmpty(envHome))
            return Path.GetFullPath(envHome);

        var cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "config", "preferences.yaml")) ||
            File.Exists(Path.Combine(cwd, "LinkedCareerAgent.sln")))
        {
            return cwd;
        }

        // Walk up from assembly location to find repo root
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LinkedCareerAgent.sln")) ||
                File.Exists(Path.Combine(dir.FullName, "config", "preferences.yaml")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        return cwd;
    }

    public string ResolvePath(string path) =>
        Path.IsPathRooted(path) ? path : Path.Combine(BaseDir, path);

    public string DbPath => ResolvePath(Env.DbPath);
    public string ReportsDir => ResolvePath(Env.ReportsDir);
    public string DataDir => ResolvePath(Env.DataDir);
    public string BrowserProfileDir => ResolvePath(Env.BrowserProfileDir);
    public string ConfigPath => ResolvePath(Env.ConfigPath);

    private AppPreferences LoadPreferences()
    {
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        foreach (var candidate in new[]
        {
            ConfigPath,
            Path.Combine(BaseDir, "config", "preferences.example.yaml"),
        })
        {
            if (File.Exists(candidate))
            {
                var yaml = File.ReadAllText(candidate);
                return deserializer.Deserialize<AppPreferences>(yaml) ?? new AppPreferences();
            }
        }

        return new AppPreferences();
    }
}
