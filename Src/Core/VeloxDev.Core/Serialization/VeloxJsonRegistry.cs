using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace VeloxDev.Serialization;

/// <summary>
/// Writes one type's members. Generated, one implementation per serializable type.
/// </summary>
/// <remarks>
/// The implementation is a straight-line sequence of member writes — every member name is a literal known when
/// the declaring assembly was compiled, so nothing here reflects over metadata.
/// </remarks>
public interface IVeloxJsonWriter
{
    /// <summary>
    /// Writes <paramref name="value"/>, which is an instance of this writer's type.
    /// </summary>
    /// <param name="writer">The document being built.</param>
    /// <param name="value">The instance to write.</param>
    /// <param name="declaredType">
    /// The member's declared type, or <see langword="null"/> when the value is the document root or is written
    /// where its own type is the only thing that could be meant. A type name is written when it differs from the
    /// value's runtime type.
    /// </param>
    void Write(VeloxJsonWriter writer, object value, Type? declaredType);

    /// <summary>
    /// Writes <paramref name="value"/> asynchronously, awaiting every handover to the output.
    /// </summary>
    /// <param name="writer">The document being built.</param>
    /// <param name="value">The instance to write.</param>
    /// <param name="declaredType">The member's declared type, as for <see cref="Write"/>.</param>
    /// <returns>A task that completes when the value has been written.</returns>
    Task WriteAsync(VeloxJsonWriter writer, object value, Type? declaredType);
}

/// <summary>
/// Builds one type's instances from a document. Generated, one implementation per serializable type.
/// </summary>
/// <remarks>
/// A reader may be handed an existing instance to fill (<c>target</c>), which is how the format restores objects
/// the graph already refers to; when it is <see langword="null"/> the reader creates one.
/// </remarks>
public interface IVeloxJsonReader
{
    /// <summary>
    /// Creates a blank instance to read into.
    /// </summary>
    /// <returns>The new instance.</returns>
    object Create();

    /// <summary>
    /// Reads this type's members into <paramref name="target"/>, consuming through the object's closing brace.
    /// </summary>
    /// <param name="reader">The document being read, positioned just inside the object.</param>
    /// <param name="target">The instance to fill. The caller has already created or reused it.</param>
    void Read(VeloxJsonReader reader, object target);

    /// <summary>
    /// Reads this type's members into <paramref name="target"/> asynchronously, awaiting every refill.
    /// </summary>
    /// <param name="reader">The document being read, positioned just inside the object.</param>
    /// <param name="target">The instance to fill.</param>
    /// <returns>A task that completes when the members have been read.</returns>
    Task ReadAsync(VeloxJsonReader reader, object target);
}

/// <summary>
/// The compile-time facts the archive serializer needs: which writer and reader belong to each type, and the
/// name a type is written as.
/// </summary>
/// <remarks>
/// <para>
/// Registration comes from generated <c>[ModuleInitializer]</c> methods in every assembly that declares a
/// serializable type, so the table is complete before any caller can reach it and no host has to wire anything.
/// </para>
/// <para>
/// A type with no entry cannot be written. That is the closed world the format lives in, and it is what removes
/// the reflection: the set of types an archive can contain is the set the generator was compiled over.
/// </para>
/// <para>
/// <b>Callbacks are the BCL's own.</b> A type joins the write and read lifecycle by putting
/// <c>[OnSerializing]</c>, <c>[OnSerialized]</c>, <c>[OnDeserializing]</c> or <c>[OnDeserialized]</c> — the
/// attributes in <c>System.Runtime.Serialization</c> — on a method, and the generated reader and writer call it
/// directly. So the method has to be reachable from generated code: <c>internal</c> or wider. A callback that
/// depends on the whole instance runs after <b>every</b> member of its type has been read, never per member as
/// it is assigned — a type whose members lean on one another must be able to rely on all of them being present.
/// </para>
/// <para>
/// <b>Lookups take no lock.</b> The five tables live in a snapshot that is replaced, never mutated, so a
/// reader sees a whole table or the previous whole table and never a half-built one. Registration stays
/// serialised behind <c>Gate</c>, which is where a new snapshot is built and published. This matters because
/// lookups sit on the per-node path — a writer is looked up for every value written and a reader for every
/// object read — so a shared lock there was a bottleneck on every document, contended or not.
/// </para>
/// </remarks>
public static class VeloxJsonRegistry
{
    // 注册只在模块初始化器里发生，之后整份快照只读；用 volatile 发布，读侧就彻底免锁了。
    private static readonly object Gate = new();
    private static volatile Snapshot _snapshot = Snapshot.Empty;

    // 一份完整的注册表。里面的表发布之后不再被任何人改动，所以并发读是安全的 —— 换表换的是整个快照。
    private sealed class Snapshot
    {
        internal static readonly Snapshot Empty = new([], [], [], [], new(StringComparer.Ordinal));

