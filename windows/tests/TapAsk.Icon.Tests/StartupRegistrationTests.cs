using System.Reflection;
using Microsoft.Win32;
using TapAsk;
using Velopack.Locators;
using Xunit;

namespace TapAsk.WindowsTests;

public sealed class StartupRegistrationTests : IDisposable
{
    private readonly string keyPath = @"Software\TapAsk.Tests\" + Guid.NewGuid().ToString("N");
    private readonly string directory = Path.Combine(Path.GetTempPath(), "tapask-startup-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(directory, "settings.json");
    private RegistryKey OpenRun() => Registry.CurrentUser.OpenSubKey(keyPath, writable: true)!;

    [Fact]
    public void FirstNormalStartRegistersAndALaterUserRemovalIsPreserved()
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        run.SetValue("OtherApp", "leave unchanged");
        var first = InstalledAt(@"C:\Old\TapAsk");

        StartupRegistration.RegisterInstalledStartup(first, new SettingsStore(SettingsPath), OpenRun);

        Assert.Equal("\"C:\\Old\\TapAsk\\TapAsk.exe\" --background", run.GetValue("TapAsk"));
        Assert.True(new SettingsStore(SettingsPath).AutoStartAttempted);
        run.DeleteValue("TapAsk");

        StartupRegistration.RegisterInstalledStartup(InstalledAt(@"D:\新目录\TapAsk"), new SettingsStore(SettingsPath), OpenRun);

        Assert.Null(run.GetValue("TapAsk"));
        Assert.Equal("leave unchanged", run.GetValue("OtherApp"));
    }

    [Fact]
    public void NormalStartRepairsMovedLauncherOnceAndPreservesWindowsDisabledState()
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        using var approved = run.CreateSubKey("StartupApproved");
        byte[] disabled = [3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        approved.SetValue("TapAsk", disabled, RegistryValueKind.Binary);
        run.SetValue("TapAsk", "\"C:\\Old\\TapAsk.exe\" --background");
        new SettingsStore(SettingsPath).SaveAutoStartAttempted();
        var installed = InstalledAt(@"D:\应用 工具\TapAsk");
        const string expected = "\"D:\\应用 工具\\TapAsk\\TapAsk.exe\" --background";

        StartupRegistration.RegisterInstalledStartup(installed, new SettingsStore(SettingsPath), OpenRun);

        Assert.Equal(expected, run.GetValue("TapAsk"));
        Assert.Equal(disabled, (byte[])approved.GetValue("TapAsk")!);

        // The type changes to String if the same value is written again.
        run.SetValue("TapAsk", expected, RegistryValueKind.ExpandString);
        StartupRegistration.RegisterInstalledStartup(installed, new SettingsStore(SettingsPath), OpenRun);

        Assert.Equal(expected, run.GetValue("TapAsk"));
        Assert.Equal(RegistryValueKind.ExpandString, run.GetValueKind("TapAsk"));
        Assert.Equal(disabled, (byte[])approved.GetValue("TapAsk")!);
    }

    [Fact]
    public void PortableStartDoesNotRegisterOrMarkAnAttempt()
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        run.SetValue("OtherApp", "leave unchanged");
        var portable = DispatchProxy.Create<IVelopackLocator, PortableLocatorProxy>();
        ((PortableLocatorProxy)portable).Inner = InstalledAt(@"D:\TapAsk Portable");
        bool openedRun = false;

        StartupRegistration.RegisterInstalledStartup(portable, new SettingsStore(SettingsPath), () =>
        {
            openedRun = true;
            return OpenRun();
        });

        Assert.False(openedRun);
        Assert.False(File.Exists(SettingsPath));
        Assert.Null(run.GetValue("TapAsk"));
        Assert.Equal("leave unchanged", run.GetValue("OtherApp"));
    }

    [Fact]
    public void FailedRegistryAccessStillRecordsTheFirstAttempt()
    {
        var installed = InstalledAt(@"D:\TapAsk");

        Assert.Throws<IOException>(() => StartupRegistration.RegisterInstalledStartup(installed,
            new SettingsStore(SettingsPath), () => throw new IOException("registry unavailable")));

        Assert.True(new SettingsStore(SettingsPath).AutoStartAttempted);
    }

    private static IVelopackLocator InstalledAt(string root) => new TestVelopackLocator(
        "TapAsk", "0.1.14", Path.Combine(root, "packages"), Path.Combine(root, "current"), root,
        Path.Combine(root, "Update.exe"), "win", null, null, Path.Combine(root, "current", "TapAsk.exe"));

    public class PortableLocatorProxy : DispatchProxy
    {
        public IVelopackLocator Inner { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == "get_IsPortable" ? true : method.Invoke(Inner, args);
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
