namespace TapAsk.Core;

/// <summary>Browser data is independent of the directory removed by the installer.</summary>
public static class WebViewDataStorage
{
    private const string MigrationIdFile = ".tapask-migration-id";
    public static string DataRoot(string localAppData) => Path.Combine(localAppData, "TapAskData");
    public static string DirectoryPath(string localAppData) => Path.Combine(DataRoot(localAppData), "WebView2");
    public static string LegacyDirectory(string localAppData) => Path.Combine(localAppData, "TapAsk", "WebView2");
    private static string StagedDirectory(string localAppData) => Path.Combine(DataRoot(localAppData), "WebView2.migrating");

    // The caller holds TapAsk's single-instance mutex, before creating any WebView.
    public static string Prepare(string localAppData)
    {
        StageLegacyData(localAppData);
        CommitStagedData(localAppData);
        var destination = DirectoryPath(localAppData);
        Directory.CreateDirectory(destination);
        return destination;
    }

    // Setup stages before Velopack can replace the old installation. It commits only
    // after installation succeeds. A completed stage survives an interrupted setup.
    // Returns true only when this attempt created the stage. An earlier complete
    // stage may be the sole surviving copy after an interrupted installation.
    public static bool StageLegacyData(string localAppData)
    {
        var destination = DirectoryPath(localAppData);
        if (Directory.Exists(destination)) return false;
        if (File.Exists(destination)) throw new IOException("网页数据目录被同名文件占用。");
        var staged = StagedDirectory(localAppData);
        var source = LegacyDirectory(localAppData);
        if (!Directory.Exists(source)) return false;
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("旧网页数据包含链接目录，无法自动迁移。");
        var sourceId = ReadMigrationId(source);
        bool refreshing = Directory.Exists(staged);
        // Velopack renames the whole original directory during installation and
        // rollback. The marker distinguishes that surviving profile from a new
        // profile created by an older portable app after an interrupted install.
        if (refreshing && (sourceId is null || sourceId != ReadMigrationId(staged)))
            throw new InvalidOperationException("检测到两份不同的网页数据，已保留旧数据和迁移副本。请先备份并确认要保留的数据，再重新打开 TapAsk 或安装程序。");
        if (sourceId is null)
        {
            using var marker = new StreamWriter(new FileStream(Path.Combine(source, MigrationIdFile),
                FileMode.CreateNew, FileAccess.Write, FileShare.None));
            marker.Write(Guid.NewGuid().ToString("N"));
        }

        Directory.CreateDirectory(DataRoot(localAppData));
        var temporary = Path.Combine(DataRoot(localAppData), "WebView2.copy-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDirectory(source, temporary);
            if (refreshing) Directory.Delete(staged, recursive: true);
            Directory.Move(temporary, staged);
            return true;
        }
        finally
        {
            if (Directory.Exists(temporary)) Directory.Delete(temporary, recursive: true);
        }
    }

    public static void CommitStagedData(string localAppData)
    {
        var staged = StagedDirectory(localAppData);
        if (!Directory.Exists(DirectoryPath(localAppData)) && Directory.Exists(staged))
        {
            Directory.Move(staged, DirectoryPath(localAppData));
            var destination = DirectoryPath(localAppData);
            RemoveSourceMarker(localAppData, ReadMigrationId(destination));
            File.Delete(Path.Combine(destination, MigrationIdFile));
        }
    }

    public static void CancelStagedData(string localAppData, bool createdByThisAttempt)
    {
        // A failed native install restores the old directory by renaming its backup.
        // This only permits discarding our own stage, never a prior recovery copy.
        if (createdByThisAttempt && Directory.Exists(StagedDirectory(localAppData)) &&
            ReadMigrationId(StagedDirectory(localAppData)) is string id && id == ReadMigrationId(LegacyDirectory(localAppData)))
        {
            Directory.Delete(StagedDirectory(localAppData), recursive: true);
            RemoveSourceMarker(localAppData, id);
        }
    }

    private static string? ReadMigrationId(string directory)
    {
        var path = Path.Combine(directory, MigrationIdFile);
        if (!File.Exists(path)) return null;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("旧网页数据包含链接，无法自动迁移。");
        var value = File.ReadAllText(path);
        return Guid.TryParseExact(value, "N", out _) ? value : throw new IOException("网页数据迁移标记无效，请保留现有数据并检查上次安装。");
    }

    private static void RemoveSourceMarker(string localAppData, string? id)
    {
        var source = LegacyDirectory(localAppData);
        if (id is not null && id == ReadMigrationId(source)) File.Delete(Path.Combine(source, MigrationIdFile));
    }

    private static void CopyDirectory(string source, string destination)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("旧网页数据包含链接目录，无法自动迁移。");
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("旧网页数据包含链接，无法自动迁移。");
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if ((attributes & FileAttributes.Directory) != 0) CopyDirectory(entry, target);
            else
            {
                // Fail instead of copying a database while a lingering browser is writing it.
                using var input = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.None);
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            }
        }
    }
}
