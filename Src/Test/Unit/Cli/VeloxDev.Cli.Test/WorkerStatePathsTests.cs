namespace VeloxDev.Cli.Test;

[TestClass]
public class WorkerStatePathsTests
{
    [TestMethod]
    public void NewStateFilesArePrunedToTheRetentionLimit()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "veloxdev-state-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);

        try
        {
            var directory = WorkerStatePaths.ResolveDirectory(workspace);
            Directory.CreateDirectory(directory);

            // 非状态文件必须原样留下；清理只认本工具的命名。
            var unrelated = Path.Combine(directory, "keep-me.txt");
            File.WriteAllText(unrelated, "not a state file");
            var otherJson = Path.Combine(directory, "graph.json");
            File.WriteAllText(otherJson, "{}");

            var created = new List<string>();
            var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var total = WorkerStatePaths.RetainedStateFiles + 5;
            for (var index = 0; index < total; index++)
            {
                var path = WorkerStatePaths.NewStateFile(workspace);
                File.WriteAllText(path, "{}");
                // 显式时间戳：同一毫秒内连续创建时，“最旧”不能靠系统时钟猜。
                File.SetLastWriteTimeUtc(path, baseTime.AddSeconds(index));
                created.Add(path);
            }

            var remaining = Directory.GetFiles(directory, "*.state.json").Length
                + Directory.GetFiles(directory, "*.node-state.json").Length;
            Assert.AreEqual(WorkerStatePaths.RetainedStateFiles, remaining);

            var pruned = total - WorkerStatePaths.RetainedStateFiles;
            for (var index = 0; index < pruned; index++)
                Assert.IsFalse(File.Exists(created[index]), $"oldest state file {index} should have been pruned");
            for (var index = pruned; index < total; index++)
                Assert.IsTrue(File.Exists(created[index]), $"newer state file {index} should be kept");

            Assert.IsTrue(File.Exists(unrelated), "unrelated files must never be deleted");
            Assert.IsTrue(File.Exists(otherJson), "unrelated JSON files must never be deleted");
        }
        finally
        {
            try { Directory.Delete(workspace, recursive: true); }
            catch { /* a test must not fail on temp cleanup */ }
        }
    }
}
