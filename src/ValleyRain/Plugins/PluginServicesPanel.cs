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
    /// 服务端内置的 WebUI「插件服务」面板（不属于任何插件）。
    ///
    /// 展示 <c>plugins/.shared</c> 共享契约、类型化服务提供者、每个插件暴露的服务，
    /// 并提供热重载 / 启停按钮与 ALC 卸载泄漏检测结果。动作通过
    /// <c>data-plugin-action</c> + <c>data-plugin-payload</c>（插件名）走
    /// <c>/api/plugins/web/action</c>，返回 <c>{ text, html }</c> 就地替换面板内容。
    /// </summary>
    internal static class PluginServicesPanel
    {
        public const string PanelId = "services";

        /// <summary>类型化服务注册表里契约键的前缀（见 PluginServices.TypedKey）。</summary>
        private const string TypedKeyPrefix = "contract:";

        public static PluginPanelInfo CreatePanel() => new()
        {
            Plugin = PluginProfilerPanel.Owner,
            Id = PanelId,
            Title = "插件服务",
            Description = "服务端内置：共享契约、类型化服务、热重载/启停与 ALC 泄漏检测",
            Icon = "🧩",
            Order = 1,
            RefreshSeconds = 0,
            Html = BuildHtml(),
            AllowActions = true
        };

        /// <summary>处理面板按钮；返回 JSON（<c>text</c> 提示 + <c>html</c> 新内容）。</summary>
        public static string Handle(string action, string? payload)
        {
            ServerConfig config = ServerConfig.Current;
            string verb = (action ?? "").Trim().ToLowerInvariant();
            string target = (payload ?? "").Trim();
            string text;

            switch (verb)
            {
                case "plugin-reload":
                    text = target.Length == 0
                        ? "缺少插件名。"
                        : PluginHost.Reload(config, target) ?? $"已重载插件 '{target}'。";
                    break;

                case "plugins-reload-all":
                    text = PluginHost.ReloadAll(config);
                    break;

                case "plugin-disable":
                case "plugin-enable":
                    bool enable = verb == "plugin-enable";
                    if (target.Length == 0)
                    {
                        text = "缺少插件名。";
                        break;
                    }

                    text = PluginHost.SetEnabled(config, target, enable) ??
                           (enable ? $"已启用插件 '{target}'。" : $"已停用插件 '{target}'。");
                    break;

                default:
                    text = "已刷新。";
                    break;
            }

            return JsonSerializer.Serialize(new { text, html = BuildHtml() });
        }

        public static string BuildHtml()
        {
            var builder = new StringBuilder();
            IReadOnlyList<LoadedPlugin> loaded = PluginHost.Loaded;
            IReadOnlyList<DiscoveredPlugin> discovered = PluginHost.Discovered;
            IReadOnlyList<string> contracts = SharedContractHost.Describe();
            IReadOnlyList<string> typedServices = PluginServices.DescribeTypedServices();
            (int pendingProbes, int leakedProbes, IReadOnlyList<string> leakedNames) = PluginHost.GetUnloadProbeSummary();
            DiscoveredPlugin[] inactive = discovered.Where(item => item.Status != PluginStatus.Loaded).ToArray();

            builder.Append("<div class=\"stack\">");
            builder.Append($"<div class=\"panel-note\">共享契约 {contracts.Count} 个 · 类型化服务 {typedServices.Count} 个 · " +
                           $"已加载 {loaded.Count} 个 · 未加载 {inactive.Length} 个 · " +
                           $"卸载检测 待检 {pendingProbes} / 泄漏 {leakedProbes}</div>");

            builder.Append("<div class=\"row-inline\" style=\"flex-wrap:wrap;gap:6px\">");
            builder.Append("<button class=\"btn sm\" data-plugin-action=\"services-refresh\">刷新</button>");
            builder.Append("<button class=\"btn sm\" data-plugin-action=\"plugins-reload-all\">重载全部插件包</button>");
            builder.Append("</div>");

            if (leakedProbes > 0)
            {
                builder.Append("<div class=\"panel-note\" style=\"color:var(--warn)\">⚠ ALC 泄漏：" +
                               $"{Escape(string.Join("、", leakedNames))} 的加载上下文在卸载 60 秒后仍被引用" +
                               "（检查静态事件、后台线程或未释放的定时器）。</div>");
            }

            AppendContracts(builder, contracts);
            AppendTypedServices(builder, typedServices);
            AppendLoadedTable(builder, loaded);
            AppendInactive(builder, inactive);

            builder.Append("</div>");
            return builder.ToString();
        }

        private static void AppendContracts(StringBuilder builder, IReadOnlyList<string> contracts)
        {
            string directory = SharedContractHost.DirectoryPath.Length > 0 ? SharedContractHost.DirectoryPath : "";
            builder.Append("<div class=\"panel-note\" style=\"margin-top:6px\">共享契约（变更需重启）：</div>");
            if (contracts.Count == 0)
            {
                builder.Append("<div class=\"hint\">没有共享契约：把接口 DLL 放进 <code>plugins/.shared</code>，" +
                               "多个插件包引用同名契约时就会共用同一份类型标识。</div>");
                return;
            }

            if (directory.Length > 0)
                builder.Append($"<div class=\"hint\"><code>{Escape(directory)}</code></div>");

            builder.Append("<div class=\"stack\" style=\"gap:2px\">");
            foreach (string contract in contracts)
                builder.Append($"<div><code>{Escape(contract)}</code></div>");
            builder.Append("</div>");
        }

        private static void AppendTypedServices(StringBuilder builder, IReadOnlyList<string> typedServices)
        {
            builder.Append($"<div class=\"panel-note\" style=\"margin-top:6px\">类型化服务（{typedServices.Count}）：</div>");
            if (typedServices.Count == 0)
            {
                builder.Append("<div class=\"hint\">还没有插件注册类型化服务（<code>Services.Register&lt;T&gt;</code>）。</div>");
                return;
            }

            builder.Append("<div class=\"stack\" style=\"gap:2px\">");
            foreach (string service in typedServices)
            {
                int arrow = service.IndexOf('←');
                if (arrow <= 0)
                {
                    builder.Append($"<div><code>{Escape(service)}</code></div>");
                    continue;
                }

                string contract = service[..arrow].Trim();
                string provider = service[(arrow + 1)..].Trim();
                builder.Append($"<div><code>{Escape(contract)}</code> ← {Escape(provider)}</div>");
            }
            builder.Append("</div>");
        }

        private static void AppendLoadedTable(StringBuilder builder, IReadOnlyList<LoadedPlugin> loaded)
        {
            builder.Append("<table style=\"margin-top:6px\"><thead><tr><th>插件</th><th>版本</th><th>包</th>" +
                           "<th>服务</th><th>操作</th></tr></thead><tbody>");
            if (loaded.Count == 0)
            {
                builder.Append("<tr><td colspan=\"5\" class=\"hint\">没有已加载的插件。</td></tr>");
            }
            else
            {
                foreach (LoadedPlugin plugin in loaded)
                {
                    IReadOnlyList<string> names = plugin.Services?.OwnedNames() ?? Array.Empty<string>();
                    int typed = names.Count(name => name.StartsWith(TypedKeyPrefix, StringComparison.OrdinalIgnoreCase));
                    int strings = names.Count - typed;

                    builder.Append("<tr>");
                    builder.Append($"<td>{Escape(plugin.Name)}{(plugin.IsBundle ? " <span class=\"badge muted\">包</span>" : "")}</td>");
                    builder.Append($"<td>v{Escape(plugin.Version)}</td>");
                    builder.Append($"<td><code>{Escape(plugin.DirectoryName)}</code></td>");
                    builder.Append(typed + strings == 0
                        ? "<td class=\"hint\">—</td>"
                        : $"<td>类型化 {typed} · 字符串 {strings}</td>");
                    builder.Append("<td><span class=\"row-inline\" style=\"gap:4px\">");
                    builder.Append($"<button class=\"btn sm\" data-plugin-action=\"plugin-reload\" " +
                                   $"data-plugin-payload=\"{Escape(plugin.Name)}\">重载</button>");
                    builder.Append($"<button class=\"btn sm ghost\" data-plugin-action=\"plugin-disable\" " +
                                   $"data-plugin-payload=\"{Escape(plugin.Name)}\">停用</button>");
                    builder.Append("</span></td>");
                    builder.Append("</tr>");
                }
            }
            builder.Append("</tbody></table>");
        }

        private static void AppendInactive(StringBuilder builder, IReadOnlyList<DiscoveredPlugin> inactive)
        {
            if (inactive.Count == 0)
                return;

            builder.Append("<div class=\"panel-note\" style=\"margin-top:6px\">未加载：</div>");
            builder.Append("<table><thead><tr><th>插件</th><th>状态</th><th>原因</th><th>操作</th></tr></thead><tbody>");
            foreach (DiscoveredPlugin plugin in inactive)
            {
                bool disabled = plugin.Status == PluginStatus.Disabled;
                builder.Append("<tr>");
                builder.Append($"<td>{Escape(plugin.Name)}</td>");
                builder.Append($"<td>{(disabled ? "已禁用" : "加载失败")}</td>");
                builder.Append($"<td class=\"hint\">{Escape(plugin.Error ?? "—")}</td>");
                builder.Append("<td>");
                if (disabled)
                {
                    builder.Append($"<button class=\"btn sm\" data-plugin-action=\"plugin-enable\" " +
                                   $"data-plugin-payload=\"{Escape(plugin.Name)}\">启用</button>");
                }
                else
                {
                    builder.Append($"<button class=\"btn sm\" data-plugin-action=\"plugin-reload\" " +
                                   $"data-plugin-payload=\"{Escape(plugin.Name)}\">重试</button>");
                }
                builder.Append("</td></tr>");
            }
            builder.Append("</tbody></table>");
        }

        private static string Escape(string? text) => WebUtility.HtmlEncode(text ?? "");
    }
}
