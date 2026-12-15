using Capture.App.Platform;
using Capture.Core.Startup;

namespace Capture.App.Tests;

public class InstallHooksTests
{
    sealed class FakeShare : IShareRegistration
    {
        public List<string> Calls { get; } = [];
        public bool Throw { get; init; }
        public Task RegisterAsync(string installDir)
        {
            Calls.Add($"register {installDir}");
            return Throw ? Task.FromException(new InvalidOperationException("deployment failed")) : Task.CompletedTask;
        }
        public Task RemoveAsync()
        {
            Calls.Add("remove");
            return Throw ? Task.FromException(new InvalidOperationException("deployment failed")) : Task.CompletedTask;
        }
    }

    sealed class FakeLogin : ILoginItem
    {
        public bool IsEnabled { get; private set; } = true;
        public void SetEnabled(bool on) => IsEnabled = on;
    }

    [Fact]
    public async Task InstallRegistersTheSharePackage()
    {
        var share = new FakeShare();
        await new InstallHooks(share, new FakeLogin()).AfterInstallAsync(@"C:\apps\current");
        Assert.Equal([@"register C:\apps\current"], share.Calls);
    }

    [Fact]
    public async Task UpdateReRegistersTheSharePackage()
    {
        var share = new FakeShare();
        await new InstallHooks(share, new FakeLogin()).AfterUpdateAsync(@"C:\apps\current");
        Assert.Equal([@"register C:\apps\current"], share.Calls);
    }

    [Fact]
    public async Task UninstallRemovesLoginItemAndSharePackageOnly()
    {
        var data = Directory.CreateTempSubdirectory("capture-data-");
        File.WriteAllText(Path.Combine(data.FullName, "records.json"), "[]");
        var share = new FakeShare();
        var login = new FakeLogin();
        await new InstallHooks(share, login).BeforeUninstallAsync();
        Assert.False(login.IsEnabled);
        Assert.Equal(["remove"], share.Calls);
        Assert.True(File.Exists(Path.Combine(data.FullName, "records.json")), "the data folder is left alone");
        data.Delete(recursive: true);
    }

    [Fact]
    public async Task HookFailuresAreLoggedNotThrown()
    {
        var hooks = new InstallHooks(new FakeShare { Throw = true }, new FakeLogin());
        await hooks.AfterInstallAsync(@"C:\apps\current");
        await hooks.AfterUpdateAsync(@"C:\apps\current");
        await hooks.BeforeUninstallAsync();
    }

    [Fact]
    public void VersionComesFromVersionFile()
    {
        var file = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "VERSION"));
        var expected = File.ReadAllText(file).Trim();
        var info = typeof(InstallHooks).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Assert.StartsWith(expected, info);
        Assert.Matches(@"^\d+\.\d+\.\d+$", expected);
    }
}
