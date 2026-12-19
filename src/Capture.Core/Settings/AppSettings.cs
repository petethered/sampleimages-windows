using System.Text.Json;
using System.Text.Json.Nodes;
using Capture.Core.Hotkey;

namespace Capture.Core.Settings;

/// <summary>What Ctrl+Shift+4 puts on the clipboard once its upload succeeds.</summary>
public enum HotkeyCopies { DefaultLink, ShareLink, AiPaste }

/// <summary>Whether the Screenshots folder is watched. Auto watches whenever the folder exists.</summary>
public enum FolderWatchMode { Auto, On, Off }

public enum SettingsTab { Account, Capture, Shortcut, General }

/// <summary>
/// The app's settings in <c>settings.json</c>, with the Mac's keys and values. Every change is
/// saved at once (atomically). A key that's missing or unreadable falls back to its default.
/// </summary>
public sealed class AppSettings
{
    public static Uri DefaultApiBase { get; } = new("https://api.sampleimages.com");
    public static Uri WebBase { get; } = new("https://sampleimages.com");

    /// <summary>Process names (no ".exe", any case) of password managers and credential prompts.</summary>
    public static IReadOnlyList<string> DefaultExcludedApps { get; } =
        ["1Password", "Bitwarden", "KeePass", "KeePassXC", "Dashlane", "Enpass", "NordPass", "RoboForm", "CredentialUIBroker"];

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    readonly string path;
    bool paused;
    HotkeyCopies copies = HotkeyCopies.DefaultLink;
    FolderWatchMode folderWatch = FolderWatchMode.Auto;
    IReadOnlyList<string> excluded = DefaultExcludedApps;
    KeyCombo? hotkey = KeyCombo.Default;
    SettingsTab tab = SettingsTab.Account;
    bool firstRunDone;
    bool browserAddresses = true;
    string? deviceName;
    bool checkUpdates = true;
    DateTimeOffset? lastUpdateCheck;

    AppSettings(string path) => this.path = path;

    /// <summary>For development only: the <c>apiBase</c> key, read at launch, with no UI.</summary>
    public Uri ApiBase { get; private init; } = DefaultApiBase;

    public bool Paused { get => paused; set { paused = value; Save(); } }
    public HotkeyCopies ControlShift4Copies { get => copies; set { copies = value; Save(); } }
    public FolderWatchMode FolderWatch { get => folderWatch; set { folderWatch = value; Save(); } }
    /// <summary>Apps never captured from while in front. The key keeps the Mac's name; it holds process names.</summary>
    public IReadOnlyList<string> ExcludedBundleIDs { get => excluded; set { excluded = [.. value]; Save(); } }
    /// <summary>The global shortcut; null when the user turned it off (stored as "").</summary>
    public KeyCombo? Hotkey { get => hotkey; set { hotkey = value; Save(); } }
    public SettingsTab SettingsTab { get => tab; set { tab = value; Save(); } }
    /// <summary>The first-run pin hint has been shown (Windows only).</summary>
    public bool FirstRunDone { get => firstRunDone; set { firstRunDone = value; Save(); } }
    /// <summary>Read the page address from browsers through UI Automation (Windows only).</summary>
    public bool BrowserAddresses { get => browserAddresses; set { browserAddresses = value; Save(); } }
    /// <summary>The name last used to sign in on this PC (Windows only); null until then.</summary>
    public string? DeviceName { get => deviceName; set { deviceName = value; Save(); } }
    /// <summary>Check for updates once a day (Settings → General).</summary>
    public bool CheckUpdates { get => checkUpdates; set { checkUpdates = value; Save(); } }
    /// <summary>When updates were last checked (Windows only; unix seconds in the file).</summary>
    public DateTimeOffset? LastUpdateCheck { get => lastUpdateCheck; set { lastUpdateCheck = value; Save(); } }

    public static AppSettings Load(string path)
    {
        JsonObject? json = null;
        try { if (File.Exists(path)) json = JsonNode.Parse(File.ReadAllText(path)) as JsonObject; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { Log.Warn("settings unreadable: {E}", e); }

        var s = new AppSettings(path) { ApiBase = ReadUri(json, "apiBase") ?? DefaultApiBase };
        if (json is null) return s;
        s.paused = Read<bool?>(json, "paused") ?? false;
        s.copies = ReadEnum(json, "controlShift4Copies", HotkeyCopies.DefaultLink);
        s.folderWatch = ReadEnum(json, "folderWatch", FolderWatchMode.Auto);
        s.excluded = Read<string?[]>(json, "excludedBundleIDs")?.OfType<string>().ToArray() ?? DefaultExcludedApps;
        s.tab = ReadEnum(json, "settingsTab", SettingsTab.Account);
        s.firstRunDone = Read<bool?>(json, "firstRunDone") ?? false;
        s.browserAddresses = Read<bool?>(json, "browserAddresses") ?? true;
        s.deviceName = Read<string>(json, "deviceName");
        s.checkUpdates = Read<bool?>(json, "checkUpdates") ?? true;
        s.lastUpdateCheck = Read<long?>(json, "lastUpdateCheck") is { } seconds
                            && seconds >= DateTimeOffset.MinValue.ToUnixTimeSeconds() && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
        s.hotkey = json["hotkey"] switch
        {
            null => KeyCombo.Default,
            JsonValue v when v.TryGetValue<string>(out var str) && str.Length == 0 => null,
            _ => Read<KeyCombo?>(json, "hotkey") is { IsValid: true } combo ? combo : KeyCombo.Default,
        };
        return s;
    }

    readonly object saving = new();

    /// <summary>Every setter saves, from any thread; one at a time, since all of them share one temp file.</summary>
    public void Save()
    {
        lock (saving) SaveLocked();
    }

    void SaveLocked()
    {
        var json = new JsonObject
        {
            ["paused"] = paused,
            ["controlShift4Copies"] = Camel(copies),
            ["folderWatch"] = Camel(folderWatch),
            ["excludedBundleIDs"] = new JsonArray([.. excluded.Select(x => (JsonNode?)x)]),
            ["hotkey"] = hotkey is { } k ? JsonSerializer.SerializeToNode(k) : "",
            ["settingsTab"] = Camel(tab),
            ["firstRunDone"] = firstRunDone,
            ["browserAddresses"] = browserAddresses,
            ["checkUpdates"] = checkUpdates,
        };
        if (deviceName is not null) json["deviceName"] = deviceName;
        if (lastUpdateCheck is { } last) json["lastUpdateCheck"] = last.ToUnixTimeSeconds();
        if (ApiBase != DefaultApiBase) json["apiBase"] = ApiBase.ToString();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, json.ToJsonString(Indented));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("settings not saved: {E}", e); }
    }

    static string Camel<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    static T ReadEnum<T>(JsonObject json, string key, T fallback) where T : struct, Enum =>
        Read<string>(json, key) is { } s && Enum.TryParse<T>(s, ignoreCase: true, out var v) && Enum.IsDefined(v) ? v : fallback;

    static T? Read<T>(JsonObject json, string key)
    {
        try { return json[key] is { } node ? node.Deserialize<T>() : default; }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return default; }
    }

    /// <summary>A development override carries the password and device token: https, or http only to this PC.</summary>
    static Uri? ReadUri(JsonObject? json, string key) =>
        json is not null && Read<string>(json, key) is { } s && Uri.TryCreate(s, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ? uri : null;
}
