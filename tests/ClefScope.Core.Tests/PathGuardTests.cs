using ClefScope.Core;

namespace ClefScope.Core.Tests;

public class PathGuardTests
{
    [Fact]
    public void Relative_path_inside_root_is_resolved()
    {
        using var dir = new TempDir();
        var file = dir.Write("logs/app.clef", "{}");
        var guard = new PathGuard(dir.Path);

        Assert.Equal(Path.GetFullPath(file), guard.ResolveFile("logs/app.clef"));
    }

    [Theory]
    [InlineData("../outside.clef")]
    [InlineData("logs/../../outside.clef")]
    public void Parent_traversal_is_rejected(string path)
    {
        using var outer = new TempDir();
        var root = Path.Combine(outer.Path, "root");
        Directory.CreateDirectory(Path.Combine(root, "logs"));
        outer.Write("outside.clef", "{}");
        var guard = new PathGuard(root);

        var ex = Assert.Throws<UnauthorizedAccessException>(() => guard.ResolveFile(path));
        Assert.Contains("outside the log root", ex.Message);
    }

    [Fact]
    public void Absolute_path_outside_root_is_rejected()
    {
        using var root = new TempDir();
        using var other = new TempDir();
        var file = other.Write("secret.clef", "{}");
        var guard = new PathGuard(root.Path);

        Assert.Throws<UnauthorizedAccessException>(() => guard.ResolveFile(file));
    }

    [Fact]
    public void Sibling_directory_with_same_prefix_is_rejected()
    {
        using var outer = new TempDir();
        Directory.CreateDirectory(Path.Combine(outer.Path, "logs"));
        outer.Write("logs-private/secret.clef", "{}");
        var guard = new PathGuard(Path.Combine(outer.Path, "logs"));

        Assert.Throws<UnauthorizedAccessException>(() => guard.ResolveFile("../logs-private/secret.clef"));
    }

    [Fact]
    public void Symlink_to_file_outside_root_is_rejected()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Creating symlinks needs extra rights on Windows.
        }

        using var root = new TempDir();
        using var other = new TempDir();
        var secret = other.Write("secret.clef", "{}");
        File.CreateSymbolicLink(Path.Combine(root.Path, "link.clef"), secret);
        var guard = new PathGuard(root.Path);

        var ex = Assert.Throws<UnauthorizedAccessException>(() => guard.ResolveFile("link.clef"));
        Assert.Contains("links to a file outside", ex.Message);
    }

    [Fact]
    public void Symlinked_directory_pointing_outside_is_rejected()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TempDir();
        using var other = new TempDir();
        other.Write("secret.clef", "{}");
        Directory.CreateSymbolicLink(Path.Combine(root.Path, "linked"), other.Path);
        var guard = new PathGuard(root.Path);

        Assert.Throws<UnauthorizedAccessException>(() => guard.ResolveFile("linked/secret.clef"));
    }

    [Fact]
    public void Missing_file_and_missing_root_are_reported()
    {
        using var root = new TempDir();
        var guard = new PathGuard(root.Path);

        Assert.Throws<FileNotFoundException>(() => guard.ResolveFile("nope.clef"));
        Assert.Throws<DirectoryNotFoundException>(() => new PathGuard(Path.Combine(root.Path, "missing")));
        Assert.Throws<ArgumentException>(() => guard.ResolveFile(" "));
    }
}
