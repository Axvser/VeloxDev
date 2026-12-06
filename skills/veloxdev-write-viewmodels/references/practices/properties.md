# Properties

## The generated property

From `[VeloxProperty] private int _index = 0;`:

```csharp
public System.Int32 Index
{
    get => this._index;
    set
    {
        if (global::System.Object.Equals(this._index, value)) return;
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

⚙ The property form synthesises a field by lower-casing only the first character: `InputSlot` → `_inputSlot`, `URL` → `_uRL`. For a workflow slot property, generated code depends on that exact name (`InitializeWorkflowCore` references it), so a hand-written field of a different name is silently ignored. Elsewhere `MVVMWriter.ResolveBackingStorage` emits its own field when the conventional `_camelCase` field is absent: an accessible field of that name is reused; if a visible field of that name cannot back the property (wrong type, `const`, `readonly` for a writable property, or `static`), the generator reports `VELOX_MVVM_PROP001` and skips it rather than emitting a second field.

⚙ `GetDefaultValue` compares keyword spellings against the rendered `System.*` names, so `bool` / `int` / `string` come out as `default(System.Boolean)` / `default(System.Int32)` / `default(System.String)`, not `false` / `0` / `string.Empty`.

### A default value with a controlled setter

Pair a plain field with an attributed `partial` property. The field supplies the initial value; the property form keeps the accessor visibility you write and reuses the field:

```csharp
private int _count = 3;                                          // plain field: holds the initial value

[VeloxProperty] public partial int Count { get; private set; }   // property form: generated accessors, private setter
```

The field carries no MVVM attribute, so only the property form runs. The generator looks for `_count`, finds it, and reuses it instead of declaring a second field.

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

⚙ **The equality guard short-circuits on `Object.Equals(field, value)`**, except for `float` / `double` (including their nullable forms), which compare bit patterns so `-0.0` and the various `NaN` values are not collapsed.

⚙ **Setter order.** Capture old → slot uninstall → `OnPropertyChanging(name)` → `OnXChanging(old, value)` → collection unsubscribe (and `OnItemRemovedFromX`) → assign → slot install → collection subscribe (and `OnItemAddedToX`) → `OnXChanged(old, value)` → `OnPropertyChanged(name)`.

That is `SetterMode.Default`; on the `FrameworkSetProperty` path (CommunityToolkit/Prism) there is no `Object.Equals` guard — `SetProperty(ref field, value, nameof(X))` does the comparison and assignment — and the slot-install, collection-subscribe and `OnXChanged` steps run inside its `if`. See [interop-and-diagnostics.md](interop-and-diagnostics.md).

## Collections

A property whose type implements `INotifyCollectionChanged` gets extra members (`string` here is the collection's element type):

```csharp
partial void OnItemAddedToItems(IEnumerable<string> items);
partial void OnItemRemovedFromItems(IEnumerable<string> items);
partial void OnItemMovedInItems(IEnumerable<string> items);
partial void OnItemsResetInItems();
```

and, unless the class itself or a base already declares a matching method, a `protected virtual void OnCollectionChanged<T>(string propertyName, NotifyCollectionChangedEventArgs e, IEnumerable<T>? oldItems, IEnumerable<T>? newItems)` (not `virtual` when the class is sealed).

⚙ **The four `OnItem…` hooks are the ergonomic path**; use `OnCollectionChanged<T>` when you need the raw event args. `Replace` calls the removed hook then the added hook; `Reset` calls `OnItemsResetInItems`.

⚙ **Base-class detection is loose, and starts with the class itself.** The generator walks from the current class up the base chain, treating the class itself or a base as already supplying `OnCollectionChanged<T>` when it finds a non-static generic method with one type parameter, four parameters, and a `string` first parameter. It does not compare the other three parameter types.

⚙ **The getter installs a subscription through `ObservableCollectionTracker.EnsureSubscribed`.** A collection initialised with `= []` is still observed even though the field initializer bypasses the setter. Replacing the collection unsubscribes the old instance and subscribes the new one. Deduplication is by `(Method, Target)`, and entries live in a `ConditionalWeakTable`.

⚙ **A collection hook needs a settable property.** The hooks and the private `On{Name}CollectionChanged` handler are emitted only when the property has a setter, but the getter still calls `EnsureSubscribed(..., On{Name}CollectionChanged)`. A get-only collection property cannot carry the hooks; [pitfalls/mvvm.md](../pitfalls/mvvm.md) records the failure.
