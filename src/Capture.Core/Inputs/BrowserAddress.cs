namespace Capture.Core.Inputs;

/// <summary>Which apps have a page address worth recording, and which text counts as one (BEHAVIOR.md §5).</summary>
public static class BrowserAddress
{
    /// <summary>Process names of browsers whose address bar UI Automation can read.</summary>
    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "msedge", "chrome", "brave", "vivaldi", "opera", "firefox", "arc" };

    public static bool IsBrowser(string processName) => Browsers.Contains(processName);

    /// <summary>
    /// The text as an http(s) address, or null. Chrome and Edge show addresses without the scheme
    /// ("example.com/page"); one with no spaces and a dotted host is taken as https.
    /// </summary>
    public static string? WebUrl(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Any(char.IsWhiteSpace)) return null;
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            var host = trimmed.Split('/', '?', '#')[0];
            if (!host.Contains('.') || host.StartsWith('.') || host.EndsWith('.')) return null;
            trimmed = "https://" + trimmed;
        }
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Length > 0 ? trimmed : null;
    }
}
