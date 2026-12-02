using TapAsk.Core;

namespace TapAsk.Core.Tests;

public sealed class WebViewDataStorageTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "tapask-data-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void MigratedDataSurvivesDeletingTheEntireDefaultInstallation()
    {
        WriteLegacy("Default/Network/Cookies", "cookie fixture");
        WriteLegacy("Default/IndexedDB/site", "site fixture");
        var data = WebViewDataStorage.Prepare(root);
        Directory.Delete(Path.Combine(root, "TapAsk"), recursive: true);
        Assert.Equal("cookie fixture", File.ReadAllText(Path.Combine(data, "Default/Network/Cookies")));
        Assert.Equal("site fixture", File.ReadAllText(Path.Combine(data, "Default/IndexedDB/site")));
    }

    [Fact]
    public void ExistingDestinationIsAuthoritativeAndLegacyCopyIsNotMerged()
    {
        WriteLegacy("Default/Network/Cookies", "old");
        var data = WebViewDataStorage.Prepare(root);
        File.WriteAllText(Path.Combine(data, "Default/Network/Cookies"), "new login");
        WriteLegacy("Default/Network/Cookies", "stale login");
        Assert.Equal(data, WebViewDataStorage.Prepare(root));
        Assert.Equal("new login", File.ReadAllText(Path.Combine(data, "Default/Network/Cookies")));
    }

    [Fact]
    public void InterruptedSetupRecoversACompleteStageAfterOldInstallationWasRemoved()
    {
        WriteLegacy("Default/Network/Cookies", "saved login");
        WebViewDataStorage.StageLegacyData(root);
        Assert.False(Directory.Exists(WebViewDataStorage.DirectoryPath(root)));
        Directory.Delete(Path.Combine(root, "TapAsk"), recursive: true);
        var data = WebViewDataStorage.Prepare(root);
        Assert.Equal("saved login", File.ReadAllText(Path.Combine(data, "Default/Network/Cookies")));
    }

    [Fact]
    public void FailedSetupKeepsLegacyDataAndNextAttemptUsesTheLatestSource()
    {
        WriteLegacy("Default/Network/Cookies", "before setup");
        bool stagedHere = WebViewDataStorage.StageLegacyData(root);
        WebViewDataStorage.CancelStagedData(root, stagedHere);
        Assert.False(Directory.Exists(WebViewDataStorage.DirectoryPath(root)));
        WriteLegacy("Default/Network/Cookies", "after cancelled setup");
        var data = WebViewDataStorage.Prepare(root);
        Assert.Equal("after cancelled setup", File.ReadAllText(Path.Combine(data, "Default/Network/Cookies")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecreatedLegacyDirectoryDoesNotReplaceACompleteRecoveryStage(bool retrySetup)
    {
        WriteLegacy("Default/Network/Cookies", "original login");
        WebViewDataStorage.StageLegacyData(root);
        Directory.Delete(Path.Combine(root, "TapAsk"), recursive: true);
        // An older portable version can recreate its fixed data path after Setup
        // has replaced the installation but before the frontend commits its copy.
        WriteLegacy("Default/Network/Cookies", "new empty-profile login");
        Assert.Throws<InvalidOperationException>(() =>
        {
            if (retrySetup) WebViewDataStorage.StageLegacyData(root);
            else WebViewDataStorage.Prepare(root);
        });
        Assert.Equal("original login", File.ReadAllText(Path.Combine(root,
            "TapAskData/WebView2.migrating/Default/Network/Cookies")));
        Assert.Equal("new empty-profile login", File.ReadAllText(Path.Combine(
            WebViewDataStorage.LegacyDirectory(root), "Default/Network/Cookies")));
    }

    [Fact]
    public void FailedRetryCannotDiscardAStageFromAnInterruptedInstallation()
    {
        WriteLegacy("Default/Network/Cookies", "original login");
        WebViewDataStorage.StageLegacyData(root);
        Directory.Delete(Path.Combine(root, "TapAsk"), recursive: true);
        WriteLegacy("Default/Network/Cookies", "recreated profile");
        Assert.Throws<InvalidOperationException>(() => WebViewDataStorage.StageLegacyData(root));
        WebViewDataStorage.CancelStagedData(root, false);
        Directory.Delete(Path.Combine(root, "TapAsk"), recursive: true);
        var data = WebViewDataStorage.Prepare(root);
        Assert.Equal("original login", File.ReadAllText(Path.Combine(data, "Default/Network/Cookies")));
    }

    [Fact]
    public void InterruptedBeforeNativeInstallRefreshesFromTheSurvivingOriginalProfile()
    {
        WriteLegacy("Default/Network/Cookies", "before setup");
        WebViewDataStorage.StageLegacyData(root);
        // The frontend can exit before starting Velopack. The older app can
        // continue using this original profile before the next installation.
        WriteLegacy("Default/Network/Cookies", "newer login");
        var data = WebViewDataStorage.Prepare(root);
        Assert.Equal("newer login", File.ReadAllText(Path.Combine(data, "Default/Network/Cookies")));
    }

    [Fact]
    public void LockedDataDoesNotCreateAPartialDestinationOrDeleteTheOriginal()
    {
        var source = WriteLegacy("Default/Network/Cookies", "locked login");
        using (var locked = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Throws<IOException>(() => WebViewDataStorage.Prepare(root));
        Assert.False(Directory.Exists(WebViewDataStorage.DirectoryPath(root)));
        Assert.Equal("locked login", File.ReadAllText(source));
        var data = WebViewDataStorage.Prepare(root);
        Assert.Equal("locked login", File.ReadAllText(Path.Combine(data, "Default/Network/Cookies")));
    }

    [Fact]
    public void FreshProfileIsOutsideTheInstallerRoot()
    {
        var data = WebViewDataStorage.Prepare(root);
        Assert.True(Directory.Exists(data));
        Assert.False(Path.GetRelativePath(Path.Combine(root, "TapAsk"), data).StartsWith("WebView2"));
        Assert.Equal(Path.Combine(root, "TapAskData", "WebView2"), data);
    }

    private string WriteLegacy(string relative, string value)
    {
        var path = Path.Combine(WebViewDataStorage.LegacyDirectory(root), relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value);
        return path;
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
}
