using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace VeloxDev.WorkflowSystem;


// 池的 active 表按引用身份比较：ViewModel 不重定义 Equals，同类型的不同实例不能互相顶替。
internal sealed class ViewReferenceComparer<T> : IEqualityComparer<T>
    where T : class
{
    public static readonly ViewReferenceComparer<T> Instance = new();

    public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

    // 用 RuntimeHelpers 的 hash，避免 ViewModel 自己的 GetHashCode override 把两个实例算成同一个桶键。
    public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
}
