namespace Capture.App.ViewModels;

/// <summary>An app in "Never capture from": the process name that's stored, and the name that's shown.</summary>
/// <param name="Found">False when the app wasn't found on this PC (it's still skipped if it appears).</param>
public sealed record ExcludedApp(string Process, string Name, bool Found)
{
    public string RemoveTip => $"Remove {Name}";
    /// <summary>Shown after the name: " · not found" when the app isn't on this PC.</summary>
    public string? Note => Found ? null : " · not found";
}
