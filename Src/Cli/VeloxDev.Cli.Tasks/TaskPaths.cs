namespace VeloxDev.Cli.Tasks;

/// <summary>Validates workspace, task and resource paths.</summary>
/// <remarks>
/// Metadata is data, not a trust root. Every relative path is re-normalized on read and every resolved path is
/// checked against its root, including the real target of existing links. Paths stored in JSON use <c>/</c>
/// regardless of the host separator.
/// </remarks>
public static class TaskPaths
{
    /// <summary>Normalizes an existing workspace root and removes a trailing separator.</summary>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public static string NormalizeWorkspace(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A workspace path is required.", nameof(path));

        var full = Path.GetFullPath(path);
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException($"The workspace directory does not exist: {full}");

        return RealPath(full).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>Resolves a relative path below <paramref name="root"/>.</summary>
    /// <exception cref="TaskPathException">The value is absolute, contains <c>..</c>, or resolves outside the root.</exception>
    public static string ResolveInside(string root, string? relative, string what)
    {
        if (string.IsNullOrWhiteSpace(relative))
            throw new TaskPathException(what, relative ?? "<empty>");

        var normalized = relative.Replace('\\', '/');
        if (Path.IsPathFullyQualified(normalized) || normalized.StartsWith('/'))
            throw new TaskPathException(what, relative);

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(part => part is "." or ".."))
            throw new TaskPathException(what, relative);

        var rootFull = RealPath(Path.GetFullPath(root));
        var target = Path.GetFullPath(Path.Combine([rootFull, .. parts]));
        var targetReal = RealPath(target);
        if (!IsWithin(rootFull, targetReal))
            throw new TaskPathException(what, relative);
        return targetReal;
    }

    /// <summary>Whether <paramref name="target"/> is the root or one of its descendants.</summary>
    public static bool IsWithin(string root, string target)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var normalizedRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalizedTarget = Path.GetFullPath(target)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normalizedRoot, normalizedTarget, comparison)) return true;
        return normalizedTarget.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>Converts a full path below <paramref name="root"/> to the JSON form.</summary>
    public static string ToRelative(string root, string full)
    {
        var rootFull = Path.GetFullPath(root);
        var fullPath = Path.GetFullPath(full);
        if (!IsWithin(rootFull, fullPath))
            throw new TaskPathException("Path", fullPath);
        return Path.GetRelativePath(rootFull, fullPath).Replace('\\', '/');
    }

    /// <summary>Rejects a path whose real target leaves the task directory.</summary>
    public static string EnsureInside(string root, string full, string what)
    {
        var rootFull = RealPath(Path.GetFullPath(root));
        var target = RealPath(Path.GetFullPath(full));
        if (!IsWithin(rootFull, target))
            throw new TaskPathException(what, full);
        return target;
    }

    /// <summary>Whether a directory entry is a link that must not be copied or followed.</summary>
    public static bool IsLink(FileSystemInfo info)
    {
        if (info.LinkTarget is not null) return true;
        return (info.Attributes & FileAttributes.ReparsePoint) != 0;
    }

    // 逐段解析已存在分量；不存在的写入目标按字符串拼接处理，越界仍由前缀比较兜住。
    private static string RealPath(string full)
    {
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return full;

        var remainder = full[root.Length..];
        var parts = remainder.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var current = root;
        var unresolved = false;
        foreach (var part in parts)
        {
            if (unresolved)
            {
                current = Path.Combine(current, part);
                continue;
            }

            var candidate = Path.Combine(current, part);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                current = candidate;
                unresolved = true;
                continue;
            }

            current = ResolveComponent(candidate);
        }

        return Path.GetFullPath(current);
    }

    private static string ResolveComponent(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
        }
        catch
        {
            // 无法读取重解析点时保持原路径；拒绝由前缀比较负责，不把权限失败当成越界。
            return path;
        }
    }
}