        internal readonly Dictionary<Type, IVeloxJsonWriter> Writers;
        internal readonly Dictionary<Type, IVeloxJsonReader> Readers;
        internal readonly Dictionary<Type, Func<object>> ContainerFactories;
        internal readonly Dictionary<Type, string> Names;
        internal readonly Dictionary<string, Type> TypesByName;

        internal Snapshot(
            Dictionary<Type, IVeloxJsonWriter> writers,
            Dictionary<Type, IVeloxJsonReader> readers,
            Dictionary<Type, Func<object>> containerFactories,
            Dictionary<Type, string> names,
            Dictionary<string, Type> typesByName)
        {
            Writers = writers;
            Readers = readers;
            ContainerFactories = containerFactories;
            Names = names;
            TypesByName = typesByName;
        }

    }

    /// <summary>The factory for a nested container type, or <see langword="null"/> when it has none.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The factory, or <see langword="null"/>.</returns>
    public static Func<object>? ContainerFactoryFor(Type type)
    {
        var snapshot = _snapshot;
        return snapshot.ContainerFactories.TryGetValue(type, out var factory) ? factory : null;
    }

    /// <summary>
    /// Registers one assembly's generated types and container factories in a single snapshot swap.
    /// </summary>
    /// <param name="types">The type registrations.</param>
    /// <param name="containers">The container factory registrations.</param>
    /// <remarks>
    /// The declaring assembly's entry wins for each type writer/reader; a consumer entry only installs when the
    /// table has no entry yet. Names and container factories are written unconditionally because repeated entries
    /// carry the same value.
    /// </remarks>
    public static void Register(
        IReadOnlyList<VeloxJsonTypeRegistration> types,
        IReadOnlyList<VeloxJsonContainerRegistration> containers)
    {
        if (types is null) throw new ArgumentNullException(nameof(types));
        if (containers is null) throw new ArgumentNullException(nameof(containers));
        if (types.Count == 0 && containers.Count == 0) return;

        lock (Gate)
        {
            var writers = new Dictionary<Type, IVeloxJsonWriter>(_snapshot.Writers);
            var readers = new Dictionary<Type, IVeloxJsonReader>(_snapshot.Readers);
            var factories = new Dictionary<Type, Func<object>>(_snapshot.ContainerFactories);
            var names = new Dictionary<Type, string>(_snapshot.Names);
            var typesByName = new Dictionary<string, Type>(_snapshot.TypesByName, StringComparer.Ordinal);

            foreach (var item in types)
            {
                if (item.Type is null)
                    throw new ArgumentException("A type registration has no type.", nameof(types));
                if (item.Writer is null || item.Reader is null)
                    throw new ArgumentException($"The registration for '{item.Type}' has no writer or reader.", nameof(types));
                if (item.WrittenName is null)
                    throw new ArgumentException($"The registration for '{item.Type}' has no written name.", nameof(types));

                if (item.DeclaresType || !writers.ContainsKey(item.Type))
                    writers[item.Type] = item.Writer;
                if (item.DeclaresType || !readers.ContainsKey(item.Type))
                    readers[item.Type] = item.Reader;

                names[item.Type] = item.WrittenName;
                typesByName[item.WrittenName] = item.Type;
            }

            foreach (var item in containers)
            {
                if (item.Type is null || item.Factory is null)
                    throw new ArgumentException("A container registration has no type or factory.", nameof(containers));

                factories[item.Type] = item.Factory;
            }

            _snapshot = new Snapshot(writers, readers, factories, names, typesByName);
        }
    }

    /// <summary>The name a type is written as, or <see langword="null"/> when it has none.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The registered name, or <see langword="null"/>.</returns>
    public static string? NameOf(Type type)
    {
        var snapshot = _snapshot;
        return snapshot.Names.TryGetValue(type, out var name) ? name : null;
    }

    /// <summary>The type a written name stands for, or <see langword="null"/> when nothing registered it.</summary>
    /// <param name="name">A name from the document.</param>
    /// <returns>The type, or <see langword="null"/>.</returns>
    public static Type? TypeOf(string name)
    {
        var snapshot = _snapshot;
        return snapshot.TypesByName.TryGetValue(name, out var type) ? type : null;
    }

    /// <summary>The writer for a type, or <see langword="null"/> when it has none.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The writer, or <see langword="null"/>.</returns>
    public static IVeloxJsonWriter? WriterFor(Type type)
    {
        var snapshot = _snapshot;
        return snapshot.Writers.TryGetValue(type, out var writer) ? writer : null;
    }

    /// <summary>The reader for a type, or <see langword="null"/> when it has none.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The reader, or <see langword="null"/>.</returns>
    public static IVeloxJsonReader? ReaderFor(Type type)
    {
        var snapshot = _snapshot;
        return snapshot.Readers.TryGetValue(type, out var reader) ? reader : null;
    }
}
