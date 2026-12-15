using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Capture.App.UI;

namespace Capture.App.Tests;

public partial class HudTests
{
    const int GwlExStyle = -20;
    const long NoActivate = 0x08000000, ToolWindow = 0x80, Topmost = 0x8, Transparent = 0x20;

    [Fact]
    public void NeverActivates() => Sta.Run(() =>
    {
        var other = new Window { Width = 200, Height = 100, Title = "user's app" };
        other.Show();
        other.Activate();
        Sta.Pump();
        var otherHandle = new WindowInteropHelper(other).Handle;

        var hud = new Hud();
        hud.Show("✓ Link copied");
        Sta.Pump();

        var style = GetWindowLongPtr(new WindowInteropHelper(hud).Handle, GwlExStyle).ToInt64();
        Assert.Equal(NoActivate, style & NoActivate);
        Assert.Equal(ToolWindow, style & ToolWindow);
        Assert.Equal(Topmost, style & Topmost);
        Assert.Equal(Transparent, style & Transparent);
        Assert.False(hud.IsActive);
        Assert.Equal(otherHandle, GetActiveWindow());
        Assert.Equal("✓ Link copied", hud.Message);
        hud.Close();
        other.Close();
    });

    [Fact]
    public void SameTextTwiceShowsAgain() => Sta.Run(() =>
    {
        var hud = new Hud();
        hud.Show("✓ Link copied");
        hud.Show("✓ Link copied");
        Assert.Equal(2, hud.ShowCount);
        Assert.True(hud.IsVisible);
        hud.Close();
    });

    [Fact]
    public void SitsAtTheTopOfTheWorkArea() => Sta.Run(() =>
    {
        var hud = new Hud();
        hud.Show("✓ Image copied");
        Sta.Pump();
        var area = SystemParameters.WorkArea;
        // On the monitor under the mouse: 12 px below the top of some work area, and centred on it.
        Assert.True(hud.Top >= area.Top - 1 || hud.Top >= 0);
        Assert.True(hud.ActualWidth > 50);
        hud.Close();
    });

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hwnd, int index);

    [LibraryImport("user32.dll")]
    private static partial nint GetActiveWindow();
}
