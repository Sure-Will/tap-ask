using System.Security.Cryptography;
using System.Text;
using TapAsk;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;
using Xunit;

namespace TapAsk.WindowsTests;

public class UpdateStateTests
{
    [Fact]
    public async Task ManualCheckReportsProgressAndDoesNotStartTwice()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"tapask-update-state-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var downloader = new ControlledDownloader();
            var updater = CreateUpdater(directory, downloader);
            var states = new List<UpdateState>();
            updater.StateChanged += () => states.Add(updater.State);

            var check = updater.CheckAsync(interactive: true);
            Assert.Equal(UpdateState.Checking, updater.State);
            Assert.True(updater.IsChecking);
            await downloader.ReleaseStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await updater.CheckAsync(interactive: true);
            Assert.Equal(1, downloader.ReleaseRequests);
            downloader.Release.SetResult("[]");
            await check;

            Assert.False(updater.IsChecking);
            Assert.Equal(new[] { UpdateState.Checking, UpdateState.UpToDate }, states);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task AvailableUpdateReportsDownloadAndReady()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"tapask-update-state-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var downloader = new ControlledDownloader();
            var updater = CreateUpdater(directory, downloader);
            var states = new List<UpdateState>();
            updater.StateChanged += () => states.Add(updater.State);

            var check = updater.CheckAsync(interactive: true);
            downloader.Release.SetResult(ControlledDownloader.ReleaseWithUpdate);
            await downloader.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(UpdateState.Downloading, updater.State);
            Assert.True(updater.IsChecking);
            downloader.AllowDownload.SetResult();
            await check;

            Assert.False(updater.IsChecking);
            Assert.Equal(new[] { UpdateState.Checking, UpdateState.Downloading, UpdateState.Ready }, states);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task FailedOrUnavailableChecksReportTheirResult()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"tapask-update-state-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var downloader = new ControlledDownloader();
            var updater = CreateUpdater(directory, downloader);
            var check = updater.CheckAsync(interactive: true);
            downloader.Release.SetException(new HttpRequestException("offline"));
            await check;
            Assert.Equal(UpdateState.Failed, updater.State);
            Assert.False(updater.IsChecking);
            downloader.ResetRelease();
            var retry = updater.CheckAsync(interactive: true);
            Assert.Equal(UpdateState.Checking, updater.State);
            downloader.Release.SetResult("[]");
            await retry;
            Assert.Equal(UpdateState.UpToDate, updater.State);

            var unavailable = new AppUpdater(new SettingsStore(Path.Combine(directory, "source.json")));
            await unavailable.CheckAsync(interactive: true);
            Assert.Equal(UpdateState.Unavailable, unavailable.State);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static AppUpdater CreateUpdater(string directory, ControlledDownloader downloader)
    {
        var source = new GithubSource("https://github.com/Sure-Will/tap-ask", null, false, downloader);
        var locator = new TestVelopackLocator("TapAsk", "0.1.11", directory, null, null, null, "win");
        var manager = new UpdateManager(source, new UpdateOptions { ExplicitChannel = "win" }, locator);
        return new AppUpdater(new SettingsStore(Path.Combine(directory, "settings.json")), manager);
    }

    private sealed class ControlledDownloader : IFileDownloader
    {
        private static readonly byte[] Package = Encoding.UTF8.GetBytes("test update package");
        public static string ReleaseWithUpdate => """
            [{"name":"0.1.12","prerelease":false,"published_at":"2026-11-16T00:00:00Z","assets":[
              {"name":"releases.win.json","browser_download_url":"https://example.test/releases.win.json"},
              {"name":"TapAsk-0.1.12-full.nupkg","browser_download_url":"https://example.test/TapAsk-0.1.12-full.nupkg"}
            ]}]
            """;
        public TaskCompletionSource<string> Release { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowDownload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ReleaseRequests;

        public void ResetRelease() => Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers = null, double timeout = 30)
        {
            if (url.Contains("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref ReleaseRequests);
                ReleaseStarted.TrySetResult();
                return Release.Task;
            }
            if (url.EndsWith("/releases.win.json", StringComparison.Ordinal))
            {
                var sha1 = Convert.ToHexString(SHA1.HashData(Package));
                var sha256 = Convert.ToHexString(SHA256.HashData(Package));
                return Task.FromResult($$"""{"Assets":[{"PackageId":"TapAsk","Version":"0.1.12","Type":"Full","FileName":"TapAsk-0.1.12-full.nupkg","SHA1":"{{sha1}}","SHA256":"{{sha256}}","Size":{{Package.Length}}}]}""");
            }
            throw new InvalidOperationException("Unexpected test URL.");
        }

        public async Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers = null, double timeout = 30) =>
            Encoding.UTF8.GetBytes(await DownloadString(url, headers, timeout));

        public async Task DownloadFile(string url, string targetFile, Action<int> progress,
            IDictionary<string, string>? headers = null, double timeout = 30, CancellationToken cancelToken = default)
        {
            if (!url.EndsWith("/TapAsk-0.1.12-full.nupkg", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected package URL.");
            DownloadStarted.SetResult();
            await AllowDownload.Task.WaitAsync(cancelToken);
            await File.WriteAllBytesAsync(targetFile, Package, cancelToken);
        }
    }
}
