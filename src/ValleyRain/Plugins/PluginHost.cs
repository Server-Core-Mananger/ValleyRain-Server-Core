#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>State of a plugin package discovered on disk.</summary>
    public enum PluginStatus
    {
        Loaded,
        Disabled,
        Failed
    }

    /// <summary>One plugin entry reported by the <c>plugins</c> command and the TUI.</summary>
    public sealed class DiscoveredPlugin
    {
        public string Name { get; init; } = "";
        public string Version { get; init; } = "";

        /// <summary>Package stem (<c>ExamplePlugin</c> for <c>ExamplePlugin.vsp</c>).</summary>
        public string DirectoryName { get; init; } = "";

        /// <summary>Same as <see cref="DirectoryName"/>; kept so bundles can show their package.</summary>
        public string PackageName { get; init; } = "";

        /// <summary>Absolute path to the <c>.vsp</c> package.</summary>
        public string SourcePath { get; init; } = "";

        /// <summary>Writable directory for this plugin (<c>plugins/&lt;包&gt;/[插件名]/</c>).</summary>
        public string DataPath { get; init; } = "";

        public PluginStatus Status { get; init; }
        public string? Error { get; init; }
        public PluginManifest? Manifest { get; init; }
        public bool IsBundle { get; init; }
        public IReadOnlyList<string> Permissions { get; init; } = Array.Empty<string>();
        public string? UpdateUrl { get; init; }
    }

    /// <summary>A plugin instance that was loaded from a package.</summary>
    public sealed class LoadedPlugin
    {
        public string Name { get; init; } = "";
        public string Version { get; init; } = "";
        public string Author { get; init; } = "";

        /// <summary>Package stem this plugin came from.</summary>
        public string DirectoryName { get; init; } = "";

        /// <summary>Absolute path to the source package.</summary>
        public string SourcePath { get; init; } = "";

        public PluginManifest Manifest { get; init; } = new();
        public IValleyPlugin Instance { get; init; } = null!;
        public IReadOnlyList<ServerCommand> Commands => _commands;
        public bool IsBundle { get; init; }

        internal readonly List<ServerCommand> _commands = new();
        internal IPluginContext? Context { get; set; }
        internal PluginEvents? Events { get; set; }
        internal PluginPackageRuntime? Runtime { get; set; }
        internal PluginAccess? Access { get; set; }
        internal IPluginStorage? Storage { get; set; }
        internal IPluginMessaging? Messaging { get; set; }
        internal PluginServices? Services { get; set; }
        internal bool Initialized { get; set; }

        /// <summary>Writable plugin data directory.</summary>
        internal string FolderPath { get; set; } = "";

        public string DataPath => FolderPath;
    }

    /// <summary>
    /// Discovers, loads, unloads and hot-reloads <c>.vsp</c> plugin packages
    /// (ValleyRain 自有格式，ZIP 容器 + plugin.json 清单):
    /// <code>
    /// plugins/
    ///   ExamplePlugin.vsp       plugin.json + ExamplePlugin.dll (+ private deps)
    ///   ExamplePlugin/          writable data: config.json, data/
    /// </code>
    /// One package may declare several plugins (<c>plugins</c> array). They share a single
    /// collectible <see cref="PackageLoadContext"/>, which is reference counted so the load
    /// context is only unloaded after its last plugin is gone. That makes
    /// <c>plugins reload</c> safe for bundles.
    /// </summary>
    internal static class PluginHost
    {
        private static readonly List<LoadedPlugin> _loaded = new();
        private static readonly List<DiscoveredPlugin> _discovered = new();
        private static readonly List<PackageRecord> _records = new();

        public static IReadOnlyList<LoadedPlugin> Loaded => _loaded;
        public static IReadOnlyList<DiscoveredPlugin> Discovered => _discovered;
        public static bool LoadingEnabled { get; private set; } = true;
        public static string RootDirectory { get; private set; } = "";

        private sealed class EntryRecord
        {
            public string Name = "";
            public string Version = "";
            public PluginManifest Manifest = new();
            public bool ManifestDisabled;
            public string? DisabledReason;
        }

        private sealed class PackageRecord
        {
            public string JarPath = "";
            public string FileName = "";
            public string Stem = "";
            public PluginManifest Manifest = new();
            public List<EntryRecord> Entries = new();
            public bool Disabled;
            public string? DisabledReason;
            public bool Failed;
            public string? Failure;

            public IEnumerable<string> Dependencies =>
                Entries.SelectMany(entry => entry.Manifest.Dependencies)
                    .Concat(Manifest.Dependencies)
                    .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------------ install

        /// <summary>
        /// Copies a plugin package (<c>.zip</c> or <c>.vsp</c>) into the plugin root.
        /// Returns null on success and reports the installed package stem.
        /// </summary>
        public static string? Install(ServerConfig config, string packagePath, bool overwrite, out string? stem)
        {
            stem = null;
            if (!File.Exists(packagePath))
                return $"找不到插件包：{packagePath}";

            string root = RootDirectory.Length > 0 ? RootDirectory : config.Plugins.ResolvePluginsRoot();
            try
            {
                Directory.CreateDirectory(root);
            }
            catch (Exception ex)
            {
                return $"无法创建插件目录 {root}：{ex.Message}";
            }

            PluginManifest manifest = PluginPackage.ReadManifest(packagePath, Path.GetFileNameWithoutExtension(packagePath));
            string name = PluginPackage.SanitizeFolderName(
                string.IsNullOrWhiteSpace(manifest.Name)
                    ? Path.GetFileNameWithoutExtension(packagePath)
                    : manifest.Name);
            if (string.IsNullOrWhiteSpace(name))
                return "插件包文件名无效。";

            string target = Path.Combine(root, name + ".vsp");
            if (File.Exists(target) && !overwrite)
                return $"插件包已存在：{target}；使用 plugins update 覆盖，或先执行 plugins delete {name} confirm。";

            try
            {
                File.Copy(packagePath, target, overwrite: true);
            }
            catch (Exception ex)
            {
                return $"复制插件包失败：{ex.Message}";
            }

            stem = name;
            Log.Info("Plugins", $"Installed plugin package '{name}' from {packagePath}.");
            return null;
        }

        /// <summary>Overwrites an existing package file (used by <c>plugins update</c>).</summary>
        public static string? ReplacePackage(ServerConfig config, string stem, string packagePath)
        {
            string root = RootDirectory.Length > 0 ? RootDirectory : config.Plugins.ResolvePluginsRoot();
            string target = Path.Combine(root, stem + ".vsp");
            try
            {
                File.Copy(packagePath, target, overwrite: true);
                Log.Info("Plugins", $"Replaced package '{stem}' with {packagePath}.");
                return null;
            }
            catch (Exception ex)
            {
                return $"替换插件包失败：{ex.Message}";
            }
        }

        // ------------------------------------------------------------------ discovery
        public static void LoadAll(ServerConfig config)
        {
            _loaded.Clear();
            _discovered.Clear();
            _records.Clear();
            LoadingEnabled = config.Plugins.Enabled;
            RootDirectory = config.Plugins.ResolvePluginsRoot();

            if (!config.Plugins.Enabled)
            {
                Log.Info("Plugins", "Plugin loading is disabled in config.json.");
                return;
            }

            try
            {
                Directory.CreateDirectory(RootDirectory);
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not create plugins directory {RootDirectory}: {ex.Message}");
                return;
            }

            List<string> packages;
            try
            {
                packages = Directory.GetFiles(RootDirectory, "*.vsp", SearchOption.TopDirectoryOnly)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not enumerate {RootDirectory}: {ex.Message}");
                return;
            }

            if (packages.Count == 0)
            {
                Log.Info("Plugins", $"No plugin packages installed in {RootDirectory}.");
                return;
            }

            foreach (string path in packages)
                _records.Add(CreateRecord(path, config));

            foreach (PackageRecord record in SolveLoadOrder(_records))
            {
                if (record.Disabled)
                {
                    Log.Info("Plugins", $"Skipped disabled package '{record.Stem}' ({record.DisabledReason}).");
                    continue;
                }
                if (record.Failed)
                {
                    Log.Error("Plugins", $"{record.Stem}: {record.Failure}");
                    continue;
                }

                LoadRecord(record, config, startNow: false);
            }

            RefreshRows();
            LogSummary();
        }

        private static PackageRecord CreateRecord(string packagePath, ServerConfig config)
        {
            string fileName = Path.GetFileName(packagePath);
            string stem = Path.GetFileNameWithoutExtension(packagePath);
            PluginManifest manifest = PluginPackage.ReadManifest(packagePath, stem);
            var record = new PackageRecord
            {
                JarPath = packagePath,
                FileName = fileName,
                Stem = stem,
                Manifest = manifest
            };

            if (manifest.IsBundle)
            {
                foreach (PluginManifest.PluginEntry entry in manifest.Plugins)
                {
                    PluginManifest effective = manifest.ForEntry(entry);
                    record.Entries.Add(new EntryRecord
                    {
                        Name = effective.Name,
                        Version = effective.Version,
                        Manifest = effective,
                        ManifestDisabled = !entry.Enabled
                    });
                }
            }
            else
            {
                record.Entries.Add(new EntryRecord
                {
                    Name = string.IsNullOrWhiteSpace(manifest.Name) ? stem : manifest.Name,
                    Version = manifest.Version,
                    Manifest = manifest
                });
            }

            ApplyDisabledState(record, config);
            return record;
        }

        private static void ApplyDisabledState(PackageRecord record, ServerConfig config)
        {
            bool marker = File.Exists(record.JarPath + ".disabled");
            bool packageDisabled =
                config.Plugins.IsDisabled(record.Stem) ||
                config.Plugins.IsDisabled(record.FileName) ||
                marker;

            record.Disabled = packageDisabled;
            record.DisabledReason = marker
                ? ".disabled 标记文件"
                : packageDisabled ? "config.json Plugins.Disabled" : null;

            foreach (EntryRecord entry in record.Entries)
            {
                if (packageDisabled)
                    entry.DisabledReason = record.DisabledReason;
                else if (entry.ManifestDisabled)
                    entry.DisabledReason = "plugin.json 中标记为禁用";
                else
                    entry.DisabledReason = config.Plugins.IsDisabled(entry.Name)
                        ? "config.json Plugins.Disabled"
                        : null;
            }
        }

        private static List<PackageRecord> SolveLoadOrder(List<PackageRecord> records)
        {
            var byName = new Dictionary<string, PackageRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (PackageRecord record in records)
            {
                AddName(record.Stem, record);
                foreach (EntryRecord entry in record.Entries)
                    AddName(entry.Name, record);
            }

            void AddName(string name, PackageRecord record)
            {
                if (string.IsNullOrWhiteSpace(name))
                    return;
                if (byName.TryGetValue(name, out PackageRecord? existing))
                {
                    if (!ReferenceEquals(existing, record))
                    {
                        record.Failed = true;
                        record.Failure = $"插件名 '{name}' 重复";
                    }
                    return;
                }
                byName[name] = record;
            }

            var ordered = new List<PackageRecord>();
            var visited = new HashSet<PackageRecord>();
            var visiting = new HashSet<PackageRecord>();

            bool Visit(PackageRecord record, List<string> chain)
            {
                if (visited.Contains(record))
                    return true;
                if (!visiting.Add(record))
                {
                    record.Failed = true;
                    record.Failure = $"循环依赖：{string.Join(" -> ", chain)} -> {record.Stem}";
                    return false;
                }

                foreach (string dependency in record.Dependencies)
                {
                    string depName = SplitDependency(dependency, out _);
                    if (byName.TryGetValue(depName, out PackageRecord? dep) && !ReferenceEquals(dep, record))
                    {
                        if (!Visit(dep, chain.Append(record.Stem).ToList()))
                        {
                            record.Failed = true;
                            record.Failure ??= $"依赖 '{depName}' 无法加载";
                        }
                    }
                }

                visiting.Remove(record);
                visited.Add(record);
                ordered.Add(record);
                return !record.Failed;
            }

            foreach (PackageRecord record in records)
            {
                if (record.Disabled)
                    continue;
                Visit(record, new List<string>());
            }

            ordered.AddRange(records.Where(record => !ordered.Contains(record)));
            return ordered;
        }

        private static string SplitDependency(string dependency, out string? minimumVersion)
        {
            minimumVersion = null;
            if (string.IsNullOrWhiteSpace(dependency))
                return "";

            int index = dependency.IndexOf(">=", StringComparison.Ordinal);
            if (index < 0)
                return dependency.Trim();

            minimumVersion = dependency[(index + 2)..].Trim();
            return dependency[..index].Trim();
        }

        private static void LoadRecord(PackageRecord record, ServerConfig config, bool startNow)
        {
            if (!PluginVersion.IsAtLeast(Banner.Version, record.Manifest.MinimumServerVersion))
            {
                record.Failed = true;
                record.Failure = $"需要服务端版本 >= {record.Manifest.MinimumServerVersion}（当前 {Banner.Version}）";
                Log.Error("Plugins", $"{record.Stem}: {record.Failure}");
                return;
            }

            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (EntryRecord entry in record.Entries)
            {
                if (entry.DisabledReason != null)
                    skip.Add(entry.Name);
            }

            string packageData = Path.Combine(RootDirectory, record.Stem);
            List<LoadedPlugin> plugins = PluginPackage.LoadAll(
                record.JarPath,
                packageData,
                record.Manifest,
                skip,
                out string? error,
                out PluginPackageRuntime? runtime);

            if (error != null)
            {
                record.Failed = true;
                record.Failure = error;
                Log.Error("Plugins", $"Failed to load '{record.Stem}': {error}");
                return;
            }

            var available = new HashSet<string>(
                plugins.Select(plugin => plugin.Name).Concat(
                    _loaded.Where(plugin => !string.Equals(plugin.DirectoryName, record.Stem, StringComparison.OrdinalIgnoreCase))
                        .Select(plugin => plugin.Name)),
                StringComparer.OrdinalIgnoreCase);

            foreach (EntryRecord entry in record.Entries)
            {
                if (entry.DisabledReason != null)
                    continue;

                foreach (string dependency in entry.Manifest.Dependencies)
                {
                    string depName = SplitDependency(dependency, out string? minimum);
                    if (!available.Contains(depName))
                    {
                        record.Failed = true;
                        record.Failure = $"插件 '{entry.Name}' 缺少依赖 '{depName}'";
                        break;
                    }

                    LoadedPlugin? dep = plugins.FirstOrDefault(p =>
                        string.Equals(p.Name, depName, StringComparison.OrdinalIgnoreCase))
                        ?? _loaded.FirstOrDefault(p =>
                            string.Equals(p.Name, depName, StringComparison.OrdinalIgnoreCase));
                    if (dep != null && !PluginVersion.IsAtLeast(dep.Version, minimum))
                    {
                        record.Failed = true;
                        record.Failure = $"插件 '{entry.Name}' 依赖 '{depName}' 版本需 >= {minimum}（当前 {dep.Version}）";
                        break;
                    }
                }

                if (record.Failed)
                    break;
            }

            if (record.Failed)
            {
                foreach (LoadedPlugin plugin in plugins)
                    Unload(plugin, callShutdown: false);
                Log.Error("Plugins", $"{record.Stem}: {record.Failure}");
                return;
            }

            foreach (LoadedPlugin plugin in plugins)
            {
                plugin.Runtime = runtime;
                plugin.Access = new PluginAccess(plugin.Name, plugin.Manifest.Permissions);
                WarnPermissions(plugin);
                _loaded.Add(plugin);
                Log.Info("Plugins", $"Loaded {plugin.Name} v{plugin.Version} from {record.FileName}.");
                if (startNow)
                    StartPlugin(plugin);
            }
        }

        private static void WarnPermissions(LoadedPlugin plugin)
        {
            if (!PluginPermissions.IsExplicit(plugin.Manifest.Permissions))
            {
                Log.Warn("Plugins",
                    $"插件 '{plugin.Name}' 的 plugin.json 未声明 permissions，已按兼容模式授予全部权限；" +
                    "建议补充 permissions（chat/players/world/commands/commands.admin/*）。");
                return;
            }
            PluginPermissions.WarnUnknown(plugin.Name, plugin.Manifest.Permissions);
        }

        private static void RefreshRows()
        {
            _discovered.Clear();
            foreach (PackageRecord record in _records)
            {
                foreach (EntryRecord entry in record.Entries)
                {
                    PluginStatus status;
                    string? error = null;
                    if (record.Disabled)
                    {
                        status = PluginStatus.Disabled;
                        error = record.DisabledReason;
                    }
                    else if (record.Failed)
                    {
                        status = PluginStatus.Failed;
                        error = record.Failure;
                    }
                    else
                    {
                        LoadedPlugin? loaded = FindLoadedExact(entry.Name);
                        if (loaded != null)
                        {
                            status = PluginStatus.Loaded;
                        }
                        else if (entry.DisabledReason != null)
                        {
                            status = PluginStatus.Disabled;
                            error = entry.DisabledReason;
                        }
                        else
                        {
                            status = PluginStatus.Failed;
                            error = record.Failure ?? "未加载（初始化失败或包内缺少入口类型）";
                        }
                    }

                    _discovered.Add(new DiscoveredPlugin
                    {
                        Name = entry.Name,
                        Version = entry.Version,
                        DirectoryName = record.Stem,
                        PackageName = record.Stem,
                        SourcePath = record.JarPath,
                        DataPath = DataDirectoryFor(record, entry.Name),
                        Status = status,
                        Error = error,
                        Manifest = entry.Manifest,
                        IsBundle = record.Manifest.IsBundle,
                        Permissions = entry.Manifest.Permissions,
                        UpdateUrl = entry.Manifest.UpdateUrl
                    });
                }
            }
        }

        private static string DataDirectoryFor(PackageRecord record, string pluginName) =>
            record.Manifest.IsBundle
                ? Path.Combine(RootDirectory, record.Stem, PluginPackage.SanitizeFolderName(pluginName))
                : Path.Combine(RootDirectory, record.Stem);

        private static LoadedPlugin? FindLoadedExact(string name) =>
            _loaded.FirstOrDefault(plugin => string.Equals(plugin.Name, name, StringComparison.OrdinalIgnoreCase));

        private static void LogSummary()
        {
            int loaded = _discovered.Count(plugin => plugin.Status == PluginStatus.Loaded);
            int disabled = _discovered.Count(plugin => plugin.Status == PluginStatus.Disabled);
            int failed = _discovered.Count(plugin => plugin.Status == PluginStatus.Failed);
            Log.Info("Plugins", $"Discovered {_discovered.Count} plugin(s) in {_discovered.Select(p => p.PackageName).Distinct().Count()} package(s) " +
                $"in {RootDirectory}: {loaded} enabled, {disabled} disabled, {failed} failed.");
        }

        // ------------------------------------------------------------------ lifecycle

        public static void StartAll(int port)
        {
            foreach (LoadedPlugin plugin in _loaded.ToArray())
                StartPlugin(plugin);

            ServerEvents.RaiseServerStarted(new ServerStartedEventArgs
            {
                Port = port,
                WorldFolder = SaveManager.ActiveWorldFolder
            });
        }

        private static bool StartPlugin(LoadedPlugin plugin)
        {
            if (plugin.Initialized)
                return true;

            try
            {
                var events = new PluginEvents(plugin.Name);
                var context = new PluginContext(plugin, events);
                plugin.Events = events;
                plugin.Context = context;
                plugin.Storage = context.Storage;
                plugin.Messaging = context.Messaging;
                plugin.Services = context.ServiceRegistry;

                PluginMetrics.Register(plugin.Name);
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    plugin.Instance.Initialize(context);
                    stopwatch.Stop();
                    PluginMetrics.RecordLoad(plugin.Name, stopwatch.Elapsed.TotalMilliseconds);
                }
                catch (Exception initializeError)
                {
                    stopwatch.Stop();
                    PluginMetrics.RecordLoadError(plugin.Name, stopwatch.Elapsed.TotalMilliseconds, initializeError);
                    throw;
                }

                plugin.Initialized = true;
                Log.Info("Plugins", $"Initialized {plugin.Name} v{plugin.Version}.");
                return true;
            }
            catch (Exception ex)
            {
                plugin.Initialized = false;
                Log.Error("Plugins", $"Plugin '{plugin.Name}' failed to initialize; unloading it", ex);
                Unload(plugin, callShutdown: false);
                PackageRecord? record = _records.FirstOrDefault(r =>
                    string.Equals(r.Stem, plugin.DirectoryName, StringComparison.OrdinalIgnoreCase));
                if (record != null && !record.Failed)
                {
                    record.Failed = true;
                    record.Failure = $"插件 '{plugin.Name}' 初始化失败：{ex.Message}";
                }
                RefreshRows();
                return false;
            }
        }

        private static void Unload(LoadedPlugin plugin, bool callShutdown)
        {
            if (callShutdown && plugin.Initialized)
            {
                try
                {
                    plugin.Instance.Shutdown();
                }
                catch (Exception ex)
                {
                    Log.Warn("Plugins", $"Plugin '{plugin.Name}' threw during shutdown: {ex.Message}");
                }
            }

            try { plugin.Storage?.Flush(); } catch { }
            try { (plugin.Messaging as IDisposable)?.Dispose(); } catch { }
            try { plugin.Events?.Dispose(); } catch { }
            try { plugin.Services?.Dispose(); } catch { }
            PluginScheduler.CancelAll(plugin.Name);
            PluginMetrics.Forget(plugin.Name);

            foreach (ServerCommand command in plugin.Commands)
                Program.CommandRegistry.Unregister(command);
            plugin._commands.Clear();

            plugin.Initialized = false;
            plugin.Events = null;
            plugin.Context = null;
            plugin.Storage = null;
            plugin.Messaging = null;
            plugin.Services = null;
            _loaded.Remove(plugin);
            try { plugin.Runtime?.Release(); } catch { }
        }

        public static void ShutdownAll()
        {
            foreach (LoadedPlugin plugin in _loaded.ToArray())
                Unload(plugin, callShutdown: true);
        }

        // ------------------------------------------------------------------ management

        public static LoadedPlugin? FindLoaded(string name) =>
            _loaded.FirstOrDefault(plugin =>
                string.Equals(plugin.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(plugin.DirectoryName, name, StringComparison.OrdinalIgnoreCase));

        public static DiscoveredPlugin? FindDiscovered(string name) =>
            _discovered.FirstOrDefault(plugin =>
                string.Equals(plugin.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(plugin.DirectoryName, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(plugin.PackageName, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Hot-reloads the whole package that contains <paramref name="name"/>.</summary>
        public static string? Reload(ServerConfig config, string name)
        {
            DiscoveredPlugin? entry = FindDiscovered(name);
            if (entry == null)
                return $"找不到插件 '{name}'。";

            string stem = entry.PackageName;
            UnloadPackage(stem);
            _records.RemoveAll(record => string.Equals(record.Stem, stem, StringComparison.OrdinalIgnoreCase));

            string packagePath = Path.Combine(RootDirectory, stem + ".vsp");
            if (!File.Exists(packagePath))
                return $"找不到插件包：{packagePath}";

            PackageRecord record = CreateRecord(packagePath, config);
            _records.Add(record);
            if (record.Disabled)
            {
                RefreshRows();
                return $"插件包 '{stem}' 当前已禁用，先执行 plugins enable {name}。";
            }

            LoadRecord(record, config, startNow: true);
            RefreshRows();
            return record.Failed
                ? $"重载 '{stem}' 失败：{record.Failure}"
                : null;
        }

        public static string ReloadAll(ServerConfig config)
        {
            string[] stems = _records.Select(record => record.Stem)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var failures = new List<string>();
            foreach (string stem in stems)
            {
                string? error = Reload(config, stem);
                if (error != null)
                    failures.Add(error);
            }

            return failures.Count == 0
                ? $"已重载 {stems.Length} 个插件包。"
                : $"重载 {stems.Length} 个插件包，{failures.Count} 个失败：{string.Join("；", failures)}";
        }

        /// <summary>Loads (or reloads) a package that was just installed.</summary>
        public static string? LoadInstalled(ServerConfig config, string stem)
        {
            _records.RemoveAll(record => string.Equals(record.Stem, stem, StringComparison.OrdinalIgnoreCase));
            foreach (string path in Directory.GetFiles(RootDirectory, stem + ".vsp"))
            {
                PackageRecord record = CreateRecord(path, config);
                _records.Add(record);
                if (record.Disabled)
                {
                    RefreshRows();
                    return $"插件包 '{stem}' 已安装但处于禁用状态（{record.DisabledReason}）。";
                }

                LoadRecord(record, config, startNow: true);
                RefreshRows();
                return record.Failed ? $"加载 '{stem}' 失败：{record.Failure}" : null;
            }

            return $"找不到插件包 {stem}.vsp。";
        }

        public static string? SetEnabled(ServerConfig config, string name, bool enabled)
        {
            DiscoveredPlugin? entry = FindDiscovered(name);
            if (entry == null)
                return $"找不到插件 '{name}'。";

            PackageRecord? record = _records.FirstOrDefault(r =>
                string.Equals(r.Stem, entry.PackageName, StringComparison.OrdinalIgnoreCase));
            if (record == null)
                return $"找不到插件包 '{entry.PackageName}'。";

            bool packageLevel = string.Equals(name, record.Stem, StringComparison.OrdinalIgnoreCase) ||
                                !record.Manifest.IsBundle;

            config.Plugins.Disabled.RemoveAll(item =>
                (enabled && (string.Equals(item, name, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(item, record.Stem, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(item, record.FileName, StringComparison.OrdinalIgnoreCase))) ||
                (!enabled && false));

            if (!enabled)
                config.Plugins.Disabled.Add(packageLevel ? record.Stem : entry.Name);

            if (enabled)
            {
                string marker = record.JarPath + ".disabled";
                if (File.Exists(marker))
                {
                    try { File.Delete(marker); }
                    catch (Exception ex) { return $"无法移除 .disabled 标记：{ex.Message}"; }
                }
            }

            ApplyDisabledState(record, config);

            if (!enabled)
            {
                if (packageLevel)
                {
                    UnloadPackage(record.Stem);
                }
                else
                {
                    LoadedPlugin? running = FindLoadedExact(entry.Name);
                    if (running != null)
                        Unload(running, callShutdown: true);
                }
            }
            else
            {
                // Re-read permissions/entries from disk and start the package.
                UnloadPackage(record.Stem);
                _records.Remove(record);
                PackageRecord fresh = CreateRecord(record.JarPath, config);
                _records.Add(fresh);
                if (!fresh.Disabled)
                    LoadRecord(fresh, config, startNow: true);
            }

            if (!ConfigLoader.Save())
                Log.Warn("Plugins", "Could not persist Plugins.Disabled to config.json.");

            RefreshRows();
            Log.Info("Plugins", $"{(enabled ? "Enabled" : "Disabled")} plugin '{(packageLevel ? record.Stem : entry.Name)}'.");
            return null;
        }

        /// <summary>
        /// Deletes a plugin package (<c>.vsp</c>) from disk. The plugin is shut down first; its
        /// writable data folder is intentionally kept so reinstalling it restores the same settings.
        /// </summary>
        public static string? Delete(ServerConfig config, string name)
        {
            DiscoveredPlugin? entry = FindDiscovered(name);
            if (entry == null)
                return $"找不到插件 '{name}'。";

            PackageRecord? record = _records.FirstOrDefault(r =>
                string.Equals(r.Stem, entry.PackageName, StringComparison.OrdinalIgnoreCase));

            UnloadPackage(entry.PackageName);

            string packagePath = record?.JarPath ?? Path.Combine(RootDirectory, entry.PackageName + ".vsp");
            try
            {
                if (File.Exists(packagePath))
                    File.Delete(packagePath);
                if (File.Exists(packagePath + ".disabled"))
                    File.Delete(packagePath + ".disabled");
            }
            catch (Exception ex)
            {
                return $"删除 '{entry.Name}' 失败：{ex.Message}";
            }

            config.Plugins.Disabled.RemoveAll(item =>
                string.Equals(item, entry.PackageName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item, entry.Name, StringComparison.OrdinalIgnoreCase));
            _records.RemoveAll(r => string.Equals(r.Stem, entry.PackageName, StringComparison.OrdinalIgnoreCase));

            if (!ConfigLoader.Save())
                Log.Warn("Plugins", "Could not persist Plugins.Disabled to config.json.");

            RefreshRows();
            Log.Info("Plugins", $"Deleted plugin package '{entry.PackageName}' ({packagePath}); data folder kept.");
            return null;
        }

        private static void UnloadPackage(string stem)
        {
            foreach (LoadedPlugin plugin in _loaded
                         .Where(plugin => string.Equals(plugin.DirectoryName, stem, StringComparison.OrdinalIgnoreCase))
                         .ToArray())
            {
                Unload(plugin, callShutdown: true);
            }
        }

        // ------------------------------------------------------------------ context

        private sealed class PluginContext : IPluginContext
        {
            private readonly LoadedPlugin _plugin;
            private readonly PluginAccess _access;
            private readonly PluginLogger _logger;
            private readonly PluginEvents _events;
            private readonly PluginGameApi _game;
            private readonly PluginPlayerService _players;
            private readonly PluginWorldService _world;
            private readonly PluginItemService _items;
            private readonly PluginFarmService _farm;
            private readonly PluginNpcService _npcs;
            private readonly PluginQuestService _quests;
            private readonly PluginRecipeService _recipes;
            private readonly PluginServices _services;
            private readonly PluginSchedulerService _scheduler;
            private readonly PluginCommandService _commands;

            public PluginContext(LoadedPlugin plugin, PluginEvents events)
            {
                _plugin = plugin;
                _events = events;
                PluginDirectory = plugin.FolderPath;
                DataDirectory = Path.Combine(plugin.FolderPath, "data");
                _access = plugin.Access ?? new PluginAccess(plugin.Name, plugin.Manifest.Permissions);
                _logger = new PluginLogger(plugin.Name);
                _players = new PluginPlayerService(_access);
                _world = new PluginWorldService(_access);
                _items = new PluginItemService();
                _farm = new PluginFarmService(_access);
                _npcs = new PluginNpcService();
                _quests = new PluginQuestService(_access, _players);
                _recipes = new PluginRecipeService(_access, _players);
                _services = new PluginServices(plugin.Name);
                _scheduler = new PluginSchedulerService(plugin.Name);
                _game = new PluginGameApi(_access, _players, _world, _scheduler);
                _commands = new PluginCommandService(plugin, _access);
                Storage = new PluginStorage(DataDirectory, plugin.Name);
                Messaging = new PluginMessaging(plugin.Name);
            }

            public string PluginName => _plugin.Name;
            public string PluginDirectory { get; }
            public string DataDirectory { get; }
            public PluginManifest Manifest => _plugin.Manifest;
            public IPluginLogger Logger => _logger;
            public IServerInfo Server => new ServerInfoSnapshot();
            public IPluginEvents Events => _events;
            public IPlayerService Players => _players;
            public IWorldService World => _world;
            public IItemService Items => _items;
            public IFarmService Farm => _farm;
            public INpcService Npcs => _npcs;
            public IQuestService Quests => _quests;
            public IRecipeService Recipes => _recipes;
            public IPluginServiceRegistry Services => _services;
            internal PluginServices ServiceRegistry => _services;
            public IPluginMetrics Metrics => PluginMetrics.SnapshotOrEmpty(_plugin.Name);
            public ISchedulerService Scheduler => _scheduler;
            public ICommandService Commands => _commands;
            public IPluginMessaging Messaging { get; }
            public IPluginStorage Storage { get; }
            public IGameApi Game => _game;

            public IReadOnlyList<string> LoadedPlugins =>
                PluginHost.Loaded.Select(plugin => plugin.Name).ToArray();

            public IReadOnlyList<string> Permissions => _access.Granted.OrderBy(value => value).ToArray();

            public bool HasPermission(string permission) => _access.Has(permission);

            public void RegisterCommand(
                string name,
                string usage,
                string description,
                Action<PluginCommandContext> handler,
                CommandPermission permission = CommandPermission.Player,
                params string[] aliases) =>
                _commands.Register(name, usage, description, handler, permission, aliases);

            public void BroadcastChat(string message)
            {
                if (!_access.Has(PluginPermissions.Chat))
                {
                    _logger.Warn(_access.Denied(PluginPermissions.Chat));
                    return;
                }
                ServerChat.Broadcast(message);
            }

            public T GetConfig<T>(string fileName = "config.json") where T : new()
            {
                string path = ResolveConfigPath(fileName);
                try
                {
                    if (!File.Exists(path))
                    {
                        var fresh = new T();
                        SaveConfig(fresh, fileName);
                        return fresh;
                    }

                    var options = new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        ReadCommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    };
                    return JsonSerializer.Deserialize<T>(File.ReadAllText(path), options) ?? new T();
                }
                catch (Exception ex)
                {
                    _logger.Warn($"Could not read {fileName}: {ex.Message}. Using defaults.");
                    return new T();
                }
            }

            public bool SaveConfig<T>(T config, string fileName = "config.json")
            {
                string path = ResolveConfigPath(fileName);
                try
                {
                    Directory.CreateDirectory(PluginDirectory);
                    string temp = path + ".tmp";
                    File.WriteAllText(temp, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(temp, path, overwrite: true);
                    return true;
                }
                catch (Exception ex)
                {
                    _logger.Warn($"Could not write {fileName}: {ex.Message}");
                    return false;
                }
            }

            private string ResolveConfigPath(string fileName) =>
                Path.Combine(PluginDirectory, string.IsNullOrWhiteSpace(fileName) ? "config.json" : fileName);
        }

        private sealed class PluginSchedulerService : ISchedulerService
        {
            private readonly string _plugin;

            public PluginSchedulerService(string plugin)
            {
                _plugin = plugin;
            }

            public Guid Schedule(TimeSpan interval, Action action) => PluginScheduler.Schedule(_plugin, interval, Guard(action));
            public Guid ScheduleDaily(Action action) => PluginScheduler.ScheduleDaily(_plugin, Guard(action));
            public Guid ScheduleOnce(TimeSpan delay, Action action) => PluginScheduler.ScheduleOnce(_plugin, delay, Guard(action));
            public bool Cancel(Guid id) => PluginScheduler.Cancel(_plugin, id);
            public void CancelAll() => PluginScheduler.CancelAll(_plugin);
            public int Count => PluginScheduler.CountFor(_plugin);

            private Action Guard(Action action) => () =>
            {
                PluginMetrics.RecordTask(_plugin);
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    PluginMetrics.RecordTaskError(_plugin, ex);
                    throw;
                }
            };
        }

        private sealed class PluginCommandService : ICommandService
        {
            private readonly LoadedPlugin _plugin;
            private readonly PluginAccess _access;

            public PluginCommandService(LoadedPlugin plugin, PluginAccess access)
            {
                _plugin = plugin;
                _access = access;
            }

            public void Register(
                string name,
                string usage,
                string description,
                Action<PluginCommandContext> handler,
                CommandPermission permission = CommandPermission.Player,
                params string[] aliases)
            {
                if (!TryRegister(name, usage, description, handler, permission, aliases))
                    Log.Warn("Plugins", $"Plugin '{_plugin.Name}' could not register command '{name}' (name or alias already in use).");
            }

            public bool TryRegister(
                string name,
                string usage,
                string description,
                Action<PluginCommandContext> handler,
                CommandPermission permission = CommandPermission.Player,
                params string[] aliases)
            {
                if (string.IsNullOrWhiteSpace(name) || handler == null)
                    return false;

                if (Program.CommandRegistry.Find(name) != null)
                    return false;

                string[] safeAliases = aliases ?? Array.Empty<string>();
                foreach (string alias in safeAliases)
                {
                    if (!string.IsNullOrWhiteSpace(alias) && Program.CommandRegistry.Find(alias) != null)
                        return false;
                }

                var command = new ServerCommand(
                    name,
                    usage,
                    description,
                    context =>
                    {
                        PluginMetrics.RecordCommand(_plugin.Name);
                        try
                        {
                            handler(new PluginCommandContext(context));
                        }
                        catch (Exception ex)
                        {
                            PluginMetrics.RecordCommandError(_plugin.Name, ex);
                            throw;
                        }
                    },
                    permission,
                    CommandScope.All,
                    safeAliases);

                Program.CommandRegistry.Register(command);
                _plugin._commands.Add(command);
                Log.Debug("Plugins", $"{_plugin.Name} registered command '{name}'.");
                return true;
            }

            public bool Exists(string name) =>
                !string.IsNullOrWhiteSpace(name) && Program.CommandRegistry.Find(name) != null;

            public bool Unregister(string name)
            {
                ServerCommand? command = _plugin._commands.FirstOrDefault(c =>
                    string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
                if (command == null)
                    return false;

                Program.CommandRegistry.Unregister(command);
                _plugin._commands.Remove(command);
                return true;
            }

            public string Execute(string commandLine)
            {
                string? denied = PluginCommandGuard.Check(commandLine, _access);
                if (denied != null)
                    return denied;

                string line = (commandLine ?? "").Trim().TrimStart('/');
                if (line.Length == 0)
                    return "";

                var output = new StringCommandOutput();
                Program.ExecuteCommand(line, CommandSource.Console, "Plugin:" + _plugin.Name, 0, output);
                return output.ToString();
            }

            public IReadOnlyList<string> Names =>
                _plugin._commands.Select(command => command.Name).ToArray();
        }
    }
}
