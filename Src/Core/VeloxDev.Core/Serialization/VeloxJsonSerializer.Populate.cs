using System;
using System.Threading;

namespace VeloxDev.Serialization;

public static partial class VeloxJsonSerializer
{
    /// <summary>
    /// Reads a document into an instance that already exists, instead of creating a new one.
    /// </summary>
    /// <param name="target">The instance to fill. Its runtime type selects the generated reader.</param>
    /// <param name="json">The document.</param>
    /// <param name="declaredType">
    /// The type the document was written as. Pass the target's runtime type when the document was written with no
    /// declaring member (a snapshot component fragment); the reader then fills <paramref name="target"/> in place.
    /// </param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// This is the existing-instance path the generated readers already implement — the archive format fills a
    /// member's current object rather than replacing it. No reflection is involved: the reader is the one
    /// <see cref="VeloxJsonRegistry"/> registered for <paramref name="declaredType"/>.
    /// </remarks>
    public static void Populate(object target, string json, Type declaredType)
    {
        if (target is null) throw new ArgumentNullException(nameof(target));
        if (json is null) throw new ArgumentNullException(nameof(json));
        if (declaredType is null) throw new ArgumentNullException(nameof(declaredType));

        var reader = new VeloxJsonReader(json);
        var read = ReadValue(reader, declaredType, target);
        if (!ReferenceEquals(read, target) && read is not null)
        {
            throw new InvalidOperationException(
                $"The document was read as '{read.GetType().FullName}' rather than filling the existing " +
                $"'{target.GetType().FullName}'; the fragment and the target disagree.");
        }

        if (!reader.AtEnd)
        {
            throw new InvalidOperationException("The document has trailing content after the populated value.");
        }
    }
}
