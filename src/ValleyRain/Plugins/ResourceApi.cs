#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>Reads embedded plugin resources and files under the plugin data directory.</summary>
    public interface IResourceService
    {
        bool Exists(string path);
        Stream? OpenRead(string path);
        string? ReadText(string path, Encoding? encoding = null);
        byte[]? ReadBytes(string path);
        IReadOnlyList<string> List(string? prefix = null);

        bool DataExists(string path);
        string? ReadDataText(string path);
        byte[]? ReadDataBytes(string path);
        bool WriteDataText(string path, string contents);
        bool WriteDataBytes(string path, byte[] contents);
        IReadOnlyList<string> ListData(string? prefix = null);
    }

    /// <summary>Simple JSON localization bundles from <c>lang/&lt;locale&gt;.json</c>.</summary>
    public interface ILocalizationService
    {
        string CurrentLocale { get; }
        bool SetLocale(string locale);
        string Get(string key, string fallback = "", params object[] args);
        IReadOnlyList<string> Keys { get; }
    }

    internal sealed class PluginResourceService : IResourceService
    {
        private readonly Assembly _assembly;
        private readonly string _dataDirectory;

        public PluginResourceService(Assembly assembly, string dataDirectory)
        {
            _assembly = assembly;
            _dataDirectory = dataDirectory;
        }

        public bool Exists(string path) => ResolveResource(path) != null;

        public Stream? OpenRead(string path)
        {
            string? name = ResolveResource(path);
            return name == null ? null : _assembly.GetManifestResourceStream(name);
        }

        public string? ReadText(string path, Encoding? encoding = null)
        {
            using Stream? stream = OpenRead(path);
            if (stream == null)
                return null;
            using var reader = new StreamReader(stream, encoding ?? Encoding.UTF8);
            return reader.ReadToEnd();
        }

        public byte[]? ReadBytes(string path)
        {
            using Stream? stream = OpenRead(path);
            if (stream == null)
                return null;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        public IReadOnlyList<string> List(string? prefix = null)
        {
            string filter = Normalize(prefix);
            return _assembly.GetManifestResourceNames()
                .Where(name => filter.Length == 0 ||
                               name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public bool DataExists(string path) => ResolveDataPath(path) is { } file && File.Exists(file);

        public string? ReadDataText(string path)
        {
            string? file = ResolveDataPath(path);
            return file != null && File.Exists(file) ? File.ReadAllText(file) : null;
        }

        public byte[]? ReadDataBytes(string path)
        {
            string? file = ResolveDataPath(path);
            return file != null && File.Exists(file) ? File.ReadAllBytes(file) : null;
        }

        public bool WriteDataText(string path, string contents)
        {
            string? file = ResolveDataPath(path);
            if (file == null)
                return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file) ?? _dataDirectory);
                string temp = file + ".tmp";
                File.WriteAllText(temp, contents ?? "");
                File.Move(temp, file, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not write plugin data '{path}': {ex.Message}");
                return false;
            }
        }

        public bool WriteDataBytes(string path, byte[] contents)
        {
            string? file = ResolveDataPath(path);
            if (file == null)
                return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file) ?? _dataDirectory);
                string temp = file + ".tmp";
                File.WriteAllBytes(temp, contents ?? Array.Empty<byte>());
                File.Move(temp, file, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not write plugin data '{path}': {ex.Message}");
                return false;
            }
        }

        public IReadOnlyList<string> ListData(string? prefix = null)
        {
            try
            {
                if (!Directory.Exists(_dataDirectory))
                    return Array.Empty<string>();
                string root = Path.GetFullPath(_dataDirectory);
                return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                    .Where(file => string.IsNullOrWhiteSpace(prefix) ||
                                   file.StartsWith(prefix!, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        private string? ResolveResource(string path)
        {
            string normalized = Normalize(path);
            if (normalized.Length == 0)
                return null;

            string[] names = _assembly.GetManifestResourceNames();
            return names.FirstOrDefault(name =>
                       string.Equals(name, normalized, StringComparison.OrdinalIgnoreCase)) ??
                   names.FirstOrDefault(name =>
                       name.EndsWith("." + normalized, StringComparison.OrdinalIgnoreCase));
        }

        private string? ResolveDataPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            try
            {
                string root = Path.GetFullPath(_dataDirectory);
                string full = Path.GetFullPath(Path.Combine(root, path.Replace('\\', '/')));
                if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                return full;
            }
            catch
            {
                return null;
            }
        }

        private static string Normalize(string? path) =>
            (path ?? "").Trim().Replace('\\', '.').Replace('/', '.');
    }

    internal sealed class PluginLocalizationService : ILocalizationService
    {
        private readonly IResourceService _resources;
        private readonly Dictionary<string, string> _strings = new(StringComparer.OrdinalIgnoreCase);
        private string _locale = "en";

        public PluginLocalizationService(IResourceService resources)
        {
            _resources = resources;
            Load(_locale);
        }

        public string CurrentLocale => _locale;

        public bool SetLocale(string locale)
        {
            string value = (locale ?? "").Trim();
            if (value.Length == 0)
                return false;
            if (!Load(value))
                return false;
            _locale = value;
            return true;
        }

        public string Get(string key, string fallback = "", params object[] args)
        {
            string value = _strings.TryGetValue(key ?? "", out string? text)
                ? text
                : (string.IsNullOrWhiteSpace(fallback) ? key ?? "" : fallback);
            try
            {
                return args.Length == 0 ? value : string.Format(value, args);
            }
            catch
            {
                return value;
            }
        }

        public IReadOnlyList<string> Keys =>
            _strings.Keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToArray();

        private bool Load(string locale)
        {
            string? json = _resources.ReadText($"lang/{locale}.json");
            if (json == null)
                json = _resources.ReadText($"lang/en.json");
            if (json == null)
                return false;

            try
            {
                Dictionary<string, string>? values =
                    JsonSerializer.Deserialize<Dictionary<string, string>>(json,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (values == null)
                    return false;
                _strings.Clear();
                foreach (var pair in values)
                    _strings[pair.Key] = pair.Value;
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not parse localization '{locale}': {ex.Message}");
                return false;
            }
        }
    }
}
