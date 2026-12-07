using System.Security.Cryptography;

namespace VeloxDev.Cli.Tasks;

/// <summary>Allocates and validates task identifiers.</summary>
/// <remarks>
/// Identifiers are UUIDv7 values. The timestamp prefix makes directory listings roughly chronological; the
/// random tail keeps them globally unique without a coordinator. Uniqueness inside one workspace is guaranteed
/// by the caller's atomic directory creation, not by this generator.
/// </remarks>
public static class TaskId
{
    /// <summary>Creates a lowercase UUIDv7 identifier.</summary>
    public static string NewId()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);

        var milliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bytes[0] = (byte)(milliseconds >> 40);
        bytes[1] = (byte)(milliseconds >> 32);
        bytes[2] = (byte)(milliseconds >> 24);
        bytes[3] = (byte)(milliseconds >> 16);
        bytes[4] = (byte)(milliseconds >> 8);
        bytes[5] = (byte)milliseconds;

        // RFC 9562: version 7 in the high nibble, RFC 4122 variant in the top two bits.
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x70);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        return Format(bytes);
    }

    /// <summary>Whether <paramref name="value"/> is a path-safe UUID string.</summary>
    public static bool IsValid(string? value)
        => value is { Length: 36 }
           && Guid.TryParseExact(value, "D", out _)
           && string.Equals(value, value.ToLowerInvariant(), StringComparison.Ordinal)
           && IsPathSegment(value);

    /// <summary>Normalizes an identifier to the lowercase form used on disk, rejecting anything else.</summary>
    /// <exception cref="ArgumentException">The value is not a valid task identifier.</exception>
    public static string Normalize(string? value)
    {
        if (value is null)
            throw new ArgumentException("A task id is required.", nameof(value));

        var normalized = value.Trim().ToLowerInvariant();
        if (!IsValid(normalized))
            throw new ArgumentException($"'{value}' is not a valid task id.", nameof(value));
        return normalized;
    }

    private static bool IsPathSegment(string value)
    {
        foreach (var c in value)
        {
            // UUID text is hex and hyphen only; a separator or a wildcard would let the id address another path.
            if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f' or '-'))
                return false;
        }

        return true;
    }

    private static string Format(ReadOnlySpan<byte> bytes)
    {
        Span<char> chars = stackalloc char[36];
        const string hex = "0123456789abcdef";
        var target = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (i is 4 or 6 or 8 or 10) chars[target++] = '-';
            chars[target++] = hex[bytes[i] >> 4];
            chars[target++] = hex[bytes[i] & 0x0F];
        }

        return new string(chars);
    }
}
