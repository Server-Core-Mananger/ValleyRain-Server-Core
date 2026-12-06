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
                _watcher = new FileSystemWatcher(root, "*.vsp")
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
            }
            catch (Exception ex)
            {
                Log.Warn("Plugins", $"Could not start plugin auto-reload watcher: {ex.Message}");
            }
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
                    if (!File.Exists(Path.Combine(PluginHost.RootDirectory, stem + ".vsp")))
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
