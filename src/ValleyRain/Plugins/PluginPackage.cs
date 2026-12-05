#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>
    /// One <c>.vsp</c> package at runtime. Several bundled plugins may share it, so the
    /// collectible <see cref="PackageLoadContext"/> is reference counted: it is unloaded
    /// only after the last plugin that came out of it has been unloaded.
    /// </summary>
    internal sealed class PluginPackageRuntime
    {
        private int _references;

        public PluginPackageRuntime(string packagePath, string stem, PluginManifest manifest, PackageLoadContext context)
        {
            PackagePath = packagePath;
            Stem = stem;
            Manifest = manifest;
            Context = context;
        }

        public string PackagePath { get; }
        public string Stem { get; }
        public PluginManifest Manifest { get; }
        public PackageLoadContext Context { get; }

        public void AddReference() => _references++;

        /// <summary>Drops one reference; unloads the load context once nobody uses it.</summary>
        public void Release()
        {
            if (_references > 0)
                _references--;
            if (_references > 0)
                return;

            try { Context.Unload(); }
            catch (Exception ex) { Log.Warn("Plugins", $"Could not unload package '{Stem}': {ex.Message}"); }
        }
    }

    /// <summary>
    /// ValleyRain 自有插件包格式 <c>.vsp</c>。
    ///
    /// 它是一个 ZIP 容器（和 .jar / .nupkg 同类的打包方式，但不是改名的 jar），
    /// 内部结构由我们自己的规范定义：
    /// <code>
    /// MyPlugin.vsp
    ///   plugin.json     清单（可选）
    ///   MyPlugin.dll    插件程序集（可附带私有依赖 DLL）
    /// </code>
    /// 一个包可以声明多个插件（清单里的 <c>plugins</c> 数组），它们共享同一个
    /// 可回收 AssemblyLoadContext，因此替换 .vsp 后可以直接热重载，无需重启服务端。
    /// 可写数据位于 <c>plugins/MyPlugin/</c>（单插件包）或
    /// <c>plugins/MyPlugin/&lt;插件名&gt;/</c>（多插件包）。
    /// </summary>
    internal static class PluginPackage
    {
        public const string Extension = ".vsp";

        private static readonly HashSet<string> HostAssemblies = new(StringComparer.OrdinalIgnoreCase)
        {
            "ValleyRain",
            "Stardew Valley",
            "StardewValley.GameData",
            "MonoGame.Framework",
            "xTile",
            "Lidgren.Network"
        };

        public static PluginManifest ReadManifest(string packagePath, string fallbackName)
        {
            try
            {
                using ZipArchive zip = ZipFile.OpenRead(packagePath);
                ZipArchiveEntry? entry = zip.GetEntry("plugin.json");
                if (entry == null)
                    return new PluginManifest { Name = fallbackName };

                using var reader = new StreamReader(entry.Open());
                string json = reader.ReadToEnd();
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                };
                PluginManifest? manifest = JsonSerializer.Deserialize<PluginManifest>(json, options);
                if (manifest == null)
                    return new PluginManifest { Name = fallbackName };

                if (string.IsNullOrWhiteSpace(manifest.Name))
                    manifest.Name = fallbackName;
                manifest.Normalize();
                return manifest;
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not read plugin.json from '{Path.GetFileName(packagePath)}': {ex.Message}");
                return new PluginManifest { Name = fallbackName };
            }
        }

        /// <summary>
        /// Loads every enabled plugin declared by the package into one shared load context.
        /// Returns an empty list (with <paramref name="error"/> set) when nothing could be loaded.
        /// </summary>
        public static List<LoadedPlugin> LoadAll(
            string packagePath,
            string packageDataDirectory,
            PluginManifest manifest,
            ISet<string>? skipNames,
            out string? error,
            out PluginPackageRuntime? runtime)
        {
            error = null;
            runtime = null;
            string fileName = Path.GetFileName(packagePath);
            string stem = Path.GetFileNameWithoutExtension(packagePath);
            var loaded = new List<LoadedPlugin>();

            try
            {
                using ZipArchive zip = ZipFile.OpenRead(packagePath);
                var assemblies = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    if (entry.Name.Length == 0 || !entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        continue;

                    using Stream stream = entry.Open();
                    using var buffer = new MemoryStream();
                    stream.CopyTo(buffer);
                    assemblies[Path.GetFileNameWithoutExtension(entry.Name)] = buffer.ToArray();
                }

                if (assemblies.Count == 0)
                {
                    error = "插件包中没有 DLL";
                    return loaded;
                }

                var context = new PackageLoadContext(fileName, assemblies);
                var types = new List<Type>();
                foreach (var pair in assemblies)
                {
                    if (HostAssemblies.Contains(pair.Key))
                        continue;

                    try
                    {
                        Assembly assembly = context.LoadFromBytes(pair.Value);
                        types.AddRange(GetLoadableTypes(assembly));
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Plugins", $"{fileName}: could not load '{pair.Key}.dll': {ex.Message}");
                    }
                }

                var candidates = types
                    .Where(type => typeof(IValleyPlugin).IsAssignableFrom(type) &&
                                   !type.IsAbstract && !type.IsInterface &&
                                   type.GetConstructor(Type.EmptyTypes) != null)
                    .ToList();

                var resolved = new List<(Type Type, PluginManifest Manifest)>();
                if (manifest.Plugins.Count > 0)
                {
                    for (int index = 0; index < manifest.Plugins.Count; index++)
                    {
                        PluginManifest.PluginEntry entry = manifest.Plugins[index];
                        string declaredName = !string.IsNullOrWhiteSpace(entry.Name)
                            ? entry.Name
                            : !string.IsNullOrWhiteSpace(entry.EntryType)
                                ? entry.EntryType.Split('.').Last()
                                : stem + "#" + (index + 1);

                        if (!entry.Enabled || (skipNames != null && skipNames.Contains(declaredName)))
                            continue;

                        Type? type = candidates.FirstOrDefault(candidate =>
                            string.Equals(candidate.FullName, entry.EntryType, StringComparison.Ordinal));
                        if (type == null)
                        {
                            Log.Warn("Plugins", $"{fileName}: 找不到入口类型 '{entry.EntryType}'，跳过该子插件。");
                            continue;
                        }

                        resolved.Add((type, manifest.ForEntry(entry)));
                    }

                    // Every bundled plugin was disabled individually: that is a valid state,
                    // not a load failure.
                    if (resolved.Count == 0 && candidates.Count > 0)
                    {
                        context.Unload();
                        return loaded;
                    }
                }
                else
                {
                    Type? entryType = null;
                    if (!string.IsNullOrWhiteSpace(manifest.EntryType))
                    {
                        entryType = candidates.FirstOrDefault(type =>
                            string.Equals(type.FullName, manifest.EntryType, StringComparison.Ordinal));
                    }

                    entryType ??= candidates.FirstOrDefault();
                    if (entryType != null)
                        resolved.Add((entryType, manifest));
                }

                if (resolved.Count == 0)
                {
                    context.Unload();
                    error = string.IsNullOrWhiteSpace(manifest.EntryType) && manifest.Plugins.Count == 0
                        ? "插件包中没有找到 IValleyPlugin 实现"
                        : "找不到可加载的插件入口类型";
                    return loaded;
                }

                runtime = new PluginPackageRuntime(packagePath, stem, manifest, context);
                bool single = !manifest.IsBundle;
                foreach ((Type type, PluginManifest effective) in resolved)
                {
                    var instance = (IValleyPlugin)Activator.CreateInstance(type)!;
                    string name = !string.IsNullOrWhiteSpace(effective.Name)
                        ? effective.Name
                        : !string.IsNullOrWhiteSpace(instance.Name)
                            ? instance.Name
                            : stem;

                    string dataDirectory = single
                        ? packageDataDirectory
                        : Path.Combine(packageDataDirectory, SanitizeFolderName(name));

                    Directory.CreateDirectory(dataDirectory);

                    var plugin = new LoadedPlugin
                    {
                        Name = name,
                        Version = string.IsNullOrWhiteSpace(effective.Version) ? instance.Version : effective.Version,
                        Author = string.IsNullOrWhiteSpace(effective.Author) ? instance.Author : effective.Author,
                        DirectoryName = stem,
                        SourcePath = packagePath,
                        Manifest = effective,
                        Instance = instance,
                        Runtime = runtime,
                        FolderPath = dataDirectory,
                        IsBundle = !single
                    };

                    runtime.AddReference();
                    loaded.Add(plugin);
                }

                return loaded;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return loaded;
            }
        }

        /// <summary>Removes characters Windows rejects in directory names.</summary>
        internal static string SanitizeFolderName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = (name ?? "").Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            string cleaned = new string(chars).Trim();
            return cleaned.Length == 0 ? "plugin" : cleaned;
        }

        private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.Where(type => type != null).Select(type => type!);
            }
            catch
            {
                return Array.Empty<Type>();
            }
        }
    }

    /// <summary>
    /// Collectible load context backed by assemblies read out of a .vsp package.
    /// Host assemblies (ValleyRain, game DLLs, BCL) resolve to the loaded copies.
    /// </summary>
    internal sealed class PackageLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, byte[]> _assemblies;

        public PackageLoadContext(string displayName, Dictionary<string, byte[]> assemblies)
            : base("Vsp:" + displayName, isCollectible: true)
        {
            _assemblies = assemblies;
        }

        public Assembly LoadFromBytes(byte[] bytes) => LoadFromStream(new MemoryStream(bytes));

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            foreach (Assembly loaded in Default.Assemblies)
            {
                if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                    return loaded;
            }

            if (assemblyName.Name != null && _assemblies.TryGetValue(assemblyName.Name, out byte[]? bytes))
                return LoadFromBytes(bytes);

            return null;
        }
    }
}
