using VeloxDev.Cli.Tasks;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskLockTests
{
    [TestMethod]
    public void OneWriterAtATime()
    {
        var directory = Path.Combine(TestPaths.Temp, "veloxdev-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ".lock");
        try
        {
            using var first = TaskLock.Acquire(path, TimeSpan.FromSeconds(1));
            Assert.ThrowsExactly<TaskBusyException>(() => TaskLock.Acquire(path, TimeSpan.Zero));
            first.Dispose();
            using var second = TaskLock.Acquire(path, TimeSpan.FromSeconds(1));
            Assert.IsTrue(File.Exists(path));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void ConcurrentAcquireHasOneWinner()
    {
        var directory = Path.Combine(TestPaths.Temp, "veloxdev-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ".lock");
        try
        {
            var winners = 0;
            var losers = 0;
            var acquired = new System.Collections.Concurrent.ConcurrentBag<TaskLock>();
            Parallel.For(0, 32, _ =>
            {
                try
                {
                    // Keep the winner held until every attempt has run; releasing inside the
                    // iteration lets a later thread acquire it and become a second winner.
                    acquired.Add(TaskLock.Acquire(path, TimeSpan.Zero));
                    Interlocked.Increment(ref winners);
                }
                catch (TaskBusyException)
                {
                    Interlocked.Increment(ref losers);
                }
            });

            try
            {
                Assert.AreEqual(1, winners);
                Assert.AreEqual(31, losers);
            }
            finally
            {
                foreach (var taskLock in acquired) taskLock.Dispose();
            }
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }
}
