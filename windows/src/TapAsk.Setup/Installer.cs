using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security;
using System.Text;
using System.Xml;
using Microsoft.Win32;
using TapAsk.Core;

namespace TapAsk.Setup;

internal sealed class Installer
{
    private readonly string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private readonly string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public string? InstalledDirectory { get; }
    public string DefaultDirectory => InstalledDirectory ?? Path.Combine(local, "TapAsk");

    public Installer() => InstalledDirectory = FindInstalledDirectory();

    private string? FindInstalledDirectory()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\TapAsk");
        if (key?.GetValue("InstallLocation") is string installed && InstallDirectory.IsTapAsk(installed))
            return installed;
        var defaultDirectory = Path.Combine(local, "TapAsk");
        return InstallDirectory.IsTapAsk(defaultDirectory) ? defaultDirectory : null;
    }

    public async Task InstallAsync(string target, SetupOptions options)
    {
        // The existing app uses this same name. Keep it closed while moving browser
        // databases and while the native installer replaces an existing installation.
        using (var mutex = new Mutex(true, @"Local\TapAsk.SingleInstance", out bool acquired))
        {
            if (!acquired) throw new InvalidOperationException("请先从托盘退出 TapAsk，并关闭其他 TapAsk 安装窗口，再点击安装。");
            // Another setup may have completed while this directory dialog was open.
            target = InstallDirectory.Validate(target, local, roaming, FindInstalledDirectory());
            string temporary = Path.Combine(Path.GetTempPath(), "TapAsk-setup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);
            try
            {
                var payload = Path.Combine(temporary, "Setup.exe");
                using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("TapAsk.Setup.Payload.exe")
                    ?? throw new InvalidOperationException("安装包缺少程序文件，请重新下载安装包。"))
                using (var output = new FileStream(payload, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await resource.CopyToAsync(output);

                bool stagedHere = await Task.Run(() => WebViewDataStorage.StageLegacyData(local));
                // Extraction and profile copying may take time. Re-check the target
                // at the native installer boundary before it is allowed to replace it.
                target = InstallDirectory.Validate(target, local, roaming, FindInstalledDirectory());
                var args = new List<string> { "--silent", "--installto", target };
                if (options.Log is not null) { args.Add("--log"); args.Add(options.Log); }
                if (options.Verbose) args.Add("--verbose");
                var start = new ProcessStartInfo(payload, JoinArguments(args)) { UseShellExecute = false };
                using var process = Process.Start(start) ?? throw new Win32Exception("无法启动安装程序。");
                // Keep the app closed until Velopack finishes its install or rollback.
                await Task.Run(process.WaitForExit);
                if (process.ExitCode != 0)
                {
                    WebViewDataStorage.CancelStagedData(local, stagedHere);
                    throw new InvalidOperationException($"安装未完成（错误码 {process.ExitCode}）。请检查磁盘空间和目录写入权限后重试。");
                }
                if (!InstallDirectory.IsTapAsk(target)) throw new IOException("安装未生成完整的 TapAsk 程序，请重试。");
                WebViewDataStorage.CommitStagedData(local);
            }
            finally
            {
                await DeleteTemporaryFilesAsync(temporary);
            }
        }

        if (!options.Silent)
        {
            var start = new ProcessStartInfo(Path.Combine(target, "TapAsk.exe"), JoinArguments(options.AppArguments))
                { UseShellExecute = false };
            start.EnvironmentVariables["VELOPACK_FIRSTRUN"] = "1";
            using var launched = Process.Start(start) ?? throw new Win32Exception("安装已完成，但无法启动 TapAsk。请从开始菜单打开。");
        }
    }

    // .NET Framework has no ArgumentList. Escape backslashes before each quote
    // (including the closing quote) so Windows can reconstruct every argument.
    internal static string JoinArguments(IEnumerable<string> arguments)
    {
        var result = new StringBuilder();
        foreach (var argument in arguments)
        {
            if (result.Length > 0) result.Append(' ');
            result.Append('"');
            int slashes = 0;
            foreach (char c in argument)
            {
                if (c == '\\') { slashes++; continue; }
                result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
                slashes = 0;
            }
            result.Append('\\', slashes * 2).Append('"');
        }
        return result.ToString();
    }

    internal static async Task DeleteTemporaryFilesAsync(string directory)
    {
        // Windows can briefly retain the executable image after the child process
        // exits. Retry only the observed access/sharing errors, with a fixed deadline.
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try { Directory.Delete(directory, recursive: true); return; }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) &&
                (ex.HResult & 0xffff) is (5 or 32) && elapsed.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(100);
            }
        }
    }

    public static bool IsExpectedFailure(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or NotSupportedException or Win32Exception or SecurityException or XmlException;
}
