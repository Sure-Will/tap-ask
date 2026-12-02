using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using TapAsk;
using TapAsk.Core;
using Xunit;
using Xunit.Abstractions;

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public class WebViewDisposalTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("healthy", false)]
    [InlineData("healthy", true)]
    [InlineData("browser-first", false)]
    [InlineData("browser-first", true)]
    [InlineData("view-first", false)]
    [InlineData("view-first", true)]
    [InlineData("browser-recovery", false)]
    [InlineData("browser-recovery", true)]
    [InlineData("shutdown-recovery", false)]
    [InlineData("shutdown-recovery", true)]
    [InlineData("shutdown-cancel-recovery", false)]
    [InlineData("shutdown-cancel-recovery", true)]
    [InlineData("menu-repeat", true)]
    public void NativeWebViewCleanupCompletes(string scenario, bool withPopup)
    {
        string folder = Path.Combine(Path.GetTempPath(), "tapask-disposal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Exception? failure = null;
        Process? browser = null;
        var thread = new Thread(() =>
        {
            MainForm? owner = null;
            ProviderSession? session = null;
            LoginPopup? popup = null;
            var browserResourcesReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var errors = new List<Exception>();
            ThreadExceptionEventHandler listener = (_, e) => errors.Add(e.Exception);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += listener;
            try
            {
                var settings = new SettingsStore(Path.Combine(folder, "settings.json"));
                settings.SaveGlobalShortcut(new GlobalShortcut((uint)Keys.F24,
                    ShortcutModifiers.Control | ShortcutModifiers.Alt | ShortcutModifiers.Shift));
                var provider = new Provider("disposal", "Disposal fixture", new Uri("https://disposal.invalid/"), ["disposal.invalid"]);
                owner = new MainForm(settingsStore: settings, providerCatalog: new([], [provider]));
                // Keep the test's profile and provider separate from the user's app.
                Field("environmentStarted").SetValue(owner, true);
                owner.Shown += async (_, _) =>
                {
                    try
                    {
                        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(folder, "webview"));
                        environment.BrowserProcessExited += (_, _) => browserResourcesReleased.TrySetResult();
                        output.WriteLine($"Scenario={scenario}, popup={withPopup}, Runtime={environment.BrowserVersionString}");
                        Field("environment").SetValue(owner, environment);
                        session = new ProviderSession(owner, provider, [], settings, environment);
                        var sessions = (Dictionary<string, ProviderSession>)Field("sessions").GetValue(owner)!;
                        sessions.Add(provider.Id, session);
                        ((Panel)Field("pageHost").GetValue(owner)!).Controls.Add(session.View);
                        var loaded = InstallPage(session.View);
                        await session.InitializeAsync();
                        await loaded.WaitAsync(TimeSpan.FromSeconds(15));
                        browser = Process.GetProcessById(checked((int)session.View.CoreWebView2.BrowserProcessId));
                        _ = browser.Handle;
                        if (withPopup)
                        {
                            popup = (LoginPopup)typeof(MainForm).GetMethod("CreateLoginPopup", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(owner, [session, provider.Home])!;
                            var popupLoaded = InstallPage(popup.View);
                            popup.Show(owner);
                            await popup.InitializeAsync(environment);
                            popup.View.CoreWebView2.Navigate(provider.Home.AbsoluteUri);
                            await popupLoaded.WaitAsync(TimeSpan.FromSeconds(15));
                        }

                        if (scenario == "browser-recovery") owner.Hide();
                        else Assert.Equal(new IntPtr(1), SendMessage(owner.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero));

                        if (scenario is "browser-first" or "browser-recovery" or "shutdown-recovery" or "shutdown-cancel-recovery")
                        {
                            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            session.View.CoreWebView2.ProcessFailed += (_, e) =>
                            {
                                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) exited.TrySetResult();
                            };
                            // Only terminate the browser created for this test's unique data folder.
                            Assert.Equal("msedgewebview2", browser.ProcessName);
                            browser.Kill();
                            await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
                            Assert.False(session.View.IsDisposed);
                        }

                        if (scenario is "shutdown-recovery" or "shutdown-cancel-recovery")
                        {
                            typeof(MainForm).GetMethod("HandleBrowserProcessExited", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(owner, null);
                            output.WriteLine($"During shutdown query: sessionRetained={sessions.GetValueOrDefault(provider.Id) == session}, disposed={owner.IsDisposed}");
                            Assert.Same(session, sessions.GetValueOrDefault(provider.Id));
                            if (scenario == "shutdown-cancel-recovery")
                            {
                                await browserResourcesReleased.Task.WaitAsync(TimeSpan.FromSeconds(15));
                                browserResourcesReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
                                SendMessage(owner.Handle, 0x0016, IntPtr.Zero, IntPtr.Zero);
                                var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                                owner.BeginInvoke(() => resumed.SetResult());
                                await resumed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                                Assert.False(owner.IsDisposed);
                                Assert.NotSame(session, sessions.GetValueOrDefault(provider.Id));
                                session = sessions[provider.Id];
                                await session.View.EnsureCoreWebView2Async(environment).WaitAsync(TimeSpan.FromSeconds(15));
                                browser.Dispose();
                                browser = Process.GetProcessById(checked((int)session.View.CoreWebView2.BrowserProcessId));
                                _ = browser.Handle;
                                popup = (LoginPopup?)Field("loginPopup").GetValue(owner);
                                if (popup is not null)
                                    await popup.View.EnsureCoreWebView2Async(environment).WaitAsync(TimeSpan.FromSeconds(15));
                                Assert.Equal(new IntPtr(1), SendMessage(owner.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero));
                            }
                        }
                        else if (scenario == "view-first")
                        {
                            session.View.Dispose();
                            popup?.View.Dispose();
                        }
                        else if (scenario == "menu-repeat")
                        {
                            DisposeMenuTwice(session);
                            DisposeMenuTwice(popup!);
                        }

                        if (scenario == "browser-recovery")
                        {
                            typeof(MainForm).GetMethod("HandleBrowserProcessExited", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(owner, null);
                            Assert.Empty(sessions);
                            Assert.True(session.View.IsDisposed);
                            if (popup is not null) Assert.True(popup.IsDisposed);
                            Assert.Equal(new IntPtr(1), SendMessage(owner.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero));
                        }

                        // Send session-ending messages only to the fixture, never to the OS or other apps.
                        SendMessage(owner.Handle, 0x0016, new IntPtr(1), IntPtr.Zero);
                        output.WriteLine($"Cleanup: errors={errors.Count}, formDisposed={owner.IsDisposed}, viewDisposed={session.View.IsDisposed}");
                        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
                        Assert.True(owner.IsDisposed);
                        Assert.True(session.View.IsDisposed);
                        if (popup is not null)
                        {
                            Assert.True(popup.IsDisposed);
                            Assert.True(popup.View.IsDisposed);
                            popup.Dispose();
                        }
                        session.Dispose();
                        owner.Dispose();
                    }
                    catch (Exception ex) { failure = ex; }
                    finally
                    {
                        // After recording failures, also release windows on the unfixed implementation.
                        if (failure is not null)
                        {
                            if (session is not null) ClearMenuForCleanup(session);
                            if (popup is not null) ClearMenuForCleanup(popup);
                        }
                        try { popup?.Dispose(); session?.View.Dispose(); owner.Dispose(); }
                        catch (Exception ex) { failure ??= ex; }
                        // Keep the UI message pump alive until WebView2 releases the temporary data folder.
                        if (browser is not null)
                        {
                            try { await browserResourcesReleased.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
                            catch (Exception ex) { failure ??= ex; }
                        }
                        Application.ExitThread();
                    }
                };
                owner.Show();
                Application.Run();
                if (errors.Count != 0) failure ??= new AggregateException(errors);
            }
            catch (Exception ex) { failure ??= ex; }
            finally { Application.ThreadException -= listener; }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(75)), "Native WebView disposal check did not complete.");
        try
        {
            using (browser)
            {
                // Also clean up the isolated browser if initialization or an assertion failed.
                if (browser is { HasExited: false })
                {
                    browser.Kill(entireProcessTree: true);
                    Assert.True(browser.WaitForExit(5000), "Fixture browser cleanup did not complete.");
                }
            }
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) { failure ??= ex; }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static FieldInfo Field(string name) => typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Fact]
    public void ShutdownQueryDoesNotCancelTheUpdaterWhenShutdownMayBeCancelled()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            string folder = Path.Combine(Path.GetTempPath(), "tapask-query-" + Guid.NewGuid().ToString("N"));
            try
            {
                var provider = new Provider("query", "Query fixture", new Uri("https://query.invalid/"), ["query.invalid"]);
                var settings = new SettingsStore(Path.Combine(folder, "settings.json"));
                settings.SaveGlobalShortcut(new GlobalShortcut((uint)Keys.F24,
                    ShortcutModifiers.Control | ShortcutModifiers.Alt | ShortcutModifiers.Shift));
                using var owner = new MainForm(settingsStore: settings, providerCatalog: new([], [provider]));
                Field("environmentStarted").SetValue(owner, true);
                var updater = Field("updater").GetValue(owner)!;
                var stopping = (CancellationTokenSource)updater.GetType().GetField("stopping", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(updater)!;
                Assert.Equal(new IntPtr(1), SendMessage(owner.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero));
                output.WriteLine($"After shutdown query: updaterStopped={stopping.IsCancellationRequested}");
                Assert.False(stopping.IsCancellationRequested);
                SendMessage(owner.Handle, 0x0016, IntPtr.Zero, IntPtr.Zero);
                Assert.False(owner.IsDisposed);
                Assert.False(stopping.IsCancellationRequested);
                Assert.Equal(new IntPtr(1), SendMessage(owner.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero));
                SendMessage(owner.Handle, 0x0016, new IntPtr(1), IntPtr.Zero);
                Assert.True(owner.IsDisposed);
                Assert.True(stopping.IsCancellationRequested);
            }
            catch (Exception ex) { failure = ex; }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Shutdown query check did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void DisposeMenuTwice(object owner)
    {
        var menu = (ExternalLinkMenu)owner.GetType().GetField("externalLinkMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
        menu.Dispose();
        menu.Dispose();
    }

    [Fact]
    public void ShutdownWithUnwritableSettingsStillDisposesWithoutAnExceptionDialog()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            string folder = Path.Combine(Path.GetTempPath(), "tapask-shutdown-save-" + Guid.NewGuid().ToString("N"));
            var errors = new List<Exception>();
            ThreadExceptionEventHandler listener = (_, e) => errors.Add(e.Exception);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += listener;
            try
            {
                var path = Path.Combine(folder, "settings.json");
                var settings = new SettingsStore(path);
                settings.SaveGlobalShortcut(new GlobalShortcut((uint)Keys.F24,
                    ShortcutModifiers.Control | ShortcutModifiers.Alt | ShortcutModifiers.Shift));
                var provider = new Provider("query", "Query fixture", new Uri("https://query.invalid/"), ["query.invalid"]);
                using var owner = new MainForm(settingsStore: settings, providerCatalog: new([], [provider]));
                Field("environmentStarted").SetValue(owner, true);
                owner.Show();
                Assert.True(owner.Visible);
                Directory.CreateDirectory(path + ".tmp");
                Assert.Equal(new IntPtr(1), SendMessage(owner.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero));
                SendMessage(owner.Handle, 0x0016, new IntPtr(1), IntPtr.Zero);
                output.WriteLine($"Unwritable settings: errors={errors.Count}, disposed={owner.IsDisposed}");
                Assert.Empty(errors);
                Assert.True(owner.IsDisposed);
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                Application.ThreadException -= listener;
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Shutdown persistence check did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void ClearMenuForCleanup(object owner) =>
        owner.GetType().GetField("externalLinkMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, null);

    private static Task InstallPage(WebView2 view)
    {
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (!e.IsSuccess) { loaded.TrySetException(e.InitializationException); return; }
            var core = view.CoreWebView2;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, request) => request.Response = core.Environment.CreateWebResourceResponse(
                new MemoryStream(Encoding.UTF8.GetBytes("<!doctype html><p>Disposal fixture without scripts or account data</p>")),
                200, "OK", "Content-Type: text/html; charset=utf-8");
            core.NavigationCompleted += (_, navigation) =>
            {
                if (navigation.IsSuccess) loaded.TrySetResult();
                else loaded.TrySetException(new InvalidOperationException("Fixture navigation failed: " + navigation.WebErrorStatus));
            };
        };
        return loaded.Task;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr wparam, IntPtr lparam);
}
