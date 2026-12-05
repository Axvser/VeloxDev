using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// A ledger of idempotency keys that a node has already applied, optionally persisted to one file.
/// </summary>
/// <remarks>
/// <para>
/// The engine is at-least-once: a retry, a redirect or a resumed run can drive the same logical node again. A node
/// that reads <see cref="IIdempotentTaskContext.CurrentIdempotencyKey"/> can use this ledger to make its external
/// effect happen once: <see cref="TryBegin"/> admits one drive per key, <see cref="MarkCompleted"/> records the
/// effect and <see cref="Abandon"/> releases a key whose effect failed.
/// </para>
/// <para>
/// The ledger only covers effects that use it. It does not turn the engine into exactly-once, and it does not
/// roll back an effect that was applied before a crash.
/// </para>
/// </remarks>
public sealed class IdempotencyLedger
{
    private const string Header = "VELOXDEV-IDEMPOTENCY-LEDGER/1";
    private readonly object _gate = new();
    private readonly HashSet<string> _completed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inFlight = new(StringComparer.Ordinal);

    /// <summary>Creates an in-memory ledger.</summary>
    public IdempotencyLedger()
    {
    }

    /// <summary>Creates a ledger backed by one file, loading what was already recorded.</summary>
    /// <param name="path">Where completed keys are kept. The directory is created on the first save.</param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <c>null</c> or empty.</exception>
    /// <exception cref="InvalidDataException">The file has content but is not a ledger.</exception>
    public IdempotencyLedger(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));
        Path = path;
        Load();
    }

    /// <summary>The file this ledger persists to, or <c>null</c> for an in-memory ledger.</summary>
    public string? Path { get; }

    /// <summary>Returns whether <paramref name="key"/> has been marked complete.</summary>
    /// <param name="key">The idempotency key.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <c>null</c>.</exception>
    public bool IsCompleted(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        lock (_gate) return _completed.Contains(key);
    }

    /// <summary>
    /// Claims <paramref name="key"/> for one effect. Returns <see langword="false"/> when it is already complete or
    /// another caller currently holds it.
    /// </summary>
    /// <param name="key">The idempotency key.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <c>null</c>.</exception>
    public bool TryBegin(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        lock (_gate)
        {
            if (_completed.Contains(key) || !_inFlight.Add(key)) return false;
            return true;
        }
    }

    /// <summary>Records that the effect for <paramref name="key"/> was applied and releases its claim.</summary>
    /// <param name="key">The idempotency key.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <c>null</c>.</exception>
    public void MarkCompleted(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        lock (_gate)
        {
            _inFlight.Remove(key);
            if (!_completed.Add(key)) return;
            Persist();
        }
    }

    /// <summary>Releases a claim without marking the effect complete, so a later drive can try again.</summary>
    /// <param name="key">The idempotency key.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <c>null</c>.</exception>
    public void Abandon(string key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        lock (_gate) _inFlight.Remove(key);
    }

    /// <summary>A snapshot of the completed keys.</summary>
    public IReadOnlyCollection<string> Completed
    {
        get
        {
            lock (_gate) return _completed.ToArray();
        }
    }

    private void Load()
    {
        if (Path is null || !File.Exists(Path)) return;
        var lines = File.ReadAllLines(Path);
        if (lines.Length == 0) return;
        if (!string.Equals(lines[0], Header, StringComparison.Ordinal))
            throw new InvalidDataException($"The idempotency ledger '{Path}' has no header.");

        for (var index = 1; index < lines.Length; index++)
        {
            if (string.IsNullOrEmpty(lines[index])) continue;
            try
            {
                _completed.Add(Uri.UnescapeDataString(lines[index]));
            }
            catch (Exception exception)
            {
                throw new InvalidDataException($"The idempotency ledger '{Path}' has an unreadable key.", exception);
            }
        }
    }

    private void Persist()
    {
        if (Path is not { } path) return;

        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                       temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, useAsync: false))
            using (var writer = new StreamWriter(
                       stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 8192, leaveOpen: true))
            {
                writer.WriteLine(Header);
                foreach (var key in _completed)
                    writer.WriteLine(Uri.EscapeDataString(key));
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            Publish(temp);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private void Publish(string temp)
    {
        if (Path is not { } path) return;

        if (File.Exists(path))
        {
            File.Replace(temp, path, destinationBackupFileName: null);
        }
        else
        {
            File.Move(temp, path);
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
