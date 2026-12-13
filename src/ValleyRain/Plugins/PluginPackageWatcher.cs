#pragma warning disable SYSLIB0050

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace ValleyRain
{
    /// <summary>
    /// Watches <c>plugins/*.vsp</c> and hot-reloads changed packages on the simulation
    /// thread. Enabled by <c>Plugins.AutoReload</c>; changes are debounced so a package
    /// being copied is reloaded once, after the write settles.
    /// </summary>
    internal static class PluginPackageWatcher
    {
        private const int DebounceMs = 750;
        private const int SuppressMs = 2500;

        private static readonly object Sync = new();
        private static readonly HashSet<string> Pending = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, long> SuppressedUntil =
            new(StringComparer.OrdinalIgnoreCase);

        private static FileSystemWatcher? _watcher;
        private static readonly List<FileSystemWatcher> _developmentWatchers = new();
        private static Timer? _timer;
        private static int _flushing;

        public static void Start()
        {
            if (_watcher != null || PluginHost.RootDirectory.Length == 0)
                return;
            if (!ServerConfig.Current.Plugins.Enabled)
            {
                Log.Info("Plugins", "Auto-reload not started because plugin loading is disabled.");
                return;
            }

            try
            {
                string root = PluginHost.RootDirectory;
                Directory.CreateDirectory(root);
                _watcher = new FileSystemWatcher(root, "*" + PluginPackage.Extension)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                    IncludeSubdirectories = false,
                    EnableRaisingEvents = true
                };
                _watcher.Changed += (_, args) => Enqueue(args.FullPath);
                _watcher.Created += (_, args) => Enqueue(args.FullPath);
                _watcher.Renamed += (_, args) => Enqueue(args.FullPath);
                _watcher.Error += (_, args) =>
                    Log.Warn("Plugins", $"Plugin watcher error: {args.GetException()?.Message}");
                Log.Info("Plugins", $"Auto-reload watching {root}.");

                if (ServerConfig.Current.Plugins.DevelopmentMode)
                    StartDevelopmentWatchers(root);
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not start plugin auto-reload watcher: {ex.Message}");
            }
        }

        /// <summary>
        /// Watches <c>plugins/&lt;名字&gt;/plugin.json</c> and <c>*.dll</c> so a rebuild is picked
        /// up without packing a <c>.vsp</c>. Only files directly inside a development folder
        /// (not its data subdirectories) trigger a reload.
        /// </summary>
        private static void StartDevelopmentWatchers(string root)
        {
            try
            {
                FileSystemWatcher dllWatcher = new(root, "*.dll")
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                    IncludeSubdirectories = true,
                    EnableRaisingEvents = true
                };
                dllWatcher.Changed += (_, args) => EnqueueDevelopment(root, args.FullPath);
                dllWatcher.Created += (_, args) => EnqueueDevelopment(root, args.FullPath);
                dllWatcher.Renamed += (_, args) => EnqueueDevelopment(root, args.FullPath);
                dllWatcher.Error += (_, args) =>
                    Log.Warn("Plugins", $"Development watcher error: {args.GetException()?.Message}");
                _developmentWatchers.Add(dllWatcher);

                FileSystemWatcher manifestWatcher = new(root, "plugin.json")
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                    IncludeSubdirectories = true,
                    EnableRaisingEvents = true
                };
                manifestWatcher.Changed += (_, args) => EnqueueDevelopment(root, args.FullPath);
                manifestWatcher.Created += (_, args) => EnqueueDevelopment(root, args.FullPath);
                manifestWatcher.Renamed += (_, args) => EnqueueDevelopment(root, args.FullPath);
                manifestWatcher.Error += (_, args) =>
                    Log.Warn("Plugins", $"Development watcher error: {args.GetException()?.Message}");
                _developmentWatchers.Add(manifestWatcher);

                Log.Info("Plugins", $"Development mode watching folders under {root} (plugin.json, *.dll).");
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not start development watcher: {ex.Message}");
            }
        }

        private static void EnqueueDevelopment(string root, string path)
        {
            string? directory = Path.GetDirectoryName(path);
            if (directory == null)
                return;

            // Only a package folder directly under the plugin root is a development package.
            string? parent = Path.GetDirectoryName(directory);
            if (parent == null || !string.Equals(
                    Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                return;

            if (!PluginPackage.IsDevelopmentPackage(directory))
                return;

            Enqueue(path);
        }

        public static void Stop()
        {
            try
            {
                if (_watcher != null)
                {
                    _watcher.EnableRaisingEvents = false;
                    _watcher.Dispose();
                    _watcher = null;
                }

                foreach (FileSystemWatcher watcher in _developmentWatchers)
                {
                    try
                    {
                        watcher.EnableRaisingEvents = false;
                        watcher.Dispose();
                    }
                    catch
                    {
                        // Best effort.
                    }
                }
                _developmentWatchers.Clear();

                _timer?.Dispose();
                _timer = null;
            }
            catch
            {
                // Shutdown is best-effort.
            }
        }

        /// <summary>Ignores watcher events for a package for a short period (used by install/update).</summary>
        public static void Suppress(string stem)
        {
            if (!string.IsNullOrWhiteSpace(stem))
                SuppressedUntil[stem] = Environment.TickCount64 + SuppressMs;
        }

        private static void Enqueue(string path)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(stem))
                return;

            lock (Sync)
            {
                Pending.Add(stem);
                ArmTimerLocked();
            }
        }

        private static void ArmTimerLocked()
        {
            _timer?.Dispose();
            _timer = new Timer(_ => Flush(), null, DebounceMs, Timeout.Infinite);
        }

        private static void Flush()
        {
            if (Interlocked.Exchange(ref _flushing, 1) == 1)
            {
                lock (Sync)
                {
                    if (Pending.Count > 0)
                        ArmTimerLocked();
                }
                return;
            }

            try
            {
                string[] stems;
                lock (Sync)
                {
                    stems = new string[Pending.Count];
                    Pending.CopyTo(stems);
                    Pending.Clear();
                }

                if (stems.Length == 0)
                    return;

                long now = Environment.TickCount64;
                var reloadable = new List<string>();
                foreach (string stem in stems)
                {
                    if (SuppressedUntil.TryGetValue(stem, out long until) && until > now)
                        continue;
                    if (!PluginHost.HasPackageSource(stem))
                        continue;
                    reloadable.Add(stem);
                }

                if (reloadable.Count == 0)
                    return;

                Program.RunOnMainThread(() =>
                {
                    foreach (string stem in reloadable)
                    {
                        string? error = PluginHost.Reload(ServerConfig.Current, stem);
                        if (error == null)
                            Log.Info("Plugins", $"Auto-reloaded plugin package '{stem}'.");
                        else
                            Log.Warn("Plugins", $"Auto-reload of '{stem}' failed: {error}");
                    }
                });
            }
            finally
            {
                Interlocked.Exchange(ref _flushing, 0);
                lock (Sync)
                {
                    if (Pending.Count > 0)
                        ArmTimerLocked();
                }
            }
        }
    }
}
