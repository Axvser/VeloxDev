using System;
using System.IO;
using System.Text;
using System.Threading;

namespace VeloxDev.Serialization;

/// <summary>
/// Turns a generated object graph into the archive JSON, and back.
/// </summary>
/// <remarks>
/// <para>
/// Everything here is driven by <see cref="VeloxJsonRegistry"/>: a value is written by the writer its runtime
/// type registered, and read by the reader the document's <c>$type</c> names. A type that registered nothing
/// cannot appear in a document — there is no reflection behind this and no fallback that would need it.
/// </para>
/// <para>
/// The output is byte-for-byte the output the archive format has always had; see
/// <see cref="VeloxJsonWriter"/> for what that means in detail.
/// </para>
/// </remarks>
public static partial class VeloxJsonSerializer
{
    /// <summary>
    /// Members whose declared type is one of these are left out of the document, whatever their value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The compiled-graph snapshot uses it to keep a node's <c>Parent</c> and a slot collection out of the file:
    /// a node reference would drag the entire tree in behind it. The rule is the old contract resolver's — the
    /// declared type is compared exactly, so a member declared as an interface is dropped while a concrete one is
    /// not.
    /// </para>
    /// <para>
    /// Ambient rather than a parameter because the writers are generated: a per-call parameter would have to be
    /// threaded through every one of them. It is an <see cref="AsyncLocal{T}"/> rather than a thread-static field
    /// because an await can resume on another thread, and the document's exclusions must follow it; the scope
    /// clears on the way out.
    /// </para>
    /// </remarks>
    private static readonly AsyncLocal<System.Collections.Generic.HashSet<Type>?> _excludedTypes = new();

    /// <summary>Whether a member declared as <paramref name="declaredType"/> is left out of the current document.</summary>
    /// <param name="declaredType">The member's declared type.</param>
    /// <returns><see langword="true"/> when the current write excludes it.</returns>
    public static bool IsExcluded(Type declaredType)
        => _excludedTypes.Value is not null && _excludedTypes.Value.Contains(declaredType);

