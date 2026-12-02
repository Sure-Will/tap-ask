using System.Runtime.ExceptionServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using TapAsk.Core;
using Xunit;

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public sealed class WebViewProfileMigrationTests
{
    [Fact]
    public void NativeCookieSurvivesMigrationAndRemovalOfTheOldInstallation()
    {
        string root = Path.Combine(Path.GetTempPath(), "tapask-profile-migration-" + Guid.NewGuid().ToString("N"));
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            using var host = new Form { ShowInTaskbar = false, ClientSize = new Size(300, 200) };
            host.Shown += async (_, _) =>
            {
                try
                {
                    await UseProfile(WebViewDataStorage.LegacyDirectory(root), async core =>
                    {
                        var cookie = core.CookieManager.CreateCookie("session-fixture", "preserved-value", "migration.invalid", "/");
                        cookie.IsSecure = true;
                        cookie.IsHttpOnly = true;
                        cookie.Expires = DateTime.UtcNow.AddDays(1);
                        core.CookieManager.AddOrUpdateCookie(cookie);
                        Assert.Equal("preserved-value", Assert.Single(await core.CookieManager.GetCookiesAsync("https://migration.invalid/")).Value);
                    });
                    WebViewDataStorage.StageLegacyData(root);
                    // A native rollback restores the original directory by
                    // renaming it. An older app can then update the same profile.
                    string legacy = WebViewDataStorage.LegacyDirectory(root);
                    Directory.Move(legacy, legacy + ".rollback");
                    Directory.Move(legacy + ".rollback", legacy);
                    await UseProfile(legacy, async core =>
                    {
                        var cookie = Assert.Single(await core.CookieManager.GetCookiesAsync("https://migration.invalid/"));
                        cookie.Value = "newer-value";
                        core.CookieManager.AddOrUpdateCookie(cookie);
                    });
                    var destination = WebViewDataStorage.Prepare(root);
                    Directory.Delete(Path.Combine(root, "TapAsk"), recursive: true);
                    await UseProfile(destination, async core =>
                    {
                        var cookie = Assert.Single(await core.CookieManager.GetCookiesAsync("https://migration.invalid/"));
                        Assert.Equal("session-fixture", cookie.Name);
                        Assert.Equal("newer-value", cookie.Value);
                        Assert.True(cookie.IsHttpOnly);
                    });
                }
                catch (Exception ex) { failure = ex; }
                finally { host.Close(); }
            };

            async Task UseProfile(string folder, Func<CoreWebView2, Task> check)
            {
                var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: folder);
                environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
                using var view = new WebView2 { Dock = DockStyle.Fill };
                host.Controls.Add(view);
                try
                {
                    await view.EnsureCoreWebView2Async(environment).WaitAsync(TimeSpan.FromSeconds(20));
                    await check(view.CoreWebView2);
                }
                finally
                {
                    host.Controls.Remove(view);
                    view.Dispose();
                    await exited.Task.WaitAsync(TimeSpan.FromSeconds(15));
                }
            }

            Application.Run(host);
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(75)), "Profile migration check did not complete.");
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
