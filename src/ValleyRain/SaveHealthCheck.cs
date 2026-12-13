#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;

namespace ValleyRain
{
    /// <summary>
    /// Read-only health check for the active world's on-disk save. It never mutates the save: it
    /// only verifies that the files exist, the XML parses, the mandatory root nodes are present,
    /// and the farmhand slots still match the cabins on the farm.
    /// </summary>
    internal static class SaveHealthCheck
    {
        // SaveManager writes player/locations/bundleData at the document root (no separate
        // netWorldState element), so those are the nodes a loadable save must contain.
        private static readonly string[] RequiredRootNodes = { "player", "locations", "bundleData" };

        public sealed class Report
        {
            public string WorldFolder { get; set; } = "";
            public string DataPath { get; set; } = "";
            public string SaveInfoPath { get; set; } = "";
            public long SizeBytes { get; set; }
            public DateTime? LastWrite { get; set; }
            public bool XmlParsed { get; set; }
            public HashSet<string> RootNodes { get; } = new(StringComparer.OrdinalIgnoreCase);
            public int FarmhandSlots { get; set; }
            public int Cabins { get; set; }
            public int BackupCount { get; set; }
            public string LatestBackup { get; set; } = "";
            public List<string> Failures { get; } = new();
            public List<string> Warnings { get; } = new();

            public bool Healthy => Failures.Count == 0;
        }

        public static Report Inspect()
        {
            var report = new Report();
            string world = SaveManager.ActiveWorldFolder;
            if (string.IsNullOrWhiteSpace(world))
            {
                report.Failures.Add("当前没有已加载的世界。");
                return report;
            }

            report.WorldFolder = world;
            string saveDir = Path.Combine(ServerConfig.Current.Paths.ResolveSavesRoot(), world);
            string dataPath = Path.Combine(saveDir, world);
            if (!File.Exists(dataPath) && File.Exists(dataPath + ".xml"))
                dataPath += ".xml";

            report.DataPath = dataPath;
            report.SaveInfoPath = Path.Combine(saveDir, "SaveGameInfo");

            if (!Directory.Exists(saveDir))
            {
                // A brand-new world has not been written yet; that is not a corrupted save.
                report.Warnings.Add("该世界还没有写入磁盘（服务器尚未保存过），保存一次后即可体检。");
                InspectFarmSlots(report);
                return report;
            }

            if (!File.Exists(dataPath))
            {
                report.Failures.Add($"存档数据文件缺失：{dataPath}");
            }
            else
            {
                var info = new FileInfo(dataPath);
                report.SizeBytes = info.Length;
                report.LastWrite = info.LastWriteTime;
                if (info.Length == 0)
                    report.Failures.Add("存档数据文件为空（0 字节）。");
                else
                    InspectXml(dataPath, report);
            }

            if (!File.Exists(report.SaveInfoPath))
                report.Warnings.Add("缺少 SaveGameInfo（客户端选择界面可能不显示该世界）。");

            InspectFarmSlots(report);

            IReadOnlyList<BackupEntry> backups = BackupManager.ListBackups();
            report.BackupCount = backups.Count;
            report.LatestBackup = backups.Count > 0 ? backups[0].FileName : "";
            if (backups.Count == 0)
                report.Warnings.Add("没有任何备份；建议先执行 backup now。");

            return report;
        }

        private static void InspectXml(string path, Report report)
        {
            try
            {
                var settings = new XmlReaderSettings
                {
                    IgnoreComments = true,
                    IgnoreWhitespace = true,
                    DtdProcessing = DtdProcessing.Prohibit,
                    CloseInput = true
                };

                using XmlReader reader = XmlReader.Create(path, settings);
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element && reader.Depth <= 1)
                        report.RootNodes.Add(reader.Name);
                }

                report.XmlParsed = true;
            }
            catch (Exception ex)
            {
                report.Failures.Add($"XML 解析失败：{ex.Message}");
                return;
            }

            foreach (string node in RequiredRootNodes)
            {
                if (!report.RootNodes.Contains(node))
                    report.Failures.Add($"存档缺少根节点 <{node}>，加载必然失败。");
            }
        }

        private static void InspectFarmSlots(Report report)
        {
            try
            {
                report.FarmhandSlots = Game1.netWorldState?.Value?.farmhandData?.FieldDict.Count ?? 0;
                Farm? farm = Game1.getFarm();
                report.Cabins = farm == null ? 0 : farm.buildings.Count(b => b.isCabin);
            }
            catch (Exception ex)
            {
                report.Warnings.Add($"农工位统计失败：{ex.Message}");
                return;
            }

            if (report.Cabins > report.FarmhandSlots)
                report.Warnings.Add($"小屋数（{report.Cabins}）多于预分配的农工位（{report.FarmhandSlots}），新玩家可能无法加入。");
        }

        /// <summary>Human-readable report lines for the console command and the log.</summary>
        public static IReadOnlyList<string> Format(Report report)
        {
            var lines = new List<string>
            {
                $"世界：{report.WorldFolder}",
                $"数据文件：{report.DataPath}" +
                (report.SizeBytes > 0 ? $"（{report.SizeBytes / 1024.0 / 1024.0:F1} MB，最后写入 {report.LastWrite:yyyy-MM-dd HH:mm:ss}）" : ""),
                $"XML 解析：{(report.XmlParsed ? $"通过（{report.RootNodes.Count} 个根节点）" : "未通过")}",
                $"农工位：{report.FarmhandSlots}，农场小屋：{report.Cabins}",
                $"备份：{report.BackupCount} 个" + (report.LatestBackup.Length > 0 ? $"（最近：{report.LatestBackup}）" : "")
            };

            foreach (string failure in report.Failures)
                lines.Add($"  ✗ {failure}");
            foreach (string warning in report.Warnings)
                lines.Add($"  ! {warning}");

            lines.Add(report.Healthy
                ? (report.Warnings.Count == 0 ? "结论：存档健康。" : $"结论：可用，但有 {report.Warnings.Count} 项需要注意。")
                : $"结论：发现 {report.Failures.Count} 个问题，请先备份并修复后再启动。");
            return lines;
        }
    }
}
