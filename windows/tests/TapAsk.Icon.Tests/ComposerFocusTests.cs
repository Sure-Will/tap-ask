using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using TapAsk;
using TapAsk.Core;
using Xunit;
using Xunit.Abstractions;

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public class ComposerFocusTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("textarea")]
    [InlineData("rich")]
    [InlineData("rich-empty")]
    [InlineData("rich-attribute")]
    [InlineData("filtered")]
    [InlineData("loading")]
    [InlineData("environment-ready")]
    [InlineData("rapid")]
    [InlineData("ambiguous")]
    [InlineData("login-fields")]
    [InlineData("hidden")]
    [InlineData("deactivated")]
    [InlineData("popup")]
    public void HotkeyShowTargetsTheComposerWithoutChangingOtherInput(string scenario)
    {
        string folder = Path.Combine(Path.GetTempPath(), "tapask-focus-" + Guid.NewGuid().ToString("N"));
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
                var store = new SettingsStore(Path.Combine(folder, "settings.json"));
                store.SaveGlobalShortcut(new GlobalShortcut((uint)Keys.F24,
                    ShortcutModifiers.Control | ShortcutModifiers.Alt | ShortcutModifiers.Shift));
                var provider = new Provider("focus-" + scenario, "Focus fixture", new Uri("https://focus.invalid/"), ["focus.invalid"]);
                using var owner = new MainForm(settingsStore: store, providerCatalog: new([], [provider]));
                Field("environmentStarted").SetValue(owner, true);
                owner.Shown += async (_, _) =>
                {
                    ProviderSession? session = null;
                    LoginPopup? popup = null;
                    var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var permitResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(folder, "webview"));
                        environment.BrowserProcessExited += (_, _) => released.TrySetResult();
                        output.WriteLine($"Scenario={scenario}, Runtime={environment.BrowserVersionString}");
                        if (scenario == "environment-ready") { Hotkey(owner); Hotkey(owner); }
                        Field("environment").SetValue(owner, environment);
                        if (scenario == "environment-ready")
                        {
                            typeof(MainForm).GetMethod("EnsureSession", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, null);
                            session = ((Dictionary<string, ProviderSession>)Field("sessions").GetValue(owner)!)[provider.Id];
                        }
                        else
                        {
                            session = new ProviderSession(owner, provider, [], store, environment);
                            ((Dictionary<string, ProviderSession>)Field("sessions").GetValue(owner)!).Add(provider.Id, session);
                            ((Panel)Field("pageHost").GetValue(owner)!).Controls.Add(session.View);
                        }
                        if (scenario != "loading") permitResponse.SetResult();
                        var loaded = InstallPage(session.View, Html(scenario), permitResponse.Task);
                        if (scenario != "environment-ready") await session.InitializeAsync();
                        else await loaded.WaitAsync(TimeSpan.FromSeconds(15));
                        var core = session.View.CoreWebView2;
                        if (scenario == "environment-ready")
                        {
                            await FocusCompletion(session).WaitAsync(TimeSpan.FromSeconds(6));
                            Assert.NotEqual(0, await Node(core, "#composer:focus"));
                        }
                        if (scenario != "loading")
                        {
                            await loaded.WaitAsync(TimeSpan.FromSeconds(15));
                            await Focus(core, "#sidebar");
                        }
                        if (scenario == "popup")
                        {
                            popup = (LoginPopup)typeof(MainForm).GetMethod("CreateLoginPopup", BindingFlags.Instance | BindingFlags.NonPublic)!
                                .Invoke(owner, [session, provider.Home])!;
                            var popupLoaded = InstallPage(popup.View, "<input id='login' type='email'>", Task.CompletedTask);
                            popup.Show(owner);
                            await popup.InitializeAsync(environment);
                            popup.View.CoreWebView2.Navigate(provider.Home.AbsoluteUri);
                            await popupLoaded.WaitAsync(TimeSpan.FromSeconds(15));
                            await Focus(popup.View.CoreWebView2, "#login");
                        }

                        // Exercise the actual registered-hotkey handler, without borrowing the user's shortcut.
                        Hotkey(owner);
                        Assert.False(owner.Visible);
                        using var other = new Form { Text = "Foreground fixture", ShowInTaskbar = false };
                        other.Show(); other.Activate();
                        Hotkey(owner);
                        Assert.True(owner.Visible);
                        if (scenario == "loading")
                        {
                            permitResponse.SetResult();
                            await loaded.WaitAsync(TimeSpan.FromSeconds(15));
                        }
                        if (scenario == "hidden") Hotkey(owner);
                        if (scenario == "deactivated") other.Activate();
                        if (scenario == "rapid")
                            for (int i = 0; i < 5; i++) { Hotkey(owner); other.Activate(); Hotkey(owner); }
                        await FocusCompletion(session).WaitAsync(TimeSpan.FromSeconds(6));

                        if (scenario is "textarea" or "rich" or "rich-empty" or "rich-attribute" or "filtered" or "loading" or "rapid" or "environment-ready")
                        {
                            Assert.NotEqual(0, await Node(core, "#composer:focus"));
                            Assert.Equal(owner.Handle, GetForegroundWindow());
                            Assert.True(session.View.ContainsFocus, "The WebView must own native keyboard focus before typing.");
                            await SendText(core, "首字A");
                            await AssertText(core, "首字A");
                            await Focus(core, "#sidebar");
                            Hotkey(owner); other.Activate(); Hotkey(owner);
                            await FocusCompletion(session).WaitAsync(TimeSpan.FromSeconds(6));
                            Assert.NotEqual(0, await Node(core, "#composer:focus"));
                            Assert.Equal(owner.Handle, GetForegroundWindow());
                            await SendText(core, "B");
                            await AssertText(core, "首字AB");
                        }
                        else if (scenario == "popup")
                        {
                            Assert.Equal(popup!.Handle, GetForegroundWindow());
                            Assert.NotEqual(0, await Node(popup.View.CoreWebView2, "#login:focus"));
                            Assert.Equal(0, await Node(core, "#composer:focus"));
                        }
                        else
                        {
                            Assert.Equal(0, await Node(core, "#composer:focus"));
                            if (scenario is "hidden" or "deactivated") Assert.Equal(other.Handle, GetForegroundWindow());
                            else Assert.NotEqual(0, await Node(core, "#sidebar:focus"));
                        }
                        Assert.False(core.Settings.AreDevToolsEnabled);
                        Assert.False(core.Settings.IsWebMessageEnabled);
                    }
                    catch (Exception ex) { failure = ex; }
                    finally
                    {
                        permitResponse.TrySetResult();
                        try
                        {
                            owner.Dispose();
                            if (session is not null) await FocusCompletion(session).WaitAsync(TimeSpan.FromSeconds(6));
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(75)), "Native composer-focus check did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        Directory.Delete(folder, recursive: true);
    }

    private static string Html(string scenario)
    {
        string editor = scenario.StartsWith("rich", StringComparison.Ordinal) ?
            "<div id='composer' " + (scenario == "rich-empty" ? "contenteditable=''" : scenario == "rich-attribute" ? "contenteditable" : "contenteditable='true'") +
            " style='height:120px;border:1px solid'></div>" :
            scenario == "login-fields" ? "<input type='email'><input type='password'>" : "<textarea id='composer'></textarea>";
        string extra = scenario switch
        {
            "filtered" => "<textarea disabled></textarea><textarea readonly></textarea><textarea hidden></textarea>" +
                "<div style='display:none'><textarea></textarea></div><textarea style='visibility:hidden'></textarea><textarea style='opacity:0'></textarea>" +
                "<div style='opacity:0'><div><textarea></textarea></div></div>",
            "ambiguous" => "<textarea></textarea>",
            _ => ""
        };
        return "<!doctype html><meta charset='utf-8'><style>body{background:white;color:black}textarea{width:250px;height:100px}</style>" +
            "<button id='sidebar'>Sidebar</button><input type='search' placeholder='Search'>" + extra + editor;
    }

    private static Task InstallPage(WebView2 view, string html, Task permit)
    {
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (!e.IsSuccess) { loaded.TrySetException(e.InitializationException); return; }
            var core = view.CoreWebView2;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += async (_, request) =>
            {
                using var deferral = request.GetDeferral();
                await permit;
                request.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
            core.NavigationCompleted += (_, navigation) =>
            {
                if (navigation.IsSuccess) loaded.TrySetResult();
                else loaded.TrySetException(new InvalidOperationException("Fixture navigation failed: " + navigation.WebErrorStatus));
            };
        };
        return loaded.Task;
    }

    private static FieldInfo Field(string name) => typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    private async Task FocusCompletion(ProviderSession session)
    {
        var pending = typeof(ProviderSession).GetField("composerFocusRequested", BindingFlags.Instance | BindingFlags.NonPublic);
        var clock = Stopwatch.StartNew();
        if (pending?.GetValue(session) is true)
            output.WriteLine("Waiting for the session's navigation handler to dispatch the pending focus request.");
        // Our navigation listener is registered before the session's. Wait for its request to be dispatched,
        // rather than accidentally awaiting the previous (already completed) operation during navigation.
        while (pending?.GetValue(session) is true)
        {
            if (clock.Elapsed >= TimeSpan.FromSeconds(5)) throw new TimeoutException("Pending composer focus was not dispatched.");
            await Task.Delay(10);
        }
        await ((Task?)typeof(ProviderSession).GetField("composerFocusTask", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(session) ?? Task.CompletedTask);
    }
    private static void Hotkey(MainForm owner) => SendMessage(owner.Handle, 0x0312, new IntPtr(1), IntPtr.Zero);
    private static async Task<JsonDocument> Call(CoreWebView2 core, string method, object parameters) =>
        JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters)).WaitAsync(TimeSpan.FromSeconds(5)));
    private static async Task<int> Node(CoreWebView2 core, string selector)
    {
        using var document = await Call(core, "DOM.getDocument", new { depth = 0 });
        using var found = await Call(core, "DOM.querySelector", new { nodeId = document.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32(), selector });
        return found.RootElement.GetProperty("nodeId").GetInt32();
    }
    private static async Task Focus(CoreWebView2 core, string selector)
    {
        using var result = await Call(core, "DOM.focus", new { nodeId = await Node(core, selector) });
    }
    private static async Task AssertText(CoreWebView2 core, string expected)
    {
        int nodeId = await Node(core, "#composer");
        var clock = Stopwatch.StartNew();
        string? actual;
        do
        {
            using var tree = await Call(core, "Accessibility.getPartialAXTree", new { nodeId, fetchRelatives = false });
            actual = tree.RootElement.GetProperty("nodes").EnumerateArray()
                .Where(n => n.TryGetProperty("value", out _)).Select(n => n.GetProperty("value").GetProperty("value").GetString()).FirstOrDefault();
            if (actual == expected) return;
            await Task.Delay(25);
        } while (clock.Elapsed < TimeSpan.FromSeconds(2));
        Assert.Equal(expected, actual);
    }
    private static async Task SendText(CoreWebView2 core, string text)
    {
        // Target this browser's focused element without sending global keystrokes to the user's desktop.
        using var result = await Call(core, "Input.insertText", new { text });
    }
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
}
