using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using TapAsk;
using Xunit;

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public class NativeTrayMenuInteractionTests
{
    [Fact]
    public void KeepOpenActionUpdatesTheDisplayedMenuAndEscapeClosesIt()
    {
        OnSta(() =>
        {
            using var foreground = new Form { ShowInTaskbar = false };
            foreground.Show(); foreground.Activate(); Application.DoEvents();
            using var menu = new NativeTrayMenu(_ => true);
            int checks = 0;
            bool remainedOpen = false;
            string? displayed = null;
            Exception? timerError = null;
            using var timer = new System.Windows.Forms.Timer { Interval = 200 };
            int ticks = 0;
            timer.Tick += (_, _) =>
            {
                try
                {
                    ticks++;
                    if (ticks == 1) { PostKey(menu.Handle, 0x28); PostKey(menu.Handle, 0x0D); }
                    else if (checks == 1)
                    {
                        var handle = ActiveMenu(menu);
                        var text = new StringBuilder(128);
                        GetMenuString(handle, 1, text, text.Capacity, 0);
                        displayed = text.ToString();
                        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
                        remainedOpen = GetGUIThreadInfo(GetCurrentThreadId(), ref info) && (info.Flags & 4) != 0;
                        timer.Stop();
                        PostKey(menu.Handle, 0x1B);
                    }
                    else if (ticks >= 12) { timer.Stop(); EndMenu(); }
                }
                catch (Exception ex) { timerError = ex; timer.Stop(); EndMenu(); }
            };
            timer.Start();
            var work = Screen.PrimaryScreen!.WorkingArea;
            var selected = menu.Show(new Point(work.Right - 25, work.Bottom - 25),
            [
                new TrayMenuItem("检查更新…", () =>
                {
                    checks++;
                    menu.UpdateItem("check", new TrayMenuItem("正在检查更新…", Enabled: false, Key: "check", KeepOpen: true));
                }, Key: "check", KeepOpen: true),
                new TrayMenuItem("其他项目", () => { })
            ]);
            timer.Stop();
            if (timerError is not null) ExceptionDispatchInfo.Capture(timerError).Throw();
            Assert.Null(selected);
            Assert.Equal(1, checks);
            Assert.True(remainedOpen);
            Assert.Equal("正在检查更新…", displayed);
            Assert.False(menu.HasItem("check"));
            menu.UpdateItem("check", new TrayMenuItem("已是最新版本"));
        });
    }

    [Fact]
    public void ACompletedUpdateCanReplaceTheCheckActionWithAnOrdinaryMenuAction()
    {
        OnSta(() =>
        {
            using var foreground = new Form { ShowInTaskbar = false };
            foreground.Show(); foreground.Activate(); Application.DoEvents();
            using var menu = new NativeTrayMenu(_ => true);
            int checks = 0, installs = 0;
            Exception? timerError = null;
            using var timer = new System.Windows.Forms.Timer { Interval = 200 };
            int ticks = 0;
            bool installSelected = false;
            timer.Tick += (_, _) =>
            {
                try
                {
                    ticks++;
                    if (ticks == 1) { PostKey(menu.Handle, 0x28); PostKey(menu.Handle, 0x0D); }
                    else if (!installSelected && checks == 1)
                    {
                        installSelected = true;
                        menu.UpdateItem("check", new TrayMenuItem("立即安装并重启", () => installs++, Key: "check"));
                        PostKey(menu.Handle, 0x28); PostKey(menu.Handle, 0x0D);
                    }
                    else if (ticks >= 12) { timer.Stop(); EndMenu(); }
                }
                catch (Exception ex) { timerError = ex; timer.Stop(); EndMenu(); }
            };
            timer.Start();
            var work = Screen.PrimaryScreen!.WorkingArea;
            var selected = menu.Show(new Point(work.Right - 25, work.Bottom - 25),
            [
                new TrayMenuItem("检查更新…", () =>
                {
                    checks++;
                    menu.UpdateItem("check", new TrayMenuItem("正在检查更新…", Enabled: false, Key: "check", KeepOpen: true));
                }, Key: "check", KeepOpen: true)
            ]);
            timer.Stop();
            if (timerError is not null) ExceptionDispatchInfo.Capture(timerError).Throw();
            Assert.Equal(1, checks);
            Assert.Equal(0, installs);
            Assert.NotNull(selected);
            selected!();
            Assert.Equal(1, installs);
        });
    }

    [Fact]
    public void ClosingTheMenuDoesNotCancelTheCheckOrReopenTheMenu()
    {
        OnSta(() =>
        {
            using var foreground = new Form { ShowInTaskbar = false };
            foreground.Show(); foreground.Activate(); Application.DoEvents();
            using var menu = new NativeTrayMenu(_ => true);
            var finishCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool started = false, completed = false;
            using var timer = new System.Windows.Forms.Timer { Interval = 200 };
            int ticks = 0;
            timer.Tick += (_, _) =>
            {
                ticks++;
                if (ticks == 1) { PostKey(menu.Handle, 0x28); PostKey(menu.Handle, 0x0D); }
                else if (started) { timer.Stop(); PostKey(menu.Handle, 0x1B); }
                else if (ticks >= 12) { timer.Stop(); EndMenu(); }
            };
            timer.Start();
            var work = Screen.PrimaryScreen!.WorkingArea;
            var selected = menu.Show(new Point(work.Right - 25, work.Bottom - 25),
            [
                new TrayMenuItem("检查更新…", async () =>
                {
                    started = true;
                    menu.UpdateItem("check", new TrayMenuItem("正在检查更新…", Enabled: false, Key: "check", KeepOpen: true));
                    await finishCheck.Task;
                    menu.UpdateItem("check", new TrayMenuItem("已是最新版本"));
                    completed = true;
                }, Key: "check", KeepOpen: true)
            ]);
            timer.Stop();
            Assert.Null(selected);
            Assert.True(started);
            Assert.False(menu.HasItem("check"));
            finishCheck.SetResult();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!completed && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(10); }
            Assert.True(completed);
            Assert.False(menu.HasItem("check"));
        });
    }

    private static IntPtr ActiveMenu(NativeTrayMenu menu)
    {
        var field = typeof(NativeTrayMenu).GetField("activeMenu", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return Assert.IsType<NativeTrayMenu.MenuHandle>(field.GetValue(menu)).DangerousGetHandle();
    }

    private static void PostKey(IntPtr window, int key)
    {
        PostMessage(window, 0x0100, new IntPtr(key), IntPtr.Zero);
        PostMessage(window, 0x0101, new IntPtr(key), IntPtr.Zero);
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Native menu interaction did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rectangle CaretRect;
    }

    [DllImport("user32.dll", EntryPoint = "GetMenuStringW", CharSet = CharSet.Unicode)]
    private static extern int GetMenuString(IntPtr menu, uint item, StringBuilder text, int maxCount, uint flags);
    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool EndMenu();
}
