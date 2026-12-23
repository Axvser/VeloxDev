# Properties

## The generated property

From `[VeloxProperty] private int _index = 0;`:

```csharp
public System.Int32 Index
{
    get => this._index;
    set
    {
        if(this._index == value) return;
        var old = this._index;
        OnPropertyChanging(nameof(Index));
        OnIndexChanging(old, value);
        this._index = value;
        OnIndexChanged(old, value);
        OnPropertyChanged(nameof(Index));
    }
}
partial void OnIndexChanging(System.Int32 oldValue, System.Int32 newValue);
partial void OnIndexChanged(System.Int32 oldValue, System.Int32 newValue);
```

Generated output renders types fully qualified — `System.Int32`, `System.String`, and so on.

When nothing in the hierarchy already supplies the notification plumbing, the class also receives `INotifyPropertyChanging` / `INotifyPropertyChanged`, the `PropertyChanging` / `PropertyChanged` events, and `public virtual void OnPropertyChanging(string)` / `OnPropertyChanged(string)` (non-virtual when the class is sealed). A base that already supplies them is reused.

⚙ **The callbacks take `(oldValue, newValue)` in one method.** Implement `OnXChanging` / `OnXChanged` with that signature.

⚙ **Naming:** one leading `_` is dropped and the next character upper-cased; otherwise just the first character. `_index` → `Index`, `title` → `Title`, `intervalMilliseconds` → `IntervalMilliseconds`, `m_value` → `M_value`. There is no camel-case splitting: `user_name` → `User_name`, not `UserName`.

## The two forms

```csharp
[VeloxProperty] private string _name = string.Empty;                  // field form
[VeloxProperty] public partial SlotDefaultViewModel InputSlot { get; set; }  // property form
```

⚙ The field form always emits a `public` property. The property form preserves the accessibility and accessor visibility you declared.

⚙ The property form synthesises a field by lower-casing only the first character: `InputSlot` → `_inputSlot`, `URL` → `_uRL`. For a workflow slot property, `InitializeWorkflowCore` references that exact name; a hand-written field of a different name is silently ignored. Elsewhere `MVVMWriter.ResolveBackingStorage` emits its own field when the conventional `_camelCase` field is absent: an accessible field of that name is reused; if a visible field of that name cannot back the property (wrong type, `const`, `readonly` for a writable property, or `static`), the generator reports `VELOX_MVVM_PROP001` and skips it rather than emitting a second field. A `readonly` field still backs a get-only property.

⚙ Synthesized fields initialize with `default(<rendered type>)` — for example `default(System.Boolean)`, `default(System.Int32)`, `default(System.String)` — and with `null` when the type is nullable.

### A default value with a controlled setter

Pair a plain field with an attributed `partial` property. The field supplies the initial value; the property form keeps the accessor visibility you write and reuses the field:

```csharp
private int _count = 3;                                          // plain field: holds the initial value

[VeloxProperty] public partial int Count { get; private set; }   // property form: generated accessors, private setter
```

Only the property form runs; it looks for `_count`, finds it, and reuses it instead of declaring a second field. Marking both the field and the property with `[VeloxProperty]` is equivalent: the field form is skipped when a property of that name exists.

## A complete ViewModel

Everything below is one `partial class` (`TodoViewModel` is a placeholder; substitute your own). The field form generates `Title` and `Items` (with its collection hooks), the command form generates `AddCommand`, and the callbacks are the partial methods the generator declares:

```csharp
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.MVVM;

public partial class TodoViewModel
{
    [VeloxProperty] private string _title = "";
    [VeloxProperty] private ObservableCollection<string> _items = [];

    [VeloxCommand] private Task AddAsync(CancellationToken ct)
    {
        Items.Add(Title);
        return Task.CompletedTask;
    }

    partial void OnTitleChanged(string oldValue, string newValue) => AddCommand.Notify();
    partial void OnItemAddedToItems(IEnumerable<string> items) { /* react to an added item */ }
}
```

## The default setter

⚙ **The equality guard returns early when the value is unchanged.** It uses `==` for non-floating primitives, enums, `decimal` and `string`; `BitConverter.DoubleToInt64Bits` for `float` / `double` (including nullable forms) so `-0.0` and distinct `NaN` bit patterns are not collapsed; and `EqualityComparer<T>.Default.Equals` for other types.

⚙ **Setter order.** Capture old → workflow slot unhook (slot properties only) → `OnPropertyChanging(name)` → `OnXChanging(old, value)` → collection unsubscribe and `OnItemRemovedFromX` → assign → workflow slot hook → collection resubscribe and `OnItemAddedToX` → `OnXChanged(old, value)` → `OnPropertyChanged(name)`.

That is `SetterMode.Default`. On the `FrameworkSetProperty` path (CommunityToolkit/Prism) there is no equality guard — `SetProperty(ref field, value, nameof(X))` does the comparison and assignment — and the slot-hook, collection-subscribe and `OnXChanged` steps run inside its `if`. The other framework paths are in [interop-and-diagnostics.md](interop-and-diagnostics.md).

## Collections

A property whose type implements `INotifyCollectionChanged` gets extra members (`string` here is the collection's element type, taken from `IEnumerable<T>`; with no generic element type the hook parameter is non-generic `IEnumerable`):

```csharp
partial void OnItemAddedToItems(IEnumerable<string> items);
partial void OnItemRemovedFromItems(IEnumerable<string> items);
partial void OnItemMovedInItems(IEnumerable<string> items);
partial void OnItemsResetInItems();
```

and, when tracking is active and neither the class itself nor a base already declares a matching method, an empty `protected virtual void OnCollectionChanged<T>(string propertyName, NotifyCollectionChangedEventArgs e, IEnumerable<T>? oldItems, IEnumerable<T>? newItems)` (not `virtual` when the class is sealed).

⚙ **Item hooks and raw args.** `Replace` calls the removed hook then the added hook; `Reset` calls `OnItemsResetInItems`. To receive the raw `NotifyCollectionChangedEventArgs`, declare a matching `protected [virtual] void OnCollectionChanged<T>(...)` yourself on the class or a base; the generator detects that shape (non-static, generic with one type parameter, four parameters, `string` first; the other three types are not compared) and routes every collection event through it. Without one, the generated empty method is invoked for derived-type instances and can be overridden by a derived class.

⚙ **Subscription happens on the first getter read or setter assignment.** The getter calls `ObservableCollectionTracker.EnsureSubscribed`; a field initializer such as `= []` bypasses the setter and is subscribed on the first read of the property. A field-initialized collection whose getter is never read is never subscribed, so its hooks do not fire. A setter replacement unsubscribes the old instance and subscribes the new one. Deduplication is by `(Method, Target)`, stored in a `ConditionalWeakTable`.

⚙ **Get-only collection properties are supported.** When tracking is active, the getter subscribes, and the hook declarations and `On{Name}CollectionChanged` handler are emitted; there is no setter path to unsubscribe or replace.

⚙ **Sealed-class elision.** A `sealed` class with no hook implementation (a body or expression body in any partial declaration) and no matching `OnCollectionChanged<T>` on the class or a base gets no collection tracking: the getter returns the field directly, no handler or hooks are emitted, and no subscription is made. Implement at least one hook, declare a matching `OnCollectionChanged<T>` on the class or a base, or leave the class non-sealed.

⚙ **Default setters are not thread-safe.** Update properties on the UI thread or marshal cross-thread writes. Declaring the backing field `volatile` (field form, or the field reused by a property form) emits one shared private lock on the class and wraps the whole setter — equality guard, hooks, assignment, notifications — in `lock`; the getter reads the field directly.
