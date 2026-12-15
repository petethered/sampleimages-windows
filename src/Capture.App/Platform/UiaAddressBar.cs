using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Capture.App.Platform;

/// <summary>
/// Reads a browser's address bar through UI Automation: Chromium's omnibox (Edge, Chrome, Brave,
/// Opera) or Firefox's URL bar, found by its class or id, never just "the first text field" (a PWA
/// or app window has none, and its first field is in the page). Page content is never searched.
/// Blocks while the browser answers; call it off the UI thread.
/// </summary>
public sealed class UiaAddressBar : IAddressBar
{
    const string ChromiumOmnibox = "OmniboxViewViews";
    const string FirefoxUrlBar = "urlbar-input";
    /// <summary>The browser's own controls number a few hundred; this stops a runaway walk.</summary>
    const int MaxElements = 2000;

    static readonly CacheRequest Props = MakeRequest();

    static CacheRequest MakeRequest()
    {
        var request = new CacheRequest { TreeFilter = Automation.ControlViewCondition };
        request.Add(AutomationElement.ClassNameProperty);
        request.Add(AutomationElement.AutomationIdProperty);
        request.Add(AutomationElement.ControlTypeProperty);
        return request;
    }

    public string? Read(nint window)
    {
        if (window == 0) return null;
        try
        {
            using (Props.Activate())
            {
                var bar = Find(AutomationElement.FromHandle(window));
                return bar?.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) == true
                    ? ((ValuePattern)pattern).Current.Value : null;
            }
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException
            or ArgumentException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>Breadth first, so the toolbar is reached before deep subtrees; documents are skipped.</summary>
    static AutomationElement? Find(AutomationElement root)
    {
        var walker = TreeWalker.ControlViewWalker;
        var queue = new Queue<AutomationElement>([root]);
        var seen = 0;
        while (queue.TryDequeue(out var element) && seen++ < MaxElements)
        {
            for (var child = walker.GetFirstChild(element, Props); child is not null; child = walker.GetNextSibling(child, Props))
            {
                if (child.Cached.ClassName == ChromiumOmnibox || child.Cached.AutomationId == FirefoxUrlBar) return child;
                if (child.Cached.ControlType != ControlType.Document) queue.Enqueue(child);
            }
        }
        return null;
    }
}
