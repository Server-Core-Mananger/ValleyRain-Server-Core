#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ValleyRain
{
    /// <summary>剖析里区分的活动类型。</summary>
    internal enum PluginActivityKind
    {
        Event,
        Command,
        Task,
        Message
    }

    /// <summary>给 WebUI 面板用的只读快照行。</summary>
    internal sealed class PluginProfileRow
    {
        public string Plugin { get; init; } = "";
        public PluginActivityKind Kind { get; init; }
        public string Name { get; init; } = "";
        public long Count { get; init; }
        public long Errors { get; init; }
        public double TotalMs { get; init; }
        public double AverageMs { get; init; }
        public double MaxMs { get; init; }
        public long SlowCount { get; init; }
        public string? SlowStack { get; init; }
        public double SlowSampleMs { get; init; }
        public DateTime? SlowSampleAt { get; init; }
        public int WindowSlow { get; init; }
        public bool Alerted { get; init; }
    }

    /// <summary>一次「窗口内慢调用超限」告警，供命令输出、诊断和 WebUI 面板展示。</summary>
    internal sealed class PluginSlowAlert
    {
        public string Plugin { get; init; } = "";
        public PluginActivityKind Kind { get; init; }
        public string Name { get; init; } = "";
        public int SlowInWindow { get; init; }
        public int WindowSeconds { get; init; }
        public double LastMs { get; init; }
        public double MaxMs { get; init; }
        public DateTime RaisedAt { get; init; }
    }

    /// <summary>与基线对比的一行：同一活动的平均耗时变化。</summary>
    internal sealed class PluginBaselineDiff
    {
        public string Plugin { get; init; } = "";
        public PluginActivityKind Kind { get; init; }
        public string Name { get; init; } = "";
        public double BeforeMs { get; init; }
        public double AfterMs { get; init; }
        public long CountBefore { get; init; }
        public long CountAfter { get; init; }
        public double ChangePercent { get; init; }
    }

    /// <summary>
    /// 插件活动剖析：按「插件 + 类型 + 名称」累计次数、总耗时、最大耗时，并对超过阈值的
    /// 慢调用保留一份最慢样本的调用栈。数据供 <c>plugins profile</c> 输出。
    ///
    /// 开销控制：每次活动只有一次字典查找 + 计数（无分配，键用值元组）；调用栈只在
    /// 超过阈值的慢调用上抓取，且同一活动至少间隔 2 秒、只保留最慢的一次。
    /// </summary>
    internal static class PluginProfiler
    {
        private sealed class Entry
        {
            public string Plugin = "";
            public PluginActivityKind Kind;
            public string Name = "";
            public long Count;
            public long Errors;
            public double TotalMs;
            public double MaxMs;
            public double LastMs;
            public long SlowCount;
            public double SlowSampleMs;
            public string? SlowStack;
            public DateTime SlowSampleAt;
            public long LastStackTicks;
            public int WindowSlow;
            public long WindowStartTicks;
            public bool Alerted;
            public DateTime AlertedAt;
            public long AlertedAtTicks;
            public double AlertMaxMs;
        }

        /// <summary>基线只保存每次活动的累计耗时与次数，用于对比平均值变化。</summary>
        private sealed class BaselineEntry
        {
            public double TotalMs;
            public long Count;
        }

        /// <summary>一次活动的资源用量：用于按窗口结算 CPU/分配配额。</summary>
        private sealed class QuotaState
        {
            public long WindowStartTicks;
            public double WindowMs;
            public long WindowBytes;
            public int ConsecutiveBreaches;
            public long TotalBreaches;
            public double LastCpuMsPerSecond;
            public double LastAllocMbPerMinute;
            public DateTime LastWindowAt;
        }

        private sealed class QuotaBreach
        {
            public string Message = "";
            public string? DisableReason;
        }

        private static readonly object Sync = new();
        private static readonly Dictionary<(string Plugin, PluginActivityKind Kind, string Name), Entry> Entries = new();
        private static readonly List<PluginSlowAlert> Alerts = new();
        private static readonly Dictionary<(string Plugin, PluginActivityKind Kind, string Name), BaselineEntry> BaselineEntries = new();
        private static readonly Dictionary<string, QuotaState> Quotas = new(StringComparer.OrdinalIgnoreCase);

        private const int MaxAlerts = 20;

        private static volatile bool _enabled = true;
        private static int _slowThresholdMs = 50;
        private static DateTime _startedAt = DateTime.Now;

        private static volatile bool _alertEnabled = true;
        private static int _alertCount = 5;
        private static int _alertWindowSeconds = 60;
        private static long _alertTotal;
        private static DateTime? _baselineAt;

        private static volatile bool _quotaEnabled;
        private static int _cpuQuotaMsPerSecond = 400;
        private static int _allocationQuotaMbPerMinute = 256;
        private static int _quotaWindowSeconds = 60;
        private static int _quotaConsecutiveWindows = 3;
        private static volatile bool _quotaAutoDisable;
        private static Action<string, string>? _quotaHandler;

        public static bool Enabled => _enabled;

        public static int SlowThresholdMs => _slowThresholdMs;

        public static bool AlertEnabled => _alertEnabled;

        public static int AlertCount => _alertCount;

        public static int AlertWindowSeconds => _alertWindowSeconds;

        /// <summary>累计触发过的告警条数（清空数据时归零）。</summary>
        public static long AlertTotal
        {
            get { lock (Sync) return _alertTotal; }
        }

        public static int ActiveAlertCount
        {
            get { lock (Sync) return Alerts.Count; }
        }

        public static bool HasBaseline
        {
            get { lock (Sync) return _baselineAt.HasValue; }
        }

        public static DateTime? BaselineAt
        {
            get { lock (Sync) return _baselineAt; }
        }

        /// <summary>启动时由 <see cref="PluginHost.LoadAll"/> 按配置应用。</summary>
        public static void Configure(bool enabled, int slowThresholdMs, bool alertEnabled, int alertCount, int alertWindowSeconds,
            bool quotaEnabled = false, int cpuQuotaMsPerSecond = 400, int allocationQuotaMbPerMinute = 256,
            int quotaWindowSeconds = 60, int quotaConsecutiveWindows = 3, bool quotaAutoDisable = false)
        {
            lock (Sync)
            {
                _enabled = enabled;
                _slowThresholdMs = slowThresholdMs > 0 ? slowThresholdMs : 50;
                _alertEnabled = alertEnabled;
                _alertCount = alertCount > 0 ? alertCount : 5;
                _alertWindowSeconds = alertWindowSeconds > 0 ? alertWindowSeconds : 60;

                _quotaEnabled = quotaEnabled;
                _cpuQuotaMsPerSecond = Math.Max(0, cpuQuotaMsPerSecond);
                _allocationQuotaMbPerMinute = Math.Max(0, allocationQuotaMbPerMinute);
                _quotaWindowSeconds = quotaWindowSeconds > 0 ? quotaWindowSeconds : 60;
                _quotaConsecutiveWindows = quotaConsecutiveWindows > 0 ? quotaConsecutiveWindows : 3;
                _quotaAutoDisable = quotaAutoDisable;
            }
        }

        /// <summary>配额连续超限触发熔断时调用（在主线程之外触发，由宿主转投主线程）。</summary>
        public static void SetQuotaHandler(Action<string, string>? handler)
        {
            lock (Sync)
                _quotaHandler = handler;
        }

        /// <summary>最近的告警（按触发时间从新到旧）。</summary>
        public static IReadOnlyList<PluginSlowAlert> RecentAlerts(int max)
        {
            lock (Sync)
            {
                int limit = Math.Clamp(max <= 0 ? 5 : max, 1, MaxAlerts);
                var result = new List<PluginSlowAlert>(Math.Min(limit, Alerts.Count));
                for (int index = Alerts.Count - 1; index >= 0 && result.Count < limit; index--)
                    result.Add(Alerts[index]);
                return result;
            }
        }

        /// <summary>记录一次活动；<paramref name="milliseconds"/> 由调用方用 Stopwatch 测得。</summary>
        public static void Record(string plugin, PluginActivityKind kind, string name, double milliseconds,
            bool error = false, long allocatedBytes = 0)
        {
            if (!_enabled || string.IsNullOrWhiteSpace(plugin))
                return;

            PluginSlowAlert? alert = null;
            QuotaBreach? breach = null;
            lock (Sync)
            {
                if (!_enabled)
                    return;

                (string, PluginActivityKind, string) key = (plugin, kind, name ?? "");
                if (!Entries.TryGetValue(key, out Entry? entry))
                {
                    entry = new Entry { Plugin = plugin, Kind = kind, Name = name ?? "" };
                    Entries[key] = entry;
                }

                entry.Count++;
                if (error)
                    entry.Errors++;
                entry.TotalMs += milliseconds;
                entry.LastMs = milliseconds;
                if (milliseconds > entry.MaxMs)
                    entry.MaxMs = milliseconds;

                long now = Environment.TickCount64;
                breach = TrackQuota(plugin, milliseconds, allocatedBytes, now);

                if (milliseconds >= _slowThresholdMs)
                {
                    entry.SlowCount++;

                    alert = TrackSlowWindow(entry, now, milliseconds);

                    // 只保留最慢的一次样本，并限制抓栈频率，避免慢循环把 CPU 全花在抓栈上。
                    if (milliseconds > entry.SlowSampleMs && now - entry.LastStackTicks >= 2000)
                    {
                        entry.LastStackTicks = now;
                        entry.SlowSampleMs = milliseconds;
                        entry.SlowSampleAt = DateTime.Now;
                        entry.SlowStack = CaptureStack();
                    }
                }
            }

            // 日志放在锁外，避免告警时把日志系统的锁卷进模拟线程。
            if (breach != null)
            {
                Log.Warn("PluginProfiler", breach.Message);
                if (breach.DisableReason != null)
                    _quotaHandler?.Invoke(plugin, breach.DisableReason);
            }

            if (alert == null)
                return;

            Log.Warn("PluginProfiler",
                $"插件慢调用告警：{alert.Plugin} · {KindLabel(alert.Kind)} {alert.Name} 在 {alert.WindowSeconds}s 内出现 " +
                $"{alert.SlowInWindow} 次慢调用（阈值 {_slowThresholdMs}ms，本次 {FormatMs(alert.LastMs)}）。" +
                "用 plugins profile 查看详情，plugins doctor 查看状态。");
        }

        /// <summary>
        /// 按窗口累计插件活动耗时与分配量，结算 CPU（ms/秒）和分配（MB/分钟）软配额。
        /// 调用方必须持有 <see cref="Sync"/>。
        /// </summary>
        private static QuotaBreach? TrackQuota(string plugin, double milliseconds, long allocatedBytes, long now)
        {
            if (!_quotaEnabled || (_cpuQuotaMsPerSecond <= 0 && _allocationQuotaMbPerMinute <= 0))
                return null;

            if (!Quotas.TryGetValue(plugin, out QuotaState? quota))
            {
                quota = new QuotaState { WindowStartTicks = now };
                Quotas[plugin] = quota;
            }

            long windowMs = Math.Max(1, _quotaWindowSeconds) * 1000L;
            if (now - quota.WindowStartTicks < windowMs)
            {
                quota.WindowMs += milliseconds;
                quota.WindowBytes += allocatedBytes;
                return null;
            }

            double seconds = Math.Max(0.001, (now - quota.WindowStartTicks) / 1000.0);
            double cpuRate = quota.WindowMs / seconds;
            double allocRate = quota.WindowBytes / 1024.0 / 1024.0 / seconds * 60.0;

            quota.LastCpuMsPerSecond = cpuRate;
            quota.LastAllocMbPerMinute = allocRate;
            quota.LastWindowAt = DateTime.Now;

            bool cpuBreach = _cpuQuotaMsPerSecond > 0 && cpuRate > _cpuQuotaMsPerSecond;
            bool allocBreach = _allocationQuotaMbPerMinute > 0 && allocRate > _allocationQuotaMbPerMinute;

            QuotaBreach? breach = null;
            if (cpuBreach || allocBreach)
            {
                quota.TotalBreaches++;
                quota.ConsecutiveBreaches++;
                breach = new QuotaBreach
                {
                    Message = $"插件资源配额告警：{plugin} · 近 {_quotaWindowSeconds}s 平均 " +
                              $"CPU {cpuRate:0.#}ms/s（配额 {_cpuQuotaMsPerSecond}ms/s）· " +
                              $"分配 {allocRate:0.#}MB/min（配额 {_allocationQuotaMbPerMinute}MB/min）" +
                              (cpuBreach && allocBreach ? " · 两项均超限" : "")
                };

                if (_quotaAutoDisable && quota.ConsecutiveBreaches >= _quotaConsecutiveWindows)
                {
                    breach.DisableReason =
                        $"资源配额连续 {quota.ConsecutiveBreaches} 个 {_quotaWindowSeconds}s 窗口超限" +
                        $"（CPU {cpuRate:0.#}ms/s，分配 {allocRate:0.#}MB/min）";
                    quota.ConsecutiveBreaches = 0;
                }
            }
            else
            {
                quota.ConsecutiveBreaches = 0;
            }

            quota.WindowStartTicks = now;
            quota.WindowMs = milliseconds;
            quota.WindowBytes = allocatedBytes;
            return breach;
        }

        /// <summary>
        /// 维护「窗口内慢调用次数」，超限且超过冷却时间就生成一条告警并写进最近告警列表。
        /// 冷却时间等于窗口长度：同一活动一个窗口内最多报一次，避免刷屏。
        /// </summary>
        private static PluginSlowAlert? TrackSlowWindow(Entry entry, long now, double milliseconds)
        {
            if (!_alertEnabled)
                return null;

            long windowMs = _alertWindowSeconds * 1000L;
            if (entry.WindowStartTicks == 0 || now - entry.WindowStartTicks >= windowMs)
            {
                entry.WindowStartTicks = now;
                entry.WindowSlow = 0;
            }

            entry.WindowSlow++;
            entry.AlertMaxMs = Math.Max(entry.AlertMaxMs, milliseconds);

            if (entry.WindowSlow < _alertCount || now - entry.AlertedAtTicks < windowMs)
                return null;

            entry.Alerted = true;
            entry.AlertedAt = DateTime.Now;
            entry.AlertedAtTicks = now;

            var alert = new PluginSlowAlert
            {
                Plugin = entry.Plugin,
                Kind = entry.Kind,
                Name = entry.Name,
                SlowInWindow = entry.WindowSlow,
                WindowSeconds = _alertWindowSeconds,
                LastMs = milliseconds,
                MaxMs = entry.AlertMaxMs,
                RaisedAt = entry.AlertedAt
            };

            Alerts.Add(alert);
            if (Alerts.Count > MaxAlerts)
                Alerts.RemoveAt(0);
            _alertTotal++;

            entry.WindowSlow = 0;
            entry.WindowStartTicks = now;
            entry.AlertMaxMs = 0;
            return alert;
        }

        public static void Reset()
        {
            lock (Sync)
            {
                Entries.Clear();
                Alerts.Clear();
                Quotas.Clear();
                _alertTotal = 0;
                _startedAt = DateTime.Now;
            }
        }

        /// <summary>把当前累计值存成基线，之后 <see cref="Report"/> 会对比平均耗时变化。</summary>
        public static int SaveBaseline()
        {
            lock (Sync)
            {
                BaselineEntries.Clear();
                foreach (KeyValuePair<(string Plugin, PluginActivityKind Kind, string Name), Entry> pair in Entries)
                {
                    BaselineEntries[pair.Key] = new BaselineEntry
                    {
                        TotalMs = pair.Value.TotalMs,
                        Count = pair.Value.Count
                    };
                }

                _baselineAt = DateTime.Now;
                return BaselineEntries.Count;
            }
        }

        public static void ClearBaseline()
        {
            lock (Sync)
            {
                BaselineEntries.Clear();
                _baselineAt = null;
            }
        }

        /// <summary>
        /// 与基线比较平均耗时，按变化幅度从大到小返回最多 <paramref name="max"/> 项。
        /// 没有基线或没有变化时返回空列表。
        /// </summary>
        public static IReadOnlyList<PluginBaselineDiff> BaselineDiff(int max)
        {
            lock (Sync)
            {
                if (!_baselineAt.HasValue || BaselineEntries.Count == 0)
                    return Array.Empty<PluginBaselineDiff>();

                var diffs = new List<PluginBaselineDiff>();
                foreach (KeyValuePair<(string Plugin, PluginActivityKind Kind, string Name), Entry> pair in Entries)
                {
                    if (!BaselineEntries.TryGetValue(pair.Key, out BaselineEntry? before) || before.Count == 0)
                        continue;

                    double beforeAverage = before.TotalMs / before.Count;
                    double afterAverage = pair.Value.Count > 0 ? pair.Value.TotalMs / pair.Value.Count : 0;
                    if (afterAverage == beforeAverage && pair.Value.Count == before.Count)
                        continue;

                    diffs.Add(new PluginBaselineDiff
                    {
                        Plugin = pair.Key.Plugin,
                        Kind = pair.Key.Kind,
                        Name = pair.Key.Name,
                        BeforeMs = beforeAverage,
                        AfterMs = afterAverage,
                        CountBefore = before.Count,
                        CountAfter = pair.Value.Count,
                        ChangePercent = beforeAverage > 0 ? (afterAverage - beforeAverage) / beforeAverage * 100 : 0
                    });
                }

                int limit = Math.Clamp(max <= 0 ? 5 : max, 1, 50);
                return diffs
                    .OrderByDescending(item => Math.Abs(item.AfterMs - item.BeforeMs))
                    .Take(limit)
                    .ToArray();
            }
        }

        /// <summary>按累计耗时排序的只读快照（WebUI 面板用）。</summary>
        public static IReadOnlyList<PluginProfileRow> Snapshot()
        {
            lock (Sync)
            {
                return Entries.Values
                    .OrderByDescending(entry => entry.TotalMs)
                    .Select(entry => new PluginProfileRow
                    {
                        Plugin = entry.Plugin,
                        Kind = entry.Kind,
                        Name = entry.Name,
                        Count = entry.Count,
                        Errors = entry.Errors,
                        TotalMs = entry.TotalMs,
                        AverageMs = entry.Count > 0 ? entry.TotalMs / entry.Count : 0,
                        MaxMs = entry.MaxMs,
                        SlowCount = entry.SlowCount,
                        SlowStack = entry.SlowStack,
                        SlowSampleMs = entry.SlowSampleMs,
                        SlowSampleAt = entry.SlowSampleAt,
                        WindowSlow = entry.WindowSlow,
                        Alerted = entry.Alerted
                    })
                    .ToArray();
            }
        }

        /// <summary>格式化剖析报告（每行一条，交给命令输出逐行打印）。</summary>
        public static IReadOnlyList<string> Report(int top)
        {
            var lines = new List<string>();

            lock (Sync)
            {
                if (Entries.Count == 0)
                {
                    lines.Add($"还没有剖析数据（{( _enabled ? "记录已开启" : "记录已关闭")} · 慢调用阈值 {_slowThresholdMs}ms）。" +
                              "运行插件命令或等待事件后再试。");
                    return lines;
                }

                Entry[] all = Entries.Values
                    .OrderByDescending(entry => entry.TotalMs)
                    .ToArray();
                double grand = all.Sum(entry => entry.TotalMs);
                double slowCalls = all.Sum(entry => entry.SlowCount);

                lines.Add($"插件性能剖析：{all.Length} 项活动 · 累计 {FormatMs(grand)} · 慢调用 {slowCalls} 次 · " +
                          $"阈值 {_slowThresholdMs}ms · 统计自 {_startedAt:HH:mm:ss}" + (_enabled ? "" : " · 记录已暂停") +
                          (Alerts.Count > 0 ? $" · 告警 {Alerts.Count} 条" : "") +
                          (_baselineAt.HasValue ? $" · 基线 {_baselineAt:HH:mm:ss}" : ""));

                int limit = Math.Clamp(top <= 0 ? 10 : top, 1, 50);
                lines.Add($"  耗时 TOP {Math.Min(limit, all.Length)}：");
                for (int index = 0; index < Math.Min(limit, all.Length); index++)
                {
                    Entry entry = all[index];
                    double average = entry.Count > 0 ? entry.TotalMs / entry.Count : 0;
                    lines.Add($"   {index + 1,2}. [{KindLabel(entry.Kind)}] {entry.Plugin} · {entry.Name} · " +
                              $"{entry.Count} 次 · 总 {FormatMs(entry.TotalMs)} · 均 {FormatMs(average)} · " +
                              $"最大 {FormatMs(entry.MaxMs)} · 慢 {entry.SlowCount}" +
                              (entry.Errors > 0 ? $" · 错误 {entry.Errors}" : ""));
                }

                lines.Add("  按类型：" + string.Join(" · ", all
                    .GroupBy(entry => entry.Kind)
                    .Select(group => (Kind: group.Key, Total: group.Sum(entry => entry.TotalMs)))
                    .OrderByDescending(item => item.Total)
                    .Select(item => $"{KindLabel(item.Kind)} {Percent(item.Total, grand)}")));

                (string Plugin, double Total, long Count)[] plugins = all
                    .GroupBy(entry => entry.Plugin, StringComparer.OrdinalIgnoreCase)
                    .Select(group => (Plugin: group.Key, Total: group.Sum(entry => entry.TotalMs),
                                      Count: group.Sum(entry => entry.Count)))
                    .OrderByDescending(item => item.Total)
                    .Take(6)
                    .ToArray();

                if (plugins.Length > 0)
                {
                    double peak = plugins[0].Total;
                    lines.Add("  按插件（占已剖析耗时）：");
                    foreach ((string plugin, double total, long count) in plugins)
                        lines.Add($"   {plugin,-22} {Bar(total, peak)} {Percent(total, grand),6}  {FormatMs(total)} · {count} 次");
                }

                AppendBaseline(lines);
                AppendAlerts(lines);
                AppendQuota(lines);

                Entry[] slowest = all
                    .Where(entry => entry.SlowStack != null)
                    .OrderByDescending(entry => entry.SlowSampleMs)
                    .Take(3)
                    .ToArray();

                if (slowest.Length > 0)
                {
                    lines.Add("  最慢调用样本：");
                    foreach (Entry entry in slowest)
                    {
                        lines.Add($"   [{FormatMs(entry.SlowSampleMs)}] {entry.Plugin} · {KindLabel(entry.Kind)} {entry.Name} · " +
                                  $"{entry.SlowSampleAt:HH:mm:ss}（共 {entry.SlowCount} 次慢调用）");
                        if (!string.IsNullOrWhiteSpace(entry.SlowStack))
                            lines.Add(entry.SlowStack!);
                    }
                }
            }

            return lines;
        }

        /// <summary>对比保存的基线，列出平均耗时变化最大的活动（调用方已持锁）。</summary>
        private static void AppendBaseline(List<string> lines)
        {
            if (!_baselineAt.HasValue || BaselineEntries.Count == 0)
                return;

            IReadOnlyList<PluginBaselineDiff> diffs = BaselineDiff(5);
            if (diffs.Count == 0)
            {
                lines.Add($"  对比基线（{_baselineAt:HH:mm:ss}）：调用次数与平均耗时都没有变化");
                return;
            }

            lines.Add($"  对比基线（{_baselineAt:HH:mm:ss}）：平均耗时变化最大的 {diffs.Count} 项");
            foreach (PluginBaselineDiff diff in diffs)
            {
                string arrow = diff.AfterMs >= diff.BeforeMs ? "↑" : "↓";
                lines.Add($"   {arrow} [{KindLabel(diff.Kind)}] {diff.Plugin} · {diff.Name}：" +
                          $"均 {FormatMs(diff.BeforeMs)} → {FormatMs(diff.AfterMs)}（{diff.ChangePercent:+0.#;-0.#;0}%）· " +
                          $"次数 {diff.CountBefore} → {diff.CountAfter}");
            }
        }

        /// <summary>列出最近的慢调用告警（调用方已持锁）。</summary>
        private static void AppendAlerts(List<string> lines)        {
            if (Alerts.Count == 0)
                return;

            lines.Add($"  慢调用告警（{_alertWindowSeconds}s 内 ≥{_alertCount} 次，累计 {_alertTotal} 条，显示最近 " +
                      $"{Math.Min(5, Alerts.Count)} 条）：");
            for (int index = Alerts.Count - 1; index >= 0 && index >= Alerts.Count - 5; index--)
            {
                PluginSlowAlert alert = Alerts[index];
                lines.Add($"   ⚠ [{KindLabel(alert.Kind)}] {alert.Plugin} · {alert.Name} · " +
                          $"{alert.WindowSeconds}s 内 {alert.SlowInWindow} 次 · 本次 {FormatMs(alert.LastMs)} · " +
                          $"最慢 {FormatMs(alert.MaxMs)} · {alert.RaisedAt:HH:mm:ss}");
            }
        }

        /// <summary>列出资源配额结算结果（调用方已持锁）。</summary>
        private static void AppendQuota(List<string> lines)
        {
            if (!_quotaEnabled || (_cpuQuotaMsPerSecond <= 0 && _allocationQuotaMbPerMinute <= 0))
                return;

            lines.Add($"  资源配额（每 {_quotaWindowSeconds}s 窗口：CPU ≤ {_cpuQuotaMsPerSecond}ms/s · " +
                      $"分配 ≤ {_allocationQuotaMbPerMinute}MB/min" +
                      (_quotaAutoDisable ? $" · 连续 {_quotaConsecutiveWindows} 窗口超限自动禁用" : "") + "）：");

            KeyValuePair<string, QuotaState>[] settled = Quotas
                .Where(pair => pair.Value.LastWindowAt != default)
                .OrderByDescending(pair => pair.Value.TotalBreaches)
                .ThenByDescending(pair => pair.Value.LastCpuMsPerSecond)
                .ToArray();

            if (settled.Length == 0)
            {
                lines.Add("   等待首个统计窗口结算…");
                return;
            }

            foreach (KeyValuePair<string, QuotaState> pair in settled.Take(8))
            {
                QuotaState quota = pair.Value;
                lines.Add($"   {pair.Key,-22} CPU {quota.LastCpuMsPerSecond,6:0.#}ms/s · " +
                          $"分配 {quota.LastAllocMbPerMinute,6:0.#}MB/min · 超限 {quota.TotalBreaches} 次 · " +
                          $"最近 {quota.LastWindowAt:HH:mm:ss}");
            }
        }

        private static string CaptureStack()
        {
            var builder = new StringBuilder();
            int frames = 0;
            foreach (string raw in System.Environment.StackTrace.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                string trimmed = line.TrimStart();
                if (!trimmed.StartsWith("at ", StringComparison.Ordinal))
                    continue;
                if (trimmed.Contains("PluginProfiler", StringComparison.Ordinal) ||
                    trimmed.Contains("System.Environment", StringComparison.Ordinal))
                {
                    continue;
                }

                builder.Append("      ").AppendLine(trimmed);
                if (++frames >= 12)
                    break;
            }

            return builder.ToString().TrimEnd();
        }

        internal static string KindLabel(PluginActivityKind kind) => kind switch
        {
            PluginActivityKind.Event => "事件",
            PluginActivityKind.Command => "命令",
            PluginActivityKind.Task => "任务",
            PluginActivityKind.Message => "消息",
            _ => kind.ToString()
        };

        internal static string FormatMs(double milliseconds)
        {
            if (milliseconds >= 60000)
                return $"{milliseconds / 60000:0.##}min";
            if (milliseconds >= 1000)
                return $"{milliseconds / 1000:0.###}s";
            if (milliseconds >= 10)
                return $"{milliseconds:0.#}ms";
            return $"{milliseconds:0.##}ms";
        }

        private static string Percent(double part, double whole) =>
            whole <= 0 ? "0%" : $"{part / whole * 100:0.#}%";

        /// <summary>20 格 ASCII 条形图，直观看出谁最吃时间。</summary>
        private static string Bar(double value, double peak)
        {
            const int width = 20;
            if (peak <= 0)
                return new string('░', width);

            int filled = Math.Clamp((int)Math.Round(value / peak * width), 0, width);
            return new string('█', filled) + new string('░', width - filled);
        }
    }
}
