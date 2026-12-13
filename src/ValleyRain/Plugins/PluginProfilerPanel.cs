#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>
    /// 服务端内置的 WebUI「性能剖析」面板（不属于任何插件）。
    ///
    /// 面板挂在 WebUI「插件 → WebUI 面板」里，数据来自 <see cref="PluginProfiler"/>；动作通过
    /// <c>data-plugin-action</c> 走 <c>/api/plugins/web/action</c>，返回
    /// <c>{ text, html }</c> 就地替换面板内容。
    /// </summary>
    internal static class PluginProfilerPanel
    {
        /// <summary>伪插件名：WebUI 动作路由据此分派到服务端内置面板。</summary>
        public const string Owner = "@host";

        private const string PanelId = "performance";

        public static PluginPanelInfo CreatePanel() => new()
        {
            Plugin = Owner,
            Id = PanelId,
            Title = "性能剖析",
            Description = "服务端内置：插件事件/命令/任务/消息耗时排行与慢调用栈",
            Icon = "📈",
            Order = 0,
            RefreshSeconds = 0,
            Html = BuildHtml(),
            AllowActions = true
        };

        /// <summary>处理面板按钮；返回 JSON（<c>text</c> 提示 + <c>html</c> 新内容）。</summary>
        public static string Handle(string action, string? payload)
        {
            ServerConfig.PluginSection config = ServerConfig.Current.Plugins;
            string text;
            switch ((action ?? "").Trim().ToLowerInvariant())
            {
                case "toggle":
                    PluginProfiler.Configure(!PluginProfiler.Enabled, config.SlowOperationMs,
                        config.SlowAlertEnabled, config.SlowAlertCount, config.SlowAlertWindowSeconds);
                    text = PluginProfiler.Enabled ? "已恢复采集。" : "已暂停采集（已有数据保留）。";
                    break;

                case "reset":
                    PluginProfiler.Reset();
                    text = "剖析数据已清空（性能基线保留）。";
                    break;

                case "baseline":
                    int saved = PluginProfiler.SaveBaseline();
                    text = saved == 0 ? "还没有数据，未保存基线。" : $"已保存性能基线：{saved} 项活动。";
                    break;

                case "baseline-clear":
                    PluginProfiler.ClearBaseline();
                    text = "性能基线已清除。";
                    break;

                default:
                    text = "已刷新。";
                    break;
            }

            return JsonSerializer.Serialize(new { text, html = BuildHtml() });
        }

        public static string BuildHtml()
        {
            IReadOnlyList<PluginProfileRow> rows = PluginProfiler.Snapshot();
            var builder = new StringBuilder();

            builder.Append("<div class=\"stack\">");
            builder.Append($"<div class=\"panel-note\">" +
                           $"{(PluginProfiler.Enabled ? "记录中" : "已暂停")} · 慢调用阈值 {PluginProfiler.SlowThresholdMs}ms · " +
                           $"{rows.Count} 项活动 · 累计 {PluginProfiler.FormatMs(rows.Sum(row => row.TotalMs))} · " +
                           $"慢调用 {rows.Sum(row => row.SlowCount)} 次" +
                           (PluginProfiler.HasBaseline ? $" · 基线 {PluginProfiler.BaselineAt:HH:mm:ss}" : "") +
                           "</div>");

            builder.Append("<div class=\"row-inline\" style=\"flex-wrap:wrap;gap:6px\">");
            builder.Append("<button class=\"btn sm\" data-plugin-action=\"refresh\">刷新</button>");
            builder.Append($"<button class=\"btn sm\" data-plugin-action=\"toggle\">" +
                           $"{(PluginProfiler.Enabled ? "暂停采集" : "恢复采集")}</button>");
            builder.Append("<button class=\"btn sm\" data-plugin-action=\"reset\">清空数据</button>");
            builder.Append("<button class=\"btn sm\" data-plugin-action=\"baseline\">保存基线</button>");
            builder.Append("<button class=\"btn sm\" data-plugin-action=\"baseline-clear\">清除基线</button>");
            builder.Append("</div>");

            AppendAlerts(builder);
            AppendBaselineDiff(builder);

            if (rows.Count == 0)
            {
                builder.Append("<div class=\"hint\">还没有数据：运行插件命令或等待事件触发后再刷新。</div></div>");
                return builder.ToString();
            }

            builder.Append("<table><thead><tr><th>#</th><th>类型</th><th>插件</th><th>活动</th>" +
                           "<th>次数</th><th>总耗时</th><th>平均</th><th>最大</th><th>慢</th></tr></thead><tbody>");
            int index = 0;
            foreach (PluginProfileRow row in rows.Take(25))
            {
                index++;
                builder.Append("<tr>");
                builder.Append($"<td>{index}</td>");
                builder.Append($"<td>{PluginProfiler.KindLabel(row.Kind)}</td>");
                builder.Append($"<td>{Escape(row.Plugin)}</td>");
                builder.Append($"<td><code>{(row.Alerted ? "⚠ " : "")}{Escape(row.Name)}</code></td>");
                builder.Append($"<td>{row.Count}</td>");
                builder.Append($"<td>{PluginProfiler.FormatMs(row.TotalMs)}</td>");
                builder.Append($"<td>{PluginProfiler.FormatMs(row.AverageMs)}</td>");
                builder.Append($"<td>{PluginProfiler.FormatMs(row.MaxMs)}</td>");
                builder.Append(row.SlowCount > 0
                    ? $"<td style=\"color:var(--warn)\">{row.SlowCount}</td>"
                    : "<td>0</td>");
                builder.Append("</tr>");
            }
            builder.Append("</tbody></table>");

            AppendPluginBars(builder, rows);
            AppendSlowSamples(builder, rows);

            builder.Append("</div>");
            return builder.ToString();
        }

        private static void AppendAlerts(StringBuilder builder)
        {
            IReadOnlyList<PluginSlowAlert> alerts = PluginProfiler.RecentAlerts(3);
            if (alerts.Count == 0)
                return;

            builder.Append("<div class=\"panel-note\" style=\"color:var(--warn)\">" +
                           $"⚠ 慢调用告警：累计 {PluginProfiler.AlertTotal} 条" +
                           $"（{PluginProfiler.AlertWindowSeconds}s 内 ≥{PluginProfiler.AlertCount} 次触发，相同窗口内不重复报）</div>");
            builder.Append("<div class=\"stack\" style=\"gap:2px\">");
            foreach (PluginSlowAlert alert in alerts)
            {
                builder.Append($"<div class=\"hint\" style=\"color:var(--warn)\">" +
                               $"[{alert.RaisedAt:HH:mm:ss}] {Escape(alert.Plugin)} · {PluginProfiler.KindLabel(alert.Kind)} {Escape(alert.Name)} · " +
                               $"{alert.WindowSeconds}s 内 {alert.SlowInWindow} 次 · 本次 {PluginProfiler.FormatMs(alert.LastMs)} · " +
                               $"最慢 {PluginProfiler.FormatMs(alert.MaxMs)}</div>");
            }
            builder.Append("</div>");
        }

        private static void AppendBaselineDiff(StringBuilder builder)
        {
            if (!PluginProfiler.HasBaseline)
                return;

            IReadOnlyList<PluginBaselineDiff> diffs = PluginProfiler.BaselineDiff(4);
            builder.Append($"<div class=\"panel-note\" style=\"margin-top:6px\">对比基线（{PluginProfiler.BaselineAt:HH:mm:ss}）：" +
                           (diffs.Count == 0 ? "调用次数与平均耗时没有变化" : "平均耗时变化最大") + "</div>");
            if (diffs.Count == 0)
                return;

            builder.Append("<div class=\"stack\" style=\"gap:2px\">");
            foreach (PluginBaselineDiff diff in diffs)
            {
                string color = diff.AfterMs > diff.BeforeMs ? "var(--warn)" : "var(--ok)";
                string arrow = diff.AfterMs >= diff.BeforeMs ? "↑" : "↓";
                builder.Append($"<div class=\"hint\" style=\"color:{color}\">{arrow} {Escape(diff.Plugin)} · " +
                               $"{PluginProfiler.KindLabel(diff.Kind)} {Escape(diff.Name)} · " +
                               $"{PluginProfiler.FormatMs(diff.BeforeMs)} → {PluginProfiler.FormatMs(diff.AfterMs)}" +
                               $"（{diff.ChangePercent:+0.#;-0.#;0}%）· {diff.CountBefore} → {diff.CountAfter} 次</div>");
            }
            builder.Append("</div>");
        }

        private static void AppendPluginBars(StringBuilder builder, IReadOnlyList<PluginProfileRow> rows)
        {
            double total = rows.Sum(row => row.TotalMs);
            if (total <= 0)
                return;

            (string Plugin, double Total, long Count)[] plugins = rows
                .GroupBy(row => row.Plugin, StringComparer.OrdinalIgnoreCase)
                .Select(group => (Plugin: group.Key, Total: group.Sum(row => row.TotalMs),
                                  Count: group.Sum(row => row.Count)))
                .OrderByDescending(item => item.Total)
                .Take(6)
                .ToArray();

            double peak = plugins[0].Total;
            builder.Append("<div class=\"panel-note\" style=\"margin-top:6px\">按插件占已剖析耗时：</div>");
            builder.Append("<div class=\"stack\" style=\"gap:4px\">");
            foreach ((string plugin, double pluginTotal, long count) in plugins)
            {
                int width = peak <= 0 ? 0 : (int)Math.Round(pluginTotal / peak * 100);
                builder.Append("<div style=\"display:grid;grid-template-columns:140px 1fr 64px;gap:8px;align-items:center\">");
                builder.Append($"<span style=\"overflow:hidden;text-overflow:ellipsis;white-space:nowrap\">{Escape(plugin)}</span>");
                builder.Append("<span style=\"height:8px;border-radius:4px;background:var(--c-line);overflow:hidden;display:block\">" +
                               $"<span style=\"display:block;height:8px;width:{Math.Clamp(width, 0, 100)}%;" +
                               "background:var(--accent);opacity:.85\"></span></span>");
                builder.Append($"<span class=\"hint\" style=\"text-align:right\">{pluginTotal / total * 100:0.#}% · {count} 次</span>");
                builder.Append("</div>");
            }
            builder.Append("</div>");
        }

        private static void AppendSlowSamples(StringBuilder builder, IReadOnlyList<PluginProfileRow> rows)
        {
            PluginProfileRow[] slow = rows
                .Where(row => !string.IsNullOrWhiteSpace(row.SlowStack))
                .OrderByDescending(row => row.SlowSampleMs)
                .Take(3)
                .ToArray();

            if (slow.Length == 0)
                return;

            builder.Append("<details style=\"margin-top:8px\"><summary class=\"hint\">最慢调用样本（点击展开）</summary>");
            foreach (PluginProfileRow row in slow)
            {
                builder.Append($"<div class=\"panel-note\" style=\"margin-top:6px\">" +
                               $"[{PluginProfiler.FormatMs(row.SlowSampleMs)}] {Escape(row.Plugin)} · " +
                               $"{PluginProfiler.KindLabel(row.Kind)} {Escape(row.Name)} · " +
                               $"{row.SlowSampleAt:HH:mm:ss}（共 {row.SlowCount} 次慢调用）</div>");
                builder.Append("<pre style=\"white-space:pre-wrap;font-family:var(--f-mono);font-size:11.5px;" +
                               "line-height:1.5;opacity:.85;margin:0\">" + Escape(row.SlowStack) + "</pre>");
            }
            builder.Append("</details>");
        }

        private static string Escape(string? text) => WebUtility.HtmlEncode(text ?? "");
    }
}