    /// <summary>
    /// Writes a value as a document.
    /// </summary>
    /// <param name="value">The value to write.</param>
    /// <param name="indented">Whether to lay the document out over lines. The default is compact.</param>
    /// <param name="excludedTypes">Member types to leave out, or <see langword="null"/> for all of them.</param>
    /// <returns>The document.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The value's type has no registered writer.</exception>
    public static string Serialize(object value, bool indented = false, System.Collections.Generic.IReadOnlyCollection<Type>? excludedTypes = null)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));

        using var text = new StringWriter();
        WriteTo(text, value, indented, excludedTypes);
        return text.ToString();
    }

    /// <summary>
    /// Writes a value as a document into <paramref name="output"/>.
    /// </summary>
    /// <param name="output">Where the document is written.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="indented">Whether to lay the document out over lines.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The value's type has no registered writer.</exception>
    public static void WriteTo(
        TextWriter output,
        object value,
        bool indented = false,
        System.Collections.Generic.IReadOnlyCollection<Type>? excludedTypes = null)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (value is null) throw new ArgumentNullException(nameof(value));

        var previous = _excludedTypes.Value;
        _excludedTypes.Value = excludedTypes is { Count: > 0 } ? [.. excludedTypes] : null;

        try
        {
            var writer = new VeloxJsonWriter(output, indented);
            WriteValue(writer, value, null);

            // 写入器自己有缓冲，收尾要把它交出去。
            writer.FlushBuffer();
        }
        finally
        {
            _excludedTypes.Value = previous;
        }
    }

    /// <summary>
    /// Writes a value as a UTF-8 document into <paramref name="output"/>, a piece at a time.
    /// </summary>
    /// <param name="output">Where the document is written. Left open.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="indented">Whether to lay the document out over lines.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The value's type has no registered writer.</exception>
    /// <remarks>
    /// No whole-document buffer is built: the writer hands characters to a <see cref="StreamWriter"/> that
    /// flushes to <paramref name="output"/> as it fills. UTF-8 without a byte order mark — the convention the
    /// rest of the library follows for text it writes.
    /// </remarks>
    public static void WriteTo(
        Stream output,
        object value,
        bool indented = false,
        System.Collections.Generic.IReadOnlyCollection<Type>? excludedTypes = null)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (value is null) throw new ArgumentNullException(nameof(value));

        using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 8192, leaveOpen: true);
        WriteTo(writer, value, indented, excludedTypes);
    }

    /// <summary>
    /// Writes one value: a scalar with its own primitive, a container as an array or an object, and anything
    /// else through the writer its runtime type registered.
    /// </summary>
    /// <param name="writer">The document being built.</param>
    /// <param name="value">The value; <see langword="null"/> is written as the JSON literal.</param>
    /// <param name="declaredType">
    /// The member's declared type, which decides whether the value's runtime type needs naming and what a
    /// container's elements are written as.
    /// </param>
    /// <exception cref="InvalidOperationException">The value's type has no registered writer.</exception>
    public static void WriteValue(VeloxJsonWriter writer, object? value, Type? declaredType)
    {
        if (writer is null) throw new ArgumentNullException(nameof(writer));

        if (value is null)
        {
            writer.WriteNull();
            return;
        }

        if (TryWriteScalar(writer, value)) return;

        // 生成了条目的类型优先：`SlotEnumerator<T>` 实现 IEnumerable，但契约一贯把它写成**对象**而不是
        // 数组（那条规则是 WritablePropertiesOnlyResolver 定下的，既有文档就是这么存的）。
        var type = value.GetType();
        if (VeloxJsonRegistry.WriterFor(type) is { } registered)
        {
            registered.Write(writer, value, declaredType);
            return;
        }

        // 容器没有生成的条目，它们是框架类型：形状由声明类型与值一起决定。
        if (value is System.Collections.IDictionary map)
        {
            var keyType = FirstTypeArgument(declaredType);
            WriteMap(
                writer, map,
                declaredType ?? value.GetType(),
                ValueTypeOf(declaredType) ?? typeof(object),
                keyType?.IsInterface == true);
            return;
        }

        if (value is System.Collections.IEnumerable sequence && value is not string)
        {
            // 元素类型只取决于声明类型，提到循环外。原先每个元素都重算一次，而 ElementTypeOf 里的
            // GetGenericArguments() 每次都会分配一个 Type[] —— 一个序列就是 N 个数组。
            var elementType = ElementTypeOf(declaredType);

            writer.WriteStartArray();
            foreach (var item in sequence)
            {
                writer.WriteNextElement();
                WriteValue(writer, item, elementType);
            }
            writer.WriteEndArray();
            return;
        }

        throw MissingWriter(type);
    }

    /// <summary>The first type argument of a declared type, or <see langword="null"/>.</summary>
    private static Type? FirstTypeArgument(Type? declaredType)
    {
        if (declaredType is null) return null;

        var arguments = declaredType.IsGenericType ? declaredType.GetGenericArguments() : null;
        return arguments is { Length: > 0 } ? arguments[0] : null;
    }

    /// <summary>The element type of a declared sequence, or <see langword="null"/> when it is not one.</summary>
    private static Type? ElementTypeOf(Type? declaredType)
    {
        if (declaredType is null) return null;
        if (declaredType.IsArray) return declaredType.GetElementType();

        return FirstTypeArgument(declaredType);
    }

    /// <summary>The value type of a declared map, or <see langword="null"/> when it is not one.</summary>
    private static Type? ValueTypeOf(Type? declaredType)
    {
        if (declaredType is null || !declaredType.IsGenericType) return null;

        var arguments = declaredType.GetGenericArguments();
        return arguments.Length == 2 ? arguments[1] : null;
    }

    /// <summary>
    /// Writes a value that is its own JSON spelling.
    /// </summary>
    /// <param name="writer">The document being built.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the value was a scalar and has been written.</returns>
    private static bool TryWriteScalar(VeloxJsonWriter writer, object value)
    {
        switch (value)
        {
            case string text: writer.WriteString(text); return true;
            case bool flag: writer.WriteBoolean(flag); return true;
            case int number: writer.WriteInt32(number); return true;
            case long number: writer.WriteInt64(number); return true;
            case double number: writer.WriteDouble(number); return true;
            case float number: writer.WriteSingle(number); return true;
            case decimal number: writer.WriteDecimal(number); return true;
            case byte number: writer.WriteInt32(number); return true;
            case short number: writer.WriteInt32(number); return true;
            case char character: writer.WriteString(character.ToString()); return true;
            // 二进制走 base64，与 STJ / Json.NET 一致 —— 也是唯一有专用拼法的数组。
            case byte[] bytes: writer.WriteString(System.Convert.ToBase64String(bytes)); return true;
            case Guid id: writer.WriteGuid(id); return true;
            case System.DateTime moment: writer.WriteString(moment.ToString("O", System.Globalization.CultureInfo.InvariantCulture)); return true;
            case System.TimeSpan span: writer.WriteString(span.ToString()); return true;
            case Enum enumeration:
                // 枚举一律写它的底层整数 —— 既有文档就是这么写的，读回来时也会退化成整数。
                writer.WriteInt64(Convert.ToInt64(enumeration, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Reads a document back into a graph.
    /// </summary>
    /// <typeparam name="T">The root type the document was written from.</typeparam>
    /// <param name="json">The document.</param>
    /// <returns>The graph, or <see langword="null"/> when the document held the JSON literal.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The document names, or implies, a type with no reader.</exception>
    public static T? Deserialize<T>(string json) where T : class
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        return (T?)ReadValue(new VeloxJsonReader(json), typeof(T), null);
    }

    /// <summary>
    /// Reads a document back into a graph of a type known only at run time.
    /// </summary>
    /// <param name="json">The document.</param>
    /// <param name="type">The root type.</param>
    /// <returns>The graph, or <see langword="null"/> when the document held the JSON literal.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The document names, or implies, a type with no reader.</exception>
    public static object? Deserialize(string json, Type type)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));
        if (type is null) throw new ArgumentNullException(nameof(type));

        return ReadValue(new VeloxJsonReader(json), type, null);
    }

    /// <summary>
    /// Reads a document from a source that does not have to hold all of it.
    /// </summary>
    /// <typeparam name="T">The root type the document was written from.</typeparam>
    /// <param name="reader">The source. Read no further than the parser needs, and left open.</param>
    /// <returns>The graph, or <see langword="null"/> when the document held the JSON literal.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// Peak memory is the reader's buffer plus the graph, rather than the whole document. The format only ever
    /// refers back to objects it has already written, so one forward pass suffices.
    /// </remarks>
    public static T? Deserialize<T>(TextReader reader) where T : class
    {
        if (reader is null) throw new ArgumentNullException(nameof(reader));

        return (T?)ReadValue(new VeloxJsonReader(reader), typeof(T), null);
    }

    /// <summary>Reads a document from a source that does not have to hold all of it, into a run-time type.</summary>
    /// <param name="reader">The source. Left open.</param>
    /// <param name="type">The root type.</param>
    /// <returns>The graph, or <see langword="null"/> when the document held the JSON literal.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static object? Deserialize(TextReader reader, Type type)
    {
        if (reader is null) throw new ArgumentNullException(nameof(reader));
        if (type is null) throw new ArgumentNullException(nameof(type));

        return ReadValue(new VeloxJsonReader(reader), type, null);
    }

    /// <summary>Reads a UTF-8 document from a stream that does not have to hold all of it.</summary>
    /// <typeparam name="T">The root type the document was written from.</typeparam>
    /// <param name="stream">The source. Left open, and honouring a byte order mark.</param>
    /// <returns>The graph, or <see langword="null"/> when the document held the JSON literal.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    public static T? Deserialize<T>(Stream stream) where T : class
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));

        return (T?)ReadValue(new VeloxJsonReader(stream), typeof(T), null);
    }

    /// <summary>Reads a UTF-8 document from a stream that does not have to hold all of it.</summary>
    /// <param name="stream">The source. Left open.</param>
    /// <param name="type">The root type.</param>
    /// <returns>The graph, or <see langword="null"/> when the document held the JSON literal.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static object? Deserialize(Stream stream, Type type)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        if (type is null) throw new ArgumentNullException(nameof(type));

        return ReadValue(new VeloxJsonReader(stream), type, null);
    }

    /// <summary>
    /// Reads one value whose declared type is <see cref="object"/>.
    /// </summary>
    /// <remarks>
    /// A member declared <see cref="object"/> has no static type to read by, so the token decides: a number
    /// comes back as a 64-bit integer, a string as itself, and an object through the type name the document
    /// carries. Reading an enum back as an integer is exactly what the previous serializer did, and the two
    /// branch types carry a type-name side channel because of it.
    /// </remarks>
    /// <param name="reader">The document being read.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    public static object? ReadUnknown(VeloxJsonReader reader)
    {
        if (reader is null) throw new ArgumentNullException(nameof(reader));

        if (reader.NextIsNull()) { reader.SkipValue(); return null; }

        // 对象成员要靠文档里的类型名才落得下去 —— 这正是两个分支类型带侧信道的原因。
        if (reader.NextIsObject()) return ReadObjectValue(reader, typeof(object), null);

        if (reader.NextIsArray())
        {
            var list = new System.Collections.Generic.List<object?>();
            reader.BeginArray();
            while (reader.NextElement()) list.Add(ReadUnknown(reader));
            reader.FinishArray();

            return list;
        }

        var text = reader.ReadText();
        if (bool.TryParse(text, out var flag)) return flag;
        if (long.TryParse(text, out var number)) return number;

        return text;
    }

    /// <summary>
    /// Reads a value into the graph, dispatching to the reader the document's type name picks.
    /// </summary>
    /// <param name="reader">The document being read.</param>
    /// <param name="declaredType">The member's declared type, used when the document names no type.</param>
    /// <param name="existing">
    /// The instance the member already holds, when there is one. The format fills that instance rather than
    /// replacing it, which is what lets a collapsed geometry object write itself back into the node it belongs
    /// to when reading finishes.
    /// </param>
    /// <returns>The value that was read or filled.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The document names, or implies, a type with no reader.</exception>
    public static object? ReadValue(VeloxJsonReader reader, Type declaredType, object? existing)
    {
        if (reader is null) throw new ArgumentNullException(nameof(reader));
        if (declaredType is null) throw new ArgumentNullException(nameof(declaredType));

        // 声明类型是 object 的成员：值可能是标量、数组或对象，只有 token 知道是哪种。
        if (declaredType == typeof(object)) return ReadUnknown(reader);

        if (reader.NextIsNull()) { reader.SkipValue(); return null; }

        // 运行期才知道的标量（集合的元素、字典的值）：按声明类型读那一个原语。
        if (TryReadScalar(reader, declaredType) is { } scalar) return scalar;

        // 容器里的容器。顶层容器由声明它的那个成员就地填，嵌一层之后就没有「就地」了 —— 而按声明类型
        // 造一个泛型容器只能靠反射，所以生成器为它见过的每个组合登记了构造方式。形状与写侧同源，
        // 都从声明类型推。
        if (VeloxJsonRegistry.ContainerFactoryFor(declaredType) is { } createContainer)
            return ReadContainer(reader, declaredType, existing, createContainer);

        // 顶层数组没有入口：集合成员由它自己的生成 reader 就地填，而按运行期类型造一个数组
        // 需要类型系统（Array.CreateInstance(Type, …) 是 RequiresDynamicCode），正是这套东西要躲开的。
        // 要读一段数组文本，走 VeloxJsonValue.Parse，它按形状给出树。
        if (reader.NextIsArray() && !declaredType.IsArray)
            throw new InvalidOperationException(
                $"'{declaredType.FullName}' is not what a top-level array reads as. A collection member is filled " +
                "by the generated reader for the type that declares it; to read an array as a tree, use Parse.");

        return ReadObjectValue(reader, declaredType, existing);
    }

    /// <summary>
    /// Reads one scalar whose type is only known at run time.
    /// </summary>
    /// <remarks>
    /// An enum is deliberately not handled here: turning a number back into an enum member needs the enum's
    /// metadata, and generated code does it with a cast instead. A collection of enums is therefore read by the
    /// member's own generated reader, not through this path.
    /// </remarks>
    private static object? TryReadScalar(VeloxJsonReader reader, Type declaredType)
    {
        var underlying = Nullable.GetUnderlyingType(declaredType) ?? declaredType;

        if (underlying.IsEnum) return null;
        if (underlying == typeof(string)) return reader.ReadString();
        if (underlying == typeof(bool)) return reader.ReadBoolean();
        if (underlying == typeof(int)) return reader.ReadInt32();
        if (underlying == typeof(long)) return reader.ReadInt64();
        if (underlying == typeof(double)) return reader.ReadDouble();
        if (underlying == typeof(float)) return reader.ReadSingle();
        if (underlying == typeof(decimal)) return reader.ReadDecimal();
        if (underlying == typeof(byte)) return (byte)reader.ReadInt32();
        if (underlying == typeof(short)) return (short)reader.ReadInt32();
        if (underlying == typeof(char)) return reader.ReadText()[0];
        // ReadValue 已经在上面把 `null` 挡掉了，所以到这里一定是带引号的字符串。
        if (underlying == typeof(byte[])) return System.Convert.FromBase64String(reader.ReadString()!);
        if (underlying == typeof(Guid)) return reader.ReadGuid();
        // RoundtripKind 是必须的：不带它，「…Z」会被解析成当地时刻并平移，写出去的值读回来就不是同一个时刻。
        if (underlying == typeof(DateTime))
            return DateTime.Parse(reader.ReadText(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind);
        if (underlying == typeof(TimeSpan))
            return TimeSpan.Parse(reader.ReadText(), System.Globalization.CultureInfo.InvariantCulture);

        return null;
    }

    /// <summary>Reads an object's members into an instance, or into a plain map when nothing registered it.</summary>
    private static object? ReadObjectValue(VeloxJsonReader reader, Type declaredType, object? existing)
    {
        if (!reader.BeginObject(out var referenceId, out var typeName))
            return reader.ResolveReference(referenceId);

        var actualType = typeName is null
            ? declaredType
            : VeloxJsonRegistry.TypeOf(typeName) ?? declaredType;

        var registered = VeloxJsonRegistry.ReaderFor(actualType);
        if (registered is null && declaredType != typeof(object)) throw MissingReader(actualType, typeName);

        if (registered is null)
        {
            // 没有条目：按文档的形状读成普通容器。`object` 成员里放的就是这些 —— 一个载荷字典、
            // 一串产物 —— 而它们的类型名是 BCL 的，永远不会有生成出来的条目。
            return ReadByShape(reader, referenceId);
        }

        var instance = existing is not null && actualType.IsInstanceOfType(existing)
            ? existing
            : registered.Create();

        // 先登记再读成员：文档里指向自己的引用要靠这张表才解得开。
        reader.RegisterReference(referenceId, instance);

        registered.Read(reader, instance);
        return instance;
    }

    /// <summary>
    /// Reads a value whose type nothing registered, by the shape the document gives it.
    /// </summary>
    /// <param name="reader">The document, positioned just inside the object.</param>
    /// <param name="referenceId">The value's reference id, registered so a later <c>$ref</c> resolves.</param>
    /// <returns>A dictionary for an object, a list for an array.</returns>
    private static object? ReadByShape(VeloxJsonReader reader, int referenceId)
    {
        var map = new System.Collections.Generic.Dictionary<string, object?>(System.StringComparer.Ordinal);
        reader.RegisterReference(referenceId, map);

        while (reader.NextMember(out var name))
        {
            map[name] = ReadUnknown(reader);
        }
        reader.FinishObject();

        return map;
    }

    /// <summary>
    /// Reads an array into <paramref name="target"/>, which the generated reader supplies from the member.
    /// </summary>
    /// <param name="reader">The document being read.</param>
    /// <param name="target">The collection to fill; the format appends to what is already there.</param>
    /// <param name="elementType">The type each element is read as.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static void ReadArray(VeloxJsonReader reader, System.Collections.IList target, Type elementType)
    {
        if (reader is null) throw new ArgumentNullException(nameof(reader));
        if (target is null) throw new ArgumentNullException(nameof(target));

        // 先清空：文档说的是这个成员**现在有什么**，不是「再添几个」。实例本身复用（身份与订阅因此活着），
        // 但内容归文档 —— 否则成员的初值非空时，加载会把文档里的元素追加到它后面（实测 [1,2] → [1,2,1,2]）。
        // 定长数组（byte[] 这类）清不了也加不进，跳过。
        if (!target.IsFixedSize) target.Clear();

        reader.BeginArray();
        while (reader.NextElement())
        {
            target.Add(ReadValue(reader, elementType, null));
        }
        reader.FinishArray();
    }

    /// <summary>
    /// Reads a map into <paramref name="target"/>.
    /// </summary>
    /// <param name="reader">The document being read.</param>
    /// <param name="target">The map to fill.</param>
    /// <param name="keyType">The map's key type.</param>
    /// <param name="valueType">The type each value is read as.</param>
    /// <param name="interfaceKeys">
    /// Whether the map is keyed by an interface, in which case the document's property names are the reference
    /// ids of the key objects.
    /// </param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static void ReadMap(
        VeloxJsonReader reader,
        System.Collections.IDictionary target,
        Type keyType,
        Type valueType,
        bool interfaceKeys)
    {
        if (reader is null) throw new ArgumentNullException(nameof(reader));
        if (target is null) throw new ArgumentNullException(nameof(target));

        // 与数组同一条：文档说的是这个成员**现在有什么**。逐键赋值只覆盖同名键，初值里那些文档没有的键会
        // 活过加载 —— 回写出来就是多出来的字节（实测 `{"stale":9}` 让文档长了 50 字节）。
        if (!target.IsFixedSize) target.Clear();

        reader.BeginObject(out _, out _);
        while (reader.NextMember(out var name))
        {
            var key = interfaceKeys
                ? reader.ResolveReference(int.Parse(name, System.Globalization.CultureInfo.InvariantCulture))
                : ReadMapKey(name, keyType);

            if (key is null) { reader.SkipValue(); continue; }

            target[key] = ReadValue(reader, valueType, target.Contains(key) ? target[key] : null);
        }
        reader.FinishObject();
    }

    // 读一个嵌在别的容器里的容器。实例只有生成代码造得出来（见 VeloxJsonRegistry.RegisterContainerFactory），
    // 形状与写侧同源：字典写成对象、序列写成数组，键是不是接口决定这张图用引用 id 当成员名。
    private static object ReadContainer(
        VeloxJsonReader reader,
        Type declaredType,
        object? existing,
        Func<object> create)
    {
        var container = existing is not null && declaredType.IsInstanceOfType(existing) ? existing : create();

        if (container is System.Collections.IDictionary map)
        {
            var keyType = FirstTypeArgument(declaredType) ?? typeof(object);
            ReadMap(reader, map, keyType, ValueTypeOf(declaredType) ?? typeof(object), keyType.IsInterface);
            return container;
        }

        ReadArray(reader, (System.Collections.IList)container, ElementTypeOf(declaredType) ?? typeof(object));
        return container;
    }

    /// <summary>
    /// Turns a document property name back into a map key.
    /// </summary>
    /// <remarks>
    /// An enum key was written as its member name. A genuinely typed key comes back as the enum; a key declared
    /// <see cref="object"/> comes back as that string, which is the behaviour the enumerator's own rebuild
    /// assumes.
    /// </remarks>
    private static object? ReadMapKey(string name, Type keyType)
    {
        if (keyType == typeof(string) || keyType == typeof(object)) return name;
        if (keyType.IsEnum) return Enum.Parse(keyType, name, ignoreCase: true);

        return Convert.ChangeType(name, keyType, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The error a document naming a type with no reader produces.
    /// </summary>
    internal static InvalidOperationException MissingReader(Type type, string? writtenName)
        => new($"'{type.FullName}' has no registered JSON reader" +
               (writtenName is null ? "." : $" for the type name '{writtenName}' this document carries."));

    /// <summary>
    /// Writes a map as a JSON object, dispatching each value the way a member of its declared type would be.
    /// </summary>
    /// <param name="writer">The document being built.</param>
    /// <param name="map">The map, as the non-generic interface every generic dictionary implements.</param>
    /// <param name="declaredType">The map's declared type, for the object bookkeeping and the type name.</param>
    /// <param name="valueType">The type each value is written as.</param>
    /// <param name="interfaceKeys">
    /// Whether the map is keyed by an interface. Such a map is written with its keys' reference ids as property
    /// names and carries no bookkeeping of its own — that shape is what existing archives hold, so it is
    /// reproduced rather than improved on.
    /// </param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static void WriteMap(
        VeloxJsonWriter writer,
        System.Collections.IDictionary map,
        Type declaredType,
        Type valueType,
        bool interfaceKeys)
    {
        if (writer is null) throw new ArgumentNullException(nameof(writer));
        if (map is null) throw new ArgumentNullException(nameof(map));

        if (interfaceKeys)
        {
            // 接口键：键写成它自己的引用 id，映射本身不拿 id —— 这是既有文档的形状。
            writer.WriteStartObjectWithoutReference();
            foreach (var raw in map)
            {
                if (raw is not System.Collections.DictionaryEntry entry) continue;
                if (entry.Key is null) continue;

                writer.WriteMemberName(writer.GetOrAddReference(entry.Key).ToString(System.Globalization.CultureInfo.InvariantCulture));
                WriteValue(writer, entry.Value, valueType);
            }
        }
        else
        {
            if (!writer.WriteStartObject(map, declaredType)) return;

            foreach (var raw in map)
            {
                if (raw is not System.Collections.DictionaryEntry entry) continue;
                if (entry.Key is null) continue;

                // 按不变区域性写：读侧用的是 Convert.ChangeType(..., InvariantCulture)，两边必须同一条 ——
                // 否则 double/decimal 这类 IFormattable 键在非 invariant 区域下写下、按 invariant 读回会漂。
                writer.WriteMemberName(System.Convert.ToString(entry.Key, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
                WriteValue(writer, entry.Value, valueType);
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// The error a value with no writer produces. The message names the type and the two ways to fix it, because
    /// the closed world is the design rather than an accident.
    /// </summary>
    internal static InvalidOperationException MissingWriter(Type type)
        => new($"'{type.FullName}' has no registered JSON writer. A type takes part in the archive format when the " +
               "VeloxDev generator compiled a writer for it — which happens for a workflow ViewModel, or for a " +
               "type reachable from one. A type outside that closure cannot be written.");
}
