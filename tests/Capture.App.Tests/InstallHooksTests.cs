using Capture.App.Platform;


namespace Capture.App.Tests;

public class InstallHooksTests
{
    sealed class FakeShare : IShareRegistration
    {
        public List<string> Calls { get; } = [];
        public bool Throw { get; init; }
        public Version? Registered { get; init; }
        public int FailRemovals { get; set; }
        public Version? RegisteredVersion()
        {
            Calls.Add("version");
            return Throw ? throw new InvalidOperationException("package manager failed") : Registered;
        }
        public Task RegisterAsync(string installDir)
        {
            Calls.Add($"register {installDir}");
            return Throw ? Task.FromException(new InvalidOperationException("deployment failed")) : Task.CompletedTask;
        }
        public Task RemoveAsync()
        {
            Calls.Add("remove");
            if (FailRemovals > 0) { FailRemovals--; return Task.FromException(new InvalidOperationException("in use")); }
            return Throw ? Task.FromException(new InvalidOperationException("deployment failed")) : Task.CompletedTask;
        }
    }

    [Fact]
    public async Task InstallRegistersTheSharePackage()
    {
        var share = new FakeShare();
        await new InstallHooks(share, new FakeLoginItem()).AfterInstallAsync(@"C:\apps\current");
        Assert.Equal([@"register C:\apps\current"], share.Calls);
    }

    [Fact]
    public async Task UpdateReRegistersTheSharePackage()
    {
        var share = new FakeShare();
        await new InstallHooks(share, new FakeLoginItem()).AfterUpdateAsync(@"C:\apps\current");
        Assert.Equal([@"register C:\apps\current"], share.Calls);
    }

    [Fact]
    public async Task UninstallRemovesLoginItemAndSharePackageOnly()
    {
        // The app's own data folder, pointed at a scratch folder (no other test reads CAPTURE_DATA_DIR).
        var data = Directory.CreateTempSubdirectory("capture-data-");
        var before = Environment.GetEnvironmentVariable("CAPTURE_DATA_DIR");
        Environment.SetEnvironmentVariable("CAPTURE_DATA_DIR", data.FullName);
        try
        {
            Assert.Equal(data.FullName, Capture.App.Platform.DataFolder.Root());
            File.WriteAllText(Path.Combine(data.FullName, "records.json"), "[]");
            var share = new FakeShare();
            var login = new FakeLoginItem();
            login.SetEnabled(true);
            await new InstallHooks(share, login, TimeSpan.Zero).BeforeUninstallAsync();
            Assert.False(login.IsEnabled);
            Assert.Equal(["remove"], share.Calls);
            Assert.True(File.Exists(Path.Combine(data.FullName, "records.json")), "the data folder is left alone");
        }
        finally
        {
            Environment.SetEnvironmentVariable("CAPTURE_DATA_DIR", before);
            try { data.Delete(recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task HookFailuresAreLoggedNotThrown()
    {
        var hooks = new InstallHooks(new FakeShare { Throw = true }, new FakeLoginItem(), TimeSpan.Zero);
        await hooks.AfterInstallAsync(@"C:\apps\current");
        await hooks.AfterUpdateAsync(@"C:\apps\current");
        await hooks.BeforeUninstallAsync();
        await hooks.RefreshAsync(@"C:\apps\current", new Version(1, 0, 2, 0));
    }

    static readonly Version App = new(1, 0, 2, 0);

    [Theory]
    [InlineData("1.0.1.0", true)]
    [InlineData(null, true)]
    [InlineData("1.0.2.0", false)]
    [InlineData("1.0.3.0", false)]
    public async Task StartReRegistersAStaleOrMissingPackage(string? registered, bool registers)
    {
        // A failed update-hook registration left the old package (Executable="Capture.exe"): shares were dropped.
        var share = new FakeShare { Registered = registered is null ? null : Version.Parse(registered) };
        await new InstallHooks(share, new FakeLoginItem()).RefreshAsync(@"C:\apps\current", App);
        Assert.Equal(registers ? ["version", @"register C:\apps\current"] : ["version"], share.Calls);
    }

    [Fact]
    public async Task UninstallRetriesTheRemovalOnce()
    {
        // A share in progress holds the package; the retry removes it once that's done.
        var share = new FakeShare { FailRemovals = 1 };
        await new InstallHooks(share, new FakeLoginItem(), TimeSpan.Zero).BeforeUninstallAsync();
        Assert.Equal(["remove", "remove"], share.Calls);
    }
}

public class VersionTests
{
    [Fact]
    public void VersionComesFromVersionFile()
    {
        var file = TestPaths.Repo("VERSION");
        var expected = File.ReadAllText(file).Trim();
        var info = typeof(InstallHooks).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Assert.StartsWith(expected, info);
        Assert.Matches(@"^\d+\.\d+\.\d+$", expected);
    }
}
