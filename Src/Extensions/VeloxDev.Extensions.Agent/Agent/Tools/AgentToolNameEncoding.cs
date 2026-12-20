using System;
using System.Globalization;
using System.Text;

namespace VeloxDev.AI.Tools;

/// <summary>Canonical tool-name construction and validation.</summary>
public static class AgentToolNameEncoding
{
    /// <summary>The reserved prefix for tools exported by MCP servers.</summary>
    public const string McpPrefix = "mcp__";

    /// <summary>The maximum canonical tool-name length.</summary>
    public const int MaxNameLength = 64;

    /// <summary>Whether a canonical name uses only the allowed characters and length.</summary>
    /// <param name="name">The name to inspect.</param>
    /// <returns><see langword="true"/> when the name is valid.</returns>
    public static bool IsValidCanonicalName(string? name)
    {
        if (name is null || name.Length == 0 || name.Length > MaxNameLength) return false;
        foreach (var ch in name)
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')
                || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_')
                continue;
            return false;
        }
        return true;
    }

    /// <summary>Builds the canonical name for a tool exported by an MCP server.</summary>
    /// <param name="serverName">The host-configured server name.</param>
    /// <param name="rawToolName">The tool's name as the server reports it.</param>
    /// <returns>A valid canonical name, hashed down when longer than the limit.</returns>
    public static string ForMcp(string serverName, string rawToolName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
            throw new ArgumentException("An MCP server name is required.", nameof(serverName));
        if (string.IsNullOrWhiteSpace(rawToolName))
            throw new ArgumentException("An MCP tool name is required.", nameof(rawToolName));

        var original = McpPrefix + EncodeSegment(serverName) + "__" + EncodeSegment(rawToolName);
        if (original.Length <= MaxNameLength) return original;

        var hash = Fnv1a64Hex(original);
        return original.Substring(0, MaxNameLength - 18) + "_h" + hash;
    }

    /// <summary>Encodes one name segment injectively into the allowed character set.</summary>
    /// <param name="segment">The raw segment.</param>
    /// <returns>The encoded segment.</returns>
    public static string EncodeSegment(string segment)
    {
        var builder = new StringBuilder(segment.Length);
        foreach (var b in Encoding.UTF8.GetBytes(segment))
        {
            if ((b >= (byte)'a' && b <= (byte)'z') || (b >= (byte)'A' && b <= (byte)'Z')
                || (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'-')
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append("_x").Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return builder.ToString();
    }

    private static string Fnv1a64Hex(string value)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset;
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            hash ^= b;
            hash *= prime;
        }
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }
}

