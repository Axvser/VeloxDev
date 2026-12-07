using System.Diagnostics;

namespace VeloxDev.Cli.Tasks;

/// <summary>An exclusive, cross-process lock on one task directory.</summary>
/// <remarks>
/// The lock is an operating-system file lease (<c>FileShare.None</c>): the kernel releases it when the owning
/// process exits, so a crash cannot leave a permanent lock. The file itself stays on disk and is reused by the
/// next owner.
/// </remarks>
public sealed class TaskLock : IDisposable
{
    private readonly FileStream _stream;
    private bool _disposed;

    private TaskLock(FileStream stream) => _stream = stream;

    /// <summary>Acquires the lock, waiting up to <paramref name="timeout"/>.</summary>
    /// <exception cref="TaskBusyException">Another writer owns the lock.</exception>
    public static TaskLock Acquire(string path, TimeSpan timeout, CancellationToken ct = default)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return Take(path);
            }
            catch (IOException) when (Stopwatch.GetTimestamp() < deadline)
            {
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException) when (Stopwatch.GetTimestamp() < deadline)
            {
                Thread.Sleep(100);
            }
            catch (IOException ex)
            {
                throw new TaskBusyException(Path.GetDirectoryName(path) ?? path, ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new TaskBusyException(Path.GetDirectoryName(path) ?? path, ex);
            }
        }
    }

    private static TaskLock Take(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var owner = $"{Environment.ProcessId}\n{Process.GetCurrentProcess().StartTime.ToUniversalTime():O}\n{Environment.MachineName}\n";
            var bytes = AtomicFile.Utf8NoBom.GetBytes(owner);
            stream.SetLength(0);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
            return new TaskLock(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Releases the lock.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stream.Dispose();
    }
}
