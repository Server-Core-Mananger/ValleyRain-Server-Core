#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ValleyRain.Smapi
{
    /// <summary>One mod as returned by a market source (NexusMods or CurseForge).</summary>
    internal sealed class ModMarketEntry
    {
        public string Source { get; init; } = "";
        public string ModId { get; init; } = "";
        public string Name { get; init; } = "";
        public string Author { get; init; } = "";
        public string Summary { get; init; } = "";
        public string Version { get; init; } = "";
        public string PageUrl { get; init; } = "";
        public string ImageUrl { get; init; } = "";
        public string FileId { get; init; } = "";
        public long Downloads { get; init; }
        public long UpdatedAt { get; init; }
    }

    /// <summary>One downloadable file of a market mod.</summary>
    internal sealed class ModMarketFile
    {
        public string FileId { get; init; } = "";
        public string FileName { get; init; } = "";
        public string Version { get; init; } = "";
        public string Category { get; init; } = "";
        public long UploadedAt { get; init; }
        public bool IsPrimary { get; init; }
    }

    /// <summary>
    /// Minimal NexusMods / CurseForge REST clients. All calls are synchronous because the market
    /// runs them on a background task, never on the simulation thread.
    /// </summary>
    internal static class SmapiModMarketApi
    {
        private const string NexusBase = "https://api.nexusmods.com/v1/games/stardewvalley";
        private const string NexusGame = "stardewvalley";
        private const string CurseForgeBase = "https://api.curseforge.com/v1";

        /// <summary>Public metadata mirror used when no CurseForge API key is configured.</summary>
        private const string CfwidgetBase = "https://api.cfwidget.com";

        /// <summary>CurseForge CDN; file URLs are derived from the numeric file id.</summary>
        private const string ForgeCdnBase = "https://mediafilez.forgecdn.net/files";

        private static readonly HttpClient Client = CreateClient();
        private static string? _curseForgeGameId;

        private static readonly Regex VersionPattern = new(@"\d+(?:\.\d+)+", RegexOptions.Compiled);

        /// <summary>The last CurseForge game-id lookup error (shown once in the dashboard).</summary>
        internal static string? LastGameLookupError { get; private set; }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ValleyRain/" + Cli.Banner.Version);
            return client;
        }

        /// <summary>Normalise a source name (<c>nexusmods</c>, <c>cf</c>, …) to its display name.</summary>
        internal static string NormalizeSource(string? source)
        {
            string text = (source ?? "").Trim().ToLowerInvariant();
            return text switch
            {
                "nexus" or "nexusmods" or "n网" => "Nexus",
                "curseforge" or "cf" => "CurseForge",
                "" => "",
                _ => ""
            };
        }

        // ------------------------------------------------------------------ search

        /// <summary>Search one source; <paramref name="error"/> explains why nothing was returned.</summary>
        internal static IReadOnlyList<ModMarketEntry> Search(string source, string query, int limit, out string? error)
            => Search(source, query, 1, limit, "popular", "all", null, out _, out error);

        /// <summary>Paged search; <paramref name="total"/> is the number of matches across all pages.</summary>
        internal static IReadOnlyList<ModMarketEntry> Search(string source, string query, int page, int pageSize, out int total, out string? error)
            => Search(source, query, page, pageSize, "popular", "all", null, out total, out error);

        /// <summary>
        /// Paged search with sorting (<c>popular|updated|name</c>) and filtering (<c>all|installed|uninstalled</c>).
        /// <paramref name="installedKeys"/> holds <c>source|modId</c> keys of market-installed mods.
        /// </summary>
        internal static IReadOnlyList<ModMarketEntry> Search(
            string source,
            string query,
            int page,
            int pageSize,
            string sort,
            string only,
            HashSet<string>? installedKeys,
            out int total,
            out string? error)
        {
            error = null;
            total = 0;
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 50);
            sort = SmapiModMarket.NormalizeSort(sort);
            only = SmapiModMarket.NormalizeOnly(only);

            switch (NormalizeSource(source))
            {
                case "Nexus":
                    return SearchNexus(query, page, pageSize, sort, only, installedKeys, out total, out error);

                case "CurseForge":
                    return SearchCurseForge(query, page, pageSize, sort, only, installedKeys, out total, out error);

                default:
                    error = $"不支持的 mod 来源 '{source}'（可用：Nexus、CurseForge）。";
                    return Array.Empty<ModMarketEntry>();
            }
        }

        /// <summary>One mod's metadata, used when installing by id.</summary>
        internal static ModMarketEntry? GetMod(string source, string modId, out string? error)
        {
            error = null;
            switch (NormalizeSource(source))
            {
                case "Nexus":
                    return GetNexusMod(modId, out error);

                case "CurseForge":
                    return GetCurseForgeMod(modId, out error);

                default:
                    error = $"不支持的 mod 来源 '{source}'。";
                    return null;
            }
        }

        /// <summary>Files of one mod, newest first.</summary>
        internal static IReadOnlyList<ModMarketFile> ListFiles(string source, string modId, out string? error)
        {
            error = null;
            switch (NormalizeSource(source))
            {
                case "Nexus":
                    return ListNexusFiles(modId, out error);

                case "CurseForge":
                    return ListCurseForgeFiles(modId, out error);

                default:
                    error = $"不支持的 mod 来源 '{source}'。";
                    return Array.Empty<ModMarketFile>();
            }
        }

        /// <summary>Resolve a direct download URL, explaining licensing/premium restrictions on failure.</summary>
        /// <param name="downloadQuery">
        /// Query string from an <c>nxm://</c> link (<c>?key=…&amp;expires=…</c>). Nexus uses it to authorize
        /// free-account downloads; without it <c>download_link.json</c> requires Premium.
        /// </param>
        internal static string? ResolveDownloadUrl(
            string source,
            string modId,
            string fileId,
            string pageUrl,
            string? fileName,
            out string? error,
            string? downloadQuery = null)
        {
            error = null;
            switch (NormalizeSource(source))
            {
                case "Nexus":
                    return ResolveNexusDownload(modId, fileId, pageUrl, out error, downloadQuery);

                case "CurseForge":
                    return ResolveCurseForgeDownload(modId, fileId, pageUrl, fileName, out error);

                default:
                    error = $"不支持的 mod 来源 '{source}'。";
                    return null;
            }
        }

        // ------------------------------------------------------------------ Nexus

        private static IReadOnlyList<ModMarketEntry> SearchNexus(
            string query,
            int page,
            int pageSize,
            string sort,
            string only,
            HashSet<string>? installedKeys,
            out int total,
            out string? error)
        {
            // Browsing is keyless: use the published SMAPI compatibility catalogue whenever it exists.
            if (SmapiNexusCatalog.Count > 0 || SmapiModMarket.NexusApiKey.Length == 0)
                return SmapiNexusCatalog.Search(query, page, pageSize, sort, only, installedKeys, out total, out error);

            // Catalogue unavailable but a key exists: fall back to the public latest-updated feed.
            return BrowseNexusApi(query, page, pageSize, only, installedKeys, out total, out error);
        }

        private static IReadOnlyList<ModMarketEntry> BrowseNexusApi(string query, int page, int pageSize, string only, HashSet<string>? installedKeys, out int total, out string? error)
        {
            var entries = new List<ModMarketEntry>();
            total = 0;
            string? key = SmapiModMarket.NexusApiKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                error = "未配置 NexusMods API Key（config.json → ModMarket.NexusApiKey）。";
                return entries;
            }

            // Nexus has no keyword-search endpoint in the public API, so browse recent updates and
            // filter locally. Installing by mod id always works.
            string url = $"{NexusBase}/mods/latest_updated.json?period=1w";
            if (!TryGetJson(url, NexusHeaders(key), out JsonNode? node, out error))
                return entries;

            foreach (JsonNode? item in EnumerateNexusMods(node))
            {
                string name = Text(item?["name"]) ?? "";
                string summary = Text(item?["summary"]) ?? "";
                string author = Text(item?["author"]) ?? "";
                if (query.Length > 0 &&
                    !name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !summary.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !author.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var entry = new ModMarketEntry
                {
                    Source = "Nexus",
                    ModId = Text(item?["mod_id"]) ?? "",
                    Name = name,
                    Author = author,
                    Summary = summary,
                    Version = Text(item?["version"]) ?? "",
                    ImageUrl = Text(item?["picture_url"]) ?? "",
                    PageUrl = $"https://www.nexusmods.com/{NexusGame}/mods/{Text(item?["mod_id"])}",
                    Downloads = ParseLong(item?["mod_downloads"] ?? item?["downloads"]),
                    UpdatedAt = ParseTimestamp(item?["updated_timestamp"])
                };
                if (!MatchesOnly(entry, only, installedKeys))
                    continue;
                entries.Add(entry);

                if (entries.Count >= 500)
                    break;
            }

            if (entries.Count == 0 && query.Length > 0)
                error = "Nexus 公共 API 不支持关键词检索，最近更新里没有匹配项；可直接用 mod id 安装（mods install Nexus:<id>）。";

            total = entries.Count;
            return entries.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        }

        private static ModMarketEntry? GetNexusMod(string modId, out string? error)
        {
            error = null;
            string? key = SmapiModMarket.NexusApiKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                error = "未配置 NexusMods API Key。";
                return null;
            }

            if (!TryGetJson($"{NexusBase}/mods/{Uri.EscapeDataString(modId)}.json", NexusHeaders(key), out JsonNode? node, out error))
                return null;

            return new ModMarketEntry
            {
                Source = "Nexus",
                ModId = Text(node?["mod_id"]) ?? modId,
                Name = Text(node?["name"]) ?? "",
                Author = Text(node?["author"]) ?? "",
                Summary = Text(node?["summary"]) ?? "",
                Version = Text(node?["version"]) ?? "",
                ImageUrl = Text(node?["picture_url"]) ?? "",
                PageUrl = $"https://www.nexusmods.com/{NexusGame}/mods/{modId}"
            };
        }

        private static IReadOnlyList<ModMarketFile> ListNexusFiles(string modId, out string? error)
        {
            error = null;
            string? key = SmapiModMarket.NexusApiKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                error = "未配置 NexusMods API Key。";
                return Array.Empty<ModMarketFile>();
            }

            if (!TryGetJson($"{NexusBase}/mods/{Uri.EscapeDataString(modId)}/files.json", NexusHeaders(key), out JsonNode? node, out error))
                return Array.Empty<ModMarketFile>();

            var files = new List<ModMarketFile>();
            if (node?["files"] is JsonArray array)
            {
                foreach (JsonNode? item in array)
                {
                    files.Add(new ModMarketFile
                    {
                        FileId = Text(item?["file_id"]) ?? "",
                        FileName = Text(item?["file_name"]) ?? "",
                        Version = Text(item?["version"]) ?? "",
                        Category = Text(item?["category_name"]) ?? "",
                        UploadedAt = ParseLong(item?["uploaded_timestamp"]),
                        IsPrimary = ParseBool(item?["is_primary"]) || ParseBool(item?["is_primary_file"])
                    });
                }
            }

            return files
                .OrderByDescending(file => file.IsPrimary)
                .ThenByDescending(file => file.UploadedAt)
                .ToArray();
        }

        private static string? ResolveNexusDownload(string modId, string fileId, string pageUrl, out string? error, string? downloadQuery = null)
        {
            error = null;
            string? key = SmapiModMarket.NexusApiKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                error = "未配置 NexusMods API Key。";
                return null;
            }

            string url = $"{NexusBase}/mods/{Uri.EscapeDataString(modId)}/files/{Uri.EscapeDataString(fileId)}/download_link.json";
            if (!string.IsNullOrWhiteSpace(downloadQuery))
                url += downloadQuery[0] == '?' ? downloadQuery : "?" + downloadQuery;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                foreach ((string name, string value) in NexusHeaders(key))
                    request.Headers.TryAddWithoutValidation(name, value);

                using HttpResponseMessage response = Client.Send(request);
                string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                {
                    error = (int)response.StatusCode switch
                    {
                        401 => "Nexus API Key 无效或已过期。",
                        403 => string.IsNullOrWhiteSpace(downloadQuery)
                            ? "Nexus 拒绝了直链下载：免费账号只能获取元数据，直链下载需要 Premium。" +
                              (string.IsNullOrWhiteSpace(pageUrl) ? "" : $" 请手动下载：{pageUrl}")
                            : "NXM 授权已过期或无效，或 API Key 与生成链接的账号不一致；请回到 N 网文件页重新点「Mod Manager Download」复制链接。" +
                              (string.IsNullOrWhiteSpace(pageUrl) ? "" : $" 页面：{pageUrl}"),
                        404 => "Nexus 找不到该文件（可能已被作者删除）。",
                        _ => $"Nexus 下载链接请求失败：HTTP {(int)response.StatusCode}。"
                    };
                    return null;
                }

                if (JsonNode.Parse(body) is JsonArray links && links.Count > 0)
                {
                    string? uri = Text(links[0]?["URI"]) ?? Text(links[0]?["uri"]);
                    if (!string.IsNullOrWhiteSpace(uri))
                        return uri;
                }

                error = "Nexus 没有返回可用的下载地址。";
                return null;
            }
            catch (TaskCanceledException)
            {
                error = "Nexus 请求超时（30 秒）。";
                return null;
            }
            catch (Exception ex)
            {
                error = $"Nexus 下载链接请求失败：{ex.Message}";
                return null;
            }
        }

        private static Dictionary<string, string> NexusHeaders(string key) => new()
        {
            ["apikey"] = key,
            ["Accept"] = "application/json"
        };

        private static IEnumerable<JsonNode?> EnumerateNexusMods(JsonNode? node)
        {
            if (node is JsonArray direct)
                return direct;

            if (node?["mods"] is JsonArray nested)
                return nested;

            return Array.Empty<JsonNode?>();
        }

        // ------------------------------------------------------------------ CurseForge

        private static IReadOnlyList<ModMarketEntry> SearchCurseForge(
            string query,
            int page,
            int pageSize,
            string sort,
            string only,
            HashSet<string>? installedKeys,
            out int total,
            out string? error)
        {
            var entries = new List<ModMarketEntry>();
            total = 0;
            error = null;
            string? key = SmapiModMarket.CurseForgeApiKey;
            if (string.IsNullOrWhiteSpace(key))
                return SmapiForgeCatalog.Search(query, page, pageSize, sort, only, installedKeys, out total, out error);

            string? gameId = ResolveCurseForgeGame(key, out error);
            if (gameId == null)
                return entries;

            // CurseForge sort fields: 2 = popularity, 3 = last updated, 4 = name.
            int sortField = sort switch
            {
                "updated" => 3,
                "name" => 4,
                _ => 2
            };

            int index = (page - 1) * pageSize;
            string url = $"{CurseForgeBase}/mods/search?gameId={gameId}&pageSize={pageSize}&index={index}&sortField={sortField}&sortOrder=desc";
            if (query.Length > 0)
                url += "&searchFilter=" + Uri.EscapeDataString(query);

            if (!TryGetJson(url, CurseForgeHeaders(key), out JsonNode? node, out error))
                return entries;

            total = (int)ParseLong(node?["pagination"]?["totalCount"]);
            IReadOnlyList<ModMarketEntry> mapped = MapCurseForgeMods(node, pageSize);
            return only == "all" ? mapped : mapped.Where(entry => MatchesOnly(entry, only, installedKeys)).ToArray();
        }

        /// <summary>Fetch one page of CurseForge search results (used by the catalogue synchroniser).</summary>
        internal static IReadOnlyList<ModMarketEntry> FetchCurseForgePage(int index, int pageSize, out string? error)
        {
            error = null;
            string? key = SmapiModMarket.CurseForgeApiKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                error = "未配置 CurseForge API Key。";
                return Array.Empty<ModMarketEntry>();
            }

            string? gameId = ResolveCurseForgeGame(key, out error);
            if (gameId == null)
                return Array.Empty<ModMarketEntry>();

            string url = $"{CurseForgeBase}/mods/search?gameId={gameId}&pageSize={Math.Clamp(pageSize, 1, 50)}" +
                         $"&index={Math.Max(0, index)}&sortField=2&sortOrder=desc";
            if (!TryGetJson(url, CurseForgeHeaders(key), out JsonNode? node, out error))
                return Array.Empty<ModMarketEntry>();

            return MapCurseForgeMods(node, pageSize);
        }

        /// <summary>Applies the <c>installed</c>/<c>uninstalled</c> filter.</summary>
        private static bool MatchesOnly(ModMarketEntry entry, string only, HashSet<string>? installedKeys)
        {
            if (only == "all" || installedKeys == null)
                return true;

            bool installed = installedKeys.Contains($"{entry.Source}|{entry.ModId}");
            return only == "installed" ? installed : !installed;
        }

        /// <summary>Reads a numeric JSON value; used by the catalogue cache loader.</summary>
        internal static long ParseNumber(JsonNode? node) => ParseLong(node);

        /// <summary>CurseForge version labels look like "Content Patcher 2.9.1 2.9.1.zip"; keep the number.</summary>
        private static string ShortVersion(string raw)
        {
            Match match = VersionPattern.Match(raw);
            return match.Success ? match.Value : raw.Replace(".zip", "", StringComparison.OrdinalIgnoreCase);
        }

        private static ModMarketEntry? GetCurseForgeMod(string modId, out string? error)
        {
            error = null;
            modId = NormalizeCurseForgeId(modId);
            string? key = SmapiModMarket.CurseForgeApiKey;
            if (string.IsNullOrWhiteSpace(key))
                return GetCurseForgeModKeyless(modId, out error);

            if (!TryGetJson($"{CurseForgeBase}/mods/{Uri.EscapeDataString(modId)}", CurseForgeHeaders(key), out JsonNode? node, out error))
                return null;

            return MapCurseForgeMods(new JsonObject { ["data"] = new JsonArray(node?["data"]?.DeepClone()) }, 1)
                .FirstOrDefault();
        }

        private static IReadOnlyList<ModMarketFile> ListCurseForgeFiles(string modId, out string? error)
        {
            error = null;
            modId = NormalizeCurseForgeId(modId);
            string? key = SmapiModMarket.CurseForgeApiKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                JsonNode? node = FetchCfwidget(modId, out error);
                return node == null ? Array.Empty<ModMarketFile>() : MapCfwidgetFiles(node);
            }

            string url = $"{CurseForgeBase}/mods/{Uri.EscapeDataString(modId)}/files?pageSize=50";
            if (!TryGetJson(url, CurseForgeHeaders(key), out JsonNode? node2, out error))
                return Array.Empty<ModMarketFile>();

            var files = new List<ModMarketFile>();
            if (node2?["data"] is JsonArray array)
            {
                foreach (JsonNode? item in array)
                {
                    files.Add(new ModMarketFile
                    {
                        FileId = Text(item?["id"]) ?? "",
                        FileName = Text(item?["fileName"]) ?? "",
                        Version = Text(item?["displayName"]) ?? "",
                        Category = Text(item?["releaseType"]) ?? "",
                        UploadedAt = ParseTimestamp(item?["fileDate"]),
                        IsPrimary = Text(item?["releaseType"]) == "1"
                    });
                }
            }

            return files
                .OrderByDescending(file => file.IsPrimary)
                .ThenByDescending(file => file.UploadedAt)
                .ToArray();
        }

        private static string? ResolveCurseForgeDownload(string modId, string fileId, string pageUrl, string? fileName, out string? error)
        {
            error = null;
            string? key = SmapiModMarket.CurseForgeApiKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                // Keyless mode: CurseForge's CDN accepts /files/{id/1000}/{id%1000}/{file name}.
                if (!long.TryParse(fileId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long numeric) || numeric <= 0)
                {
                    error = "文件 id 无效，无法构造 CurseForge 下载地址。";
                    return null;
                }

                if (string.IsNullOrWhiteSpace(fileName))
                {
                    error = "缺少文件名，无法构造 CurseForge 下载地址。" +
                            (string.IsNullOrWhiteSpace(pageUrl) ? "" : $" 请手动下载：{pageUrl}");
                    return null;
                }

                string prefix = (numeric / 1000).ToString(CultureInfo.InvariantCulture);
                string suffix = (numeric % 1000).ToString(CultureInfo.InvariantCulture);
                return $"{ForgeCdnBase}/{prefix}/{suffix}/{Uri.EscapeDataString(fileName)}";
            }

            string url = $"{CurseForgeBase}/mods/{Uri.EscapeDataString(modId)}/files/{Uri.EscapeDataString(fileId)}/download-url";
            if (!TryGetJson(url, CurseForgeHeaders(key), out JsonNode? node, out error))
                return null;

            string? uri = Text(node?["data"]);
            if (string.IsNullOrWhiteSpace(uri))
            {
                error = "作者未授权第三方下载（CurseForge 返回空下载地址）。" +
                        (string.IsNullOrWhiteSpace(pageUrl) ? "" : $" 请手动下载：{pageUrl}");
                return null;
            }

            return uri;
        }

        /// <summary>Keyless metadata via the public cfwidget mirror (accepts a numeric id or a slug).</summary>
        private static ModMarketEntry? GetCurseForgeModKeyless(string modId, out string? error)
        {
            string idOrSlug = NormalizeCurseForgeId(modId);
            if (idOrSlug.Length == 0)
            {
                error = "请提供 CurseForge mod ID 或 mod 页面链接。";
                return null;
            }

            JsonNode? node = FetchCfwidget(idOrSlug, out error);
            if (node == null)
                return null;

            string? author = node["members"] is JsonArray members && members.Count > 0
                ? Text(members[0]?["username"])
                : null;
            JsonNode? latest = node["download"] ?? (node["files"] is JsonArray files ? files.FirstOrDefault() : null);

            return new ModMarketEntry
            {
                Source = "CurseForge",
                ModId = Text(node["id"]) ?? idOrSlug,
                Name = Text(node["title"]) ?? idOrSlug,
                Author = author ?? "",
                Summary = Text(node["summary"]) ?? "",
                Version = Text(latest?["display"]) ?? Text(latest?["name"]) ?? "",
                ImageUrl = Text(node["thumbnail"]) ?? "",
                PageUrl = Text(node["urls"]?["curseforge"]) ?? $"https://www.curseforge.com/stardewvalley/mods/{idOrSlug}",
                FileId = Text(latest?["id"]) ?? ""
            };
        }

        private static JsonNode? FetchCfwidget(string idOrSlug, out string? error)
        {
            string url = long.TryParse(idOrSlug, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                ? $"{CfwidgetBase}/{idOrSlug}"
                : $"{CfwidgetBase}/stardewvalley/mods/{Uri.EscapeDataString(idOrSlug)}";

            if (!TryGetJson(url, new Dictionary<string, string> { ["Accept"] = "application/json" }, out JsonNode? node, out error))
                return null;

            // cfwidget answers unknown projects with {"error": "..."}.
            string? widgetError = Text(node?["error"]);
            if (!string.IsNullOrWhiteSpace(widgetError))
            {
                error = $"CurseForge 项目不存在或暂未被 cfwidget 收录：{widgetError}";
                return null;
            }

            return node;
        }

        /// <summary>Files from a cfwidget response; <c>display</c> carries the human version label.</summary>
        private static IReadOnlyList<ModMarketFile> MapCfwidgetFiles(JsonNode node)
        {
            var files = new List<ModMarketFile>();
            if (node["files"] is not JsonArray array)
                return files;

            foreach (JsonNode? item in array)
            {
                string type = Text(item?["type"]) ?? "";
                files.Add(new ModMarketFile
                {
                    FileId = Text(item?["id"]) ?? "",
                    FileName = Text(item?["name"]) ?? "",
                    Version = ShortVersion(Text(item?["display"]) ?? Text(item?["name"]) ?? ""),
                    Category = type,
                    UploadedAt = ParseTimestamp(item?["uploaded_at"]),
                    IsPrimary = type.Equals("release", StringComparison.OrdinalIgnoreCase)
                });
            }

            return files
                .OrderByDescending(file => file.IsPrimary)
                .ThenByDescending(file => file.UploadedAt)
                .ToArray();
        }

        /// <summary>
        /// Accept a numeric project id, a slug, or any curseforge.com URL
        /// (<c>/stardewvalley/mods/&lt;slug&gt;</c> or <c>…/files/123</c>).
        /// </summary>
        internal static string NormalizeCurseForgeId(string? value)
        {
            string text = (value ?? "").Trim();
            if (text.Length == 0)
                return "";

            int mods = text.IndexOf("/mods/", StringComparison.OrdinalIgnoreCase);
            if (mods >= 0)
            {
                text = text[(mods + "/mods/".Length)..];
                int cut = text.IndexOfAny(new[] { '/', '?', '#' });
                if (cut > 0)
                    text = text[..cut];
            }

            return text.Trim();
        }

        private static IReadOnlyList<ModMarketEntry> MapCurseForgeMods(JsonNode? node, int limit)
        {
            var entries = new List<ModMarketEntry>();
            if (node?["data"] is not JsonArray array)
                return entries;

            foreach (JsonNode? item in array)
            {
                if (item == null)
                    continue;

                JsonNode? latest = item["latestFiles"] is JsonArray files && files.Count > 0
                    ? files
                        .Where(file => file != null && Text(file!["releaseType"]) == "1")
                        .OrderByDescending(file => ParseTimestamp(file?["fileDate"]))
                        .FirstOrDefault()
                        ?? files.OrderByDescending(file => ParseTimestamp(file?["fileDate"])).FirstOrDefault()
                    : null;

                string? author = item["authors"] is JsonArray authors && authors.Count > 0
                    ? Text(authors[0]?["name"])
                    : null;

                entries.Add(new ModMarketEntry
                {
                    Source = "CurseForge",
                    ModId = Text(item["id"]) ?? "",
                    Name = Text(item["name"]) ?? "",
                    Author = author ?? "",
                    Summary = Text(item["summary"]) ?? "",
                    Version = Text(latest?["displayName"]) ?? "",
                    ImageUrl = Text(item["logo"]?["thumbnailUrl"]) ?? "",
                    PageUrl = Text(item["links"]?["websiteUrl"]) ?? "",
                    FileId = Text(latest?["id"]) ?? "",
                    Downloads = ParseLong(item["downloadCount"]),
                    UpdatedAt = ParseTimestamp(latest?["fileDate"])
                });

                if (entries.Count >= Math.Max(1, limit))
                    break;
            }

            return entries;
        }

        /// <summary>Resolve and cache the CurseForge game id for Stardew Valley.</summary>
        private static string? ResolveCurseForgeGame(string key, out string? error)
        {
            error = null;
            if (_curseForgeGameId != null)
                return _curseForgeGameId;

            if (!TryGetJson($"{CurseForgeBase}/games?pageSize=50", CurseForgeHeaders(key), out JsonNode? node, out error))
                return null;

            if (node?["data"] is not JsonArray games)
            {
                error = "CurseForge 返回了意外的响应（没有 games 数组）。";
                return null;
            }

            foreach (JsonNode? game in games)
            {
                string slug = Text(game?["slug"]) ?? "";
                string name = Text(game?["name"]) ?? "";
                if (slug.Equals("stardew-valley", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Stardew", StringComparison.OrdinalIgnoreCase))
                {
                    _curseForgeGameId = Text(game?["id"]);
                    if (_curseForgeGameId != null)
                        return _curseForgeGameId;
                }
            }

            error = "找不到 Stardew Valley 游戏条目（该 CurseForge API Key 可能未开通此游戏）。";
            LastGameLookupError = error;
            return null;
        }

        private static Dictionary<string, string> CurseForgeHeaders(string key) => new()
        {
            ["x-api-key"] = key,
            ["Accept"] = "application/json"
        };

        /// <summary>Forget the cached CurseForge game id (a new API key was saved).</summary>
        internal static void ResetCache()
        {
            _curseForgeGameId = null;
            LastGameLookupError = null;
        }

        // ------------------------------------------------------------------ HTTP helpers

        private static bool TryGetJson(string url, Dictionary<string, string> headers, out JsonNode? node, out string? error)
        {
            node = null;
            error = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                foreach ((string name, string value) in headers)
                    request.Headers.TryAddWithoutValidation(name, value);

                using HttpResponseMessage response = Client.Send(request);
                string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                {
                    error = (int)response.StatusCode switch
                    {
                        401 or 403 => $"API Key 无效或没有权限（HTTP {(int)response.StatusCode}）。",
                        404 => "找不到请求的资源（HTTP 404）。",
                        429 => "请求过于频繁，请稍后重试（HTTP 429）。",
                        _ => $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}"
                    };
                    return false;
                }

                node = JsonNode.Parse(
                    body,
                    nodeOptions: null,
                    documentOptions: new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    });
                return true;
            }
            catch (TaskCanceledException)
            {
                error = "请求超时（30 秒）。";
                return false;
            }
            catch (Exception ex)
            {
                error = $"请求失败：{ex.Message}";
                return false;
            }
        }

        internal static string? Text(JsonNode? node)
        {
            if (node == null)
                return null;
            if (node is JsonValue value)
            {
                if (value.TryGetValue<string>(out string? text))
                    return text;
                return value.ToJsonString().Trim('"');
            }
            return null;
        }

        private static long ParseLong(JsonNode? node)
        {
            string? text = Text(node);
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0;
        }

        private static bool ParseBool(JsonNode? node)
        {
            string? text = Text(node);
            return bool.TryParse(text, out bool value) && value;
        }

        private static long ParseTimestamp(JsonNode? node)
        {
            if (node is JsonValue value && value.TryGetValue<DateTime>(out DateTime date))
                return new DateTimeOffset(date.ToUniversalTime()).ToUnixTimeSeconds();
            string? text = Text(node)?.Trim('"');
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed)
                ? parsed.ToUnixTimeSeconds()
                : 0;
        }
    }
}
