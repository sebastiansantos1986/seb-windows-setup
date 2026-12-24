// =============================================================
// Windows Setup Assistant v2 — Azure Blob Package Discovery
// Creator: Sebastian Santos
//
// Improvements over v1:
//   - Shared static HttpClient (no per-app socket exhaustion)
//   - Azure Blob NextMarker pagination (>5,000 blobs supported)
//   - 3-attempt exponential backoff on transient HTTP/network failures
//   - Pre-flight container reachability & optional remote apps.yaml fetch
// =============================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using WindowsSetupAssistant.Models;

namespace WindowsSetupAssistant.Services
{
    public sealed class BlobDiscoveryService
    {
        private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
        private readonly string _containerUrl;

        public BlobDiscoveryService(string containerUrl)
        {
            _containerUrl = containerUrl ?? "";
        }

        public async Task<(bool Reachable, long LatencyMs, string Detail)> CheckConnectivityAsync(CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(_containerUrl))
                return (false, 0, "blobContainerUrl is not configured");

            var sw = Stopwatch.StartNew();
            try
            {
                var baseUri = new Uri(_containerUrl);
                string sas = baseUri.Query.TrimStart('?');
                string probeUrl = $"{baseUri.Scheme}://{baseUri.Host}{baseUri.AbsolutePath}?restype=container&comp=list&maxresults=1&{sas}";

                using var response = await SendWithRetryAsync(() => SharedHttp.GetAsync(probeUrl, ct), ct: ct);
                sw.Stop();

                if (response.IsSuccessStatusCode)
                    return (true, sw.ElapsedMilliseconds, $"{baseUri.Host} · {sw.ElapsedMilliseconds} ms");

                if (response.StatusCode == HttpStatusCode.Forbidden)
                    return (false, sw.ElapsedMilliseconds, "HTTP 403 — SAS token expired or invalid");

                return (false, sw.ElapsedMilliseconds, $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");
            }
            catch (Exception ex)
            {
                sw.Stop();
                return (false, sw.ElapsedMilliseconds, ex.Message);
            }
        }

        public async Task<string?> TryDownloadTextAsync(string relativeBlobPath, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(_containerUrl) || string.IsNullOrWhiteSpace(relativeBlobPath))
                return null;

            try
            {
                string url = BuildBlobUrl(relativeBlobPath);
                using var response = await SendWithRetryAsync(() => SharedHttp.GetAsync(url, ct), ct: ct);
                if (!response.IsSuccessStatusCode) return null;
                return await response.Content.ReadAsStringAsync(ct);
            }
            catch
            {
                return null;
            }
        }

        public async Task<ResolvedBlobPaths?> ResolveAsync(
            DeploymentItem entry,
            string architecture,
            Action<string> log,
            CancellationToken ct = default)
        {
            bool isArm64 = architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase);
            string folder = isArm64 && !string.IsNullOrWhiteSpace(entry.BlobFolderArm64)
                ? entry.BlobFolderArm64
                : entry.BlobFolder;

            if (!string.IsNullOrWhiteSpace(folder))
            {
                if (entry.VersionDiscovery)
                {
                    ResolvedBlobPaths? versioned = await ResolveVersionedReleaseAsync(entry, folder, architecture, log, ct);
                    if (versioned != null) return versioned;
                    log("       INFO [Version discovery] No ready versioned release; falling back to flat folder");
                }

                return await ResolveFlatFolderAsync(entry, folder, architecture, log, ct);
            }

            string fixedPath = isArm64 && !string.IsNullOrWhiteSpace(entry.BlobPathArm64)
                ? entry.BlobPathArm64
                : entry.BlobPath;

