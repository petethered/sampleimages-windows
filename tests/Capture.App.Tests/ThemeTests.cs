using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Xml.Linq;
using Capture.App.UI;

namespace Capture.App.Tests;

/// <summary>
/// Settings and the flyout follow Windows: light, dark and the contrast themes (Aquatic, Desert, Dusk, Night sky), live.
/// In a contrast theme every colour comes from the theme itself.
/// </summary>
public class ThemeTests
{
    static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    static string Ui(string file) => TestPaths.Repo("src", "Capture.App", "UI", file);
    static IEnumerable<string> WindowXaml() =>
        Directory.GetFiles(Ui(""), "*.xaml").Where(f => !Path.GetFileName(f).StartsWith("Colors.") && Path.GetFileName(f) != "Tokens.xaml");

    static HashSet<string> Keys(string file) =>
        XDocument.Load(Ui(file)).Root!.Elements().Select(e => (string?)e.Attribute(X + "Key")).OfType<string>().ToHashSet();

    [Theory]
    [InlineData(false, true, ThemeKind.Light)]
    [InlineData(false, false, ThemeKind.Dark)]
    [InlineData(true, true, ThemeKind.Contrast)]
    [InlineData(true, false, ThemeKind.Contrast)]
    public void PicksTheThemeWindowsUses(bool highContrast, bool appsLight, ThemeKind expected) =>
        Assert.Equal(expected, Theme.Pick(highContrast, appsLight));

    [Theory]
    [InlineData("light", ThemeKind.Light)]
    [InlineData("dark", ThemeKind.Dark)]
    [InlineData("contrast", ThemeKind.Contrast)]
    [InlineData("", null)]
    [InlineData("purple", null)]
    public void ATestRunCanForceATheme(string value, ThemeKind? expected) => Assert.Equal(expected, Theme.Forced(value));

    [Fact]
    public void OnlyDarkGetsADarkTitleBar()
    {
        Assert.True(Theme.DarkTitleBar(ThemeKind.Dark));
        Assert.False(Theme.DarkTitleBar(ThemeKind.Light));
        Assert.False(Theme.DarkTitleBar(ThemeKind.Contrast)); // Windows draws contrast title bars itself
    }

    [Fact]
    public void EveryThemeDefinesTheSameColours()
    {
        var light = Keys("Colors.Light.xaml");
        Assert.Equal(light.Order(), Keys("Colors.Dark.xaml").Order());
        Assert.Equal(light.Order(), Theme.ContrastColors(Palette).Keys.Cast<string>().Order());
        // The accent moved out of Tokens.xaml so a contrast theme can replace it.
        Assert.Superset(new HashSet<string> { "Accent", "AccentWash", "OnAccent", "AccentText", "Selected", "OnSelected", "Edge", "FocusRing", "TextDisabled" }, light);
        Assert.DoesNotContain("Accent", Keys("Tokens.xaml"));
    }

    static readonly ContrastPalette Palette = new(
        Window: Color.FromRgb(0x20, 0x20, 0x20), WindowText: Color.FromRgb(0xFF, 0xFF, 0xFF),
        Highlight: Color.FromRgb(0xD6, 0xB4, 0xFD), HighlightText: Color.FromRgb(0x2B, 0x2B, 0x2B),
        HotTrack: Color.FromRgb(0x75, 0xE9, 0xFC), GrayText: Color.FromRgb(0xA6, 0xA6, 0xA6),
        ButtonFace: Color.FromRgb(0x20, 0x20, 0x21), ButtonText: Color.FromRgb(0xFF, 0xFF, 0xFE));

