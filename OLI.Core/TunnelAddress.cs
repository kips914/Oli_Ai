namespace OLI.Core;

/// <summary>
/// Normalises the public address the phone will use.
///
/// The phone refuses plain http outside the LAN (Android blocks cleartext by default), so a
/// typed "oli.example.com" must become "https://oli.example.com" — and an "http://" address
/// must be refused now, on the PC, instead of failing later on the phone with a vague error.
/// </summary>
public static class TunnelAddress
{
    /// <summary>"oli.example.com/" → "https://oli.example.com"; anything not https → "".</summary>
    public static string Normalize(string? raw)
    {
        var text = (raw ?? "").Trim().TrimEnd('/');
        if (text.Length == 0) return "";

        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            text = "https://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
            return "";

        return uri.Scheme == Uri.UriSchemeHttps ? "https://" + uri.Host.ToLowerInvariant() : "";
    }

    /// <summary>true when the address is a stable, user-owned public address.</summary>
    public static bool IsFixed(string? raw) => Normalize(raw).Length > 0;
}
