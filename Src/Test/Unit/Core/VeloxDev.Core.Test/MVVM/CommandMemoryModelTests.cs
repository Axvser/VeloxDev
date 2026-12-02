using System.Reflection;
using System.Runtime.CompilerServices;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>
/// <see cref="CommandPipeline{TParam,TResult}.CanExecuteCore"/> reads the lock flag outside the state lock. On x64
/// the stale value is virtually impossible to observe, so the compiler-level guarantee is pinned directly.
/// </summary>
[TestClass]
public class CommandMemoryModelTests
{
    /// <summary>
    /// The flag behind <c>CanExecute</c> must publish its writes: <c>Lock()</c>/<c>Unlock()</c> run on one thread and
    /// <c>CanExecute</c> is typically read on another, without the state lock to pair the two.
    /// </summary>
    [TestMethod]
    public void ForceLockFlag_IsVolatile()
    {
        var field = typeof(CommandPipeline<object?, object?>)
            .GetField("_isForceLocked", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.IsNotNull(field, "_isForceLocked moved; update this guard");
        var modifiers = field!.GetRequiredCustomModifiers();
        Assert.IsTrue(
            modifiers.Contains(typeof(IsVolatile)),
            "CanExecuteCore reads _isForceLocked without _stateLock; the field must be volatile so Lock()/Unlock() has a release/acquire pairing with that read.");
    }
}
