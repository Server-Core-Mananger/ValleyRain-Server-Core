#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;

namespace ValleyRain
{
    /// <summary>Disk usage reporting and age-based cleanup for saves, backups, logs and updates.</summary>
    internal static class StorageInspector
    {
        public sealed class FolderUsage
        {
            public string Name { get; init; } = "";
            public string Path { get; init; } = "";
            public long Bytes { get; init; }
            public int Files { get; init; }
            public bool Exists { get; init; }
        }

        public static IReadOnlyList<FolderUsage> Snapshot()
        {
            var result = new List<FolderUsage>
            {
                Measure("存档", ServerConfig.Current.Paths.ResolveSavesRoot()),
                Measure("备份", BackupManager.ResolveBackupRoot()),
                Measure("日志", Log.LogDirectory),
                Measure("更新包", Path.Combine(AppContext.BaseDirectory, "updates"))
            };
            return result;
        }

        public static long FreeBytes()
        {
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(AppContext.BaseDirectory) ?? "/");
                return drive.AvailableFreeSpace;
            }
            catch
            {
                return 0;
            }
        }

        public static (int Deleted, long Freed, string Message) CleanupLogs(int olderThanDays)
        {
            string directory = Log.LogDirectory;
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return (0, 0, "日志目录不存在。");

            return Cleanup(directory, file => file.Name.StartsWith("server-", StringComparison.OrdinalIgnoreCase)
                                              || file.Name.StartsWith("crash-", StringComparison.OrdinalIgnoreCase),
                olderThanDays, "日志");
        }

        public static (int Deleted, long Freed, string Message) CleanupBackups(int olderThanDays)
        {
            string directory = BackupManager.ResolveBackupRoot();
            if (!Directory.Exists(directory))
                return (0, 0, "备份目录不存在。");

            return Cleanup(directory, file => file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase),
                olderThanDays, "备份");
        }

        private static (int Deleted, long Freed, string Message) Cleanup(
            string directory, Func<FileInfo, bool> filter, int olderThanDays, string label)
        {
            int days = Math.Clamp(olderThanDays, 1, 3650);
            DateTime cutoff = DateTime.Now.AddDays(-days);
            int deleted = 0;
            long freed = 0;

            try
            {
                foreach (FileInfo file in new DirectoryInfo(directory).GetFiles())
                {
                    if (!filter(file) || file.LastWriteTime >= cutoff)
                        continue;

                    try
                    {
                        long length = file.Length;
                        file.Delete();
                        deleted++;
                        freed += length;
                    }
                    catch
                    {
                        // A file held open by another process is skipped.
                    }
                }
            }
            catch (Exception ex)
            {
                return (deleted, freed, $"清理{label}失败：{ex.Message}");
            }

            return (deleted, freed, $"已清理 {deleted} 个{label}文件，释放 {Format(freed)}。");
        }

        private static FolderUsage Measure(string name, string path)
        {
            long bytes = 0;
            int files = 0;
            bool exists = false;

            try
            {
                if (Directory.Exists(path))
                {
                    exists = true;
                    foreach (FileInfo file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
                    {
                        bytes += file.Length;
                        files++;
                    }
                }
            }
            catch
            {
            }

            return new FolderUsage { Name = name, Path = path, Bytes = bytes, Files = files, Exists = exists };
        }

        public static string Format(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            if (bytes < 1024 * 1024)
                return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024L * 1024 * 1024)
                return $"{bytes / 1024.0 / 1024.0:F1} MB";
            return $"{bytes / 1024.0 / 1024.0 / 1024.0:F2} GB";
        }
    }
}
