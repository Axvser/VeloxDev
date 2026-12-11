using System;
using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Serialization;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Serialization;

/// <summary>
/// Persists an <see cref="ExecutionCheckpoint"/>: the JSON form, and the <see cref="IExecutionCheckpointStore"/>
/// that keeps it in a file.
/// </summary>
/// <remarks>
/// <para>
/// <b>It goes through the same settings the rest of the library uses</b> — the ones behind
/// <see cref="ViewModelSerializer"/> — rather than a private set of its own, so a checkpoint and the graph it
/// belongs to are written the same way, and a payload keeps its shape: a dictionary comes back as a dictionary
/// rather than a loosely typed tree.
/// </para>
/// <para>
/// <b>Numbers do not keep their type, and that is measured, not assumed.</b> A payload is
/// <see cref="object"/>, and JSON has one integer type: an <see cref="int"/> that went in comes back as a
/// <see cref="long"/>, a <see cref="float"/> as a <see cref="double"/>. No setting helps — the archive format
/// writes an enum as its underlying integer and a primitive as a bare JSON value by design. The engine's own fields
/// (<see cref="ExecutionCheckpoint.Attempt"/>, the keys, the shape) are exact; a node that pattern-matches a
/// payload on <see cref="int"/> will not match after a resume. The store that keeps the object graph as it is —
/// <see cref="InMemoryCheckpointStore"/> — has no such gap.
/// </para>
/// <para>
/// <b>A checkpoint is a plain document, not a view model</b>, which is why it does not go through
/// <see cref="ViewModelSerializer.Serialize{T}(T)"/>: that surface is constrained to
/// <see cref="System.ComponentModel.INotifyPropertyChanged"/>. It takes part in the archive format by declaring
/// itself serializable — see <see cref="ArchivableAttribute"/>.
/// </para>
/// <para>
/// Like <see cref="CompiledGraphEx"/>, this stays in this assembly while the engine and the general view-model
/// surface live in <c>VeloxDev.Core</c>: these two are the workflow domain's own wrappers over it.
/// </para>
/// </remarks>
/// <seealso cref="FileCheckpointStore"/>
public static class CheckpointEx
{
    /// <summary>Writes a checkpoint as JSON.</summary>
    /// <param name="checkpoint">The checkpoint to write.</param>
    /// <returns>The JSON text, indented — it is a file a person may end up opening.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="checkpoint"/> is <c>null</c>.</exception>
    public static string SerializeCheckpoint(this ExecutionCheckpoint checkpoint)
    {
        if (checkpoint is null) throw new ArgumentNullException(nameof(checkpoint));
        return VeloxJsonSerializer.Serialize(checkpoint, indented: true);
    }

    /// <summary>Reads a checkpoint back.</summary>
    /// <param name="json">What <see cref="SerializeCheckpoint"/> wrote.</param>
    /// <returns>The checkpoint, or <c>null</c> when the text is empty or is not a checkpoint.</returns>
    public static ExecutionCheckpoint? DeserializeCheckpoint(this string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            var checkpoint = VeloxJsonSerializer.Deserialize<ExecutionCheckpoint>(json);
            if (checkpoint is null) return null;

            EnsureSupported(checkpoint, "the checkpoint text");
            checkpoint.FormatVersion = ExecutionCheckpoint.CurrentFormatVersion;
            return checkpoint;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    // 版本比本编译新就无法安全解释：字段可能已被重新解释。缺失（0）是版本化之前的文档，按当前格式读入。
    internal static void EnsureSupported(ExecutionCheckpoint checkpoint, string source)
    {
        if (checkpoint.FormatVersion < 0 || checkpoint.FormatVersion > ExecutionCheckpoint.CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"{source} uses checkpoint format {checkpoint.FormatVersion}; " +
                $"this build reads format {ExecutionCheckpoint.CurrentFormatVersion} and older.");
        }
    }
}

