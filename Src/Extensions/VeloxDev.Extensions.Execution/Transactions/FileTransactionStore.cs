using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Serialization;

/// <summary>
/// A durable <see cref="ITransactionStore"/> backed by one file per transaction, so a run's write-ahead decisions
/// outlive the process that wrote them.
/// </summary>
/// <remarks>
/// <para>
/// <b>One file per transaction.</b> Records live under <c>&lt;root&gt;/&lt;run&gt;/&lt;hash&gt;.txn</c>; the file
/// name is a hash of the transaction id, so an id that contains <c>:</c> — which every attempt id does — still maps
/// to a legal file name on every platform.
/// </para>
/// <para>
/// <b>Atomic replace.</b> A save writes a temporary file in the same directory, flushes it to disk, then replaces
/// the target. A crash or a concurrent reader sees the previous complete record or the new one, never a torn file.
/// Ordinary saves and run-wide reads are serialised by an in-process gate plus a per-run lock file, the same
/// cross-process discipline <see cref="FileCheckpointStore"/> uses.
/// </para>
/// <para>
/// <b>The recovery lease is a held handle, not a timestamp.</b> <see cref="TryAcquireRecoveryLeaseAsync"/> opens
/// the run's lease file exclusively and keeps the handle until <see cref="ReleaseRecoveryLeaseAsync"/>; if the
/// process dies the OS releases it. That makes a stale lease from a crashed recovery impossible to observe, and
/// lets the same process recover and later run again without waiting out a TTL.
/// </para>
/// </remarks>
/// <seealso cref="ITransactionStore"/>
/// <seealso cref="ITransactionRecoveryLease"/>
public sealed class FileTransactionStore : ITransactionStore, ITransactionRecoveryLease
{
    private const string RecordExtension = ".txn";
    private const string TempExtension = ".tmp";
    private const string LockFileName = ".lock";
    private const string LeaseFileName = "recovery.lease";
    private const int LockRetryMilliseconds = 10;
    private static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _leaseGate = new();
    private readonly Dictionary<string, FileStream> _leases = new(StringComparer.Ordinal);
    private readonly TimeSpan _lockTimeout;

