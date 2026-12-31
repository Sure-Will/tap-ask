using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using TapAsk.Core;

namespace TapAsk;

internal sealed class MainForm : Form
{
    private const int WmHotkey = 0x0312, WsExToolWindow = 0x80;
    private const int WmNcCalcSize = 0x0083, WmNcHitTest = 0x0084, WmNcLButtonDown = 0x00A1, WmEnterSizeMove = 0x0231;
    private const int WmQueryEndSession = 0x0011, WmEndSession = 0x0016;
    private const string CheckUpdateKey = "check-update", InstallUpdateKey = "install-update";
    private readonly NotifyIcon tray;
    private Icon trayIcon;
    private readonly NativeTrayMenu menu = new();
    private readonly Panel pageHost = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(30, 30, 30) };
    private readonly Panel loadOverlay = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(30, 30, 30), Visible = false };
    private readonly Label loadMessage = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White };
    private readonly Button retryButton = new() { Text = "重试", AutoSize = true, Anchor = AnchorStyles.None, Visible = false };
    private readonly System.Windows.Forms.Timer maintenanceTimer = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer noticeTimer = new() { Interval = 4500 };
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60 * 60 * 1000 };
    private readonly Label noticeLabel = new() { Dock = DockStyle.Top, Height = 36, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, BackColor = Color.FromArgb(55, 55, 55), AutoEllipsis = true, Visible = false };
    private readonly Label originLabel = new() { Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, BackColor = Color.FromArgb(45, 45, 45), AutoEllipsis = true, Visible = false };
    private readonly NavigationNoticeGate noticeGate = new();
    private readonly ProviderCatalog catalog;
    private readonly SettingsStore settings;
    private readonly AppUpdater updater;
    private readonly Dictionary<string, ProviderSession> sessions = new(StringComparer.Ordinal);
    private readonly SessionRetentionPolicy retention = new();
    private Provider[] providers;
    private Provider provider;
    private CoreWebView2Environment? environment;
    private LoginPopup? loginPopup;
    private Uri? interruptedLoginUrl;
    private ShortcutSettingsForm? shortcutSettings;
    private SettingsPopup? settingsPopup;
    private GlobalShortcut shortcut;
    private int hotkeyId = 1;
    private LayeredOverlayForm[] frameOverlays = [];
    private InfoOverlayForm? originOverlay, noticeOverlay, loadingOverlay;
    private bool hotkeyRegistered, quitting;
    private bool sessionEnding, browserRecoveryPending;
    private bool installUpdateOnExit, startHiddenAfterUpdate;
    private bool suppressInitialShow;
    private bool expanded;
    private Task browserFrame = Task.CompletedTask;
    private ResizePreviewForm? idleSurface, preparedResize, transition, sizingViewport;
    private bool previewClaimed;
    private bool suppressPopupFocus;
    private bool environmentStarted;
    private IntPtr previousForeground;

    public MainForm(bool startHidden = false, SettingsStore? settingsStore = null, ProviderCatalog? providerCatalog = null)
    {
        suppressInitialShow = startHidden;
        settings = settingsStore ?? new SettingsStore();
        updater = new AppUpdater(settings);
        updater.StateChanged += OnUpdateStateChanged;
        Text = "TapAsk";
        BackColor = pageHost.BackColor;
        ClientSize = new Size(480, 720);
        MinimumSize = new Size(360, 480);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        TopMost = true;
        catalog = providerCatalog ?? ProviderCatalog.Load(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "providers.json")));
        providers = ProviderOrder.Ordered(catalog.Providers, settings.GetProviderOrder());
        shortcut = settings.GetGlobalShortcut();
        provider = ProviderSelection.Restored(providers, settings.GetLastProviderId())
            ?? throw new InvalidDataException("服务商目录必须至少包含一个服务商。");
        settings.SaveLastProviderId(provider.Id);
        retention.DidDisplay(provider.Id, Now());
        Controls.Add(pageHost);
        noticeTimer.Tick += (_, _) => { noticeTimer.Stop(); noticeLabel.Visible = false; RefreshInfoOverlays(); };
        loadOverlay.Controls.Add(retryButton);
        loadOverlay.Controls.Add(loadMessage);
        retryButton.BringToFront();
        loadOverlay.Resize += (_, _) => retryButton.Location = new Point((loadOverlay.Width - retryButton.Width) / 2, loadOverlay.Height / 2 + 32);
        retryButton.Click += (_, _) => ActiveSession?.Reload();
        trayIcon = StatusIcon.Create();
        tray = new NotifyIcon { Icon = trayIcon, Text = "TapAsk — 单击呼出，右键菜单", Visible = true };
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) TogglePanel();
            else if (e.Button == MouseButtons.Right) ShowTrayMenu(Cursor.Position);
        };
        Shown += (_, _) => PlaceOnCursorScreen();
        Shown += (_, _) =>
        {
            var dragHandle = new DragHandleForm(this);
            dragHandle.PressStarted += PrepareResize;
            dragHandle.ToggleExpansionRequested += ToggleExpansion;
            frameOverlays = [
                new ResizeBorderForm(this, FrameHit.Top), new ResizeBorderForm(this, FrameHit.Bottom),
                new ResizeBorderForm(this, FrameHit.Left), new ResizeBorderForm(this, FrameHit.Right),
                dragHandle
            ];
            foreach (var overlay in frameOverlays) { overlay.Show(this); overlay.UpdatePosition(); }
            originOverlay = new InfoOverlayForm(this); originOverlay.InitializeOverlay();
            noticeOverlay = new InfoOverlayForm(this); noticeOverlay.InitializeOverlay();
            loadingOverlay = new InfoOverlayForm(this, centered: true, retry: () => ActiveSession?.Reload()); loadingOverlay.InitializeOverlay();
            RefreshInfoOverlays();
        };
        Deactivate += (_, _) => CancelResize();
        Move += (_, _) =>
        {
            CancelResize();
            // A size change delivers Move before Resize. Position the overlays once.
            if (sizingViewport is null && pageHost.Size == ClientSize) UpdateOverlays();
        };
        Resize += (_, _) => { CancelResize(); if (sizingViewport is null) UpdateOverlays(); };
        DpiChanged += (_, _) =>
        {
            CancelResize();
            UpdateOverlays();
            // WinForms applies the suggested DPI-scaled bounds after this event.
            if (expanded) BeginInvoke(() =>
            {
                if (expanded && Visible && !Stopping) Bounds = PreparePanelBounds(Screen.FromControl(this), expanded);
            });
        };
        VisibleChanged += (_, _) =>
        {
            if (Stopping) return;
            if (!Visible) CancelResize();
            foreach (var session in sessions.Values) session.SetMemoryTarget(Visible);
            loginPopup?.SetMemoryTarget(Visible);
            RefreshInfoOverlays();
            foreach (var overlay in frameOverlays)
                if (Visible) overlay.Show(this); else overlay.Hide();
            if (Visible) UpdateOverlays();
        };
        ResizeEnd += (_, _) => SaveFrame();
        maintenanceTimer.Tick += (_, _) =>
        {
            if (Stopping) return;
            var now = Now();
            ReleaseSession(retention.Expire(now));
            foreach (var retainedSession in sessions.Values.ToArray()) retainedSession.CheckTimeout(now);
            if (ActiveSession is { } session && (session.Initializing || session.Loading)) SessionChanged(session);
            UpdateMaintenanceTimer();
        };
        updateTimer.Tick += async (_, _) => { if (!Stopping) await updater.CheckIfDueAsync(); };
        updateTimer.Start();
    }

    private ProviderSession? ActiveSession => sessions.GetValueOrDefault(provider.Id);
    private bool Stopping => quitting || sessionEnding || IsDisposed || Disposing;
    internal bool IsEndingSession => sessionEnding;
    internal bool IsActiveSession(ProviderSession session) => Visible && !Stopping && ActiveSession == session;
    internal bool CanFocusComposer(ProviderSession session) => IsActiveSession(session) &&
        loginPopup is not { IsDisposed: false } && GetForegroundWindow() == Handle;
    private static TimeSpan Now() => Stopwatch.GetElapsedTime(0);

    protected override CreateParams CreateParams
    {
        get { var value = base.CreateParams; value.ExStyle |= WsExToolWindow; return value; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int roundCorners = 2;
        DwmSetWindowAttribute(Handle, 33, ref roundCorners, sizeof(int));
        hotkeyRegistered = RegisterHotKey(Handle, hotkeyId, (uint)shortcut.Modifiers | 0x4000, shortcut.Key);
        NavigationLog.Write(provider.Id, "hotkey-register", null, hotkeyRegistered ? "registered" : "failed");
        if (!hotkeyRegistered)
            BeginInvoke(() => MessageBox.Show(this, $"无法注册 {shortcut}。请检查其他程序是否占用了该快捷键；仍可使用托盘图标。", "TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Warning));
        StartEnvironment();
    }

    private void StartEnvironment()
    {
        if (environmentStarted) return;
        environmentStarted = true;
        BeginInvoke(async () => { await InitializeEnvironmentAsync(); if (!Stopping) await updater.CheckIfDueAsync(); });
    }

    protected override void SetVisibleCore(bool value)
    {
        if (value && suppressInitialShow)
        {
            suppressInitialShow = false;
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
            return;
        }
        base.SetVisibleCore(value);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (hotkeyRegistered) UnregisterHotKey(Handle, hotkeyId);
        hotkeyRegistered = false;
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmEnterSizeMove) CancelResize();
        if (message.Msg == WmQueryEndSession)
        {
            sessionEnding = true;
            foreach (var session in sessions.Values) session.CancelComposerFocus();
            base.WndProc(ref message);
            if (message.Result == IntPtr.Zero) ResumeAfterCancelledShutdown();
            return;
        }
        if (message.Msg == WmEndSession)
        {
            if (message.WParam != IntPtr.Zero)
            {
                sessionEnding = quitting = true;
                SaveStateForSystemExit();
                updater.Stop();
                base.WndProc(ref message);
            }
            else
            {
                base.WndProc(ref message);
                ResumeAfterCancelledShutdown();
            }
            return;
        }
        if (message.Msg == WmNcCalcSize && message.WParam != IntPtr.Zero) { message.Result = IntPtr.Zero; return; }
        if (expanded && message.Msg == WmNcLButtonDown &&
            message.WParam.ToInt32() is >= (int)FrameHit.Left and <= (int)FrameHit.BottomRight)
        {
            // ResizeEnd also fires after moving. Only a completed edge drag replaces the normal size.
            var before = Size;
            base.WndProc(ref message);
            if (Size != before && !Stopping)
            {
                expanded = false;
                SaveFrame();
            }
            return;
        }
        if (message.Msg == WmNcHitTest)
        {
            base.WndProc(ref message);
            if (message.Result.ToInt32() == (int)FrameHit.Client)
            {
                long coordinates = message.LParam.ToInt64();
                var point = PointToClient(new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16))));
                int border = Math.Max(1, (int)Math.Round(6 * DeviceDpi / 96.0));
                message.Result = new IntPtr((int)WindowFrameHitTest.At(ClientSize.Width, ClientSize.Height, point.X, point.Y, border));
            }
            return;
        }
        if (message.Msg == WmHotkey && message.WParam.ToInt32() == hotkeyId)
        {
            if (shortcutSettings is not null) { shortcutSettings.RecordShortcut(shortcut); return; }
            NavigationLog.Write(provider.Id, "hotkey", null, Visible ? "hide" : "show");
            TogglePanel(); return;
        }
        if ((uint)message.Msg == Program.ShowExistingMessage) { ShowPanel(); return; }
        base.WndProc(ref message);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => HandleWebShortcut(keyData) || base.ProcessCmdKey(ref msg, keyData);

    internal bool HandleWebShortcut(Keys keyData)
    {
        if ((keyData & Keys.Modifiers) != Keys.Control) return false;
        var key = keyData & Keys.KeyCode;
        if (key >= Keys.D1 && key <= Keys.D6)
        {
            var index = (int)key - (int)Keys.D1;
            if (index < providers.Length) SwitchProvider(providers[index]);
            return true;
        }
        if (key == Keys.R) { ActiveSession?.Reload(); return true; }
        if (key == Keys.Oemcomma) { ShowShortcutSettings(); return true; }
        return false;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.WindowsShutDown)
        {
            // WM_QUERYENDSESSION must return promptly. Saving and cancellation belong
            // to WM_ENDSESSION, and a system shutdown must not launch an update installer.
            base.OnFormClosing(e);
            e.Cancel = false;
            return;
        }
        if (sessionEnding) { e.Cancel = true; return; }
        if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HidePanel(); }
        else
        {
            ActiveSession?.SaveCurrentPage();
            SaveFrame();
            try
            {
                if (!updater.PrepareExit(installUpdateOnExit, startHiddenAfterUpdate))
                {
                    e.Cancel = true;
                    quitting = installUpdateOnExit = false;
                    MessageBox.Show("更新尚未准备好，请稍后再试。", "TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or COMException
                or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                NavigationLog.Write("app", "update-apply", null, ex.GetType().Name);
                if (installUpdateOnExit)
                {
                    e.Cancel = true;
                    quitting = installUpdateOnExit = false;
                    MessageBox.Show("无法启动更新，请稍后再试。", "TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            quitting = true;
            updater.Stop();
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            CancelResize();
            maintenanceTimer.Dispose();
            noticeTimer.Dispose();
            updateTimer.Dispose();
            updater.StateChanged -= OnUpdateStateChanged;
            loginPopup?.Dispose();
            foreach (var session in sessions.Values) session.Dispose();
            sessions.Clear();
            settingsPopup?.Dispose();
            foreach (var overlay in frameOverlays) overlay.Dispose();
            originOverlay?.Dispose(); noticeOverlay?.Dispose(); loadingOverlay?.Dispose();
            tray.Visible = false; menu.Dispose(); tray.Dispose(); trayIcon.Dispose();
        }
        base.Dispose(disposing);
    }

    private void ResumeAfterCancelledShutdown()
    {
        sessionEnding = false;
        if (Stopping) return;
        BeginInvoke(() =>
        {
            if (Stopping) return;
            OnUpdateStateChanged();
            StartEnvironment();
            if (browserRecoveryPending || sessions.Values.Any(session => session.NeedsRecreate)) HandleBrowserProcessExited();
            else
            {
                EnsureSession();
                foreach (var session in sessions.Values) session.ResumeAfterCancelledShutdown();
                if (loginPopup?.ResumeAfterCancelledShutdown() == true) interruptedLoginUrl = null;
                if (Visible)
                {
                    if (interruptedLoginUrl is not null) RestoreAfterBrowserExit();
                    if (ActiveSession is { } active) SessionChanged(active);
                }
            }
        });
    }

    private void SaveStateForSystemExit()
    {
        try { ActiveSession?.SaveCurrentPage(forSystemExit: true); SaveFrame(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A disk failure must not open a modal error dialog on the shutdown desktop.
            try { NavigationLog.Write("app", "shutdown-save", null, ex.GetType().Name); }
            catch (Exception logError) when (logError is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine("TapAsk shutdown-save failed; diagnostic log unavailable.");
            }
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!IsHandleCreated || IsDisposed || Disposing) return;
        try { BeginInvoke(() =>
        {
            if (IsDisposed || Disposing) return;
            var previous = trayIcon;
            trayIcon = StatusIcon.Create();
            tray.Icon = trayIcon;
            previous.Dispose();
        }); }
        catch (InvalidOperationException) { /* The window closed before the notification was delivered. */ }
    }

    private void ShowTrayMenu(Point anchor)
    {
        Action? action;
        try { action = menu.Show(anchor, BuildMenu(anchor)); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            NavigationLog.Write("app", "tray-menu", null, ex.GetType().Name);
            MessageBox.Show("无法打开托盘菜单。", "TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!IsDisposed && !Disposing) action?.Invoke();
    }

    internal List<TrayMenuItem> BuildMenu(Point? anchor = null)
    {
        var items = new List<TrayMenuItem>
        {
            new(Visible ? "隐藏 TapAsk" : "显示 TapAsk", TogglePanel, Shortcut: shortcut.ToString()),
            TrayMenuItem.Separator
        };
        for (int i = 0; i < providers.Length; i++)
        {
            var itemProvider = providers[i];
            items.Add(new TrayMenuItem(itemProvider.Name, () => SwitchProvider(itemProvider),
                                       Checked: itemProvider.Id == provider.Id, Shortcut: $"Ctrl+{i + 1}"));
        }
        items.Add(TrayMenuItem.Separator);
        bool startup = StartupRegistration.IsEnabled();
        bool automatic = updater.Enabled;
        items.Add(new TrayMenuItem("登录时启动 TapAsk", () => SetStartupEnabled(!StartupRegistration.IsEnabled()), Checked: startup));
        items.Add(new TrayMenuItem("自动检查并下载更新", () => updater.SetEnabled(!updater.Enabled), Checked: automatic));
        items.Add(new TrayMenuItem("设置快捷键…", () => ShowShortcutSettings(anchor)));
        items.Add(new TrayMenuItem("调整服务商顺序…", () => ShowProviderOrder(anchor)));
        items.Add(UpdateMenuItem(updater.State, updater.HasPendingUpdate, false, false, CheckForUpdates, InstallReadyUpdate));
        AddUpdateMenuItems(items, updater.HasPendingUpdate, InstallReadyUpdate);
        items.Add(new TrayMenuItem($"TapAsk {Application.ProductVersion}", Enabled: false));
        items.Add(TrayMenuItem.Separator);
        items.Add(new TrayMenuItem("重新加载", () => ActiveSession?.Reload(), Shortcut: "Ctrl+R"));
        items.Add(TrayMenuItem.Separator);
        items.Add(new TrayMenuItem("退出 TapAsk", ExitApp));
        return items;
    }

    internal static void AddUpdateMenuItems(List<TrayMenuItem> items, bool ready, Action install)
    {
        if (!ready) return;
        items.Add(new TrayMenuItem("更新已下载", Enabled: false));
        items.Add(new TrayMenuItem("立即安装并重启", install, Key: InstallUpdateKey));
    }

    internal static TrayMenuItem UpdateMenuItem(UpdateState state, bool ready, bool installItemPresent,
                                                bool showResult, Action check, Action install)
    {
        if (!showResult && state is not (UpdateState.Checking or UpdateState.Downloading)) state = UpdateState.Idle;
        return state switch
        {
            UpdateState.Checking => new("正在检查更新…", Enabled: false, Key: CheckUpdateKey, KeepOpen: true),
            UpdateState.Downloading => new("正在下载更新…", Enabled: false, Key: CheckUpdateKey, KeepOpen: true),
            UpdateState.UpToDate => new("已是最新版本（再次检查）", check, Key: CheckUpdateKey, KeepOpen: true),
            UpdateState.Failed => new("检查或下载失败（点击重试）", check, Key: CheckUpdateKey, KeepOpen: true),
            UpdateState.Unavailable => new("源码版不支持自动更新", Enabled: false, Key: CheckUpdateKey, KeepOpen: true),
            UpdateState.Ready when ready && !installItemPresent => new("更新已下载，立即安装并重启", install, Key: CheckUpdateKey),
            UpdateState.Ready when !ready => new("更新已下载", Enabled: false, Key: CheckUpdateKey, KeepOpen: true),
            _ => new("检查更新…", check, Key: CheckUpdateKey, KeepOpen: true)
        };
    }

    private async void CheckForUpdates() => await updater.CheckAsync(interactive: true);

    private void OnUpdateStateChanged()
    {
        if (Stopping) return;
        try
        {
            bool ready = updater.State == UpdateState.Ready && updater.HasPendingUpdate;
            menu.UpdateItem(CheckUpdateKey, UpdateMenuItem(updater.State, ready, menu.HasItem(InstallUpdateKey),
                                                         true, CheckForUpdates, InstallReadyUpdate));
        }
        catch (Win32Exception ex) { NavigationLog.Write("app", "update-menu", null, ex.GetType().Name); }
    }

    private void InstallReadyUpdate()
    {
        if (!updater.HasPendingUpdate)
        {
            MessageBox.Show("更新尚未准备好，请稍后再试。", "TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        installUpdateOnExit = true;
        startHiddenAfterUpdate = !Visible;
        ExitApp();
    }

    private void SetStartupEnabled(bool enabled)
    {
        try
        {
            bool effective = StartupRegistration.SetEnabled(enabled);
            var (message, saveFailed) = SaveStartupPreference(settings, enabled, effective);
            if (message is not null)
                MessageBox.Show(message, saveFailed ? "无法保存自启偏好" : "需要在 Windows 中开启",
                    MessageBoxButtons.OK, saveFailed ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            MessageBox.Show(ex.Message, "无法更改登录时启动", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal static (string? Message, bool SaveFailed) SaveStartupPreference(SettingsStore settings, bool enabled, bool effective)
    {
        string? message = enabled && !effective
            ? "启动路径已更新，但 Windows 已关闭 TapAsk 的登录启动。\n请在 Windows“设置 > 应用 > 启动”中开启 TapAsk。"
            : null;
        try { settings.SaveAutoStartAttempted(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            string applied = message ?? (enabled ? "登录时启动已开启。" : "登录时启动已关闭。");
            return ($"{applied}\n自启偏好未能保存：{ex.Message}", true);
        }
        return (message, false);
    }

    private void ShowShortcutSettings(Point? anchor = null) => ShowSettingsPopup(() =>
    {
        var form = new ShortcutSettingsForm(shortcut, SaveShortcut);
        shortcutSettings = form;
        return form;
    }, anchor);

    private void ShowProviderOrder(Point? anchor = null) => ShowSettingsPopup(() =>
    {
        var form = new ProviderOrderForm(catalog.Providers, providers);
        form.FormClosed += (_, _) =>
        {
            if (form.DialogResult != DialogResult.OK) return;
            providers = form.OrderedProviders;
            settings.SaveProviderOrder(providers.Select(p => p.Id));
        };
        return form;
    }, anchor);

    private void ShowSettingsPopup(Func<Form> makeContent, Point? anchor)
    {
        BeginInvoke(() =>
        {
            if (IsDisposed || Disposing) return;
            settingsPopup?.Close();
            var popup = new SettingsPopup(makeContent());
            settingsPopup = popup;
            popup.Closed += (_, _) =>
            {
                if (settingsPopup == popup) { settingsPopup = null; shortcutSettings = null; }
                // ToolStripDropDown still uses its handle after raising Closed.
                if (!IsDisposed && !Disposing) BeginInvoke(() => popup.Dispose());
            };
            var screen = anchor is { } position ? Screen.FromPoint(position) : Screen.FromControl(this);
            popup.ShowAt(anchor ?? SettingsPopup.DefaultAnchor(screen.Bounds, screen.WorkingArea));
        });
    }

    private bool SaveShortcut(GlobalShortcut next)
    {
        if (next == shortcut && hotkeyRegistered) return true;
        int nextId = hotkeyId == 1 ? 2 : 1;
        if (!RegisterHotKey(Handle, nextId, (uint)next.Modifiers | 0x4000, next.Key))
        {
            MessageBox.Show(shortcutSettings, "这组快捷键已被占用，原快捷键保持不变。", "TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (hotkeyRegistered) UnregisterHotKey(Handle, hotkeyId);
        hotkeyId = nextId;
        hotkeyRegistered = true;
        shortcut = next;
        settings.SaveGlobalShortcut(next);
        return true;
    }

    private void SwitchProvider(Provider next)
    {
        if (Stopping) return;
        if (provider.Id == next.Id)
        {
            if (!Visible) ShowPanel();
            else if (ActiveSession is { } current) RecoverSession(current);
            return;
        }
        interruptedLoginUrl = null;
        noticeTimer.Stop();
        noticeLabel.Visible = false;
        RefreshInfoOverlays();
        suppressPopupFocus = true;
        try { loginPopup?.Close(); }
        finally { suppressPopupFocus = false; }
        ActiveSession?.SaveCurrentPage();
        if (ActiveSession is { } old) { old.CancelComposerFocus(); old.View.Visible = false; }
        ReleaseSession(retention.Expire(Now()));
        provider = next;
        settings.SaveLastProviderId(provider.Id);
        ReleaseSession(retention.DidDisplay(provider.Id, Now()));
        EnsureSession();
        UpdateMaintenanceTimer();
        if (ActiveSession is { } active) RecoverSession(active);
        if (ActiveSession is { } session) SessionChanged(session);
        if (Visible) ActiveSession?.View.Focus(); else ShowPanel();
    }

    private void ReleaseSession(string? id)
    {
        if (id is null || !sessions.Remove(id, out var session)) return;
        pageHost.Controls.Remove(session.View);
        session.Dispose();
        UpdateMaintenanceTimer();
    }

    private void EnsureSession()
    {
        if (Stopping || environment is null || sessions.ContainsKey(provider.Id)) return;
        var session = new ProviderSession(this, provider, catalog.IdentityHosts, settings, environment);
        sessions.Add(provider.Id, session);
        pageHost.Controls.Add(session.View);
        _ = session.InitializeAsync();
        if (CanFocusComposer(session)) session.RequestComposerFocus();
        UpdateMaintenanceTimer();
    }

    internal void SessionChanged(ProviderSession session)
    {
        if (Stopping) return;
        UpdateMaintenanceTimer();
        if (session.Provider.Id != provider.Id) return;
        CancelResize();
        if (session.NeedsRecreate)
        {
            loadMessage.Text = "正在恢复网页…";
            retryButton.Visible = false;
            loadOverlay.Visible = true;
            RefreshInfoOverlays();
            return;
        }
        var current = session.CurrentUrl;
        originLabel.Visible = current is not null && session.Policy.IsPanelUrl(current) && !session.Policy.IsProviderUrl(current);
        originLabel.Text = originLabel.Visible ? NavigationPolicy.Origin(current) : "";
        bool waiting = session.Initializing || (session.Loading && DateTimeOffset.UtcNow - session.LoadingStarted >= TimeSpan.FromMilliseconds(400));
        bool failed = session.Failure is not null;
        loadMessage.Text = failed ? session.Failure : "正在打开…";
        retryButton.Visible = failed && !session.Initializing;
        loadOverlay.Visible = waiting || failed;
        session.View.Visible = true;
        session.View.BringToFront();
        RefreshInfoOverlays();
    }

    private void UpdateMaintenanceTimer()
    {
        maintenanceTimer.Enabled = MaintenanceSchedule.NeedsTimer(retention.NextExpiration is not null,
            sessions.Values.Select(session => (session.Initializing, session.Loading)));
    }

    internal void SessionProcessFailed(ProviderSession session)
    {
        if (Stopping) return;
        if (!sessions.TryGetValue(session.Provider.Id, out var retained) || retained != session) return;
        // The environment event coordinates recovery of all WebViews after a browser-process crash.
        if (session.NeedsRecreate) { SessionChanged(session); return; }
        if (Visible && session.Provider.Id == provider.Id) RecoverSession(session);
        if (ActiveSession is { } active) SessionChanged(active);
    }

    private void RecoverSession(ProviderSession session)
    {
        if (!session.NeedsRecreate) session.PrepareForDisplay();
    }

    internal void NavigationBlocked(ProviderSession session, Uri? url, NavigationDecision decision)
    {
        if (session.Provider.Id != provider.Id || url is null || string.IsNullOrEmpty(url.IdnHost) ||
            !noticeGate.ShouldShow(NavigationMessages.Kind(decision), url.IdnHost, Now())) return;
        noticeLabel.Text = NavigationMessages.Blocked(decision, url.IdnHost, provider.Name);
        noticeLabel.Visible = true;
        noticeTimer.Stop(); noticeTimer.Start();
        RefreshInfoOverlays();
    }

    internal void OpenExternal(ProviderSession session, Uri url)
    {
        if (!IsActiveSession(session)) return;
        bool opened = ExternalBrowser.Open(url);
        NavigationLog.Write(session.Provider.Id, "browser-open", url, opened ? "opened" : "failed");
        if (!noticeGate.ShouldShow(opened ? "browser" : "browser-failed", url.IdnHost, Now())) return;
        noticeLabel.Text = opened ? $"已在浏览器中打开 {url.IdnHost}" : $"无法打开浏览器：{url.IdnHost}";
        noticeLabel.Visible = true;
        noticeTimer.Stop(); noticeTimer.Start();
        RefreshInfoOverlays();
    }

    internal async void HandleNewWindow(ProviderSession session, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (Stopping || !Visible || session.Provider.Id != provider.Id) { e.Handled = true; return; }
        var url = ProviderSession.Parse(e.Uri);
        var source = ProviderSession.Parse(e.OriginalSourceFrameInfo?.Source);
        var decision = session.Policy.Action(url, true, e.IsUserInitiated, null, false, source);
        NavigationLog.Write(session.Provider.Id, "main-new-window", url,
            decision == NavigationDecision.Browser ? "cancel-unknown-method" : decision.ToString().ToLowerInvariant());
        if (decision != NavigationDecision.Allow || url is null)
        {
            e.Handled = true;
            NavigationBlocked(session, url, decision);
            return;
        }
        if (session.Policy.IsProviderUrl(url))
        {
            e.Handled = true;
            session.Navigate(url);
            return;
        }

        using var deferral = e.GetDeferral();
        loginPopup?.Close();
        var popup = CreateLoginPopup(session, url);
        try
        {
            popup.PlaceNear(this);
            popup.Show(this);
            await popup.InitializeAsync(environment!);
            if (Stopping || popup.IsDisposed || loginPopup != popup || provider.Id != session.Provider.Id)
            {
                if (sessionEnding && !quitting && !popup.IsDisposed && loginPopup == popup && provider.Id == session.Provider.Id)
                    interruptedLoginUrl = url;
                e.Handled = true;
                return;
            }
            e.NewWindow = popup.View.CoreWebView2;
            if (Visible) { popup.Activate(); popup.View.Focus(); }
            else popup.Hide();
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
        {
            e.Handled = true;
            if (sessionEnding && !quitting && loginPopup == popup && provider.Id == session.Provider.Id)
                interruptedLoginUrl = url;
            if (!popup.IsDisposed) popup.Close();
            NavigationLog.Write(session.Provider.Id, "popup-create", url, ex.GetType().Name);
        }
    }

    private LoginPopup CreateLoginPopup(ProviderSession session, Uri url)
    {
        var popup = new LoginPopup(session, url);
        loginPopup = popup;
        popup.FormClosed += (_, _) =>
        {
            if (loginPopup == popup) loginPopup = null;
            if (!suppressPopupFocus && Visible && !Stopping) { Activate(); ActiveSession?.View.Focus(); }
        };
        popup.Completed += () =>
        {
            popup.Close();
            if (provider.Id == session.Provider.Id) session.Reload();
        };
        return popup;
    }

    private async Task RestoreInterruptedLoginAsync(ProviderSession session, Uri url)
    {
        var popup = CreateLoginPopup(session, url);
        try
        {
            popup.PlaceNear(this);
            popup.Show(this);
            await popup.InitializeAsync(environment!);
            if (Stopping || popup.IsDisposed || loginPopup != popup || provider.Id != session.Provider.Id)
            {
                if (sessionEnding && !quitting && !popup.IsDisposed && loginPopup == popup && provider.Id == session.Provider.Id)
                    interruptedLoginUrl = url;
                return;
            }
            NavigateInterruptedLogin(popup, url);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
        {
            if (sessionEnding && !quitting && loginPopup == popup && provider.Id == session.Provider.Id)
                interruptedLoginUrl = url;
            if (!popup.IsDisposed) popup.Close();
            NavigationLog.Write(session.Provider.Id, "popup-recover", url, ex.GetType().Name);
        }
    }

    private void NavigateInterruptedLogin(LoginPopup popup, Uri url)
    {
        popup.View.CoreWebView2.Navigate(url.AbsoluteUri);
        if (Visible) { popup.Activate(); popup.View.Focus(); }
        else popup.Hide();
    }

    private async Task InitializeEnvironmentAsync()
    {
        try
        {
            var userData = WebViewDataStorage.DirectoryPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userData);
            if (IsDisposed || Disposing) return;
            environment.BrowserProcessExited += (_, e) =>
            {
                if (e.BrowserProcessExitKind == CoreWebView2BrowserProcessExitKind.Failed && !IsDisposed && !Disposing && IsHandleCreated)
                {
                    try { BeginInvoke(HandleBrowserProcessExited); }
                    catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
                }
            };
            EnsureSession();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            if (sessionEnding && !quitting) { environment = null; environmentStarted = false; return; }
            if (Stopping) return;
            if (MessageBox.Show(this, "需要安装 Microsoft Edge WebView2 Runtime。现在打开微软下载页面吗？", "TapAsk", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            if (sessionEnding && !quitting) { environment = null; environmentStarted = false; return; }
            if (Stopping) return;
            MessageBox.Show(this, $"无法启动网页：{ex.GetType().Name}", "TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void HandleBrowserProcessExited()
    {
        if (sessionEnding) { browserRecoveryPending = true; return; }
        if (Stopping) return;
        browserRecoveryPending = false;
        interruptedLoginUrl = loginPopup?.InitialUrl ?? interruptedLoginUrl;
        suppressPopupFocus = true;
        try { loginPopup?.Close(); }
        finally { suppressPopupFocus = false; }
        foreach (var session in sessions.Values) session.InvalidateAfterBrowserExit();
        foreach (var id in sessions.Keys.ToArray()) ReleaseSession(id);
        retention.ReleaseBackground();
        NavigationLog.Write(provider.Id, "browser-process", null, "exited");
        if (Visible) RestoreAfterBrowserExit();
    }

    private void RestoreAfterBrowserExit()
    {
        EnsureSession();
        if (interruptedLoginUrl is { } url && ActiveSession is { } session)
        {
            interruptedLoginUrl = null;
            if (!session.Policy.IsPanelUrl(url)) return;
            if (loginPopup is not { IsDisposed: false } popup) _ = RestoreInterruptedLoginAsync(session, url);
            else
            {
                try { NavigateInterruptedLogin(popup, url); }
                catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
                {
                    if (!popup.IsDisposed) popup.Close();
                    NavigationLog.Write(session.Provider.Id, "popup-recover", url, ex.GetType().Name);
                }
            }
        }
    }

    private void TogglePanel() { if (Stopping) return; if (Visible) HidePanel(); else ShowPanel(); }
    private void UpdateOverlays()
    {
        if (Stopping) return;
        foreach (var overlay in frameOverlays) overlay.UpdatePosition();
        if (originOverlay?.Visible == true) originOverlay.UpdatePosition();
        if (noticeOverlay?.Visible == true) noticeOverlay.UpdatePosition();
        if (loadingOverlay?.Visible == true) loadingOverlay.UpdatePosition();
    }

    private void RefreshInfoOverlays()
    {
        originOverlay?.SetContent(originLabel.Text, originLabel.Visible);
        noticeOverlay?.SetContent(noticeLabel.Text, noticeLabel.Visible, originLabel.Visible ? 72 : 28);
        loadingOverlay?.SetContent(loadMessage.Text, loadOverlay.Visible, canRetry: retryButton.Visible);
    }
    private void ShowPanel()
    {
        if (Stopping) return;
        var foreground = GetForegroundWindow();
        if (foreground != Handle) previousForeground = foreground;
        try { VirtualDesktop.MoveToForegroundDesktop(Handle, foreground); }
        catch (COMException) { NavigationLog.Write(provider.Id, "virtual-desktop", null, "move-failed"); }
        PlaceOnCursorScreen();
        Show(); Activate();
        if (ActiveSession is null || interruptedLoginUrl is not null) RestoreAfterBrowserExit();
        if (ActiveSession is { } active) RecoverSession(active);
        if (loginPopup is { IsDisposed: false } popup) { popup.PlaceNear(this); popup.Show(this); popup.Activate(); popup.View.Focus(); }
        else if (ActiveSession is { } session) { session.View.Focus(); session.RequestComposerFocus(); }
    }
    private void HidePanel()
    {
        ActiveSession?.CancelComposerFocus();
        ActiveSession?.SaveCurrentPage();
        SaveFrame();
        var wasForeground = GetForegroundWindow() == Handle || (loginPopup is not null && GetForegroundWindow() == loginPopup.Handle);
        loginPopup?.Hide();
        Hide();
        if (wasForeground && previousForeground != IntPtr.Zero && IsWindow(previousForeground)) SetForegroundWindow(previousForeground);
    }
    private void ExitApp() { if (sessionEnding) return; quitting = true; Close(); }

    private bool HasVisiblePage => ActiveSession is { HasPage: true, View.Visible: true };

    private async void PrepareRestoreSurface()
    {
        // Let the enlarged panel reach the desktop before allocating its cover.
        // A press can claim the managed form while this wait is outstanding.
        var surface = idleSurface = new ResizePreviewForm(this);
        int result = await Task.Run(DwmFlush);
        if (idleSurface != surface) return;
        if (result >= 0 && surface.TryReserve()) return;
        idleSurface = null;
        surface.Dispose();
        NavigationLog.Write(provider.Id, "panel-resize", null, "reserve-unavailable");
    }

    private async void PrepareResize(Task released)
    {
        if (Stopping || !HasVisiblePage || WindowState != FormWindowState.Normal) return;
        // A double-click has already claimed this frame and is waiting for it.
        if (previewClaimed) return;
        var surface = idleSurface;
        idleSurface = null;
        CancelResize();
        // Keep native window creation out of the interval between clicks.
        // Even starting a WinForms timer here can delay the second press.
        var expiry = Task.Delay(SystemInformation.DoubleClickTime);
        var frame = preparedResize = surface ?? new ResizePreviewForm(this);
        frame.Prepare(ActiveSession!.View, released);
        await expiry;
        if (preparedResize == frame && !previewClaimed) CancelResize();
    }

    private ResizePreviewForm? TakePreview()
    {
        if (preparedResize is not { } frame) return null;
        previewClaimed = false;
        preparedResize = null;
        return frame;
    }

    private void CancelResize()
    {
        idleSurface?.Dispose();
        idleSurface = null;
        TakePreview()?.CancelPreparation();
        if (transition is not { } cover) return;
        transition = null;
        // The browser is already at the target size, but the panel hasn't moved.
        pageHost.Size = ClientSize;
        ResumeViewport(cover);
        cover.Dispose();
        UpdateOverlays();
    }

    private async void ToggleExpansion()
    {
        if (transition is not null || idleSurface is not null) CancelResize();
        if (preparedResize is { } frame)
        {
            // Accept the native double-click now, even if the first click's frame
            // is still drawing. A move, hide or session change can invalidate it.
            previewClaimed = true;
            await frame.Ready;
            if (preparedResize != frame) return;
        }

        var screen = Screen.FromControl(this);
        // A drag to the top edge can also put Windows into its own maximized state.
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        SaveFrame();
        bool expand = !expanded;
        var target = PreparePanelBounds(screen, expand);
        if (!HasVisiblePage || target.Size == ClientSize)
        {
            CancelResize();
            expanded = expand;
            Bounds = target;
            return;
        }

        using var preview = TakePreview() ?? ResizePreviewForm.CaptureCurrent(this);
        // Keep the real panel in place until its new content is ready. Even
        // a fully opaque layered window can miss its first desktop present.
        sizingViewport = preview;
        SuspendLayout();
        try
        {
            bool retained = preview.TryReveal();
            pageHost.Size = target.Size;
            if (!retained)
            {
                NavigationLog.Write(provider.Id, "panel-resize", null, "frame-unavailable");
                if (expand) FlushComposition(); // Never wait with a shrinking page exposed.
                expanded = expand;
                Bounds = target;
                return;
            }

            if (expand) pageHost.Refresh();
            transition = preview;
            await WaitForFrameAsync(preview);
            if (transition != preview) return;
            transition = null;
            expanded = expand;
            if (!preview.TryApplyBounds(target, frameOverlays.OfType<DragHandleForm>().Single()))
            {
                NavigationLog.Write(provider.Id, "panel-resize", null, "batch-failed");
                Bounds = target;
            }
        }
        finally
        {
            ResumeViewport(preview);
            if (!preview.IsDisposed)
            {
                UpdateOverlays();
                if (expand && expanded && !Stopping && Visible && HasVisiblePage) PrepareRestoreSurface();
            }
        }
    }

    private void ResumeViewport(ResizePreviewForm preview)
    {
        if (sizingViewport != preview) return;
        sizingViewport = null;
        ResumeLayout();
    }

    private async Task WaitForFrameAsync(ResizePreviewForm preview)
    {
        // A cancelled check can still be stopping on this WebView. Keep its
        // cleanup from cancelling the next resize's frame request.
        await browserFrame;
        if (transition != preview) return;
        var ready = WebViewFrame.WaitAsync(ActiveSession!.View.CoreWebView2, preview, pageHost.Size);
        browserFrame = ready;
        if (expanded) pageHost.Refresh();

        bool rendered = await ready;
        if (transition != preview) return;
        if (!rendered) NavigationLog.Write(provider.Id, "panel-resize", null, "render-unavailable");

        // WebView2 can still display the previous buffer for a composition
        // after the new frame arrives. Earlier flushes cannot count toward these.
        int passes = rendered ? 2 : 4;
        for (int i = 0; i < passes; i++)
        {
            // On restore, submit immediately while the browser frame is fresh.
            // Yield to input between every pair of compositor waits.
            if (i != 0 || !expanded) await preview.NextPaintAsync();
            if (transition != preview || !FlushComposition()) break;
        }
    }

    private bool FlushComposition()
    {
        if (DwmFlush() >= 0) return true;
        NavigationLog.Write(provider.Id, "panel-resize", null, "flush-failed");
        return false;
    }

    private void PlaceOnCursorScreen()
    {
        WindowState = FormWindowState.Normal;
        Bounds = PreparePanelBounds(Screen.FromPoint(Cursor.Position), expanded);
    }

    private Rectangle PreparePanelBounds(Screen screen, bool expand)
    {
        var work = ToPanelRect(screen.WorkingArea);
        MinimumSize = new Size(Math.Min((int)Math.Round(360 * DeviceDpi / 96.0), work.Width),
            Math.Min((int)Math.Round(480 * DeviceDpi / 96.0), work.Height));
        if (expand) return screen.WorkingArea;
        var preferred = settings.GetPanelFrame() ?? ToPanelRect(Bounds);
        var result = PanelPlacement.Place(preferred, ToPanelRect(screen.Bounds), work,
            Math.Min(MinimumSize.Width, work.Width), Math.Min(MinimumSize.Height, work.Height));
        return new Rectangle(result.X, result.Y, result.Width, result.Height);
    }

    private void SaveFrame()
    {
        if (!expanded && Visible && WindowState == FormWindowState.Normal) settings.SavePanelFrame(ToPanelRect(Bounds));
    }

    private static PanelRect ToPanelRect(Rectangle rectangle) => new(rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
