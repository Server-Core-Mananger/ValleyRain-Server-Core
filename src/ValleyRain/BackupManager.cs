using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace ValleyRain
{
    /// <summary>
    /// Zip snapshots of the active world under the saves directory, so a bad save can be rolled
    /// back without stopping the server. Only the simulation thread calls into this class.
    /// </summary>
    internal static class BackupManager
    {
        private static readonly object sync = new();
        private static bool startupHandled;
        private static long lastBackupMs;

        public static string ResolveBackupRoot()
        {
            string directory = ServerConfig.Current.Backup.Directory;
            if (string.IsNullOrWhiteSpace(directory))
                directory = "backups";

            return Path.IsPathRooted(directory)
                ? directory
                : Path.Combine(ServerConfig.Current.Paths.ResolveSavesRoot(), directory.Trim());
        }

        private static string ResolveWorldFolder()
        {
            if (!string.IsNullOrWhiteSpace(SaveManager.ActiveWorldFolder))
                return SaveManager.ActiveWorldFolder;

            string configured = ServerConfig.Current.Paths.WorldSave;
            if (string.IsNullOrWhiteSpace(configured) ||
                configured.Equals(SaveSelection.NewWorldChoice, StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }

            return configured;
        }

        /// <summary>Runs on every simulation tick; handles the startup snapshot and the timer.</summary>
        public static void Tick(int onlinePlayers, long nowMs)
        {
            ServerConfig.BackupSection config = ServerConfig.Current.Backup;

            if (!startupHandled)
            {
                startupHandled = true;
                lastBackupMs = nowMs;
                if (config.Enabled && config.OnStartup)
                    BackupNow("启动");
                return;
            }

            if (!config.Enabled || config.IntervalMinutes <= 0)
                return;

            // Never snapshot with players online: the save folder is about to change and the
            // zip would capture a half-written save.
            if (onlinePlayers > 0)
            {
                lastBackupMs = nowMs;
                return;
            }

            if (nowMs - lastBackupMs < config.IntervalMinutes * 60_000L)
                return;

            lastBackupMs = nowMs;
            BackupNow("定时");
        }

        public static bool BackupNow(string reason)
        {
            lock (sync)
            {
                ServerConfig.BackupSection config = ServerConfig.Current.Backup;
                string world = ResolveWorldFolder();
                if (world.Length == 0)
                {
                    Log.Warn("Backup", "无法备份：当前世界尚未确定。");
                    return false;
                }

                string source = Path.Combine(ServerConfig.Current.Paths.ResolveSavesRoot(), world);
                if (!Directory.Exists(source))
                {
                    Log.Warn("Backup", $"无法备份：找不到世界目录 {source}。");
                    return false;
                }

                string root = ResolveBackupRoot();
                Directory.CreateDirectory(root);

                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                string target = Path.Combine(root, $"{world}_{stamp}.zip");

                var watch = Stopwatch.StartNew();
                try
                {
                    ZipFile.CreateFromDirectory(source, target, CompressionLevel.Optimal, includeBaseDirectory: false);
                }
                catch (Exception ex)
                {
                    Log.Error("Backup", $"备份失败：{ex.Message}");
                    try { if (File.Exists(target)) File.Delete(target); } catch { }
                    return false;
                }

                Prune(root, world, Math.Max(1, config.Keep));
                long size = 0;
                try { size = new FileInfo(target).Length; } catch { }

                Log.Info("Backup",
                    $"已备份世界 '{world}'（{reason}）：{target}（{size / 1024.0 / 1024.0:F1} MB，{watch.ElapsedMilliseconds} ms）。");
                return true;
            }
        }

        private static void Prune(string root, string world, int keep)
        {
            try
            {
                foreach (FileInfo file in new DirectoryInfo(root)
                             .GetFiles($"{world}_*.zip")
                             .OrderByDescending(file => file.LastWriteTimeUtc)
                             .Skip(keep))
                {
                    file.Delete();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Backup", $"清理旧备份失败：{ex.Message}");
            }
        }
    }
}
