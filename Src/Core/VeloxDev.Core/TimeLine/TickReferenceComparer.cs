using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace VeloxDev.TimeLine;

// 强注册字典的引用相等比较器：哈希碰撞只影响桶，不会把两个不同实例当成同一条目。
internal sealed class TickReferenceComparer : IEqualityComparer<ITick>
{
    public static readonly TickReferenceComparer Instance = new();

    private TickReferenceComparer()
    {
    }

    public bool Equals(ITick? x, ITick? y) => ReferenceEquals(x, y);

    public int GetHashCode(ITick obj) => RuntimeHelpers.GetHashCode(obj);
}
