using System.Text.Json.Serialization;

namespace OLI.Core;

public record ChatMessage(string Role, string Content);
public record ChatRequest(string Model, IReadOnlyList<ChatMessage> Messages, double Temperature = 0.7, int MaxTokens = 512);
public record ChatResponse(string Text);
public record SearchResult(string Title, string Url, string Snippet);

public enum GenerationMode { Fast, Performance }
public enum OliTheme { Dark, Light, System }

public enum OliLanguage { Auto, Russian, English }

/// <summary>Search back-ends OLI can use. Auto tries them in a sensible order.</summary>
public enum OliSearchProvider { Auto, DuckDuckGo, Bing, Mojeek, Searx, Wikipedia }

/// <summary>
/// Telegram bot transport settings. Telegram is partially throttled/blocked in
/// Russia, so OLI can reach the Bot API through (in order) a proxy, a relay
/// (e.g. the bundled Cloudflare Worker), or a direct connection with a DNS-over-HTTPS
/// bootstrap that defeats DNS poisoning.
/// </summary>
public sealed class TelegramSettings
{
    public bool Enabled { get; set; }
    public string BotToken { get; set; } = "";
    /// <summary>http:// or socks5:// proxy, e.g. socks5://127.0.0.1:1080</summary>
    public string ProxyUrl { get; set; } = "";
    /// <summary>Reverse-proxy / relay base URL that speaks the Bot API, e.g. https://oli-bot.example.workers.dev</summary>
    public string RelayBaseUrl { get; set; } = "";
    /// <summary>Shared secret for the Cloudflare Worker (RELAY_SECRET), optional.</summary>
    public string RelaySecret { get; set; } = "";
    /// <summary>Resolve api.telegram.org through DNS-over-HTTPS and connect by IP (defeats DNS blocking).</summary>
    public bool DohFallback { get; set; } = true;
    /// <summary>Comma separated numeric Telegram user ids allowed to talk to the bot. Empty = anyone.</summary>
    public string AllowedUserIds { get; set; } = "";
    /// <summary>Allow the bot to run workspace commands (off by default for remote users).</summary>
    public bool AllowCommands { get; set; }
    public int PollTimeoutSeconds { get; set; } = 50;
    public long MaxDocumentBytes { get; set; } = 50L * 1024 * 1024;
}

/// <summary>
/// Settings for turning this PC into the OLI server that the Android app talks to.
/// </summary>
public sealed class ServerSettings
{
    /// <summary>Server was started once and should come back with the app (phone pairs by itself).</summary>
    public bool Enabled { get; set; } = true;
    public bool AutoStartWithApp { get; set; } = true;
    public string Host { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 8765;
    public bool AllowRegistration { get; set; } = true;
    public string InviteCode { get; set; } = "";
    /// <summary>Per-user workspace/file allowance on the server (1 GB by default).</summary>
    public long UserQuotaBytes { get; set; } = 1024L * 1024 * 1024;
    public string AdminToken { get; set; } = "";
    public bool WebSearchEnabled { get; set; } = true;
    public bool OpenWeb { get; set; } = true;
    public bool WorkspaceToolsEnabled { get; set; } = true;

    /// <summary>Token allowance (in + out) for a user who is alone on the server.</summary>
    public int SoloHourlyTokens { get; set; } = 150_000;
    public int SoloDailyTokens { get; set; } = 600_000;
    /// <summary>Floor of the allowance when the server is crowded.</summary>
    public int MinHourlyTokens { get; set; } = 20_000;
    public int MinDailyTokens { get; set; } = 80_000;
    public int BusyUsers { get; set; } = 8;

    /// <summary>Light model used after the token limit is exhausted (Olim Son).</summary>
    public string LiteModel { get; set; } = "oli-son";

    /// <summary>Public access for phones that are not on the same Wi-Fi (mobile data, university).</summary>
    public TunnelSettings Tunnel { get; set; } = new();

    public string Preamble { get; set; } =
        "Ты OLI — локальный ИИ-помощник. Пользователь общается с тобой через мобильное приложение. " +
        "Отвечай кратко и по делу; длинные ответы структурируй списками.";
}

/// <summary>
/// Settings for publishing the OLI server to the internet through a reverse tunnel,
/// so a phone on mobile data (not on the home Wi-Fi) can still reach it.
/// </summary>
public sealed class TunnelSettings
{
    /// <summary>Start the tunnel together with the server.</summary>
    public bool Enabled { get; set; }
    /// <summary>cloudflared (default, no account) · ngrok · custom command.</summary>
    public string Mode { get; set; } = "cloudflare";
    /// <summary>Path to cloudflared.exe; empty = look next to OLI.exe and on PATH.</summary>
    public string CloudflaredPath { get; set; } = "";
    /// <summary>Path to ngrok.exe (only for Mode = ngrok).</summary>
    public string NgrokPath { get; set; } = "";
    /// <summary>ngrok authtoken (Mode = ngrok).</summary>
    public string AuthToken { get; set; } = "";
    /// <summary>Any command that prints a public https URL (Mode = custom), e.g. a named Cloudflare tunnel.</summary>
    public string CustomCommand { get; set; } = "";
    /// <summary>
    /// A ready-made public https address (a named Cloudflare tunnel the user created by hand,
    /// or a domain in front of the quick tunnel). When set, the phone pairs with this address
    /// immediately — no need to wait for cloudflared to print a URL, and it never changes.
    /// </summary>
    public string FixedAddress { get; set; } = "";
    /// <summary>Last public address the tunnel reported, kept for the phone's join code.</summary>
    public string LastPublicUrl { get; set; } = "";
}

public sealed class OliSettings
{
    public string LlamaBaseUrl { get; set; } = "http://127.0.0.1:8080";
    public string Model { get; set; } = "oli";

