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

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public sealed class ShutdownRecoveryTests
{
    [Theory]
    [InlineData("main-initialization")]
    [InlineData("popup-initialization")]
    [InlineData("popup-confirmed")]
    [InlineData("popup-renderer")]
    public void ShutdownQueryDefersNavigationAndCancellationResumesIt(string scenario)
    {
        string folder = Path.Combine(Path.GetTempPath(), "tapask-shutdown-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var errors = new List<Exception>();
            ThreadExceptionEventHandler listener = (_, e) => errors.Add(e.Exception);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += listener;
            try
            {
                var settings = new SettingsStore(Path.Combine(folder, "settings.json"));
                settings.SaveGlobalShortcut(new GlobalShortcut((uint)Keys.F24,
                    ShortcutModifiers.Control | ShortcutModifiers.Alt | ShortcutModifiers.Shift));
                settings.SaveLastPage("fixture", "https://shutdown.invalid/saved");
                var provider = new Provider("fixture", "Shutdown fixture", new Uri("https://shutdown.invalid/"), ["shutdown.invalid"]);
                using var owner = new MainForm(settingsStore: settings, providerCatalog: new([], [provider]));
                Field("environmentStarted").SetValue(owner, true);
                owner.Shown += async (_, _) =>
                {
                    var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    CoreWebView2Environment? environment = null;
                    try
                    {
                        environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(folder, "webview"));
                        environment.BrowserProcessExited += (_, _) => released.TrySetResult();
                        Field("environment").SetValue(owner, environment);
                        var session = new ProviderSession(owner, provider, [], settings, environment);
                        ((Dictionary<string, ProviderSession>)Field("sessions").GetValue(owner)!).Add(provider.Id, session);
                        ((Panel)Field("pageHost").GetValue(owner)!).Controls.Add(session.View);

                        if (scenario == "main-initialization")
                        {
                            var probe = new NavigationProbe(session.View);
                            var initialization = session.InitializeAsync();
                            Assert.False(initialization.IsCompleted, "Fixture must enter shutdown while initialization is pending.");
                            QueryShutdown(owner);
                            await initialization.WaitAsync(TimeSpan.FromSeconds(20));
                            await AssertNoNavigation(probe, 0);
                            CancelShutdown(owner);
                            await probe.WaitForCount(1);
                            Assert.Equal("https://shutdown.invalid/saved", probe.Urls[0]);
                        }
                        else if (scenario == "popup-initialization")
                        {
                            var initial = new Uri("https://shutdown.invalid/login");
                            var initialization = (Task)typeof(MainForm).GetMethod("RestoreInterruptedLoginAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(owner, [session, initial])!;
                            Assert.False(initialization.IsCompleted, "Fixture must enter shutdown while popup initialization is pending.");
                            var popup = (LoginPopup)Field("loginPopup").GetValue(owner)!;
                            var probe = new NavigationProbe(popup.View);
                            QueryShutdown(owner);
                            await initialization.WaitAsync(TimeSpan.FromSeconds(20));
                            await AssertNoNavigation(probe, 0);
                            CancelShutdown(owner);
                            await probe.WaitForCount(1);
                            Assert.Equal(initial.AbsoluteUri, probe.Urls[0]);
                        }
                        else if (scenario == "popup-confirmed")
                        {
                            var popup = (LoginPopup)typeof(MainForm).GetMethod("CreateLoginPopup", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(owner, [session, provider.Home])!;
                            popup.Show(owner);
                            var eventFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            popup.View.CoreWebView2InitializationCompleted += (_, e) =>
                            {
                                try
                                {
                                    if (!e.IsSuccess) throw e.InitializationException ?? new InvalidOperationException("Popup initialization failed.");
                                    QueryShutdown(owner);
                                    SendMessage(owner.Handle, 0x0016, new IntPtr(1), IntPtr.Zero);
                                    Assert.True(owner.IsDisposed);
                                    Assert.True(popup.IsDisposed);
                                    Assert.True(popup.View.IsDisposed);
                                }
                                catch (Exception ex) { failure = ex; }
                                finally { eventFinished.TrySetResult(); }
                            };
                            var initialization = popup.InitializeAsync(environment);
                            await eventFinished.Task.WaitAsync(TimeSpan.FromSeconds(20));
                            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
                            await initialization.WaitAsync(TimeSpan.FromSeconds(20));
                            await Task.Delay(250);
                            Assert.Empty(errors);
                        }
                        else
                        {
                            var popup = (LoginPopup)typeof(MainForm).GetMethod("CreateLoginPopup", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(owner, [session, provider.Home])!;
                            var probe = new NavigationProbe(popup.View);
                            popup.Show(owner);
                            await popup.InitializeAsync(environment).WaitAsync(TimeSpan.FromSeconds(20));
                            popup.View.CoreWebView2.Navigate(provider.Home.AbsoluteUri);
                            await probe.WaitForCount(1);
                            await probe.Loaded.Task.WaitAsync(TimeSpan.FromSeconds(20));
                            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            popup.View.CoreWebView2.ProcessFailed += (_, e) =>
                            {
                                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) failed.TrySetResult();
                            };
                            QueryShutdown(owner);
                            var renderers = environment.GetProcessInfos().Where(info => info.Kind == CoreWebView2ProcessKind.Renderer).ToArray();
                            Assert.NotEmpty(renderers);
                            foreach (var renderer in renderers)
                            {
                                using var process = Process.GetProcessById(checked((int)renderer.ProcessId));
                                Assert.Equal("msedgewebview2", process.ProcessName);
                                process.Kill();
                            }
                            await failed.Task.WaitAsync(TimeSpan.FromSeconds(15));
                            await AssertNoNavigation(probe, 1);
                            CancelShutdown(owner);
                            await probe.WaitForCount(2);
                            Assert.Equal(provider.Home.AbsoluteUri, probe.Urls[1]);
                        }
                    }
                    catch (Exception ex) { failure = ex; }
                    finally
                    {
                        try
                        {
                            owner.Dispose();
                            // A popup disposed during initialization may never start a browser.
                            if (scenario != "popup-confirmed" || environment?.GetProcessInfos().Any() == true)
                                await released.Task.WaitAsync(TimeSpan.FromSeconds(15));
                        }
                        catch (Exception ex) { failure ??= ex; }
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(75)), "Shutdown recovery check did not complete.");
        try { DeleteFixtureDirectory(folder); }
        catch (Exception ex) { failure ??= ex; }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void DeleteFixtureDirectory(string folder)
    {
        var elapsed = Stopwatch.StartNew();
        while (Directory.Exists(folder))
        {
            try { Directory.Delete(folder, recursive: true); return; }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) &&
                (ex.HResult & 0xffff) is (5 or 32) && elapsed.Elapsed < TimeSpan.FromSeconds(15))
            {
                Thread.Sleep(100);
            }
        }
    }

    private static FieldInfo Field(string name) => typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static void QueryShutdown(MainForm owner) =>
        Assert.Equal(new IntPtr(1), SendMessage(owner.Handle, 0x0011, IntPtr.Zero, IntPtr.Zero));

    private static void CancelShutdown(MainForm owner) => SendMessage(owner.Handle, 0x0016, IntPtr.Zero, IntPtr.Zero);

    private static async Task AssertNoNavigation(NavigationProbe probe, int expectedCount)
    {
        await Task.Delay(1000);
        Assert.Equal(expectedCount, probe.Urls.Count);
    }

    private sealed class NavigationProbe
    {
        public List<string> Urls { get; } = [];
        public TaskCompletionSource Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public NavigationProbe(WebView2 view)
        {
            view.CoreWebView2InitializationCompleted += (_, e) =>
            {
                if (!e.IsSuccess) { Loaded.TrySetException(e.InitializationException); return; }
                var core = view.CoreWebView2;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, request) => request.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream(Encoding.UTF8.GetBytes("<!doctype html><p>Shutdown fixture</p>")),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
                core.NavigationStarting += (_, navigation) =>
                {
                    if (navigation.Uri.StartsWith("https://shutdown.invalid/", StringComparison.Ordinal)) Urls.Add(navigation.Uri);
                };
                core.NavigationCompleted += (_, navigation) =>
                {
                    if (navigation.IsSuccess) Loaded.TrySetResult();
                };
            };
        }

        public async Task WaitForCount(int count)
        {
            var elapsed = Stopwatch.StartNew();
            while (Urls.Count < count && elapsed.Elapsed < TimeSpan.FromSeconds(15)) await Task.Delay(25);
            Assert.True(Urls.Count >= count, $"Expected {count} navigations, got {Urls.Count}.");
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr wparam, IntPtr lparam);
}
