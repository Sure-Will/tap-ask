using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace TapAsk.Core;

public static class InstallDirectory
{
    public static bool IsTapAsk(string directory)
    {
        if (File.Exists(Path.Combine(directory, ".portable"))) return false;
        if (!InstallationLayout.HasVelopackMetadata(Path.Combine(directory, "current"))) return false;
        var manifest = XDocument.Load(Path.Combine(directory, "current", "sq.version"));
        return manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "id")?.Value == "TapAsk";
    }

    public static string Validate(string value, string localAppData, string roamingAppData, string? installedDirectory)
    {
        // A rooted Windows path can still be drive-relative (C:apps) or omit the drive (\apps).
        bool windows = Path.DirectorySeparatorChar == '\\';
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value) ||
            (windows && Path.GetPathRoot(value)!.Length < 3))
            throw new InvalidOperationException("请选择完整的本地安装路径。");
        var path = Path.GetFullPath(value);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || Directory.GetParent(path) is null ||
            (windows && new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network))
            throw new InvalidOperationException("请在本机磁盘上选择一个专用文件夹，不要选择磁盘根目录或网络目录。");
        path = TrimSeparators(path);
        if (windows)
        {
            var device = new StringBuilder(32768);
            if (QueryDosDevice(path.Substring(0, 2), device, device.Capacity) == 0)
                throw new IOException("无法确认安装磁盘，请检查该磁盘是否可用。", new Win32Exception(Marshal.GetLastWin32Error()));
            if (device.ToString().StartsWith(@"\??\", StringComparison.Ordinal))
                throw new InvalidOperationException("请选择磁盘上的实际目录，不要使用映射到文件夹的盘符。");
        }
        if (Overlaps(path, WebViewDataStorage.DataRoot(localAppData)) || Overlaps(path, Path.Combine(roamingAppData, "TapAsk")))
            throw new InvalidOperationException("安装目录不能与 TapAsk 的用户数据目录重叠。");
        if (installedDirectory is not null && !Same(path, installedDirectory))
            throw new InvalidOperationException("已安装 TapAsk，更新将沿用原目录。如需更换位置，请先在原目录完成本次更新，再卸载并重新安装。");
        RejectLinks(path);
        RejectLinks(WebViewDataStorage.DataRoot(localAppData));
        RejectLinks(Path.Combine(roamingAppData, "TapAsk"));
        if (File.Exists(path)) throw new InvalidOperationException("安装路径已被同名文件占用。");
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any() && !IsTapAsk(path)
            && !IsLegacyDataOnly(path, localAppData))
            throw new InvalidOperationException("请选择空文件夹，避免覆盖已有文件。");
        return path;
    }

    private static void RejectLinks(string path)
    {
        for (var parent = new DirectoryInfo(path); parent is not null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("安装目录和用户数据目录不能经过链接或目录联接。");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string deviceName, StringBuilder targetPath, int maxLength);

    private static bool IsLegacyDataOnly(string path, string localAppData) =>
        Same(path, Path.Combine(localAppData, "TapAsk")) && Directory.EnumerateFileSystemEntries(path).All(entry =>
            Directory.Exists(entry) && Path.GetFileName(entry) is "WebView2" or "logs");

    private static string TrimSeparators(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool Same(string first, string second) => string.Equals(
        TrimSeparators(Path.GetFullPath(first)), TrimSeparators(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);

    private static bool Overlaps(string first, string second) => Same(first, second) ||
        first.StartsWith(TrimSeparators(second) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
        second.StartsWith(TrimSeparators(first) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
