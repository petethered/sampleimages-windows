using Capture.App.Platform;
using Microsoft.Win32;

namespace Capture.App.Tests;

public sealed class LoginItemTests : IDisposable
{
    readonly string path = $@"Software\CaptureTests\{Guid.NewGuid():N}";
    readonly RegistryKey root;
    const string Exe = @"C:\Program Files\Capture\Capture.exe";

    public LoginItemTests() => root = Registry.CurrentUser.CreateSubKey(path);

    public void Dispose()
    {
        root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
    }

    LoginItem Item() => new(root, Exe);
    object? Run() => root.OpenSubKey(LoginItem.RunKey)?.GetValue(LoginItem.ValueName);

    [Fact]
    public void OffByDefault() => Assert.False(Item().IsEnabled);

    [Fact]
    public void EnableWritesQuotedExePath()
    {
        Item().SetEnabled(true);
        Assert.Equal($"\"{Exe}\"", Run());
        Assert.True(Item().IsEnabled);
    }

    [Fact]
    public void DisableRemovesValue()
    {
        Item().SetEnabled(true);
        Item().SetEnabled(false);
        Assert.Null(Run());
        Assert.False(Item().IsEnabled);
    }

    [Fact]
    public void DisabledInTaskManagerReadsOff()
    {
        Item().SetEnabled(true);
        using (var approved = root.CreateSubKey(LoginItem.ApprovedKey))
            approved.SetValue(LoginItem.ValueName, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        Assert.False(Item().IsEnabled);
    }

    [Fact]
    public void ReEnablingClearsTaskManagerDisable()
    {
        using (var approved = root.CreateSubKey(LoginItem.ApprovedKey))
            approved.SetValue(LoginItem.ValueName, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        Item().SetEnabled(true);
        Assert.True(Item().IsEnabled);
        var bytes = (byte[])root.OpenSubKey(LoginItem.ApprovedKey)!.GetValue(LoginItem.ValueName)!;
        Assert.Equal(2, bytes[0]);
    }
}