    [Fact]
    public void AContrastThemeUsesOnlyItsOwnColours()
    {
        var colours = Theme.ContrastColors(Palette);
        Color C(string key) => ((SolidColorBrush)colours[key]).Color;

        Assert.Equal(Palette.Window, C("Surface"));
        Assert.Equal(Palette.WindowText, C("Text"));
        Assert.Equal(Palette.WindowText, C("TextSecondary"));
        Assert.Equal(Palette.GrayText, C("TextDisabled"));
        Assert.Equal(Palette.Highlight, C("Accent"));
        Assert.Equal(Palette.HighlightText, C("OnAccent"));
        Assert.Equal(Palette.HotTrack, C("AccentText"));
        Assert.Equal(Palette.Highlight, C("Selected"));
        Assert.Equal(Palette.HighlightText, C("OnSelected"));
        Assert.Equal(Palette.ButtonFace, C("Control"));
        Assert.Equal(Palette.ButtonText, C("ControlBorder"));
        Assert.Equal(Palette.WindowText, C("Edge"));
        foreach (var status in new[] { "Ok", "Busy", "Problem" }) Assert.Equal(Palette.WindowText, C(status));

        var allowed = new HashSet<Color> { Palette.Window, Palette.WindowText, Palette.Highlight, Palette.HighlightText, Palette.HotTrack, Palette.GrayText, Palette.ButtonFace, Palette.ButtonText, Colors.Transparent };
        foreach (string key in colours.Keys) Assert.Contains(C(key), allowed);
    }

    [Fact]
    public void ColoursAreLookedUpLiveSoAThemeChangeReachesOpenWindows()
    {
        var colours = Keys("Colors.Light.xaml");
        var stale = new List<string>();
        foreach (var file in WindowXaml().Append(Ui("Controls.xaml")))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"\{StaticResource (\w+)\}"))
                if (colours.Contains(m.Groups[1].Value)) stale.Add($"{Path.GetFileName(file)}: {m.Value}");
        Assert.Empty(stale);
    }

    [Fact]
    public void EveryColourTheWindowsUseExists()
    {
        var known = Keys("Colors.Light.xaml").Union(Keys("Tokens.xaml")).ToHashSet();
        var missing = new List<string>();
        foreach (var file in WindowXaml().Append(Ui("Controls.xaml")))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"\{DynamicResource (\w+)\}"))
                if (!known.Contains(m.Groups[1].Value)) missing.Add($"{Path.GetFileName(file)}: {m.Value}");
        Assert.Empty(missing);
    }

    [Fact]
    public void NoWindowHardCodesAColour()
    {
        var found = new List<string>();
        foreach (var file in WindowXaml().Append(Ui("Controls.xaml")))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), "=\"#[0-9A-Fa-f]{3,8}\""))
                found.Add($"{Path.GetFileName(file)}: {m.Value}");
        Assert.Empty(found);
    }

    [Fact]
    public void StatusColoursFollowATheme()
    {
        // A converter looked the brush up once, so an open flyout kept the old theme's status colours.
        Assert.DoesNotContain("ToneBrush", File.ReadAllText(Ui("Flyout.xaml")));
    }

    [Theory]
    [InlineData("Button")]
    [InlineData("CheckBox")]
    [InlineData("TextBox")]
    [InlineData("PasswordBox")]
    [InlineData("ScrollBar")]
    [InlineData("ToolTip")]
    public void PlainControlsAreStyledForEveryTheme(string control)
    {
        // Without a style, WPF's own look ignores dark mode and half-follows a contrast theme.
        var implicitStyles = XDocument.Load(Ui("Controls.xaml")).Root!.Elements()
            .Where(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key") is null)
            .Select(e => (string?)e.Attribute("TargetType"));
        Assert.Contains(control, implicitStyles);
    }

    [Fact]
    public void EveryButtonStyleSetsItsTextColour()
    {
        // A keyed style replaces the themed Button style, and WPF's own default text is black: the flyout's rows went
        // black on dark.
        var unset = XDocument.Load(Ui("Controls.xaml")).Root!.Elements()
            .Where(e => e.Name.LocalName == "Style" && (string?)e.Attribute("TargetType") == "Button" && e.Attribute("BasedOn") is null)
            .Where(e => !e.Elements().Any(s => s.Name.LocalName == "Setter" && (string?)s.Attribute("Property") == "Foreground"))
            .Select(e => (string?)e.Attribute(X + "Key") ?? "(implicit)");
        Assert.Empty(unset);
    }

    [Fact]
    public void SettingsDoesNotHideTheSharedFieldStyles()
    {
        // A window's own implicit TextBox style would replace the themed one from Controls.xaml.
        string[] themed = ["Button", "CheckBox", "TextBox", "PasswordBox", "ScrollBar", "ToolTip"];
        var settings = XDocument.Load(Ui("SettingsWindow.xaml")).Descendants()
            .Where(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key") is null && themed.Contains((string?)e.Attribute("TargetType")));
        Assert.Empty(settings);
    }
}
