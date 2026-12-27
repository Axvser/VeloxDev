using System.Collections.Generic;
using System.Runtime.CompilerServices;
namespace VeloxDev.TimeLine;

internal sealed class ObjectPool<T>(int maxSize) where T : class, new()
{
    private readonly Stack<T> _pool = new(maxSize);
    private readonly object _gate = new();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T Get()
    {
        lock (_gate)
        {
            if (_pool.Count > 0) return _pool.Pop();
        }
        return new T();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Return(T item)
    {
        lock (_gate)
        {
            if (_pool.Count < maxSize) _pool.Push(item);
        }
    }
}
