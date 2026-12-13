#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ValleyRain
{
    internal sealed class PluginRepositorySource
    {
        public string Name { get; init; } = "";
        public string Url { get; init; } = "";
    }

    internal sealed class PluginRepositoryEntry
    {
        public string Repository { get; init; } = "";
        public string Name { get; init; } = "";
        public string Version { get; init; } = "";
        public string Author { get; init; } = "";
        public string Description { get; init; } = "";
        public string Url { get; init; } = "";
        public string Homepage { get; init; } = "";
        public IReadOnlyList<string> Permissions { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Dependencies { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();

        /// <summary>Optional SHA-256 of the package; verified after download when present.</summary>
        public string? Sha256 { get; init; }
    }

    /// <summary>
    /// Remote plugin index support: <c>plugins/repositories.json</c> lists index URLs,
    /// <c>plugins search</c> queries them and <c>plugins install &lt;名字&gt;</c> installs the
    /// newest matching entry. Indexes are JSON arrays or <c>{ "plugins": [ ... ] }</c>.
    /// </summary>
    internal static class PluginRepository
    {
        private sealed class CacheEntry
        {
            public DateTime FetchedAt;
            public List<PluginRepositoryEntry> Entries = new();
        }

        private static readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

        public static string ConfigPath =>
            Path.Combine(PluginHost.RootDirectory.Length > 0 ? PluginHost.RootDirectory : "plugins", "repositories.json");

        // ------------------------------------------------------------------ sources

        public static IReadOnlyList<PluginRepositorySource> LoadSources()
        {
            try
            {
                if (!File.Exists(ConfigPath))
                    return Array.Empty<PluginRepositorySource>();

                JsonNode? root = JsonNode.Parse(
                    File.ReadAllText(ConfigPath),
                    nodeOptions: null,
                    documentOptions: new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    });

                JsonArray? array = root switch
                {
                    JsonArray direct => direct,
                    JsonObject obj when obj["repositories"] is JsonArray nested => nested,
                    _ => null
                };
                if (array == null)
                    return Array.Empty<PluginRepositorySource>();

                var sources = new List<PluginRepositorySource>();
                foreach (JsonNode? node in array)
                {
                    if (node is not JsonObject obj)
                        continue;
                    string? name = Text(obj["name"]);
                    string? url = Text(obj["url"]);
                    if (string.IsNullOrWhiteSpace(url))
                        continue;
                    sources.Add(new PluginRepositorySource
                    {
                        Name = string.IsNullOrWhiteSpace(name) ? url! : name!,
                        Url = url!
                    });
                }
                return sources;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"读取 {ConfigPath} 失败：{ex.Message}");
                return Array.Empty<PluginRepositorySource>();
            }
        }

        public static string? SaveSources(IEnumerable<PluginRepositorySource> sources)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath) ?? ".");
                var array = new JsonArray();
                foreach (PluginRepositorySource source in sources)
                {
                    array.Add(new JsonObject
                    {
                        ["name"] = source.Name,
                        ["url"] = source.Url
                    });
                }
                var root = new JsonObject { ["repositories"] = array };
                File.WriteAllText(ConfigPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                return null;
            }
            catch (Exception ex)
            {
                return $"写入 {ConfigPath} 失败：{ex.Message}";
            }
        }

        public static string? Add(string name, string url)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                return "用法：plugins repo add <名字> <索引 URL>";
            if (!PluginInstaller.IsUrl(url))
                return "索引地址必须是 http/https URL。";

            List<PluginRepositorySource> sources = LoadSources().ToList();
            if (sources.Any(source => string.Equals(source.Name, name, StringComparison.OrdinalIgnoreCase)))
                return $"仓库 '{name}' 已存在。";

            sources.Add(new PluginRepositorySource { Name = name.Trim(), Url = url.Trim() });
            string? error = SaveSources(sources);
            if (error == null)
                Cache.Clear();
            return error;
        }

        public static string? Remove(string name)
        {
            List<PluginRepositorySource> sources = LoadSources().ToList();
            int removed = sources.RemoveAll(source => string.Equals(source.Name, name, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
                return $"找不到仓库 '{name}'。";

            string? error = SaveSources(sources);
            if (error == null)
                Cache.Clear();
            return error;
        }

        public static IReadOnlyList<string> DescribeSources()
        {
            IReadOnlyList<PluginRepositorySource> sources = LoadSources();
            var lines = new List<string>();
            if (sources.Count == 0)
            {
                lines.Add($"没有配置仓库。添加：plugins repo add <名字> <索引 URL>（写入 {ConfigPath}）");
                return lines;
            }

            foreach (PluginRepositorySource source in sources)
                lines.Add($"  {source.Name}｜{source.Url}");
            return lines;
        }

        // ------------------------------------------------------------------ search

        public static IReadOnlyList<PluginRepositoryEntry> Search(string keyword, out IReadOnlyList<string> errors)
        {
            var errorList = new List<string>();
            var matches = new List<PluginRepositoryEntry>();

            foreach (PluginRepositorySource source in LoadSources())
            {
                List<PluginRepositoryEntry> entries = Fetch(source, errorList);
                foreach (PluginRepositoryEntry entry in entries)
                {
                    if (string.IsNullOrWhiteSpace(keyword) ||
                        entry.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                        entry.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                        entry.Author.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(entry);
                    }
                }
            }

            errors = errorList;
            return matches
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public static string? Resolve(string pluginName, out PluginRepositoryEntry? entry)
        {
            entry = null;
            var errors = new List<string>();

            foreach (PluginRepositorySource source in LoadSources())
            {
                List<PluginRepositoryEntry> entries = Fetch(source, errors);
                PluginRepositoryEntry? found = entries.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, pluginName, StringComparison.OrdinalIgnoreCase));
                if (found == null)
                    continue;

                // Pick the newest version if an index lists several.
                entry = entries
                    .Where(candidate => string.Equals(candidate.Name, pluginName, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(candidate => candidate.Version, Comparer<string>.Create(PluginVersion.Compare))
                    .First();
                return null;
            }

            if (errors.Count > 0)
                return errors[0];
            return $"仓库中找不到插件 '{pluginName}'。先运行 plugins repo add 添加索引，或 plugins search 搜索。";
        }

        private static List<PluginRepositoryEntry> Fetch(PluginRepositorySource source, List<string> errors)
        {
            if (Cache.TryGetValue(source.Url, out CacheEntry? cached) &&
                DateTime.UtcNow - cached.FetchedAt < CacheTtl)
            {
                return cached.Entries;
            }

            string? error = PluginInstaller.DownloadText(source.Url, out string? json);
            if (error != null)
            {
                errors.Add($"{source.Name}: {error}");
                return new List<PluginRepositoryEntry>();
            }

            try
            {
                JsonNode? root = JsonNode.Parse(
                    json!,
                    nodeOptions: null,
                    documentOptions: new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    });

                JsonArray? array = root switch
                {
                    JsonArray direct => direct,
                    JsonObject obj when obj["plugins"] is JsonArray nested => nested,
                    JsonObject obj when obj["entries"] is JsonArray nested => nested,
                    _ => null
                };

                var entries = new List<PluginRepositoryEntry>();
                if (array != null)
                {
                    foreach (JsonNode? node in array)
                    {
                        if (node is not JsonObject obj)
                            continue;
                        string? name = Text(obj["name"]);
                        string? url = Text(obj["url"]) ?? Text(obj["download"]) ?? Text(obj["downloadUrl"]);
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                            continue;

                        var permissions = new List<string>();
                        if (obj["permissions"] is JsonArray permissionArray)
                        {
                            foreach (JsonNode? permission in permissionArray)
                            {
                                string? value = Text(permission);
                                if (!string.IsNullOrWhiteSpace(value))
                                    permissions.Add(value!);
                            }
                        }

                        entries.Add(new PluginRepositoryEntry
                        {
                            Repository = source.Name,
                            Name = name!,
                            Version = Text(obj["version"]) ?? "1.0.0",
                            Author = Text(obj["author"]) ?? "",
                            Description = Text(obj["description"]) ?? "",
                            Url = url!,
                            Homepage = Text(obj["homepage"]) ?? Text(obj["website"]) ?? Text(obj["home"]) ?? "",
                            Permissions = permissions,
                            Dependencies = ReadStringArray(obj["dependencies"]) ?? ReadStringArray(obj["requires"]),
                            Tags = ReadStringArray(obj["tags"]),
                            Sha256 = Text(obj["sha256"]) ?? Text(obj["hash"])
                        });
                    }
                }

                Cache[source.Url] = new CacheEntry { FetchedAt = DateTime.UtcNow, Entries = entries };
                return entries;
            }
            catch (Exception ex)
            {
                errors.Add($"{source.Name}: 索引不是有效 JSON（{ex.Message}）");
                return new List<PluginRepositoryEntry>();
            }
        }

        private static IReadOnlyList<string> ReadStringArray(JsonNode? node)
        {
            if (node is not JsonArray array)
                return Array.Empty<string>();

            var values = new List<string>();
            foreach (JsonNode? child in array)
            {
                string? text = Text(child);
                if (!string.IsNullOrWhiteSpace(text))
                    values.Add(text!);
            }
            return values;
        }

        private static string? Text(JsonNode? node)
        {
            if (node == null)
                return null;
            if (node is JsonValue value)
            {
                if (value.TryGetValue<string>(out string? text))
                    return text;
                return value.ToJsonString().Trim('"');
            }
            return node.ToJsonString();
        }
    }
}
