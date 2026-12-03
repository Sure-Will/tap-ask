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
        var root = Path.Combine(directory, "Old", "TapAsk");
        CreateLauncher(root);
        var first = InstalledAt(root);

        StartupRegistration.RegisterInstalledStartup(first, new SettingsStore(SettingsPath), OpenRun);

        Assert.Equal(Command(Path.Combine(root, "TapAsk.exe")), run.GetValue("TapAsk"));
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
        var root = Path.Combine(directory, "应用 工具", "TapAsk");
        var executable = CreateLauncher(root);
        var installed = InstalledAt(root);
        string expected = Command(executable);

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

    [Fact]
    public void ManualEnableUsesQuotedCurrentLauncherAndBackgroundArgument()
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        string executable = CreateLauncher(Path.Combine(directory, "应用 工具"));

        Assert.True(StartupRegistration.SetEnabled(true, executable, run, null));

        Assert.Equal(Command(executable), run.GetValue("TapAsk"));
        Assert.Equal(RegistryValueKind.String, run.GetValueKind("TapAsk"));
        Assert.True(StartupRegistration.IsEnabled(executable, run, null));
        Assert.True(StartupRegistration.IsEnabled(executable.ToUpperInvariant(), run, null));
    }

    [Fact]
    public void MovedPortableRequiresExplicitEnableAndThenUsesNewPath()
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        string oldRoot = Path.Combine(directory, "Original");
        string oldExecutable = CreateLauncher(oldRoot);
        Assert.True(StartupRegistration.SetEnabled(true, oldExecutable, run, null));
        string newRoot = Path.Combine(directory, "移动 目录");
        Directory.Move(oldRoot, newRoot);
        string executable = Path.Combine(newRoot, "TapAsk.exe");
        var portable = DispatchProxy.Create<IVelopackLocator, PortableLocatorProxy>();
        ((PortableLocatorProxy)portable).Inner = InstalledAt(newRoot);

        StartupRegistration.RegisterInstalledStartup(portable, new SettingsStore(SettingsPath), OpenRun);

        Assert.Equal(Command(oldExecutable), run.GetValue("TapAsk"));
        Assert.False(StartupRegistration.IsEnabled(executable, run, null));
        Assert.True(StartupRegistration.SetEnabled(true, executable, run, null));
        Assert.Equal(Command(executable), run.GetValue("TapAsk"));
        Assert.True(StartupRegistration.IsEnabled(executable, run, null));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(3, 2)]
    [InlineData(7, 2)]
    public void ManualEnableRepairsPathButPreservesWindowsDisabledState(byte state, byte enabledState)
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        using var approved = run.CreateSubKey("Approval");
        byte[] disabled = [state, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
        approved.SetValue("TapAsk", disabled, RegistryValueKind.Binary);
        run.SetValue("TapAsk", Command(Path.Combine(directory, "Old", "TapAsk.exe")));
        string executable = CreateLauncher(Path.Combine(directory, "Current"));

        Assert.False(StartupRegistration.SetEnabled(true, executable, run, approved));

        Assert.Equal(Command(executable), run.GetValue("TapAsk"));
        Assert.Equal(disabled, (byte[])approved.GetValue("TapAsk")!);
        Assert.False(StartupRegistration.IsEnabled(executable, run, approved));
        approved.SetValue("TapAsk", new byte[12] { enabledState, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        Assert.True(StartupRegistration.IsEnabled(executable, run, approved));
    }

    [Fact]
    public void ValidOtherCopyIsNotShownAsEnabledOrChangedUntilExplicitEnable()
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        string other = CreateLauncher(Path.Combine(directory, "Other"));
        string executable = CreateLauncher(Path.Combine(directory, "Current"));
        run.SetValue("TapAsk", Command(other));

        Assert.False(StartupRegistration.IsEnabled(executable, run, null));
        Assert.Equal(Command(other), run.GetValue("TapAsk"));
        Assert.True(StartupRegistration.SetEnabled(true, executable, run, null));
        Assert.Equal(Command(executable), run.GetValue("TapAsk"));
    }

    [Fact]
    public void MissingLauncherIsNotShownAsEnabledAndCannotReplaceAnExistingEntry()
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        string executable = Path.Combine(directory, "Missing", "TapAsk.exe");
        run.SetValue("TapAsk", Command(executable));
        Assert.False(StartupRegistration.IsEnabled(executable, run, null));
        string other = CreateLauncher(Path.Combine(directory, "Other"));
        run.SetValue("TapAsk", Command(other));

        Assert.Throws<InvalidOperationException>(() => StartupRegistration.SetEnabled(true, executable, run, null));

        Assert.Equal(Command(other), run.GetValue("TapAsk"));
    }

    [Fact]
    public void ManualDisableRemovesEntryWithoutNeedingLauncherOrChangingWindowsApproval()
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        using var approved = run.CreateSubKey("Approval");
        byte[] disabled = [3, 0, 0, 0];
        approved.SetValue("TapAsk", disabled, RegistryValueKind.Binary);
        run.SetValue("TapAsk", "stale command");
        run.SetValue("OtherApp", "leave unchanged");

        Assert.False(StartupRegistration.SetEnabled(false, null, run, approved));

        Assert.Null(run.GetValue("TapAsk"));
        Assert.Equal("leave unchanged", run.GetValue("OtherApp"));
        Assert.Equal(disabled, (byte[])approved.GetValue("TapAsk")!);
    }

    [Fact]
    public void InstalledRegistrationDoesNotWriteAMissingLauncher()
    {
        using var run = Registry.CurrentUser.CreateSubKey(keyPath);
        var installed = InstalledAt(Path.Combine(directory, "Missing"));

        Assert.Throws<IOException>(() => StartupRegistration.RegisterInstalledStartup(installed,
            new SettingsStore(SettingsPath), OpenRun));

        Assert.Null(run.GetValue("TapAsk"));
        Assert.True(new SettingsStore(SettingsPath).AutoStartAttempted);
    }

    private static string CreateLauncher(string root)
    {
        Directory.CreateDirectory(root);
        string executable = Path.Combine(root, "TapAsk.exe");
        File.WriteAllBytes(executable, []);
        return executable;
    }

    private static string Command(string executable) => $"\"{executable}\" --background";

    [Theory]
    [InlineData(true, false, "Windows 已关闭 TapAsk 的登录启动")]
    [InlineData(true, true, "登录时启动已开启")]
    [InlineData(false, false, "登录时启动已关闭")]
    public void PreferenceWriteFailureStillReportsTheAppliedStartupState(bool enabled, bool effective, string expected)
    {
        var settings = new SettingsStore(SettingsPath);
        // A directory at the atomic-write destination makes saving fail deterministically.
        Directory.CreateDirectory(SettingsPath + ".tmp");

        var result = MainForm.SaveStartupPreference(settings, enabled, effective);

        Assert.True(result.SaveFailed);
        Assert.Contains(expected, result.Message);
        Assert.Contains("自启偏好未能保存", result.Message);
        if (enabled && !effective) Assert.Contains("设置 > 应用 > 启动", result.Message);
        Assert.False(File.Exists(SettingsPath));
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
