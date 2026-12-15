using System.Net;

namespace Capture.Core.Inputs;

/// <summary>Which apps have a page address worth recording, and which text counts as one (BEHAVIOR.md §5).</summary>
public static class BrowserAddress
{
    /// <summary>
    /// Process names of browsers whose address bar is looked for. The Settings hint names the main
    /// ones (SettingsViewModel.BrowserHint): keep it true when changing this list.
    /// </summary>
    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "msedge", "chrome", "brave", "vivaldi", "opera", "firefox", "arc" };

    public static bool IsBrowser(string processName) => Browsers.Contains(processName);

    /// <summary>
    /// The text as an http(s) address, or null. Chrome and Edge show addresses without the scheme
    /// ("example.com/page"): a dotted host is taken as https, localhost and IP addresses as http.
    /// Addresses with a user name ("bob@example.com", typed text) are dropped.
    /// </summary>
    public static string? WebUrl(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Any(char.IsWhiteSpace)) return null;
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            var host = trimmed.Split('/', '?', '#')[0].Split(':')[0];
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (host.Contains('.') && IPAddress.TryParse(host, out _)))
                trimmed = "http://" + trimmed;
            else if (host.Contains('.') && !host.StartsWith('.') && !host.EndsWith('.'))
                trimmed = "https://" + trimmed;
            else
                return null;
        }
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Length > 0 && uri.UserInfo.Length == 0 ? trimmed : null;
    }
}
