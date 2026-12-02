using TapAsk.Core;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace TapAsk;

internal enum UpdateState { Idle, Checking, Downloading, UpToDate, Ready, Failed, Unavailable }

internal sealed class AppUpdater(SettingsStore settings, UpdateManager? managerOverride = null)
{
    private readonly UpdateManager? manager = managerOverride ?? (InstallationLayout.HasVelopackMetadata(AppContext.BaseDirectory)
        ? new(new GithubSource("https://github.com/Sure-Will/tap-ask", null, false), locator: new UpdateLocator(VelopackLocator.Current))
        : null);
    private readonly CancellationTokenSource stopping = new();
    public bool Enabled => settings.AutoUpdateEnabled;
    public bool IsInstalled => manager?.IsInstalled == true;
    public bool HasPendingUpdate => IsInstalled && manager?.UpdatePendingRestart is not null;
    public bool IsChecking => State is UpdateState.Checking or UpdateState.Downloading;
    public UpdateState State { get; private set; }
    public event Action? StateChanged;

    public void SetEnabled(bool enabled) => settings.SaveAutoUpdateEnabled(enabled);

    public async Task CheckIfDueAsync()
    {
        if (IsInstalled && UpdateSchedule.ShouldCheck(Enabled, settings.LastUpdateCheck, DateTimeOffset.UtcNow))
            await CheckAsync(interactive: false);
    }

    public async Task CheckAsync(bool interactive)
    {
        if (IsChecking) return;
        if (manager is null || !manager.IsInstalled)
        {
            if (interactive) SetState(UpdateState.Unavailable);
            return;
        }
        SetState(UpdateState.Checking);
        try
        {
            settings.SaveLastUpdateCheck(DateTimeOffset.UtcNow);
            var update = await manager.CheckForUpdatesAsync().WaitAsync(TimeSpan.FromSeconds(30), stopping.Token);
            if (update is null)
            {
                SetState(UpdateState.UpToDate);
                return;
            }
            SetState(UpdateState.Downloading);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            await manager.DownloadUpdatesAsync(update, cancelToken: timeout.Token);
            SetState(UpdateState.Ready);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            if (stopping.IsCancellationRequested) { SetState(UpdateState.Idle); return; }
            SetState(UpdateState.Failed);
            NavigationLog.Write("app", "update", null, ex.GetType().Name);
        }
    }

    private void SetState(UpdateState state) { State = state; StateChanged?.Invoke(); }

    public void Stop() => stopping.Cancel();

    public bool PrepareExit(bool restart, bool startHidden)
    {
        if (manager is not null && manager.IsInstalled && manager.UpdatePendingRestart is { } pending)
        {
            // Only hand off immediately before exit: Velopack waits at most 60 seconds.
            manager.WaitExitThenApplyUpdates(pending, silent: true, restart: restart,
                restartArgs: restart && startHidden ? ["--background"] : null);
        }
        else if (restart) return false;
        Stop();
        return true;
    }
}