            if (!string.IsNullOrWhiteSpace(fixedPath))
            {
                var companions = isArm64 && entry.BlobCompanionFilesArm64?.Count > 0
                    ? entry.BlobCompanionFilesArm64
                    : entry.BlobCompanionFiles;
                log($"       INFO [Fixed path] Using: {fixedPath}");
                return new ResolvedBlobPaths
                {
                    MainFilePath = fixedPath,
                    CompanionFilePaths = companions ?? new List<string>()
                };
            }

            log($"       WARN No blob path or folder configured for {entry.Name}");
            return null;
        }

        private async Task<ResolvedBlobPaths?> ResolveVersionedReleaseAsync(
            DeploymentItem entry,
            string productFolder,
            string architecture,
            Action<string> log,
            CancellationToken ct)
        {
            log($"       INFO [Version discovery] Scanning product root: {productFolder}");
            List<string>? files = await ListBlobFilesAsync(productFolder, recursive: true, log, ct);
            if (files == null || files.Count == 0)
            {
                log("       WARN [Version discovery] Product root is empty");
                return null;
            }

            string prefix = productFolder.TrimEnd('/') + "/";
            string manifestName = string.IsNullOrWhiteSpace(entry.ReleaseManifest)
                ? "_oobe-release.json"
                : entry.ReleaseManifest;
            string markerName = string.IsNullOrWhiteSpace(entry.ReleaseMarker)
                ? ".release-ready"
                : entry.ReleaseMarker;

            var releases = files
                .Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(path => new { FullPath = path, Relative = path[prefix.Length..] })
                .Where(x => x.Relative.Contains('/'))
                .GroupBy(x => x.Relative.Split('/')[0], StringComparer.OrdinalIgnoreCase)
                .Select(group => new
                {
                    FolderName = group.Key,
                    Version = ParseVersion(group.Key),
                    Files = group.Select(x => x.FullPath).ToList()
                })
                .Where(release => release.Version != null)
                .Where(release => release.Files.Any(path =>
                    Path.GetFileName(path).Equals(manifestName, StringComparison.OrdinalIgnoreCase)))
                .Where(release => release.Files.Any(path =>
                    Path.GetFileName(path).Equals(markerName, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(release => release.Version)
                .ToList();

            if (releases.Count == 0)
            {
                log($"       WARN [Version discovery] No complete semantic-version release has both {manifestName} and {markerName}");
                return null;
            }

            foreach (var release in releases)
            {
                string releaseRoot = $"{prefix}{release.FolderName}";
                string manifestPath = $"{releaseRoot}/{manifestName}";
                try
                {
                    using var resp = await SendWithRetryAsync(() => SharedHttp.GetAsync(BuildBlobUrl(manifestPath), ct), ct: ct);
                    resp.EnsureSuccessStatusCode();
                    string manifestJson = await resp.Content.ReadAsStringAsync(ct);

                    var manifest = JsonSerializer.Deserialize<OobeReleaseManifest>(manifestJson,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    if (manifest == null || string.IsNullOrWhiteSpace(manifest.Installer))
                    {
                        log($"       WARN [Version discovery] {release.FolderName}: invalid manifest");
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(manifest.Architecture)
                        && !manifest.Architecture.Equals(architecture, StringComparison.OrdinalIgnoreCase))
                    {
                        log($"       WARN [Version discovery] {release.FolderName}: manifest architecture does not match {architecture}");
                        continue;
                    }

                    string installerPath = $"{releaseRoot}/{manifest.Installer.TrimStart('/')}";
                    if (!release.Files.Contains(installerPath, StringComparer.Ordinal))
                    {
                        log($"       WARN [Version discovery] {release.FolderName}: installer listed by manifest is missing");
                        continue;
                    }

                    var companions = (manifest.CompanionFiles ?? new List<string>())
                        .Select(path => $"{releaseRoot}/{path.TrimStart('/')}")
                        .ToList();
                    var missing = companions.Where(path => !release.Files.Contains(path, StringComparer.Ordinal)).ToList();
                    if (missing.Count > 0)
                    {
                        log($"       WARN [Version discovery] {release.FolderName}: {missing.Count} companion file(s) are missing");
                        continue;
                    }

                    log($"       INFO [Version discovery] Selected {entry.Name} {release.FolderName} for {architecture.ToUpperInvariant()}");
                    return new ResolvedBlobPaths
                    {
                        MainFilePath = installerPath,
                        CompanionFilePaths = companions,
                        DiscoveredFolder = releaseRoot,
                        Version = release.FolderName,
                        SilentArgs = manifest.SilentArgs ?? "",
                        ExpectedSha256 = manifest.Sha256 ?? ""
                    };
                }
                catch (Exception ex)
                {
                    log($"       WARN [Version discovery] {release.FolderName}: manifest could not be used: {ex.Message}");
                }
            }

            log("       WARN [Version discovery] No valid complete release could be selected");
            return null;
        }

        private async Task<ResolvedBlobPaths?> ResolveFlatFolderAsync(
            DeploymentItem entry,
            string folder,
            string architecture,
            Action<string> log,
            CancellationToken ct)
        {
            log($"       INFO [Discovery] Scanning blob folder: {folder}");
            List<string>? files = await ListBlobFilesAsync(folder, recursive: false, log, ct);
            if (files == null || files.Count == 0)
            {
                log($"       WARN [Discovery] No files found in folder: {folder}");
                return null;
            }

            bool isArm64 = architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase);
            string exactName = isArm64 && !string.IsNullOrWhiteSpace(entry.BlobMainFileArm64)
                ? entry.BlobMainFileArm64 : entry.BlobMainFile;
            string installerPattern = isArm64 && !string.IsNullOrWhiteSpace(entry.BlobMainPatternArm64)
                ? entry.BlobMainPatternArm64 : entry.BlobMainPattern;
            string? mainFile = ResolveMainFile(files, exactName, installerPattern, log);
            if (mainFile == null) return null;

            var companions = new List<string>();
            foreach (string pattern in entry.BlobCompanionPatterns)
            {
                companions.AddRange(files.Where(file =>
                    !file.Equals(mainFile, StringComparison.OrdinalIgnoreCase)
                    && MatchesPattern(Path.GetFileName(file), pattern)));
            }

            return new ResolvedBlobPaths
            {
                MainFilePath = mainFile,
                CompanionFilePaths = companions.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                DiscoveredFolder = folder
            };
        }

        private async Task<List<string>?> ListBlobFilesAsync(string folder, bool recursive, Action<string> log, CancellationToken ct)
        {
            try
            {
                var baseUri = new Uri(_containerUrl);
                string prefix = Uri.EscapeDataString(folder.TrimEnd('/') + "/");
                string delimiter = recursive ? "" : "&delimiter=%2F";
                string sas = baseUri.Query.TrimStart('?');

                var results = new List<string>();
                string? marker = null;

                do
                {
                    string markerParam = string.IsNullOrWhiteSpace(marker)
                        ? ""
                        : $"&marker={Uri.EscapeDataString(marker)}";
                    string listUrl = $"{baseUri.Scheme}://{baseUri.Host}{baseUri.AbsolutePath}" +
                        $"?restype=container&comp=list&prefix={prefix}{delimiter}{markerParam}&{sas}";

                    using HttpResponseMessage response = await SendWithRetryAsync(() => SharedHttp.GetAsync(listUrl, ct), log, ct);
                    if (!response.IsSuccessStatusCode)
                    {
                        log($"       WARN [Discovery] Blob list failed: {response.StatusCode}");
                        return null;
                    }

                    string xml = await response.Content.ReadAsStringAsync(ct);
                    XDocument doc = XDocument.Parse(xml);
                    XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;

                    results.AddRange(doc.Descendants(ns + "Blob")
                        .Select(blob => blob.Element(ns + "Name")?.Value)
                        .Where(name => !string.IsNullOrWhiteSpace(name))
                        .Select(name => name!)
                        .Where(name => !Path.GetFileName(name).Equals(".keep", StringComparison.OrdinalIgnoreCase)));

                    marker = doc.Root?.Element(ns + "NextMarker")?.Value;
                }
                while (!string.IsNullOrWhiteSpace(marker));

                return results;
            }
            catch (Exception ex)
            {
                log($"       WARN [Discovery] Error listing blobs: {ex.Message}");
                return null;
            }
        }

        public string BuildBlobUrl(string blobPath)
        {
            var baseUri = new Uri(_containerUrl);
            string encodedPath = string.Join("/", blobPath.Replace("\\", "/")
                .TrimStart('/').Split('/').Select(Uri.EscapeDataString));
            string baseUrl = $"{baseUri.Scheme}://{baseUri.Host}{baseUri.AbsolutePath.TrimEnd('/')}";
            return $"{baseUrl}/{encodedPath}{baseUri.Query}";
        }

        private static async Task<HttpResponseMessage> SendWithRetryAsync(
            Func<Task<HttpResponseMessage>> send,
            Action<string>? log = null,
            CancellationToken ct = default)
        {
            const int maxAttempts = 3;
            Exception? lastError = null;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    var response = await send();
                    int code = (int)response.StatusCode;
                    bool transient = code == 408 || code == 429 || code >= 500;
                    if (!transient || attempt == maxAttempts)
                        return response;

                    response.Dispose();
                    log?.Invoke($"       RETRY Transient HTTP {code} — retrying ({attempt}/{maxAttempts})...");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (attempt < maxAttempts)
                {
                    lastError = ex;
                    log?.Invoke($"       RETRY Network error ({ex.Message}) — retrying ({attempt}/{maxAttempts})...");
                }

                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
            }

            throw lastError ?? new HttpRequestException("HTTP request failed after retries.");
        }

        private static Version? ParseVersion(string folderName)
        {
            string value = folderName.Trim().TrimStart('v', 'V');
            int suffix = value.IndexOfAny(new[] { '-', '+' });
            if (suffix >= 0) value = value[..suffix];
            return Version.TryParse(value, out Version? version) ? version : null;
        }

        private static string? ResolveMainFile(List<string> files, string exactName, string pattern, Action<string> log)
        {
            if (!string.IsNullOrWhiteSpace(exactName))
            {
                string? exact = files.FirstOrDefault(file =>
                    Path.GetFileName(file).Equals(exactName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }

            if (!string.IsNullOrWhiteSpace(pattern))
            {
                string? match = files.FirstOrDefault(file => MatchesPattern(Path.GetFileName(file), pattern));
                if (match != null) return match;
            }

            log("       WARN [Discovery] Main installer was not found");
            return null;
        }

        private static bool MatchesPattern(string filename, string pattern)
        {
            if (pattern == "*") return true;
            if (pattern.StartsWith("*.", StringComparison.Ordinal))
                return filename.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase);
            if (pattern.StartsWith('*'))
                return filename.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase);
            if (pattern.EndsWith('*'))
                return filename.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase);
            return filename.Equals(pattern, StringComparison.OrdinalIgnoreCase);
        }
    }

    public sealed class OobeReleaseManifest
    {
        public int SchemaVersion { get; set; } = 1;
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string Architecture { get; set; } = "";
        public string Installer { get; set; } = "";
        public string InstallerType { get; set; } = "";
        public string? SilentArgs { get; set; }
        public List<string> CompanionFiles { get; set; } = new();
        public string? Sha256 { get; set; }
    }

    public sealed class ResolvedBlobPaths
    {
        public string MainFilePath { get; set; } = "";
        public List<string> CompanionFilePaths { get; set; } = new();
        public string? DiscoveredFolder { get; set; }
        public string Version { get; set; } = "";
        public string SilentArgs { get; set; } = "";
        public string ExpectedSha256 { get; set; } = "";
    }
}
