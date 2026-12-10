using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VeloxDev.Cli;

// 只做 GitHub 读取；manifest、计划与落盘在 SkillsInstaller。
internal sealed class GitHubSkillsClient
{
    private const string Api = "https://api.github.com";
    private const string Raw = "https://raw.githubusercontent.com";
    private const string Codeload = "https://codeload.github.com";
    private const string UserAgent = "veloxdev-skills-fetcher/1";
    private const int MaxAttempts = 4;

    private static readonly int[] TransientStatus = [408, 425, 429, 500, 502, 503, 504];

    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;
    private readonly string? _token;

    public GitHubSkillsClient(HttpClient http, string? token, double timeoutSeconds)
    {
        _http = http;
        _token = string.IsNullOrWhiteSpace(token) ? null : token;
        _timeout = TimeSpan.FromSeconds(timeoutSeconds);
    }

    public string? Token => _token;

    public async Task<(string Ref, bool Private, string? Warning)> ResolveRefAsync(
        string repo, string? requested, CancellationToken cancellationToken)
    {
        string? defaultBranch = null;
        var isPrivate = false;
        string? warning = null;
        try
        {
            using var metadata = await GetJsonAsync($"{Api}/repos/{repo}", auth: true, cancellationToken)
                .ConfigureAwait(false);
            if (metadata.RootElement.TryGetProperty("default_branch", out var branch) &&
                branch.ValueKind == JsonValueKind.String)
            {
                defaultBranch = branch.GetString();
            }
            if (metadata.RootElement.TryGetProperty("private", out var privateFlag))
                isPrivate = privateFlag.ValueKind == JsonValueKind.True;
        }
        catch (SkillsException ex)
        {
            warning = $"repository metadata unavailable ({ex.Message})";
        }

        var reference = string.IsNullOrWhiteSpace(requested)
            ? string.IsNullOrWhiteSpace(defaultBranch) ? "master" : defaultBranch
            : requested;
        return (reference, isPrivate, warning);
    }

