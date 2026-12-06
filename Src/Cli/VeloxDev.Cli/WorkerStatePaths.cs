namespace VeloxDev.Cli;

// stateFile 会被 LoadArchive 采纳；带 --workspace 时必须落回沙箱内，否则父进程自己会拒绝它。
internal static class WorkerStatePaths
{
    public static string Directory(string? workspace)
    {
        var root = string.IsNullOrWhiteSpace(workspace)
            ? Path.Combine(Path.GetTempPath(), "veloxdev-worker")
            : Path.Combine(Path.GetFullPath(workspace), ".veloxdev", "worker");
        System.IO.Directory.CreateDirectory(root);
        return root;
    }

    public static string NewStateFile(string? workspace)
        => Path.Combine(Directory(workspace), $"{Guid.NewGuid():N}.state.json");
}
