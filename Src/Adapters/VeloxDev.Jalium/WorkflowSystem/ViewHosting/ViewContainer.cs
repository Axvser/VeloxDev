using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Data;
using Jalium.UI.Media;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WorkflowSystem.ViewHosting;

/// <summary>Owns a Jalium view's panel membership and bound state for the main view pool.</summary>
/// <remarks>
/// Recycled views stay in <see cref="Panel.Children"/>; <see cref="Deactivate"/> hides them, clears
/// <see cref="FrameworkElement.DataContext"/> and releases their <see cref="ItemsControl.ItemsSource"/>
/// bindings so a live model cannot root the pooled view, and only <see cref="Destroy"/> removes them.
/// </remarks>
public sealed class ViewContainer : IViewContainer<Panel, FrameworkElement, IWorkflowComponent>
{
    private readonly HashSet<FrameworkElement> _attached = new(ElementReferenceComparer.Instance);

    /// <inheritdoc />
    public void Attach(Panel host, FrameworkElement view)
    {
        if (_attached.Add(view))
        {
            host.Children.Add(view);
        }
    }

    /// <inheritdoc />
    public void Detach(Panel host, FrameworkElement view)
    {
        // 回收的视图留在 Children 里：Deactivate 已经隐藏并清掉 DataContext，摘树会失去复用意义。
    }

    /// <inheritdoc />
    public void Activate(FrameworkElement view, IWorkflowComponent item)
    {
        // 先接回 ItemsSource（此时 DataContext 仍是空，绑定只解析成 null），再换 DataContext；
        // 反序时同步重建容器会抢在继承的 DataContext 传播之前，子元素的 DataContext 绑定停在旧源。
        RestoreItems(view);
        view.DataContext = item;
        view.Visibility = Visibility.Visible;
    }

    /// <inheritdoc />
    public void Deactivate(FrameworkElement view)
    {
        // 先摘 ItemsSource 再清 DataContext：反序时绑定同步把 ItemsSource 收成 null，
        // CollectItems 就看不到这些控件，集合订阅继续把池化视图根住。
        ReleaseItems(view);
        view.DataContext = null;
        view.Visibility = Visibility.Collapsed;
    }

    /// <inheritdoc />
    public void SetZOrder(FrameworkElement view, int zIndex)
    {
        // 节点/连线模板自己绑 Panel.ZIndex（Anchor.Layer / -1），容器不再写一遍。
    }

    /// <inheritdoc />
    public void Destroy(Panel host, FrameworkElement view)
    {
        ReleaseItems(view);
        s_released.Remove(view);
        if (_attached.Remove(view))
        {
            host.Children.Remove(view);
        }
    }

    // 回收的视图留在 Children 里，它的 ItemsSource 绑定仍然订阅着模型的集合；集合活着，
    // 订阅就把模板容器连同视图一起根住。停用时摘掉绑定，激活时按原绑定重建。
    private static readonly ConditionalWeakTable<FrameworkElement, ReleasedItems> s_released = new();

    private sealed class ReleasedItems
    {
        public List<(ItemsControl Control, BindingBase? Binding, object? LocalValue)> Entries { get; } = [];
    }

    private static void ReleaseItems(FrameworkElement view)
    {
        if (s_released.TryGetValue(view, out _))
        {
            return;
        }

        var state = new ReleasedItems();
        var controls = new List<ItemsControl>();
        CollectItems(view, controls);
        foreach (var control in controls)
        {
            var binding = BindingOperations.GetBindingBase(control, ItemsControl.ItemsSourceProperty);
            state.Entries.Add((control, binding, binding is null ? control.ItemsSource : null));
            // Jalium 的 ClearValue / 赋 null 都留着绑定表达式，DataContext 一变又推回来；
            // 先 ClearBinding 摘掉表达式，再清本地值，集合订阅才真正断开。
            if (binding is not null)
            {
                BindingOperations.ClearBinding(control, ItemsControl.ItemsSourceProperty);
            }

            control.ItemsSource = null;
        }

        if (state.Entries.Count > 0)
        {
            s_released.Add(view, state);
        }
    }

    // 先收齐再清：清掉外层会摘走内层容器，先清就看不到内层 ItemsControl 的绑定。
    private static void CollectItems(DependencyObject node, List<ItemsControl> controls)
    {
        if (node is ItemsControl { ItemsSource: not null } control)
        {
            controls.Add(control);
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(node, index);
            if (child is not null)
            {
                CollectItems(child, controls);
            }
        }
    }

    private static void RestoreItems(FrameworkElement view)
    {
        if (!s_released.TryGetValue(view, out var state))
        {
            return;
        }

        s_released.Remove(view);

        foreach (var (control, binding, localValue) in state.Entries)
        {
            if (binding is not null)
            {
                BindingOperations.SetBinding(control, ItemsControl.ItemsSourceProperty, binding);
            }
            else if (localValue is not null)
            {
                control.ItemsSource = (IEnumerable)localValue;
            }
        }
    }

    private sealed class ElementReferenceComparer : IEqualityComparer<FrameworkElement>
    {
        public static readonly ElementReferenceComparer Instance = new();

        public bool Equals(FrameworkElement? x, FrameworkElement? y) => ReferenceEquals(x, y);

        // 元素身份按引用；不能依赖可能被重写的 Equals/GetHashCode 来判同一实例。
        public int GetHashCode(FrameworkElement obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