    public async Task<(List<string> Paths, string? TreeSha)> ListTreeAsync(
        string repo, string reference, string subdir, CancellationToken cancellationToken)
    {
        var url = $"{Api}/repos/{repo}/git/trees/{EscapeRef(reference)}?recursive=1";
        using var document = await GetJsonAsync(url, auth: true, cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (!root.TryGetProperty("tree", out var tree) || tree.ValueKind != JsonValueKind.Array)
            throw new SkillsException("parse", "tree listing has no tree array");
        if (root.TryGetProperty("truncated", out var truncated) && truncated.ValueKind == JsonValueKind.True)
            throw new SkillsException("tree", "GitHub returned a truncated tree listing");

        var prefix = subdir + "/";
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in tree.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            if (!entry.TryGetProperty("type", out var type) || type.GetString() != "blob") continue;
            if (entry.TryGetProperty("mode", out var mode) && mode.GetString() == "120000") continue;
            var path = entry.TryGetProperty("path", out var pathElement) ? pathElement.GetString() : null;
            if (path is null || !path.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var relative = ValidateRel(path[prefix.Length..]);
            if (seen.Add(relative)) paths.Add(relative);
        }

        if (paths.Count == 0)
            throw new SkillsException("validation", $"no files found under '{subdir}' in {repo}@{reference}");
        var treeSha = root.TryGetProperty("sha", out var sha) ? sha.GetString() : null;
        return (paths, treeSha);
    }

    public async Task<Dictionary<string, byte[]>> DownloadFilesAsync(
        string repo, string reference, string subdir, IReadOnlyList<string> paths, bool isPrivate,
        CancellationToken cancellationToken)
    {
        var rawPrefix = $"{Raw}/{repo}/{EscapeRef(reference)}/";
        var results = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var gate = new SemaphoreSlim(8);
        var tasks = paths.Select(async relative =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var remotePath = $"{subdir}/{relative}";
                byte[] data;
                if (isPrivate)
                {
                    data = await DownloadContentsAsync(repo, reference, remotePath, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    try
                    {
                        data = await GetAsync(rawPrefix + EscapePath(remotePath), auth: false, accept: "*/*",
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (SkillsException ex) when (ex.Status == 404 && _token is not null)
                    {
                        // 私有仓库读不到 raw；有 token 时改走 contents API。
                        data = await DownloadContentsAsync(repo, reference, remotePath, cancellationToken)
                            .ConfigureAwait(false);
                    }
                }

                lock (results) results[relative] = data;
            }
            catch (SkillsException ex)
            {
                var hint = ex.Status == 404 && _token is null
                    ? " (private repositories need GITHUB_TOKEN)"
                    : string.Empty;
                throw new SkillsException(ex.Kind, $"cannot download '{relative}': {ex.Message}{hint}", ex.Status);
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return paths.ToDictionary(path => path, path => results[path], StringComparer.Ordinal);
    }

    public async Task<(Dictionary<string, byte[]> Files, string? Commit)> FetchViaTarballAsync(
        string repo, string reference, string subdir, CancellationToken cancellationToken)
    {
        var urls = new List<string> { $"{Codeload}/{repo}/tar.gz/{EscapeRef(reference)}" };
        if (_token is not null)
            urls.Add($"{Api}/repos/{repo}/tarball/{EscapeRef(reference)}");

        var errors = new List<string>();
        foreach (var url in urls)
        {
            var temp = Path.Combine(Path.GetTempPath(), $"veloxdev-skills-{Guid.NewGuid():N}.tar.gz");
            try
            {
                await DownloadToFileAsync(url, temp, cancellationToken).ConfigureAwait(false);
                return ExtractSkills(temp, subdir);
            }
            catch (SkillsException ex)
            {
                errors.Add(ex.Message);
                if (ex.Kind == "validation") throw;
            }
            finally
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        throw new SkillsException("network", "tarball fallback failed: " + string.Join(" | ", errors));
    }

    public async Task<string?> ResolveCommitAsync(string repo, string reference, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await GetJsonAsync(
                $"{Api}/repos/{repo}/commits/{EscapeRef(reference)}", auth: true, cancellationToken)
                .ConfigureAwait(false);
            return document.RootElement.TryGetProperty("sha", out var sha) ? sha.GetString() : null;
        }
        catch (SkillsException)
        {
            return null;
        }
    }

    internal static (Dictionary<string, byte[]> Files, string? Commit) ExtractSkills(string archivePath, string subdir)
    {
        var wanted = subdir.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string? commit = null;

        try
        {
            using var file = File.OpenRead(archivePath);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new TarReader(gzip);
            TarEntry? entry;
            while ((entry = reader.GetNextEntry()) is not null)
            {
                if (entry.EntryType is not TarEntryType.RegularFile and not TarEntryType.V7RegularFile)
                    continue;

                var name = entry.Name.Replace('\\', '/');
                if (name.StartsWith('/') || IsDriveQualified(name))
                    throw new SkillsException("parse", $"archive contains an absolute path: '{entry.Name}'");
                var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries)
                    .Where(part => part != ".").ToArray();
                if (parts.Any(part => part == ".."))
                    throw new SkillsException("parse", $"archive contains a parent path: '{entry.Name}'");
                if (parts.Length < 2) continue;

                // GitHub archive 顶层是 owner-repo-sha/，先丢掉。
                var rest = parts[1..];
                if (rest.Length < wanted.Length ||
                    !rest.Take(wanted.Length).SequenceEqual(wanted, StringComparer.Ordinal))
                {
                    continue;
                }

                var relativeParts = rest[wanted.Length..];
                if (relativeParts.Length == 0) continue;
                var relative = ValidateRel(string.Join('/', relativeParts));
                using var stream = entry.DataStream;
                if (stream is null) continue;
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                var data = memory.ToArray();
                if (files.TryGetValue(relative, out var existing) && !existing.AsSpan().SequenceEqual(data))
                    throw new SkillsException("parse", $"archive has conflicting copies of '{relative}'");
                files[relative] = data;
                commit ??= CommitFromRoot(parts[0]);
            }
        }
        catch (SkillsException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or EndOfStreamException or FormatException)
        {
            throw new SkillsException("parse", $"cannot read repository tarball: {ex.Message}");
        }

        if (files.Count == 0)
            throw new SkillsException("validation", $"tarball contains no files under '{subdir}'");
        return (files, commit);
    }

    private async Task<byte[]> DownloadContentsAsync(
        string repo, string reference, string remotePath, CancellationToken cancellationToken)
    {
        if (_token is null)
            throw new SkillsException("auth", $"{repo} is private or not readable; set GITHUB_TOKEN", 404);
        var url = $"{Api}/repos/{repo}/contents/{EscapePath(remotePath)}?ref={EscapeRef(reference)}";
        return await GetAsync(url, auth: true, accept: "application/vnd.github.raw", cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<JsonDocument> GetJsonAsync(string url, bool auth, CancellationToken cancellationToken)
    {
        var data = await GetAsync(url, auth, "application/vnd.github+json", cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonDocument.Parse(data);
        }
        catch (JsonException ex)
        {
            throw new SkillsException("parse", $"cannot parse {url}: {ex.Message}");
        }
    }

    private async Task<byte[]> GetAsync(
        string url, bool auth, string accept, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            using var request = CreateRequest(url, auth, accept);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_timeout);
                using var response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

                var retryAfter = RetryAfter(response);
                var transient = TransientStatus.Contains((int)response.StatusCode) ||
                    (response.StatusCode == HttpStatusCode.Forbidden && retryAfter is not null);
                if (transient && attempt + 1 < MaxAttempts)
                {
                    await DelayAsync(attempt, retryAfter, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw HttpError(url, response, body);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (attempt + 1 < MaxAttempts)
                {
                    await DelayAsync(attempt, null, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                throw new SkillsException("network", $"cannot reach {url}: timed out");
            }
            catch (HttpRequestException ex)
            {
                if (attempt + 1 < MaxAttempts)
                {
                    await DelayAsync(attempt, null, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                throw new SkillsException("network", $"cannot reach {url}: {ex.Message}");
            }
        }

        throw new SkillsException("network", $"cannot reach {url}");
    }

    private async Task DownloadToFileAsync(string url, string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            using var request = CreateRequest(url, auth: true, accept: "application/x-gzip");
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(_timeout.TotalSeconds * 4, 60)));
                using var response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    await using var source = await response.Content.ReadAsStreamAsync(cancellationToken)
                        .ConfigureAwait(false);
                    await using var target = File.Create(path);
                    await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                    return;
                }

                var retryAfter = RetryAfter(response);
                var transient = TransientStatus.Contains((int)response.StatusCode) ||
                    (response.StatusCode == HttpStatusCode.Forbidden && retryAfter is not null);
                if (transient && attempt + 1 < MaxAttempts)
                {
                    await DelayAsync(attempt, retryAfter, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw HttpError(url, response, body);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (attempt + 1 < MaxAttempts)
                {
                    await DelayAsync(attempt, null, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                throw new SkillsException("network", $"cannot download {url}: timed out");
            }
            catch (HttpRequestException ex)
            {
                if (attempt + 1 < MaxAttempts)
                {
                    await DelayAsync(attempt, null, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                throw new SkillsException("network", $"cannot download {url}: {ex.Message}");
            }
        }

        throw new SkillsException("network", $"cannot download {url}");
    }

    private HttpRequestMessage CreateRequest(string url, bool auth, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        if (auth && _token is not null)
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {_token}");
        return request;
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta)
            return TimeSpan.FromSeconds(Math.Min(delta.TotalSeconds, 10));
        if (response.Headers.RetryAfter?.Date is { } date)
            return TimeSpan.FromSeconds(Math.Clamp((date - DateTimeOffset.UtcNow).TotalSeconds, 0, 10));
        return null;
    }

    private static Task DelayAsync(int attempt, TimeSpan? retryAfter, CancellationToken cancellationToken)
    {
        var seconds = retryAfter?.TotalSeconds ?? Math.Min(0.5 * Math.Pow(2, attempt), 4);
        return Task.Delay(TimeSpan.FromSeconds(Math.Min(seconds, 10)), cancellationToken);
    }

    private static SkillsException HttpError(string url, HttpResponseMessage response, string body)
    {
        var detail = body.Trim();
        if (detail.Length > 300) detail = detail[..300];
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.String)
            {
                detail = message.GetString() ?? detail;
            }
        }
        catch (JsonException)
        {
            // 非 JSON 错误体保留截断后的原文。
        }

        var text = $"HTTP {(int)response.StatusCode} for {url}";
        if (!string.IsNullOrWhiteSpace(detail)) text += $": {detail}";
        if (response.StatusCode == HttpStatusCode.Forbidden &&
            response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) &&
            remaining.FirstOrDefault() == "0")
        {
            text += " (GitHub API rate limit exceeded; set GITHUB_TOKEN to raise it)";
        }

        return new SkillsException("http", text, (int)response.StatusCode);
    }

    internal static string ValidateRel(string relative)
    {
        if (string.IsNullOrEmpty(relative) || relative.Contains('\0'))
            throw new SkillsException("validation", $"invalid remote path: '{relative}'");
        if (relative.StartsWith('/') || relative.StartsWith('\\') || IsDriveQualified(relative))
            throw new SkillsException("validation", $"absolute remote path: '{relative}'");

        var parts = relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part != ".").ToArray();
        if (parts.Length == 0 || parts.Any(part => part == ".."))
            throw new SkillsException("validation", $"unsafe remote path: '{relative}'");
        return string.Join('/', parts);
    }

    internal static string NormalizeSubdir(string value)
    {
        var text = value.Replace('\\', '/').Trim().Trim('/');
        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => part != ".").ToArray();
        if (parts.Length == 0 || parts.Any(part => part == ".."))
            throw new SkillsException("usage", "--subdir must name a directory inside the repository");
        if (text.StartsWith('/') || IsDriveQualified(text))
            throw new SkillsException("usage", "--subdir must be a relative path");
        return string.Join('/', parts);
    }

    private static bool IsDriveQualified(string value)
        => value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':';

    private static string EscapeRef(string reference)
        => string.Join('/', reference.Split('/').Select(Uri.EscapeDataString));

    private static string EscapePath(string path)
        => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private static string? CommitFromRoot(string root)
    {
        var suffix = root[(root.LastIndexOf('-') + 1)..];
        return suffix.Length is >= 7 and <= 40 && Regex.IsMatch(suffix, "^[0-9a-f]+$")
            ? suffix
            : null;
    }
}

internal sealed class SkillsException(string kind, string message, int? status = null) : Exception(message)
{
    public string Kind { get; } = kind;

    public int? Status { get; } = status;
}
