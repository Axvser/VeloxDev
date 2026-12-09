#if !NET5_0_OR_GREATER
namespace System.Runtime.CompilerServices;

// record/init 在 netstandard2.0 上需要的编译期标记；BCL 从 .NET 5 起自带。
internal static class IsExternalInit
{
}
#endif
