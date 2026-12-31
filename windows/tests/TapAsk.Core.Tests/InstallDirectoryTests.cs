using TapAsk.Core;

namespace TapAsk.Core.Tests;

public sealed class InstallDirectoryTests : IDisposable
{
    // Use the build directory: macOS's system temp path passes through /var, a
    // symlink, which this Windows installation policy deliberately refuses.
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "tapask-install-" + Guid.NewGuid().ToString("N"));
    private string Local => Path.Combine(root, "Local");
    private string Roaming => Path.Combine(root, "Roaming");

    [Fact]
    public void AcceptsAnEmptyCustomDirectoryWithSpacesAndUnicode()
    {
        var target = Path.Combine(root, "应用", "My TapAsk");
        Assert.Equal(target, InstallDirectory.Validate(target, Local, Roaming, null));
        Directory.CreateDirectory(target);
        Assert.Equal(target, InstallDirectory.Validate(target + Path.DirectorySeparatorChar, Local, Roaming, null));
    }

    [Fact]
    public void RefusesToReplaceUnrelatedFiles()
    {
        var target = Path.Combine(root, "documents");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep.txt"), "user file");
        Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(target, Local, Roaming, null));
        Assert.Equal("user file", File.ReadAllText(Path.Combine(target, "keep.txt")));
    }

    [Fact]
    public void RecognizesOnlyTapAskAndKeepsAnExistingInstallationInItsDirectory()
    {
        var target = Path.Combine(root, "custom");
        CreateInstallation(target, "TapAsk");
        Assert.Equal(target, InstallDirectory.Validate(target, Local, Roaming, target));
        Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(Path.Combine(root, "second"), Local, Roaming, target));
        var unrelated = Path.Combine(root, "other");
        CreateInstallation(unrelated, "OtherApp");
        Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(unrelated, Local, Roaming, null));
    }

    [Fact]
    public void PortableExtractionDoesNotAuthorizeReplacingItsSurroundingDirectory()
    {
        var target = Path.Combine(root, "shared-tools");
        CreateInstallation(target, "TapAsk");
        File.WriteAllText(Path.Combine(target, ".portable"), "");
        File.WriteAllText(Path.Combine(target, "keep.txt"), "unrelated user file");
        Assert.False(InstallDirectory.IsTapAsk(target));
        Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(target, Local, Roaming, null));
        Assert.Equal("unrelated user file", File.ReadAllText(Path.Combine(target, "keep.txt")));
    }

    [Fact]
    public void ProtectsDataDirectoriesTheirParentsAndTheirChildren()
    {
        foreach (var target in new[] { Local, WebViewDataStorage.DataRoot(Local), WebViewDataStorage.DirectoryPath(Local),
                     Path.Combine(Roaming, "TapAsk"), Path.Combine(Roaming, "TapAsk", "program") })
            Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(target, Local, Roaming, null));
        Assert.Equal(Path.Combine(Local, "TapAskData2"), InstallDirectory.Validate(Path.Combine(Local, "TapAskData2"), Local, Roaming, null));
    }

    [Fact]
    public void RejectsRelativePathsAndDriveRoots()
    {
        Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate("TapAsk", Local, Roaming, null));
        Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(Path.GetPathRoot(root)!, Local, Roaming, null));
        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(@"C:TapAsk", Local, Roaming, null));
            Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(@"\TapAsk", Local, Roaming, null));
            Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(@"\\server\share\TapAsk", Local, Roaming, null));
        }
    }

    [Fact]
    public void DefaultInstallCanMigrateDataLeftByThePortableApp()
    {
        Directory.CreateDirectory(WebViewDataStorage.LegacyDirectory(Local));
        var target = Path.Combine(Local, "TapAsk");
        Assert.Equal(target, InstallDirectory.Validate(target, Local, Roaming, null));
        File.WriteAllText(Path.Combine(target, "unrelated.txt"), "keep");
        Assert.Throws<InvalidOperationException>(() => InstallDirectory.Validate(target, Local, Roaming, null));
    }

    private static void CreateInstallation(string target, string id)
    {
        Directory.CreateDirectory(Path.Combine(target, "current"));
        File.WriteAllText(Path.Combine(target, "Update.exe"), "fixture");
        File.WriteAllText(Path.Combine(target, "current", "sq.version"), $"<package><metadata><id>{id}</id></metadata></package>");
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
}
