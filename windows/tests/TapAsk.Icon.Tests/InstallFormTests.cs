using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using TapAsk.Setup;
using Xunit;

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public sealed class InstallFormTests
{
    [Fact]
    public void CustomDirectoryReachesInstallerAndSuccessfulInstallClosesTheDialog()
    {
        Run(() =>
        {
            string? received = null;
            using var form = new InstallForm(@"C:\Default\TapAsk", false, path => { received = path; return Task.CompletedTask; });
            form.DirectoryText = @"D:\应用和工具\TapAsk";
            InvokeInstall(form).GetAwaiter().GetResult();
            Assert.Equal(@"D:\应用和工具\TapAsk", received);
            Assert.True(form.Installed);
        });
    }

    [Fact]
    public void FailureKeepsTheChosenDirectoryAndAllowsRetry()
    {
        Run(() =>
        {
            int calls = 0;
            using var form = new InstallForm(@"D:\Apps\TapAsk", false, _ => ++calls == 1
                ? Task.FromException(new IOException("磁盘空间不足")) : Task.CompletedTask);
            InvokeInstall(form).GetAwaiter().GetResult();
            Assert.False(form.Installed);
            Assert.Equal(@"D:\Apps\TapAsk", form.DirectoryText);
            var status = (Label)typeof(InstallForm).GetField("status", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
            Assert.Equal("磁盘空间不足", status.Text);
            InvokeInstall(form).GetAwaiter().GetResult();
            Assert.True(form.Installed);
        });
    }

    [Fact]
    public void CancellingWithoutInstallingHasNoSideEffects()
    {
        Run(() =>
        {
            int calls = 0;
            using var form = new InstallForm(@"D:\Apps\TapAsk", false, _ => { calls++; return Task.CompletedTask; });
            form.Show();
            form.CancelButton!.PerformClick();
            Assert.True(form.IsDisposed);
            Assert.False(form.Installed);
            Assert.Equal(0, calls);
        });
    }

    [Fact]
    public async Task TemporaryPayloadCleanupWaitsForTheFileToBeReleased()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tapask-setup-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var stream = new FileStream(Path.Combine(directory, "Setup.exe"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var cleanup = Installer.DeleteTemporaryFilesAsync(directory);
            Assert.False(cleanup.IsCompleted);
            stream.Dispose();
            await cleanup.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(Directory.Exists(directory));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void LargeTextAndWrappedErrorsKeepActionsInsideTheWindow()
    {
        Run(() =>
        {
            using var form = new InstallForm(@"D:\Apps\TapAsk", false, _ => Task.FromException(
                new IOException("无法写入所选目录。请选择可写的本地文件夹，再重新安装。旧数据已经保留。")));
            using var font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 18);
            form.Font = font;
            form.Show();
            InvokeInstall(form).GetAwaiter().GetResult();
            form.PerformLayout();
            foreach (var field in new[] { "install", "cancel", "status" })
            {
                var control = (Control)typeof(InstallForm).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
                var bounds = form.RectangleToClient(control.Parent!.RectangleToScreen(control.Bounds));
                Assert.True(form.ClientRectangle.Contains(bounds), $"{field} is clipped: {bounds} outside {form.ClientRectangle}.");
            }
        });
    }

    [Fact]
    public void CommandLineKeepsPathsAndApplicationArgumentsAsSeparateValues()
    {
        var options = SetupOptions.Parse(["--silent", "--installto", @"D:\My Apps\TapAsk", "--log", @"D:\Logs\install log.txt", "--", "--background"]);
        Assert.True(options.Silent);
        Assert.Equal(@"D:\My Apps\TapAsk", options.Directory);
        Assert.Equal(@"D:\Logs\install log.txt", options.Log);
        Assert.Equal(["--background"], options.AppArguments);
        Assert.Throws<ArgumentException>(() => SetupOptions.Parse(["--installto"]));
        Assert.Throws<ArgumentException>(() => SetupOptions.Parse(["--unknown"]));
    }

    [Fact]
    public void WindowsReceivesTheOriginalPathsAndForwardedArguments()
    {
        string[] expected = ["--installto", @"D:\应用 软件\TapAsk\", "--log", @"D:\日志\安装 1.txt",
            "--", "", "--background", "a\"b", "one\\\"two", @"ends\\"];
        var argv = CommandLineToArgvW("Setup.exe " + Installer.JoinArguments(expected), out int count);
        Assert.NotEqual(IntPtr.Zero, argv);
        try
        {
            Assert.Equal(expected.Length + 1, count);
            for (int i = 0; i < expected.Length; i++)
                Assert.Equal(expected[i], Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, (i + 1) * IntPtr.Size)));
        }
        finally { Marshal.FreeHGlobal(argv); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    private static Task InvokeInstall(InstallForm form) =>
        (Task)typeof(InstallForm).GetMethod("InstallAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null)!;

    private static void Run(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { test(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Installer form check did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
