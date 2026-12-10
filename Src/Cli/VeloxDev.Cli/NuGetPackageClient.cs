using System.Globalization;
using System.Net;
using System.Text.Json;
using NuGet.Versioning;

namespace VeloxDev.Cli;

// 只读 NuGet V3：service index → flat container + registration。update 与 templates 共用。
internal sealed class NuGetPackageClient
{
    private readonly HttpClient _http;
    private readonly Dictionary<string, NuGetSource> _sources = new(StringComparer.Ordinal);

    public NuGetPackageClient(HttpClient http) => _http = http;

    public async Task<NuGetVersionSet> GetVersionsAsync(
        string source, string packageId, CancellationToken cancellationToken)
    {
        var resources = await GetSourceAsync(source, cancellationToken).ConfigureAwait(false);
        var versions = await ReadVersionsAsync(resources.Flat, packageId, source, cancellationToken)
            .ConfigureAwait(false);

        var warnings = new List<string>();
        Dictionary<string, (bool Listed, DateTimeOffset? Published)>? metadata = null;
        if (resources.Registration is not null)
        {
            try
            {
                metadata = await ReadRegistrationAsync(resources.Registration, packageId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException)
            {
                warnings.Add($"registration metadata unavailable for {packageId} ({ex.Message})");
            }
        }
        else
        {
            warnings.Add("the source exposes no registration resource; listed/published data is incomplete");
        }

        var result = new List<NuGetPackageVersion>();
        foreach (var raw in versions)
        {
            if (!NuGetVersion.TryParse(raw, out var parsed)) continue;
            var listed = metadata is null
                ? (bool?)true
                : metadata.TryGetValue(raw, out var meta) ? meta.Listed : false;
            var published = metadata is not null && metadata.TryGetValue(raw, out var publishedEntry)
                ? publishedEntry.Published
                : null;
            result.Add(new NuGetPackageVersion(raw, parsed, listed, published));
        }

        result.Sort((left, right) => VersionComparer.VersionRelease.Compare(right.Version, left.Version));
        if (result.Count == 0)
            throw new InvalidDataException($"the NuGet package {packageId} has no published versions at {source}");
        return new NuGetVersionSet(result, warnings);
    }

    private async Task<NuGetSource> GetSourceAsync(string source, CancellationToken cancellationToken)
    {
        if (_sources.TryGetValue(source, out var cached)) return cached;

        using var document = await GetJsonAsync(source, cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("resources", out var resources) ||
            resources.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"the NuGet source {source} has no resources array");
        }

        string? flat = null;
        string? registration = null;
        var registrationRank = -1;
        foreach (var resource in resources.EnumerateArray())
        {
            var id = resource.TryGetProperty("@id", out var idElement) ? idElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(id)) continue;

            foreach (var type in ReadTypes(resource))
            {
                if (type.StartsWith("PackageBaseAddress/3.0.0", StringComparison.Ordinal))
                    flat ??= id;
                var rank = type.StartsWith("RegistrationsBaseUrl/3.6.0", StringComparison.Ordinal) ? 3
                    : type.StartsWith("RegistrationsBaseUrl/3.4.0", StringComparison.Ordinal) ? 2
                    : type.StartsWith("RegistrationsBaseUrl/3.0.0", StringComparison.Ordinal) ? 1
                    : 0;
                if (rank > registrationRank)
                {
                    registrationRank = rank;
                    registration = id;
                }
            }
        }

        if (flat is null)
            throw new InvalidDataException($"the NuGet source {source} exposes no PackageBaseAddress resource");

        var resolved = new NuGetSource(flat, registration);
        _sources[source] = resolved;
        return resolved;
    }

    private static IEnumerable<string> ReadTypes(JsonElement resource)
    {
        if (!resource.TryGetProperty("@type", out var type)) yield break;
        if (type.ValueKind == JsonValueKind.String)
        {
            var value = type.GetString();
            if (!string.IsNullOrWhiteSpace(value)) yield return value;
        }
        else if (type.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in type.EnumerateArray())
            {
                var value = item.GetString();
                if (!string.IsNullOrWhiteSpace(value)) yield return value;
            }
        }
    }

    private async Task<List<string>> ReadVersionsAsync(
        string flatBase, string packageId, string source, CancellationToken cancellationToken)
    {
        var url = $"{flatBase.TrimEnd('/')}/{packageId.ToLowerInvariant()}/index.json";
        using var document = await GetJsonAsync(url, cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("versions", out var versions) ||
            versions.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"the NuGet package index at {url} has no versions array");
        }

        var result = new List<string>();
        foreach (var version in versions.EnumerateArray())
        {
            var value = version.GetString();
            if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
        }
        if (result.Count == 0)
            throw new InvalidDataException($"the NuGet package {packageId} has no published versions at {source}");
        return result;
    }

    private async Task<Dictionary<string, (bool Listed, DateTimeOffset? Published)>> ReadRegistrationAsync(
        string registrationBase, string packageId, CancellationToken cancellationToken)
    {
        var url = $"{registrationBase.TrimEnd('/')}/{packageId.ToLowerInvariant()}/index.json";
        using var document = await GetJsonAsync(url, cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("items", out var pages) ||
            pages.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"the NuGet registration index at {url} has no items array");
        }

        var result = new Dictionary<string, (bool Listed, DateTimeOffset? Published)>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in pages.EnumerateArray())
        {
            if (page.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                ReadRegistrationPage(items, result);
                continue;
            }

            // registration 的 page 可以懒加载；没有内联 items 时按 @id 取这一页。
            var pageUrl = page.TryGetProperty("@id", out var id) ? id.GetString() : null;
            if (string.IsNullOrWhiteSpace(pageUrl)) continue;
            using var pageDocument = await GetJsonAsync(pageUrl, cancellationToken).ConfigureAwait(false);
            if (pageDocument.RootElement.TryGetProperty("items", out var pageItems) &&
                pageItems.ValueKind == JsonValueKind.Array)
            {
                ReadRegistrationPage(pageItems, result);
            }
        }

        return result;
    }

    private static void ReadRegistrationPage(
        JsonElement items,
        Dictionary<string, (bool Listed, DateTimeOffset? Published)> result)
    {
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("catalogEntry", out var entry) || entry.ValueKind != JsonValueKind.Object)
                continue;

            var version = entry.TryGetProperty("version", out var versionElement) ? versionElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(version)) continue;

            var listed = !entry.TryGetProperty("listed", out var listedElement) ||
                listedElement.ValueKind != JsonValueKind.False;
            DateTimeOffset? published = null;
            if (entry.TryGetProperty("published", out var publishedElement) &&
                publishedElement.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(publishedElement.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var parsed) &&
                parsed.Year > 1900)
            {
                published = parsed;
            }

            result[version] = (listed, published);
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var detail = body.Trim();
            if (detail.Length > 300) detail = detail[..300];
            throw new HttpRequestException(
                $"HTTP {(int)response.StatusCode} for {url}{(detail.Length > 0 ? $": {detail}" : string.Empty)}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}

internal sealed record NuGetSource(string Flat, string? Registration);

internal sealed record NuGetPackageVersion(
    string Raw, NuGetVersion Version, bool? Listed, DateTimeOffset? Published)
{
    public bool IsPrerelease => Version.IsPrerelease;
}

internal sealed record NuGetVersionSet(
    IReadOnlyList<NuGetPackageVersion> Versions,
    IReadOnlyList<string> Warnings);
