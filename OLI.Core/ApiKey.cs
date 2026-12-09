using System.Security.Cryptography;
using System.Text;

namespace OLI.Core;

/// <summary>What a key is allowed to do.</summary>
public enum ApiKeyScope
{
    /// <summary>Chat, models, own history — everything the phone does.</summary>
    Chat = 0,
    /// <summary>Chat plus files inside the key owner's workspace.</summary>
    Files = 1,
    /// <summary>Everything, including /api/admin.</summary>
    Admin = 2,
}

/// <summary>
/// One API key. Only the hash is persisted: the key itself is shown once, at creation,
/// and cannot be recovered from the file on disk (same rule as passwords).
/// </summary>
public sealed class ApiKeyRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>First characters, safe to show in lists: "oli_7f3a…".</summary>
    public string Prefix { get; set; } = "";
    public string KeyHash { get; set; } = "";
    /// <summary>The account this key acts as. Created on demand; one key = one isolated user.</summary>
    public string AccountId { get; set; } = "";
    public ApiKeyScope Scope { get; set; } = ApiKeyScope.Chat;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Empty = never expires.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public bool Revoked { get; set; }

    public bool IsExpired => ExpiresAt is { } expires && expires <= DateTimeOffset.UtcNow;

    public string State => Revoked ? "отозван" : IsExpired ? "истёк" : "активен";
}

/// <summary>
/// API keys for OLI's own server.
///
/// The rule that keeps this simple: a key IS a user. Every key gets its own account, so
/// quotas, chat history, workspaces and usage statistics work exactly as they do for the
/// phone — no second permission system to keep in sync, and revoking a key is one flag.
/// </summary>
public static class ApiKeys
{
    /// <summary>Visible prefix, so a key in a config file is recognisable as OLI's.</summary>
    public const string Prefix = "oli_";

    private const string Alphabet = "abcdefghijkmnopqrstuvwxyz23456789"; // no 0/1/l/o: unreadable in fonts

    /// <summary>A fresh key: "oli_" + 32 characters (~160 bits of entropy).</summary>
    public static string Create()
    {
        var chars = new char[32];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return Prefix + new string(chars);
    }

    /// <summary>True for anything shaped like an OLI key — used to tell keys from login tokens.</summary>
    public static bool LooksLikeKey(string? token) =>
        !string.IsNullOrEmpty(token) &&
        token.StartsWith(Prefix, StringComparison.Ordinal) &&
        token.Length >= Prefix.Length + 20;

    /// <summary>SHA-256 of the key, hex. The only form that is stored.</summary>
    public static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key ?? "")));

    /// <summary>"oli_7f3a9b…" — what the admin list shows instead of the secret.</summary>
    public static string Mask(string key) =>
        LooksLikeKey(key) ? key[..(Prefix.Length + 4)] + "…" + key[^4..] : "(скрыт)";

    /// <summary>
    /// Reads a key out of an HTTP request: Authorization: Bearer, X-Api-Key, or ?key=
    /// (last one for `curl` and simple clients that cannot set headers).
    /// </summary>
    public static string? FromHeaders(string? authorization, string? apiKeyHeader, string? queryKey)
    {
        if (!string.IsNullOrWhiteSpace(authorization))
        {
            var value = authorization.Trim();
            if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) value = value[7..].Trim();
            if (LooksLikeKey(value)) return value;
        }
        if (LooksLikeKey(apiKeyHeader?.Trim())) return apiKeyHeader!.Trim();
        if (LooksLikeKey(queryKey?.Trim())) return queryKey!.Trim();
        return null;
    }

    /// <summary>The OpenAI "model" name a key may ask for. Unknown ids fall back to the default.</summary>
    public static string NormalizeModel(string? requested, string serverModel, string liteModel)
    {
        var wanted = (requested ?? "").Trim();
        if (wanted.Length == 0) return serverModel;
        // Clients often send the model id from /v1/models, which is the alias "oli".
        return wanted switch
        {
            "oli" => serverModel,
            "oli-pass" => serverModel,
            "oli-son" => liteModel,
            "oli-lite" => liteModel,
            _ => serverModel,
        };
    }
}