/// <summary>
/// A checkpoint store backed by one file, so a run's place outlives the process that took it.
/// </summary>
/// <remarks>
/// <para>
/// <b>One store, one file, one run.</b> Each save replaces the file's contents; the directory is created on the
/// first save if it does not exist.
/// </para>
/// <para>
/// The engine can have two fan-out branches saving at once (they interleave rather than run on separate threads,
/// but an await is enough to overlap them), so writes are serialised behind a gate — two writers on one file would
/// otherwise be free to interleave their bytes.
/// </para>
/// <para>
/// A save writes a temporary file, flushes it to disk and replaces the target. A crash or a concurrent reader
/// therefore observes the previous complete document or the new one, never a half-written file. By default the
/// document is streamed in both directions, so no whole-document string or byte array is allocated; the caller's
/// thread performs the write. Pass <c>offloadWrites: true</c> to serialize synchronously into a pooled buffer (a
/// snapshot) and move the blocking file I/O to the thread pool. A lock file serialises store instances across
/// processes, and an expected <see cref="RunId"/> refuses a checkpoint written by another run.
/// </para>
/// </remarks>
public sealed class FileCheckpointStore : IExecutionCheckpointStore
{
    private const int LockRetryMilliseconds = 10;
    private static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _lockTimeout;
    private PooledBufferStream? _offloadBuffer;
    private bool _runSidecarVerified;

