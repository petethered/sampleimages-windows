using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Capture.App.Platform;

/// <summary>
/// Reads a browser's address bar through UI Automation: the first editable text field in the
/// window, which in Edge, Chrome, Firefox and the rest is the address bar (the toolbar comes
/// before the page in the tree). Blocks while the browser answers; call it off the UI thread.
/// </summary>
public sealed class UiaAddressBar : IAddressBar
{
    static readonly Condition EditWithValue = new AndCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
        new PropertyCondition(AutomationElement.IsValuePatternAvailableProperty, true));

    public string? Read(nint window)
    {
        if (window == 0) return null;
        try
        {
            var root = AutomationElement.FromHandle(window);
            var edit = root.FindFirst(TreeScope.Descendants, EditWithValue);
            return edit?.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) == true
                ? ((ValuePattern)pattern).Current.Value : null;
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException
            or ArgumentException or TimeoutException)
        {
            return null;
        }
    }
}
