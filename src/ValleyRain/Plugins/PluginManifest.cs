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

        /// <summary>Minimum ValleyRain version, e.g. <c>0.9.0</c>.</summary>
        public string? MinimumServerVersion { get; set; }

        /// <summary>
        /// Other plugins this one needs, as <c>Name</c>, <c>Name&gt;=1.2.0</c>, <c>Name^1.2.0</c>,
        /// <c>Name~1.2</c>, <c>Name*</c> or a range <c>Name&gt;=1.2.0 &lt;2.0.0</c>.
        /// Dependencies are loaded first; a missing or incompatible dependency disables this plugin.
        /// </summary>
        public List<string> Dependencies { get; set; } = new();

        /// <summary>
        /// Optional dependencies, same syntax as <see cref="Dependencies"/>. They only affect
        /// load order: when the plugin is missing the dependent plugin still loads.
        /// </summary>
        public List<string> SoftDependencies { get; set; } = new();

        /// <summary>
        /// Plugins that should load after this one (<c>Name</c> or package stem). Ordering only;
        /// a missing target is ignored.
        /// </summary>
        public List<string> LoadBefore { get; set; } = new();

        /// <summary>
        /// Plugins that should load before this one (<c>Name</c> or package stem). Ordering only;
        /// a missing target is ignored.
        /// </summary>
        public List<string> LoadAfter { get; set; } = new();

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
        /// Optional settings schema used by the WebUI to render a form instead of raw JSON.
        /// </summary>
        public List<PluginConfigField> ConfigSchema { get; set; } = new();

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
                SoftDependencies = SoftDependencies,
                LoadBefore = LoadBefore,
                LoadAfter = LoadAfter,
                Permissions = entry.Permissions.Count > 0 ? entry.Permissions : Permissions,
                UpdateUrl = UpdateUrl,
                UpdateSha256 = UpdateSha256,
                ConfigSchema = ConfigSchema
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
            SoftDependencies ??= new List<string>();
            LoadBefore ??= new List<string>();
            LoadAfter ??= new List<string>();
            Permissions ??= new List<string>();
            Plugins ??= new List<PluginEntry>();
            ConfigSchema ??= new List<PluginConfigField>();
            Dependencies.RemoveAll(string.IsNullOrWhiteSpace);
            SoftDependencies.RemoveAll(string.IsNullOrWhiteSpace);
            LoadBefore.RemoveAll(string.IsNullOrWhiteSpace);
            LoadAfter.RemoveAll(string.IsNullOrWhiteSpace);
            foreach (PluginConfigField field in ConfigSchema)
                field.Normalize();
            foreach (PluginEntry entry in Plugins)
                entry.Normalize();
        }

        /// <summary>One schema-driven plugin setting.</summary>
        public sealed class PluginConfigField
        {
            public string Key { get; set; } = "";
            public string Label { get; set; } = "";
            public string Type { get; set; } = "text";
            public string Description { get; set; } = "";
            public string Default { get; set; } = "";
            public string Group { get; set; } = "";
            public string Placeholder { get; set; } = "";
            public bool Required { get; set; }
            public bool Secret { get; set; }
            public bool Multiline { get; set; }
            public double? Min { get; set; }
            public double? Max { get; set; }
            public List<string> Choices { get; set; } = new();

            public void Normalize()
            {
                Key = Key?.Trim() ?? "";
                Label = string.IsNullOrWhiteSpace(Label) ? Key : Label.Trim();
                Type = string.IsNullOrWhiteSpace(Type) ? "text" : Type.Trim().ToLowerInvariant();
                Description = Description?.Trim() ?? "";
                Group = Group?.Trim() ?? "";
                Placeholder = Placeholder?.Trim() ?? "";
                Choices ??= new List<string>();
                if (Type == "choice" && Choices.Count == 0)
                    Type = "text";
            }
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

    /// <summary>
    /// Parsed <c>plugin.json</c> dependency spec: <c>Name</c>, <c>Name&gt;=1.2.0</c>,
    /// <c>Name&lt;2.0.0</c>, <c>Name=1.2.0</c>, <c>Name^1.2.0</c>, <c>Name~1.2</c>,
    /// <c>Name*</c> or a range <c>Name&gt;=1.2.0 &lt;2.0.0</c>. Several constraints may be
    /// separated by spaces or commas.
    /// </summary>
    internal sealed class PluginDependency
    {
        public string Name { get; private init; } = "";

        /// <summary>Original text from <c>plugin.json</c>; shown in load errors.</summary>
        public string Spec { get; private init; } = "";

        public string? MinimumVersion { get; private init; }
        public bool MinimumExclusive { get; private init; }
        public string? MaximumVersion { get; private init; }
        public bool MaximumExclusive { get; private init; }

        public bool IsVersionSatisfied(string? actual)
        {
            string version = string.IsNullOrWhiteSpace(actual) ? "0" : actual;
            if (MinimumVersion != null)
            {
                int compare = PluginVersion.Compare(version, MinimumVersion);
                if (compare < 0 || (compare == 0 && MinimumExclusive))
                    return false;
            }
            if (MaximumVersion != null)
            {
                int compare = PluginVersion.Compare(version, MaximumVersion);
                if (compare > 0 || (compare == 0 && MaximumExclusive))
                    return false;
            }
            return true;
        }

        /// <summary>Original spec so operators see exactly what <c>plugin.json</c> asked for.</summary>
        public string Describe() => string.IsNullOrWhiteSpace(Spec) ? Name : Spec;

        public static PluginDependency Parse(string? spec)
        {
            string text = (spec ?? "").Trim();
            if (text.Length == 0)
                return new PluginDependency();

            int cut = text.IndexOfAny(new[] { '>', '<', '=', '^', '~', '*', ' ', ',' });
            if (cut < 0)
                return new PluginDependency { Name = text, Spec = text };

            string name = text[..cut].Trim();
            string rest = text[cut..].Trim();
            string? minimum = null;
            string? maximum = null;
            bool minExclusive = false;
            bool maxExclusive = false;

            int index = 0;
            while (index < rest.Length)
            {
                if (char.IsWhiteSpace(rest[index]) || rest[index] == ',')
                {
                    index++;
                    continue;
                }

                char current = rest[index];
                string op;
                if (current is '>' or '<' or '=' or '^' or '~' or '*')
                {
                    if (current is '>' or '<' && index + 1 < rest.Length && rest[index + 1] == '=')
                    {
                        op = rest.Substring(index, 2);
                        index += 2;
                    }
                    else
                    {
                        op = current.ToString();
                        index++;
                    }
                }
                else
                {
                    // A bare version after the name is treated as a minimum.
                    op = ">=";
                }

                int start = index;
                while (index < rest.Length && !char.IsWhiteSpace(rest[index]) &&
                       rest[index] is not ('>' or '<' or '=' or '^' or '~' or '*' or ','))
                    index++;

                string value = rest[start..index].Trim();
                if (value.Length == 0 || value == "*")
                    continue;

                bool inclusive = op.EndsWith("=", StringComparison.Ordinal);
                if (op.StartsWith(">", StringComparison.Ordinal))
                {
                    minimum = value;
                    minExclusive = !inclusive;
                }
                else if (op.StartsWith("<", StringComparison.Ordinal))
                {
                    maximum = value;
                    maxExclusive = !inclusive;
                }
                else if (op == "^")
                {
                    minimum = value;
                    maximum = CaretUpperBound(value);
                    minExclusive = false;
                    maxExclusive = true;
                }
                else if (op == "~")
                {
                    minimum = value;
                    maximum = TildeUpperBound(value);
                    minExclusive = false;
                    maxExclusive = true;
                }
                else
                {
                    minimum = value;
                    maximum = value;
                    minExclusive = false;
                    maxExclusive = false;
                }
            }

            return new PluginDependency
            {
                Name = name,
                Spec = text,
                MinimumVersion = minimum,
                MinimumExclusive = minExclusive,
                MaximumVersion = maximum,
                MaximumExclusive = maxExclusive
            };
        }

        /// <summary>Caret range: bump the left-most non-zero component (<c>^1.2.3</c> → &lt;2.0.0).</summary>
        private static string CaretUpperBound(string version)
        {
            int[] parts = VersionNumbers(version);
            if (parts[0] > 0)
                return $"{parts[0] + 1}.0.0";
            if (parts[1] > 0)
                return $"0.{parts[1] + 1}.0";
            return $"0.0.{parts[2] + 1}";
        }

        /// <summary>Tilde range: same major.minor (<c>~1.2.3</c> → &lt;1.3.0, <c>~1</c> → &lt;2.0.0).</summary>
        private static string TildeUpperBound(string version)
        {
            int[] parts = VersionNumbers(version);
            return StripSuffix(version).IndexOf('.') >= 0
                ? $"{parts[0]}.{parts[1] + 1}.0"
                : $"{parts[0] + 1}.0.0";
        }

        private static string StripSuffix(string version)
        {
            string text = (version ?? "").Trim().TrimStart('v', 'V');
            int cut = text.IndexOfAny(new[] { '-', '+' });
            return cut >= 0 ? text[..cut] : text;
        }

        private static int[] VersionNumbers(string version)
        {
            string[] parts = StripSuffix(version).Split('.');
            var numbers = new int[3];
            for (int i = 0; i < parts.Length && i < 3; i++)
                numbers[i] = int.TryParse(parts[i], out int value) ? value : 0;
            return numbers;
        }
    }
}
