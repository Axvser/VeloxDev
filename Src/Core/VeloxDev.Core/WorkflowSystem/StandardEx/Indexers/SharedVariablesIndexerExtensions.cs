using System;
using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>
/// Indexer sugar over <see cref="ISharedVariables"/> for callers that need a value rather than a
/// <see langword="bool"/> + <c>out</c> pair.
/// </summary>
/// <remarks>
/// <para>
/// The getter delegates to <see cref="ISharedVariables.TryGet"/> and throws when the key is absent; the setter
/// delegates to <see cref="ISharedVariables.Set"/>. The interface keeps its no-throw read contract, and
/// <see cref="ISharedVariables.Set"/> still ignores an empty key.
/// </para>
/// </remarks>
public static class SharedVariablesIndexerExtensions
{
    extension(ISharedVariables variables)
    {
        /// <summary>Reads the shared variable stored under <paramref name="key"/>.</summary>
        /// <param name="key">The shared-variable key.</param>
        /// <returns>The stored value; <see langword="null"/> is a valid value.</returns>
        /// <exception cref="KeyNotFoundException">No variable is stored under <paramref name="key"/>.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="variables"/> is <see langword="null"/>.</exception>
        public object? this[string key]
        {
            get
            {
                if (variables is null)
                    throw new ArgumentNullException(nameof(variables));

                if (!variables.TryGet(key, out var value))
                    throw new KeyNotFoundException($"The shared variables hold no value for key '{key}'.");

                return value;
            }
            set
            {
                if (variables is null)
                    throw new ArgumentNullException(nameof(variables));

                variables.Set(key, value);
            }
        }
    }
}
