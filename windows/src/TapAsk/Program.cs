using System.Runtime.InteropServices;
using TapAsk.Core;
using Velopack;

namespace TapAsk;

internal static class Program
{
    internal static uint ShowExistingMessage { get; private set; }

    [STAThread]
    private static void Main(string[] args)
    {
        bool installedLayout = InstallationLayout.HasVelopackMetadata(AppContext.BaseDirectory);
        if (installedLayout)
            VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        ShowExistingMessage = RegisterWindowMessage("TapAsk.ShowExisting.37B357B3");
        using var mutex = new Mutex(true, @"Local\TapAsk.SingleInstance", out bool firstInstance);
        if (!firstInstance)
        {
            if (!args.Contains("--background", StringComparer.Ordinal))
                PostMessage(new IntPtr(0xffff), ShowExistingMessage, IntPtr.Zero, IntPtr.Zero);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            WebViewDataStorage.Prepare(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("无法准备网页数据。旧数据已保留，请确认 TapAsk 已完全退出、磁盘有可用空间且数据目录可写，再重新打开。",
                "TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (installedLayout) StartupRegistration.RegisterInstalledStartup();
        Application.Run(new MainForm(args.Contains("--background", StringComparer.Ordinal)));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
