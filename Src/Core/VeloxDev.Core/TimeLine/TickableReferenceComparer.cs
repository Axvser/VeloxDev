using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace VeloxDev.TimeLine;

// 强注册字典的引用相等比较器：哈希碰撞只影响桶，不会把两个不同实例当成同一条目。
internal sealed class TickableReferenceComparer : IEqualityComparer<ITickable>
{
    public static readonly TickableReferenceComparer Instance = new();

    private TickableReferenceComparer()
    {
    }

    public bool Equals(ITickable? x, ITickable? y) => ReferenceEquals(x, y);

    public int GetHashCode(ITickable obj) => RuntimeHelpers.GetHashCode(obj);
}