    /// <summary>Creates the store.</summary>
    /// <param name="path">The file to keep the checkpoint in. Created, with its directory, on the first save.</param>
    /// <param name="offloadWrites">
    /// <see langword="false"/> (the default) streams the document on the caller's thread with no whole-document
    /// copy. <see langword="true"/> serializes it synchronously into a pooled buffer, then performs the blocking
    /// write and fsync on the thread pool — use it when saves are issued from a UI thread.
    /// </param>
    /// <param name="runId">
    /// The run this store serves; <see langword="null"/> (the default) accepts any checkpoint. When set, saving or
    /// loading a checkpoint whose <see cref="ExecutionCheckpoint.RunId"/> differs is refused; a legacy checkpoint
    /// with no id is accepted and stamped with this id.
    /// </param>
    /// <param name="lockTimeout">
    /// How long a save/load waits for the cross-process lock; <see langword="null"/> (the default) waits five
    /// seconds. Zero makes one attempt and throws.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <c>null</c> or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lockTimeout"/> is negative.</exception>
    public FileCheckpointStore(
        string path, bool offloadWrites = false, string? runId = null, TimeSpan? lockTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));
        var timeout = lockTimeout ?? DefaultLockTimeout;
        if (timeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lockTimeout), timeout, "The lock timeout cannot be negative.");

        Path = path;
        OffloadWrites = offloadWrites;
        RunId = string.IsNullOrWhiteSpace(runId) ? null : runId;
        _lockTimeout = timeout;
    }

    /// <summary>The file this store reads and writes.</summary>
    public string Path { get; }

    /// <summary>Whether the blocking write runs on the thread pool.</summary>
    public bool OffloadWrites { get; }

    /// <summary>The run this store serves, or <see langword="null"/> when it accepts any run.</summary>
    public string? RunId { get; }

    /// <summary>How long a save/load waits for the cross-process lock.</summary>
    public TimeSpan LockTimeout => _lockTimeout;

    /// <inheritdoc />
    public async Task SaveAsync(ExecutionCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureSaveBelongsToThisRun(checkpoint);
            using var fileLock = await AcquireFileLockAsync(cancellationToken).ConfigureAwait(false);
            EnsureRunSidecar();
            if (checkpoint.RunId is null && RunId is { Length: > 0 } expected)
                checkpoint.RunId = expected;

            if (OffloadWrites)
            {
                // 缓冲归 store 所有，跨保存复用；只有在门下才碰它，因此不需要再分配一份文档。
                var buffer = _offloadBuffer ??= new PooledBufferStream();
                buffer.Reset();
                VeloxJsonSerializer.WriteTo(buffer, checkpoint, indented: true);
                var length = (int)buffer.Length;

                // 序列化已拍下快照；阻塞的写盘与 fsync 交给线程池，调用线程只 await。
                await Task.Run(
                    () => WriteBufferAtomically(buffer.Buffer, length), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            else
            {
                WriteAtomically(checkpoint);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    /// <exception cref="InvalidDataException">
    /// The file exists and is not empty, but its contents are not a checkpoint. A missing or empty file still
    /// returns <see langword="null"/> — that is "nothing was saved", not corruption.
    /// </exception>
    public async Task<ExecutionCheckpoint?> LoadAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 从未保存过的位置仍然「无事发生」：既不建目录也不建锁文件。
            // 但目标可能在保存方替换目录项的瞬间短暂不可见；锁文件一旦创建就不再删除，
            // 所以「目标缺失 + 锁文件存在」必须等锁后复查，不能据此报告「没保存过」。
            if (!File.Exists(Path) && !File.Exists(Path + ".lock")) return null;
            using var fileLock = await AcquireFileLockAsync(cancellationToken).ConfigureAwait(false);
            using var stream = await OpenWhenPresentAsync(cancellationToken).ConfigureAwait(false);
            if (stream is null || stream.Length == 0) return null;
            if (IsWhitespaceOnly(stream)) return null;
            stream.Position = 0;

            try
            {
                var checkpoint = VeloxJsonSerializer.Deserialize<ExecutionCheckpoint>(stream)
                    ?? throw new InvalidDataException($"The checkpoint file '{Path}' contains JSON null.");

                CheckpointEx.EnsureSupported(checkpoint, $"The checkpoint file '{Path}'");
                EnsureLoadBelongsToThisRun(checkpoint);
                checkpoint.FormatVersion = ExecutionCheckpoint.CurrentFormatVersion;
                return checkpoint;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (IOException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new InvalidDataException(
                    $"The checkpoint file '{Path}' is not a readable checkpoint.", exception);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureSaveBelongsToThisRun(ExecutionCheckpoint checkpoint)
    {
        if (RunId is not { Length: > 0 } expected) return;
        // 旧文档没有 id：先让 sidecar 核对归属，成功后再在 SaveAsync 里补上，避免失败路径改到调用方对象。
        if (checkpoint.RunId is null) return;
        if (string.Equals(checkpoint.RunId, expected, StringComparison.Ordinal)) return;
        throw new InvalidOperationException(
            $"The checkpoint store '{Path}' belongs to run '{expected}', " +
            $"but this checkpoint is for run '{checkpoint.RunId}'.");
    }

    private void EnsureLoadBelongsToThisRun(ExecutionCheckpoint checkpoint)
    {
        if (RunId is not { Length: > 0 } expected) return;
        if (checkpoint.RunId is null)
        {
            checkpoint.RunId = expected;
            return;
        }

        if (string.Equals(checkpoint.RunId, expected, StringComparison.Ordinal)) return;
        throw new InvalidDataException(
            $"The checkpoint file '{Path}' belongs to run '{checkpoint.RunId}', " +
            $"not run '{expected}'.");
    }

    // 同一路径只服务一个 run：第一次保存时把 run id 写进 sidecar，之后别的 run 的 store 一眼就能拒绝，
    // 不需要为了判断归属去反序列化整份 checkpoint。
    private void EnsureRunSidecar()
    {
        if (RunId is not { Length: > 0 } expected || _runSidecarVerified) return;

        var sidecar = Path + ".run";
        if (File.Exists(sidecar))
        {
            var existing = File.ReadAllText(sidecar).Trim();
            if (existing.Length > 0 && !string.Equals(existing, expected, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"The checkpoint file '{Path}' belongs to run '{existing}', not run '{expected}'.");
        }
        else if (File.Exists(Path))
        {
            // 旧文件没有 sidecar：只读一次它的 RunId，然后由 sidecar 接管后续判断。
            using var stream = new FileStream(
                Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, useAsync: false);
            var checkpoint = VeloxJsonSerializer.Deserialize<ExecutionCheckpoint>(stream);
            if (checkpoint?.RunId is { Length: > 0 } existing &&
                !string.Equals(existing, expected, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The checkpoint file '{Path}' belongs to run '{existing}', not run '{expected}'.");
            }
        }

        WriteSidecarAtomically(sidecar, expected);
        _runSidecarVerified = true;
    }

    // sidecar 很小，但半份 id 会让下一次启动把合法文件判成别人的 run；与 checkpoint 一样走临时文件 + 刷盘 + 替换。
    private static void WriteSidecarAtomically(string sidecar, string id)
    {
        var directory = System.IO.Path.GetDirectoryName(sidecar);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var temp = sidecar + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                       temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256, useAsync: false))
            using (var writer = new StreamWriter(
                       stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 256, leaveOpen: true))
            {
                writer.Write(id);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(sidecar))
                File.Replace(temp, sidecar, destinationBackupFileName: null);
            else
                File.Move(temp, sidecar);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    // 跨进程锁：同一路径的 store 在写/读期间独占一个 .lock 文件；同进程的并发先由 _gate 串行化。
    private async Task<FileStream> AcquireFileLockAsync(CancellationToken cancellationToken)
    {
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var lockPath = Path + ".lock";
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
                        $"The checkpoint lock '{lockPath}' is still held after " +
                        $"{_lockTimeout.TotalSeconds:F1} s.", exception);
                }

                var delay = remaining < TimeSpan.FromMilliseconds(LockRetryMilliseconds)
                    ? remaining
                    : TimeSpan.FromMilliseconds(LockRetryMilliseconds);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // 先写同目录临时文件并刷盘，再替换目标：崩溃或并发读只会看到旧版或新版，不会看到半份 JSON。
    // 直接写流，不先拼整份 string 与 byte[]：检查点越大，这两份临时副本越接近文档本身。
    // 已序列化字节的落盘路径：用于把阻塞 I/O 从调用线程移走。字节是调用时拍下的快照。
    private void WriteBufferAtomically(byte[] buffer, int length)
    {
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                       temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, useAsync: false))
            {
                stream.Write(buffer, 0, length);
                stream.Flush(flushToDisk: true);
            }

            Publish(temp);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private void WriteAtomically(ExecutionCheckpoint checkpoint)
    {
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var temp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                       temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, useAsync: false))
            {
                VeloxJsonSerializer.WriteTo(stream, checkpoint, indented: true);
                stream.Flush(flushToDisk: true);
            }

            Publish(temp);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    // 替换的瞬间目录项可能短暂不可见；对「文件曾经存在」的调用方重试几次，把平台窗口挡在存储内部。
    private async Task<FileStream?> OpenWhenPresentAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (!File.Exists(Path))
                {
                    if (attempt < 4)
                    {
                        await Task.Delay(5, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    return null;
                }

                // 读者带 FileShare.Delete，Windows 上的替换才不会与正在读的句柄互相阻塞。
                return new FileStream(
                    Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, useAsync: false);
            }
            catch (FileNotFoundException) when (attempt < 4)
            {
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
            catch (DirectoryNotFoundException) when (attempt < 4)
            {
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (attempt < 4)
            {
                // Windows 在替换目标时可能短暂要求独占；重试比把一次正常的替换报成损坏更接近真实语义。
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsWhitespaceOnly(FileStream stream)
    {
        var buffer = new byte[256];
        var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, stream.Length));
        var start = read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
        for (var index = start; index < read; index++)
        {
            if (buffer[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') continue;
            return false;
        }

        return read == stream.Length;
    }

    private void Publish(string temp)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(Path))
                {
                    File.Replace(temp, Path, destinationBackupFileName: null);
                }
                else
                {
                    File.Move(temp, Path);
                }

                return;
            }
            catch (IOException) when (attempt < 3)
            {
                // 杀毒软件或另一个打开句柄可能短暂挡住替换；重试比把半份文件留给读者好。
                Thread.Sleep(10);
            }
            catch (FileNotFoundException)
            {
                File.Move(temp, Path);
                return;
            }
            catch (PlatformNotSupportedException)
            {
                // 某些平台不实现 File.Replace；退化为删除后移动，至少保证最终只留完整文件。
                if (File.Exists(Path)) File.Delete(Path);
                File.Move(temp, Path);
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

    // 一次保存独占的池化 UTF-8 缓冲；写满时租更大的数组、归还旧的，Dispose 归还最后的。
    private sealed class PooledBufferStream : Stream
    {
        private byte[] _buffer;
        private int _length;

        public PooledBufferStream() => _buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);

        public byte[] Buffer => _buffer;

        public void Reset() => _length = 0;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;

        public override long Position
        {
            get => _length;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Ensure(count);
            System.Buffer.BlockCopy(buffer, offset, _buffer, _length, count);
            _length += count;
        }

#if NET8_0_OR_GREATER
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Ensure(buffer.Length);
            buffer.CopyTo(_buffer.AsSpan(_length));
            _length += buffer.Length;
        }
#endif

        private void Ensure(int extra)
        {
            if (extra <= _buffer.Length - _length) return;

            var required = _length + extra;
            var size = _buffer.Length > int.MaxValue / 2
                ? required
                : Math.Max(_buffer.Length * 2, required);
            var next = ArrayPool<byte>.Shared.Rent(size);
            System.Buffer.BlockCopy(_buffer, 0, next, 0, _length);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = next;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _buffer.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = Array.Empty<byte>();
            }

            base.Dispose(disposing);
        }
    }
}