    /// <summary>Creates a store rooted at a directory.</summary>
    /// <param name="rootDirectory">The directory transaction files are written under; created on first use.</param>
    /// <param name="lockTimeout">
    /// How long a save or run-wide read waits for the cross-process lock; <see langword="null"/> waits five seconds.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="rootDirectory"/> is <c>null</c> or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lockTimeout"/> is negative.</exception>
    public FileTransactionStore(string rootDirectory, TimeSpan? lockTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory)) throw new ArgumentNullException(nameof(rootDirectory));
        var timeout = lockTimeout ?? DefaultLockTimeout;
        if (timeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lockTimeout), timeout, "The lock timeout cannot be negative.");

        RootDirectory = rootDirectory;
        _lockTimeout = timeout;
    }

    /// <summary>The directory transaction files are written under.</summary>
    public string RootDirectory { get; }

    /// <summary>How long a save or run-wide read waits for the cross-process lock.</summary>
    public TimeSpan LockTimeout => _lockTimeout;

    /// <inheritdoc />
    public async Task SaveAsync(TransactionRecord record, CancellationToken ct)
    {
        if (record is null) throw new ArgumentNullException(nameof(record));
        ct.ThrowIfCancellationRequested();

        var runId = record.RunId ?? string.Empty;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var fileLock = await AcquireRunLockAsync(runId, ct).ConfigureAwait(false);
            WriteAtomically(runId, record);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<TransactionRecord?> LoadAsync(string runId, string transactionId, CancellationToken ct)
    {
        var key = runId ?? string.Empty;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var path = Path.Combine(RunDirectory(key), StemOf(transactionId) + RecordExtension);
            if (!File.Exists(path)) return null;

            using var fileLock = await AcquireRunLockAsync(key, ct).ConfigureAwait(false);
            using var stream = OpenRecord(path);
            if (stream is null) return null;
            return Read(stream, path);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TransactionRecord>> LoadOpenAsync(string runId, CancellationToken ct)
    {
        var key = runId ?? string.Empty;
        var open = new List<TransactionRecord>();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var directory = RunDirectory(key);
            if (!Directory.Exists(directory)) return open;

            using var fileLock = await AcquireRunLockAsync(key, ct).ConfigureAwait(false);
            foreach (var path in Directory.GetFiles(directory, "*" + RecordExtension))
            {
                using var stream = OpenRecord(path);
                if (stream is null) continue;

                var record = Read(stream, path);
                // 终态（回滚完成 / 失败 / 放弃）不再有意义；Committed 仍要能被找到，回放与合并都依赖它。
                if (record is not null && IsOpen(record.State)) open.Add(record);
            }
        }
        finally
        {
            _gate.Release();
        }

        return open;
    }

    /// <inheritdoc />
    public Task<bool> TryAcquireRecoveryLeaseAsync(string runId, TimeSpan lease, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = runId ?? string.Empty;

        lock (_leaseGate)
        {
            if (_leases.ContainsKey(key)) return Task.FromResult(true);

            var directory = RunDirectory(key);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, LeaseFileName);
            try
            {
                // 独占句柄就是租约：别的进程打不开；本进程退出时系统自动释放。
                var stream = new FileStream(
                    path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
                _leases[key] = stream;
                return Task.FromResult(true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Task.FromResult(false);
            }
        }
    }

    /// <inheritdoc />
    public Task ReleaseRecoveryLeaseAsync(string runId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = runId ?? string.Empty;

        lock (_leaseGate)
        {
            if (!_leases.TryGetValue(key, out var stream)) return Task.CompletedTask;
            _leases.Remove(key);
            try { stream.Dispose(); } catch (IOException) { }
        }

        // 不删除租约文件：独占性来自句柄，删除会在 Unix 上留下「旧句柄仍有效、新文件却被别人打开」的空档。
        return Task.CompletedTask;
    }

    // 终态只有回滚完成 / 失败 / 放弃；Committed 仍要能被找到。
    private static bool IsOpen(TransactionState state)
        => state is not (TransactionState.RolledBack or TransactionState.Failed or TransactionState.Abandoned);

    private string RunDirectory(string runId) => Path.Combine(RootDirectory, RunSegment(runId));

    // run id 通常是 guid；带非法路径字符时用稳定哈希，跨进程也能算出同一个目录。
    private static string RunSegment(string runId)
    {
        if (string.IsNullOrEmpty(runId)) return "_";

        var safe = true;
        foreach (var c in runId)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.') continue;
            safe = false;
            break;
        }

        if (safe && runId is not "." and not "..") return runId;
        return "h" + StemOf(runId).Substring(0, 32);
    }

    // 事务 id 里有冒号（平台不允许出现在文件名里）且很长；哈希后文件名合法且同一 id 一定落到同一文件。
    private static string StemOf(string transactionId)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(transactionId ?? string.Empty));
        var builder = new StringBuilder(hash.Length * 2);
        foreach (var value in hash) builder.Append(value.ToString("x2"));
        return builder.ToString();
    }

    // 跨进程锁：同一 run 的保存在一个 .lock 文件上串行；同进程的并发先由 _gate 挡住。
    private async Task<FileStream> AcquireRunLockAsync(string runId, CancellationToken ct)
    {
        var directory = RunDirectory(runId);
        Directory.CreateDirectory(directory);

        var lockPath = Path.Combine(directory, LockFileName);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(
                    lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                var remaining = _lockTimeout - clock.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new IOException(
                        $"The transaction lock '{lockPath}' is still held after " +
                        $"{_lockTimeout.TotalSeconds:F1} s.", exception);
                }

                var delay = remaining < TimeSpan.FromMilliseconds(LockRetryMilliseconds)
                    ? remaining
                    : TimeSpan.FromMilliseconds(LockRetryMilliseconds);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
    }

    // 先写同目录临时文件并刷盘，再替换目标：崩溃或并发读只会看到旧版或新版，不会看到半份 JSON。
    private void WriteAtomically(string runId, TransactionRecord record)
    {
        var directory = RunDirectory(runId);
        Directory.CreateDirectory(directory);

        var target = Path.Combine(directory, StemOf(record.TransactionId) + RecordExtension);
        var temp = target + "." + Guid.NewGuid().ToString("N") + TempExtension;
        try
        {
            using (var stream = new FileStream(
                       temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, useAsync: false))
            {
                VeloxJsonSerializer.WriteTo(stream, record, indented: true);
                stream.Flush(flushToDisk: true);
            }

            Publish(temp, target);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    // 替换的瞬间目录项可能短暂不可见；对「文件曾经存在」的调用方重试几次，把平台窗口挡在存储内部。
    private static FileStream? OpenRecord(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, useAsync: false);
            }
            catch (Exception exception) when (exception is IOException or FileNotFoundException or DirectoryNotFoundException)
            {
                if (attempt >= 4) throw;
                Thread.Sleep(5);
            }
        }
    }

    private static TransactionRecord? Read(FileStream stream, string path)
    {
        try
        {
            var record = VeloxJsonSerializer.Deserialize<TransactionRecord>(stream);
            if (record is null) return null;
            if (record.FormatVersion > TransactionRecord.CurrentFormatVersion)
            {
                throw new InvalidDataException(
                    $"The transaction file '{path}' uses format {record.FormatVersion}; " +
                    $"this build reads format {TransactionRecord.CurrentFormatVersion} and older.");
            }

            record.FormatVersion = TransactionRecord.CurrentFormatVersion;
            return record;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new InvalidDataException($"The transaction file '{path}' is not a readable transaction record.", exception);
        }
    }

    private static void Publish(string temp, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(target))
                    File.Replace(temp, target, destinationBackupFileName: null);
                else
                    File.Move(temp, target);
                return;
            }
            catch (IOException) when (attempt < 3)
            {
                // 杀毒软件或另一个打开句柄可能短暂挡住替换；重试比把半份文件留给读者好。
                Thread.Sleep(10);
            }
            catch (FileNotFoundException)
            {
                File.Move(temp, target);
                return;
            }
            catch (PlatformNotSupportedException)
            {
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                return;
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
