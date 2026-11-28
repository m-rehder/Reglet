namespace Reglet.Mcp;

/// <summary>
/// The directories the server may read and write (ADR-0045): the <c>--root</c> arguments, or the working directory.
/// Every path a tool gets is resolved against the first root, made absolute, and must lie inside a root after
/// following symbolic links, so that neither <c>..</c> nor a link leads out.
/// </summary>
public sealed class PathPolicy
{
    private readonly IReadOnlyList<string> _roots;

    /// <summary>Creates the policy for the given roots (at least one).</summary>
    /// <exception cref="ArgumentException">There is no root or a root does not exist.</exception>
    public PathPolicy(IEnumerable<string> roots)
    {
        _roots = roots.Select(root => Normalize(Real(Path.GetFullPath(root)))).Distinct(StringComparer.Ordinal).ToList();
        if (_roots.Count == 0)
        {
            throw new ArgumentException("The server needs at least one root directory.", nameof(roots));
        }

        foreach (var root in _roots.Where(root => !Directory.Exists(root)))
        {
            throw new ArgumentException($"The root directory '{root}' does not exist.", nameof(roots));
        }
    }

    /// <summary>The allowed directories, for the server's description.</summary>
    public IReadOnlyList<string> Roots => _roots;

    /// <summary>A file to read: it must exist inside a root.</summary>
    public string Existing(string path)
    {
        var full = Resolve(path);
        if (!File.Exists(full))
        {
            throw new ModelContextProtocol.McpException($"The file '{path}' does not exist.");
        }

        return full;
    }

    /// <summary>A file to write: its folder must exist inside a root; an existing file is replaced only when allowed.</summary>
    public string Writable(string path, bool overwrite)
    {
        var full = Resolve(path);
        if (Directory.Exists(full))
        {
            throw new ModelContextProtocol.McpException($"'{path}' is a directory.");
        }

        if (File.Exists(full) && !overwrite)
        {
            throw new ModelContextProtocol.McpException($"'{path}' exists; pass overwrite: true to replace it.");
        }

        var folder = Path.GetDirectoryName(full);
        if (folder is null || !Directory.Exists(folder))
        {
            throw new ModelContextProtocol.McpException($"The folder of '{path}' does not exist.");
        }

        return full;
    }

    private string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ModelContextProtocol.McpException("A path is required.");
        }

        string full;
        try
        {
            full = Path.GetFullPath(path, _roots[0]);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ModelContextProtocol.McpException($"'{path}' is not a valid path.");
        }

        // The file and every folder above it are followed through links before the check, a link whose target does not
        // exist yet included (writing to it would create the target).
        var real = Real(full);
        if (!_roots.Any(root => IsInside(Normalize(real), root)))
        {
            throw new ModelContextProtocol.McpException($"'{path}' is outside the directories this server may use ({string.Join(", ", _roots)}).");
        }

        return real;
    }

    /// <summary>
    /// The real path: every part followed through links, one part at a time, and the target of a link resolved again as a
    /// whole, so a link inside it is followed too (a dangling link included: writing to it would create the target).
    /// An existing part takes its spelling on disk, so the check also holds on a case-sensitive volume.
    /// </summary>
    private static string Real(string path) => Real(path, 0);

    private static string Real(string path, int hops)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is null)
        {
            return path;
        }

        var folder = Real(parent, hops);
        var name = Path.GetFileName(path);
        if (name.Length == 0 || name == ".")
        {
            return folder;
        }

        if (name == "..")
        {
            return Path.GetDirectoryName(folder) ?? folder;
        }

        var current = Path.Combine(folder, NameOnDisk(folder, name));
        string? target;
        try
        {
            target = (Directory.Exists(current) ? new DirectoryInfo(current) : (FileSystemInfo)new FileInfo(current)).LinkTarget;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ModelContextProtocol.McpException($"'{path}' cannot be resolved: {exception.Message}");
        }

        if (target is null)
        {
            return current;
        }

        if (hops >= 40)
        {
            throw new ModelContextProtocol.McpException($"'{path}' has too many levels of symbolic links.");
        }

        return Real(Path.Combine(folder, target), hops + 1);
    }

    /// <summary>The spelling of an entry on disk: on a case-insensitive volume <c>reports</c> opens <c>Reports</c>.</summary>
    private static string NameOnDisk(string folder, string name)
    {
        try
        {
            string? other = null;
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos(name, new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 }))
            {
                if (entry.Name == name)
                {
                    return name;
                }

                if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    other ??= entry.Name;
                }
            }

            // Only where the given spelling opens the other entry is it the same entry.
            return other is not null && Path.Exists(Path.Combine(folder, name)) ? other : name;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return name;
        }
    }

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(path);

    private static bool IsInside(string path, string root)
    {
        // Existing parts carry their spelling on disk (Real), so only Windows, whose paths ignore case anyway, compares without it.
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Equals(root, comparison) || path.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }
}