    // ---- model selection -------------------------------------------------
    /// <summary>Hugging Face GGUF spec passed to llama-server's -hf.</summary>
    public string ModelGguf { get; set; } = "unsloth/Qwen3.5-4B-GGUF:Q4_K_M";
    public string ModelDisplayName { get; set; } = "Qwen3.5 4B (Q4_K_M)";
    public bool ThinkingEnabled { get; set; }
    public double TopP { get; set; } = 0.95;
    public int TopK { get; set; } = 20;
    public double MinP { get; set; } = 0.0;
    public double RepeatPenalty { get; set; } = 1.05;
    public int MaxTokens { get; set; } = 512;
    public double Temperature { get; set; } = 0.7;

    // ---- web search ------------------------------------------------------
    public bool WebSearchEnabled { get; set; } = true;
    public int WebSearchResultLimit { get; set; } = 5;
    /// <summary>true = the whole web (minus the block list), false = only AllowedSites.</summary>
    public bool WebSearchOpenWeb { get; set; } = true;
    public OliSearchProvider SearchProvider { get; set; } = OliSearchProvider.Auto;
    public int SearchTimeoutSeconds { get; set; } = 20;
    public List<string> WebSearchBlockedDomains { get; set; } = DefaultAllowedSites.DefaultBlocked();
    public List<AllowedSite> AllowedSites { get; set; } = DefaultAllowedSites.Create();

    // ---- generation / runtime -------------------------------------------
    public GenerationMode Mode { get; set; } = GenerationMode.Fast;
    public OliTheme Theme { get; set; } = OliTheme.Dark;
    public int FastMaxTokens { get; set; } = 512;
    public int PerformanceMaxTokens { get; set; } = 1536;
    public int ContextSize { get; set; } = 8192;
    public int BatchSize { get; set; } = 128;
    public int UBatchSize { get; set; } = 64;
    public int Parallel { get; set; } = 1;
    public int CpuThreads { get; set; } = 8;
    public int GpuLayers { get; set; } = 99;

    // ---- local model folder ("модели") ----------------------------------
    /// <summary>
    /// The .gguf the user dropped into the model folder. When set and the file exists,
    /// OLI starts llama-server with <c>-m &lt;file&gt;</c> instead of downloading by name.
    /// </summary>
    public string LocalModelPath { get; set; } = "";
    /// <summary>Optional custom llama-server.exe path; empty = look next to OLI.exe.</summary>
    public string LlamaServerPath { get; set; } = "";
    /// <summary>Start the engine automatically on launch using the file from the model folder.</summary>
    public bool AutoStartLocalModel { get; set; } = true;

    // ---- workspace (sandboxed file sandbox for the model) ----------------
    public bool WorkspaceEnabled { get; set; } = true;
    public long WorkspaceQuotaBytes { get; set; } = 1024L * 1024 * 1024; // 1 GB
    public long WorkspaceMaxFileBytes { get; set; } = 64L * 1024 * 1024;
    public bool AllowCommandExecution { get; set; } = true;
    public List<string> AllowedCommands { get; set; } = DefaultCommands.Create();

    // ---- telegram --------------------------------------------------------
    public TelegramSettings Telegram { get; set; } = new();

    // ---- server (PC as backend for the Android app) -----------------------
    public ServerSettings Server { get; set; } = new();

    // ---- first-run setup -------------------------------------------------
    /// <summary>
    /// Set once the first-run setup has finished (components checked + self-test). A fresh
    /// install shows the setup window; an existing one opens straight into the chat.
    /// </summary>
    public bool SetupCompleted { get; set; }
    /// <summary>Version in which the setup last ran, so an upgrade can re-check components.</summary>
    public string SetupVersion { get; set; } = "";

    // ---- misc ------------------------------------------------------------
    public string SystemPromptExtra { get; set; } = "";
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    public string GitHubRepositoryUrl { get; set; } = "https://github.com/kips914/Oli_Ai";
    public OliLanguage Language { get; set; } = OliLanguage.Auto;
}

/// <summary>Safe-by-default list of programs the workspace run_command tool may start.</summary>
public static class DefaultCommands
{
    public static List<string> Create() =>
    [
        "python", "python3", "py", "node", "git", "dotnet", "tar", "7z"
    ];
}
