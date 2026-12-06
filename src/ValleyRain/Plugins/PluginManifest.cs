#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>
    /// Optional <c>plugin.json</c> placed beside the plugin DLL. Every field is
    /// optional: missing values fall back to the <see cref="IValleyPlugin"/> properties.
    /// </summary>
    public sealed class PluginManifest
    {
        public string Name { get; set; } = "";
        public string Version { get; set; } = "1.0.0";
        public string Author { get; set; } = "";
        public string Description { get; set; } = "";

        /// <summary>Full type name to instantiate when a folder contains several plugin classes.</summary>
        public string? EntryType { get; set; }

        /// <summary>
        /// Plugin API generation this plugin was written for. New plugins should use
        /// <see cref="PluginApiVersion.Current"/>; 0/3 is treated as legacy.
        /// </summary>
        public int ApiVersion { get; set; } = 3;

        /// <summary>Minimum ValleyRain version, e.g. <c>0.6.14</c>.</summary>
        public string? MinimumServerVersion { get; set; }

        /// <summary>
        /// Other plugins this one needs, as <c>Name</c> or <c>Name&gt;=1.2.0</c>.
        /// Dependencies are loaded first; a missing dependency disables this plugin.
        /// </summary>
        public List<string> Dependencies { get; set; } = new();

        /// <summary>
        /// Capabilities granted to this plugin, such as <c>chat</c>, <c>players</c>,
        /// <c>world</c>, <c>commands</c>, <c>commands.admin</c> or <c>*</c>.
        /// An empty list means "no declared permissions": every capability is granted
        /// but a warning is written to the log so operators can tighten it later.
        /// </summary>
        public List<string> Permissions { get; set; } = new();

        /// <summary>
        /// URL of a newer <c>.vsp</c> used by <c>plugins check-updates</c> / <c>plugins update</c>.
        /// HTTP and HTTPS only.
        /// </summary>
        public string? UpdateUrl { get; set; }

        /// <summary>
        /// Optional SHA-256 of the package downloaded from <see cref="UpdateUrl"/>.
        /// <c>plugins update</c> refuses a package whose hash does not match.
        /// </summary>
        public string? UpdateSha256 { get; set; }

        /// <summary>
        /// Optional list of plugins packed inside this single <c>.vsp</c>. When empty the
        /// package holds exactly one plugin, selected by <see cref="EntryType"/> or by
        /// picking the first <see cref="IValleyPlugin"/> implementation.
        /// </summary>
        public List<PluginEntry> Plugins { get; set; } = new();

        public bool IsBundle => Plugins.Count > 0;

        /// <summary>
        /// Builds the manifest a single bundled plugin sees: package-level values with
        /// entry-level overrides applied.
        /// </summary>
        public PluginManifest ForEntry(PluginEntry entry)
        {
            string name = entry.Name;
            if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(entry.EntryType))
                name = entry.EntryType.Split('.').Last();

            return new PluginManifest
            {
                Name = string.IsNullOrWhiteSpace(name) ? Name : name,
                Version = string.IsNullOrWhiteSpace(entry.Version) ? Version : entry.Version,
                Author = string.IsNullOrWhiteSpace(entry.Author) ? Author : entry.Author,
                Description = string.IsNullOrWhiteSpace(entry.Description) ? Description : entry.Description,
                EntryType = entry.EntryType,
                ApiVersion = ApiVersion,
                MinimumServerVersion = MinimumServerVersion,
                Dependencies = Dependencies,
                Permissions = entry.Permissions.Count > 0 ? entry.Permissions : Permissions,
                UpdateUrl = UpdateUrl,
                UpdateSha256 = UpdateSha256
            };
        }

        public static PluginManifest Load(string pluginDirectory, string fallbackName)
        {
            string path = Path.Combine(pluginDirectory, "plugin.json");
            var manifest = new PluginManifest { Name = fallbackName };
            if (!File.Exists(path))
                return manifest;

            try
            {
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                };
                PluginManifest? loaded = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(path), options);
                if (loaded != null)
                {
                    manifest = loaded;
                    if (string.IsNullOrWhiteSpace(manifest.Name))
                        manifest.Name = fallbackName;
                    manifest.Normalize();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"plugin.json in '{fallbackName}' is invalid: {ex.Message}");
            }

            return manifest;
        }

        /// <summary>Fills null collections so callers can enumerate them without guards.</summary>
        public void Normalize()
        {
            Dependencies ??= new List<string>();
            Permissions ??= new List<string>();
            Plugins ??= new List<PluginEntry>();
            foreach (PluginEntry entry in Plugins)
                entry.Normalize();
        }

        /// <summary>Bundled plugin declaration inside <c>plugin.json</c>.</summary>
        public sealed class PluginEntry
        {
            /// <summary>Full type name of the <see cref="IValleyPlugin"/> implementation.</summary>
            public string EntryType { get; set; } = "";

            public string Name { get; set; } = "";
            public string Version { get; set; } = "";
            public string Author { get; set; } = "";
            public string Description { get; set; } = "";

            /// <summary>Per-plugin permission list; empty inherits the package list.</summary>
            public List<string> Permissions { get; set; } = new();

            /// <summary>Set to false to ship a bundled plugin disabled by default.</summary>
            public bool Enabled { get; set; } = true;

            public void Normalize() => Permissions ??= new List<string>();
        }
    }

    /// <summary>Lenient dotted version comparison used by manifests.</summary>
    internal static class PluginVersion
    {
        public static bool IsAtLeast(string? actual, string? required)
        {
            if (string.IsNullOrWhiteSpace(required))
                return true;
            return Compare(actual ?? "0", required) >= 0;
        }

        public static int Compare(string left, string right)
        {
            int[] a = Parse(left);
            int[] b = Parse(right);
            int length = Math.Max(a.Length, b.Length);
            for (int i = 0; i < length; i++)
            {
                int x = i < a.Length ? a[i] : 0;
                int y = i < b.Length ? b[i] : 0;
                if (x != y)
                    return x < y ? -1 : 1;
            }
            return 0;
        }

        private static int[] Parse(string version)
        {
            string text = (version ?? "").Trim().TrimStart('v', 'V');
            int cut = text.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0)
                text = text[..cut];

            string[] parts = text.Split('.');
            var numbers = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                numbers[i] = int.TryParse(parts[i], out int value) ? value : 0;
            return numbers;
        }
    }
}
