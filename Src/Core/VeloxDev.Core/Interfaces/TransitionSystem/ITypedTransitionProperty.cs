namespace VeloxDev.TransitionSystem
{
    /// <summary>
    /// The optional typed companion of <see cref="ITransitionProperty"/>: a setter that takes the value by value, so a
    /// sampler holding a struct local never turns it into a heap allocation on the way into the property.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Implementing this interface is optional. A property that implements only <see cref="ITransitionProperty"/>
    /// keeps working exactly as before — <see cref="ITransitionProperty.SetValue(object, object?)"/> boxes and
    /// writes — and a sampler that asks for a typed setter gets <see langword="null"/> and falls back to it.
    /// </para>
    /// <para>
    /// The delegates are compiled once and cached per property and per value type; a sampler should hold the one it
    /// obtained for the whole animation rather than ask again on every frame.
    /// </para>
    /// </remarks>
    /// <seealso cref="TypedTransitionPropertyExtensions"/>
    public interface ITypedTransitionProperty
    {
        /// <summary>
        /// Returns a setter specialised to <typeparamref name="T"/>, or <see langword="null"/> when the path's value
        /// type is not <typeparamref name="T"/> or the path cannot be written.
        /// </summary>
        /// <remarks>
        /// The returned delegate takes the value as <typeparamref name="T"/> and assigns it directly: no boxing, no
        /// reflection, no per-call allocation. It reports the same outcome as <see
        /// cref="ITransitionProperty.SetValue(object, object?)"/> — <see langword="false"/> when the target does not
        /// match the path.
        /// </remarks>
        /// <typeparam name="T">The value type the sampler computes with.</typeparam>
        Func<object, T, bool>? GetTypedSetter<T>();
    }

    /// <summary>Convenience access for the typed path, usable from a property known only as <see cref="ITransitionProperty"/>.</summary>
    public static class TypedTransitionPropertyExtensions
    {
        /// <summary>
        /// Returns the typed setter when the property implements <see cref="ITypedTransitionProperty"/> and its value
        /// type is <typeparamref name="T"/>; otherwise <see langword="null"/>.
        /// </summary>
        /// <typeparam name="T">The value type the sampler computes with.</typeparam>
        public static Func<object, T, bool>? FindTypedSetter<T>(this ITransitionProperty property)
            => property is ITypedTransitionProperty typed ? typed.GetTypedSetter<T>() : null;

        /// <summary>
        /// Writes <paramref name="value"/> through the typed path when the property supports it, and through
        /// <see cref="ITransitionProperty.SetValue(object, object?)"/> otherwise.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <paramref name="working"/> is the sampler's per-animation scratch slot: the first call stores the setter
        /// there, so the following frames only re-test one reference instead of re-resolving the delegate.
        /// </para>
        /// <para>
        /// The fallback is the same call the samplers made before this path existed, so a property that does not
        /// implement <see cref="ITypedTransitionProperty"/> keeps its exact behaviour.
        /// </para>
        /// </remarks>
        /// <typeparam name="T">The value type the sampler computes with.</typeparam>
        public static void WriteTyped<T>(
            this ITransitionProperty property, ref object? working, object target, T value)
        {
            if (working is Func<object, T, bool> setter)
            {
                setter(target, value);
                return;
            }

            if (property is ITypedTransitionProperty typed && typed.GetTypedSetter<T>() is { } found)
            {
                working = found;
                found(target, value);
                return;
            }

            property.SetValue(target, value);
        }
    }
}
