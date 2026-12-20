using System;
using System.IO;
using System.Runtime.InteropServices;

namespace VeloxDev.AI.Workflow;

// 模型只给相对路径；这个类把路径锁在宿主指定的目录里。net8 下解析已有分量的链接，netstandard2.0 只做前缀检查。
internal static class WorkflowFileSandbox
{
    public static string NormalizeRoot(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("A workflow directory is required.", nameof(directory));

        var full = Path.GetFullPath(directory);
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException($"The workflow directory does not exist: {full}");

#if NET8_0_OR_GREATER
        full = ResolveRealPath(full);
#endif
        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // 盘符根 / 文件系统根不能把分隔符剪掉，否则 "C:" 会变成驱动器相对路径。
        return trimmed.Length == 0 || (trimmed.Length == 2 && trimmed[1] == ':') ? full : trimmed;
    }

    public static string Resolve(string root, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ArgumentException("A relative file path is required.", nameof(relativePath));
        if (Path.IsPathRooted(relativePath))
            throw new ArgumentException(
                "Use a path relative to the configured workflow directory, not an absolute path.",
                nameof(relativePath));

        ValidateRelativeSegments(relativePath);

        var full = ResolveWithinRoot(root, Path.GetFullPath(Path.Combine(root, relativePath)));
        return full;
    }

    // 解析并校验一个已拼好的候选路径。工具生成的兄弟路径（.tmp/.lock/.bak）也要过这一关，
    // 否则目录里一个同名链接就能把写入引到外面。
    public static string ResolveWithinRoot(string root, string candidateFull)
    {
        var basePath = Path.GetFullPath(root).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var resolved = candidateFull;
#if NET8_0_OR_GREATER
        resolved = ResolveRealPath(candidateFull);
#else
        RejectReparsePoints(candidateFull);
#endif
        var prefix = basePath + Path.DirectorySeparatorChar;
        var comparison = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!resolved.StartsWith(prefix, comparison))
            throw new InvalidOperationException(
                $"'{candidateFull}' is outside the configured workflow directory.");

        return resolved;
    }

    // Windows 会忽略段尾的点/空格，并把 NUL/CON/COM1 一类名字映射到设备；这些都会绕过普通前缀检查。
    private static void ValidateRelativeSegments(string relativePath)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;

        if (relativePath.IndexOf(':') >= 0)
            throw new InvalidOperationException("Alternate data streams are not allowed in workflow file paths.");

        var parts = relativePath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.EndsWith(" ", StringComparison.Ordinal) || part.EndsWith(".", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"'{relativePath}' has a path segment ending in a dot or space, which Windows treats ambiguously.");
            if (IsReservedDeviceName(part))
                throw new InvalidOperationException(
                    $"'{relativePath}' uses the reserved Windows device name '{part}'.");
        }
    }

    private static bool IsReservedDeviceName(string segment)
    {
        var baseName = segment.Split('.')[0].TrimEnd(' ', '.');
        if (baseName.Length == 0) return false;
        if (string.Equals(baseName, "CON", StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseName, "PRN", StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseName, "AUX", StringComparison.OrdinalIgnoreCase)
            || string.Equals(baseName, "NUL", StringComparison.OrdinalIgnoreCase))
            return true;
        if (baseName.Length == 4
            && (baseName.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || baseName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && baseName[3] >= '1' && baseName[3] <= '9')
            return true;
        return false;
    }

#if !NET8_0_OR_GREATER
    // netstandard2.0 拿不到 ResolveLinkTarget，只能逐段拒绝重解析点。目录里的 junction 指向别处时，
    // 拼接出的路径仍然落在配置目录的前缀内，只做前缀检查挡不住它。
    private static void RejectReparsePoints(string full)
    {
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) return;

        var parts = full.Substring(root.Length).Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        var current = root;
        foreach (var part in parts)
        {
            var candidate = Path.Combine(current, part);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return;

            // 不可读时让异常上抛（由调用方转成拒绝），失败必须偏向拒绝而不是放行。
            if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(
                    $"'{candidate}' is a symbolic link or junction, which the configured workflow directory does not allow.");

            current = candidate;
        }
    }
#endif

#if NET8_0_OR_GREATER
    // 逐段解析已有分量的链接：只解析末段会漏掉中间目录是 junction 的情况。
    private static string ResolveRealPath(string full)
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
        catch (Exception ex)
        {
            // 解析失败必须拒绝：保留原路径会让一个链接在权限/IO 失败时继续通过前缀检查。
            throw new InvalidOperationException(
                $"'{path}' could not be resolved safely: {ex.Message}", ex);
        }
    }
#endif
}
