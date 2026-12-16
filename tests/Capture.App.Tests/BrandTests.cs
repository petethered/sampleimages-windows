using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Capture.App.Platform;
using Capture.App.UI;
using Capture.App.ViewModels;
using Capture.Core.Store;

namespace Capture.App.Tests;

/// <summary>
/// The rebrand (API-CHANGES.md item 4): people read "SampleImages"; the identities an installed 1.0.0 relies on
/// (package ID, data folder, Run-key value, share package application ID) keep the old name on purpose.
/// </summary>
public class BrandTests
{
    static readonly Regex OldName = new(@"\bCapture\b");
    static readonly string[] CopyAttributes = ["Title", "Text", "Content", "ToolTip", "Header", "AutomationProperties.Name"];

    /// <summary>Settings labels that name the action, not the app: the Mac kept them too.</summary>
    static readonly Dictionary<string, string[]> Allowed = new() { ["SettingsWindow.xaml"] = ["Capture", "Capture shortcut"] };

    [Fact]
    public void NoWindowShowsTheOldName()
    {
        var found = new List<string>();
        foreach (var file in Directory.GetFiles(TestPaths.Repo("src", "Capture.App", "UI"), "*.xaml"))
        {
            var name = Path.GetFileName(file);
            var allowed = Allowed.GetValueOrDefault(name, []);
            foreach (var attr in XDocument.Load(file).Descendants().Attributes())
            {
                if (!CopyAttributes.Contains(attr.Name.LocalName) || attr.Value.StartsWith('{')) continue;
                if (OldName.IsMatch(attr.Value) && !allowed.Contains(attr.Value)) found.Add($"{name}: {attr.Name.LocalName}=\"{attr.Value}\"");
            }
        }
        Assert.Empty(found);
    }

    [Fact]
    public void WindowTitlesSaySampleImages()
    {
        Assert.Equal("SampleImages Settings — General", new SettingsTitle().Convert("General", typeof(string), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("SampleImages", Title("Flyout.xaml"));
        Assert.Equal("SampleImages", Title("Hud.xaml"));
        Assert.Equal("Welcome to SampleImages", Title("PinHintWindow.xaml"));
    }

    static string? Title(string xaml) => (string?)XDocument.Load(TestPaths.Repo("src", "Capture.App", "UI", xaml)).Root!.Attribute("Title");

    [Fact]
    public void SettingsSaySampleImages()
    {
        var settings = File.ReadAllText(TestPaths.Repo("src", "Capture.App", "UI", "SettingsWindow.xaml"));
        Assert.Contains("Content=\"Open SampleImages at login\"", settings);
        Assert.Equal("Off: they'll appear when SampleImages next connects.", SettingsViewModel.LiveOffHint);
        Assert.StartsWith("Pin SampleImages so", SettingsViewModel.PinHint);
    }

    [Fact]
    public void StartFailureSaysSampleImages()
    {
        Assert.Equal("SampleImages couldn't start. Restart your PC and try again; if it keeps happening, reinstall SampleImages.", App.StartFailedMessage);
        Assert.Equal("SampleImages", App.ProductName);
    }

    [Fact]
    public void ExeDescribesItselfAsSampleImages()
    {
        // Task Manager (Startup apps, Processes) and the file's properties show these.
        var info = FileVersionInfo.GetVersionInfo(Path.Combine(AppContext.BaseDirectory, "Capture.exe"));
        Assert.Equal("SampleImages", info.ProductName);
        Assert.Equal("SampleImages", info.FileDescription);
    }

    [Fact]
    public void ShareTargetSaysSampleImages()
    {
        var package = XDocument.Load(TestPaths.Repo("packaging", "share", "AppxManifest.xml"));
        string Value(string local) => package.Descendants().First(e => e.Name.LocalName == local).Value;
        XElement Element(string local) => package.Descendants().Single(e => e.Name.LocalName == local);
        Assert.Equal("SampleImages", Value("DisplayName"));
        Assert.Equal("SampleImages", (string?)Element("VisualElements").Attribute("DisplayName"));
        Assert.Equal("Upload images to SampleImages and copy their links", (string?)Element("VisualElements").Attribute("Description"));
        Assert.Equal("Upload images to SampleImages and copy their links", (string?)Element("ShareTarget").Attribute("Description"));
    }

    [Fact]
    public void UpdatesComeFromSampleImagesCom() =>
        Assert.Equal("https://sampleimages.com/download/windows/", VelopackUpdates.FeedUrl);

    [Fact]
    public void IdentitiesKeepTheOldName()
    {
        Assert.Equal("com.meezer.capturesampleimages", ShareRegistration.PackageName);
        Assert.Equal("Capture", LoginItem.ValueName);
        Assert.Equal("Capture", Path.GetFileName(LocalStore.DefaultRoot));
        var app = XDocument.Load(TestPaths.Repo("src", "Capture.Share", "app.manifest"));
        Assert.Equal("Capture", (string?)app.Descendants().Single(e => e.Name.LocalName == "msix").Attribute("applicationId"));
        var package = XDocument.Load(TestPaths.Repo("packaging", "share", "AppxManifest.xml"));
        Assert.Equal("Capture", (string?)package.Descendants().Single(e => e.Name.LocalName == "Application").Attribute("Id"));
        Assert.Equal("Capture", typeof(App).Assembly.GetName().Name);
    }
}
