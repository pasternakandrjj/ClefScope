namespace ClefScope.Core;

/// <summary>
/// Keeps every file access inside one root directory. Relative paths are resolved against the root;
/// "..", absolute paths outside the root and symbolic links that point outside are rejected.
/// </summary>
public sealed class PathGuard
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    public PathGuard(string root)
    {
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Log root '{root}' does not exist.");
        }

        Root = ResolveLinks(Path.GetFullPath(root));
    }

    public string Root { get; }

    /// <summary>Returns the full, link-resolved path of an existing file under the root, or throws.</summary>
    public string ResolveFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path is empty.");
        }

        var full = Path.GetFullPath(Path.Combine(Root, path));
        if (!IsUnderRoot(full))
        {
            throw new UnauthorizedAccessException($"'{path}' is outside the log root.");
        }

        if (!File.Exists(full))
        {
            throw new FileNotFoundException($"Log file '{path}' was not found under the log root.");
        }

        var real = ResolveLinks(full);
        if (!IsUnderRoot(real))
        {
            throw new UnauthorizedAccessException($"'{path}' links to a file outside the log root.");
        }

        return real;
    }

    private bool IsUnderRoot(string fullPath)
    {
        var root = Root.EndsWith(Path.DirectorySeparatorChar) ? Root : Root + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(root, PathComparison);
    }

    /// <summary>Resolves symbolic links in every segment of an absolute path.</summary>
    private static string ResolveLinks(string fullPath)
    {
        var pathRoot = Path.GetPathRoot(fullPath)!;
        var current = pathRoot;
        var segments = fullPath[pathRoot.Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

        for (var hops = 0; ; hops++)
        {
            var changed = false;
            foreach (var segment in segments)
            {
                var next = Path.Combine(current, segment);
                FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                if (info.LinkTarget is not null)
                {
                    var target = info.ResolveLinkTarget(returnFinalTarget: true);
                    next = target is null ? next : Path.GetFullPath(target.FullName);
                    changed = true;
                }

                current = next;
            }

            if (!changed || hops > 0)
            {
                return Path.GetFullPath(current);
            }

            // One more pass so that links inside a link target are resolved too.
            pathRoot = Path.GetPathRoot(current)!;
            segments = current[pathRoot.Length..]
                .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            current = pathRoot;
        }
    }
}
