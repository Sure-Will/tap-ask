using Microsoft.Win32;
using TapAsk.Core;
using Velopack;
using Velopack.Sources;
using Velopack.Locators;

namespace TapAsk;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static bool IsEnabled()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovalKey);
        return IsEnabled(CurrentExecutable(), run, approved);
    }

    internal static bool IsEnabled(string? executable, RegistryKey? run, RegistryKey? approved)
    {
        var command = CommandFor(executable);
        return command is not null &&
            string.Equals(run?.GetValue("TapAsk") as string, command, StringComparison.OrdinalIgnoreCase) &&
            !IsDisabledByWindows(approved);
    }

    private static bool IsDisabledByWindows(RegistryKey? approved) =>
        // Windows 11 also writes 1 when its startup toggle is off.
        approved?.GetValue("TapAsk") is byte[] state && state.Length > 0 && state[0] is 1 or 3 or 7;

    public static bool SetEnabled(bool enabled)
    {
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovalKey);
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
            ?? throw new IOException("无法打开登录启动项。");
        return SetEnabled(enabled, enabled ? CurrentExecutable() : null, run, approved);
    }

    // Return the effective state: updating the path must not override Windows' approval.
    internal static bool SetEnabled(bool enabled, string? executable, RegistryKey run, RegistryKey? approved)
    {
        if (!enabled)
        {
            run.DeleteValue("TapAsk", throwOnMissingValue: false);
            return false;
        }
        var command = CommandFor(executable)
            ?? throw new InvalidOperationException("找不到 TapAsk.exe 启动程序，请确认程序文件完整并从 TapAsk.exe 启动后重试。");
        run.SetValue("TapAsk", command, RegistryValueKind.String);
        return !IsDisabledByWindows(approved);
    }

    private static string? CurrentExecutable()
    {
        var root = InstallationLayout.HasVelopackMetadata(AppContext.BaseDirectory)
            ? VelopackLocator.Current.RootAppDir : null;
        return root is null ? Environment.ProcessPath : Path.Combine(root, "TapAsk.exe");
    }

    private static string? CommandFor(string? executable) =>
        executable is not null &&
        string.Equals(Path.GetFileName(executable), "TapAsk.exe", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(executable) ? $"\"{executable}\" --background" : null;

    public static void RegisterInstalledStartup()
    {
        try
        {
            RegisterInstalledStartup(VelopackLocator.Current, new SettingsStore(), () =>
                Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                    ?? throw new IOException("无法打开登录启动项。"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            NavigationLog.Write("app", "autostart", null, "registration-failed");
        }
    }

    internal static void RegisterInstalledStartup(IVelopackLocator locator, SettingsStore settings, Func<RegistryKey> openRun)
    {
        if (locator.IsPortable) return;
        var manager = new UpdateManager(new GithubSource("https://github.com/Sure-Will/tap-ask", null, false), locator: locator);
        var root = locator.RootAppDir;
        if (!manager.IsInstalled || root is null) return;
        bool previouslyAttempted = settings.AutoStartAttempted;
        if (!previouslyAttempted) settings.SaveAutoStartAttempted();
        using var run = openRun();
        // A reinstall can move the launcher. Repair an existing registration while
        // preserving a removed entry and Windows' separate StartupApproved state.
        var current = run.GetValue("TapAsk") as string;
        if (previouslyAttempted && current is null) return;
        var desired = CommandFor(Path.Combine(root, "TapAsk.exe"))
            ?? throw new IOException("找不到 TapAsk.exe 启动程序。");
        if (!string.Equals(current, desired, StringComparison.Ordinal))
            run.SetValue("TapAsk", desired, RegistryValueKind.String);
    }
}
