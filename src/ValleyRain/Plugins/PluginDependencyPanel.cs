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
    /// 服务端内置的 WebUI「插件依赖」面板（不属于任何插件）。
    ///
    /// 把每个插件声明的硬依赖 / 软依赖 / <c>LoadBefore</c>/<c>LoadAfter</c> 与提供方状态摊平，
    /// 标出未安装、提供方被禁用、加载失败、版本不满足与依赖循环，并提供按依赖顺序重载。
    /// 动作通过 <c>data-plugin-action</c> + <c>data-plugin-payload</c>（包名）走
    /// <c>/api/plugins/web/action</c>，返回 <c>{ text, html }</c> 就地替换面板内容。
    /// </summary>
    internal static class PluginDependencyPanel
    {
        public const string PanelId = "dependencies";

        public static PluginPanelInfo CreatePanel() => new()
        {
            Plugin = PluginProfilerPanel.Owner,
            Id = PanelId,
            Title = "插件依赖",
            Description = "服务端内置：依赖/顺序约束、版本满足情况、循环与批量重载",
            Icon = "🔗",
            Order = 2,
            RefreshSeconds = 0,
            Html = BuildHtml(),
            AllowActions = true
        };

        /// <summary>Handles this panel's buttons; the reply replaces the panel body.</summary>
        public static string Handle(string action, string? payload)
        {
            ServerConfig config = ServerConfig.Current;
            string verb = (action ?? "").Trim().ToLowerInvariant();
            string target = (payload ?? "").Trim();
            string text;

            switch (verb)
            {
                case "dependencies-reload":
                    text = target.Length == 0
                        ? "缺少插件名。"
                        : PluginHost.Reload(config, target) ?? $"已重载 '{target}'。";
                    break;

                case "dependencies-reload-all":
                    text = PluginHost.ReloadAll(config);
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
            IReadOnlyList<DiscoveredPlugin> discovered = PluginHost.Discovered;
            (IReadOnlyDictionary<string, string> cycles, IReadOnlyDictionary<string, string> problems) =
                PluginHost.GetDependencyDiagnostics();

            DiscoveredPlugin[] rows = discovered
                .OrderBy(plugin => plugin.PackageName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(plugin => plugin.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var providers = new Dictionary<string, DiscoveredPlugin>(StringComparer.OrdinalIgnoreCase);
            foreach (DiscoveredPlugin plugin in rows)
            {
                providers.TryAdd(plugin.Name, plugin);
                providers.TryAdd(plugin.PackageName, plugin);
            }

            int hard = 0, soft = 0, order = 0, unmet = 0;
            foreach (DiscoveredPlugin plugin in rows)
            {
                PluginManifest manifest = plugin.Manifest ?? new PluginManifest { Name = plugin.Name };
                hard += manifest.Dependencies.Count;
                soft += manifest.SoftDependencies.Count;
                order += manifest.LoadBefore.Count + manifest.LoadAfter.Count;

                foreach (string spec in manifest.Dependencies)
                {
                    if (CheckSpec(spec, plugin, providers) != null)
                        unmet++;
                }
            }

            builder.Append("<div class=\"stack\">");
            builder.Append($"<div class=\"panel-note\">插件 {rows.Length} 个 · 硬依赖 {hard} · 软依赖 {soft} · " +
                           $"顺序约束 {order} · 循环 {cycles.Count} · 未满足 {unmet}</div>");

            builder.Append("<div class=\"row-inline\" style=\"flex-wrap:wrap;gap:6px\">");
            builder.Append("<button class=\"btn sm\" data-plugin-action=\"dependencies-refresh\">刷新</button>");
            builder.Append("<button class=\"btn sm\" data-plugin-action=\"dependencies-reload-all\">按依赖顺序重载全部</button>");
            builder.Append("</div>");

            if (unmet > 0 || cycles.Count > 0)
            {
                builder.Append("<div class=\"panel-note\" style=\"color:var(--warn)\">⚠ 依赖未满足或存在循环：" +
                               "这些插件会被拒绝加载（未就绪的软依赖只影响顺序）。</div>");
            }

            AppendGraph(builder, rows, cycles);
            AppendTable(builder, rows, providers, cycles);
            AppendProblems(builder, cycles, problems);
            AppendArbitration(builder);

            builder.Append("</div>");
            return builder.ToString();
        }

        /// <summary>Returns a readable reason when <paramref name="spec"/> cannot be satisfied.</summary>
        private static string? CheckSpec(
            string spec,
            DiscoveredPlugin owner,
            IReadOnlyDictionary<string, DiscoveredPlugin> providers)
        {
            PluginDependency dependency = PluginDependency.Parse(spec);
            if (string.IsNullOrWhiteSpace(dependency.Name))
                return null;

            if (!providers.TryGetValue(dependency.Name, out DiscoveredPlugin? provider))
                return $"{dependency.Describe()}：未安装";

            if (provider.Status == PluginStatus.Disabled)
                return $"{dependency.Describe()}：提供方 '{provider.PackageName}' 已禁用";
            if (provider.Status == PluginStatus.Failed)
                return $"{dependency.Describe()}：提供方 '{provider.PackageName}' 加载失败";
            if (!dependency.IsVersionSatisfied(provider.Version))
                return $"{dependency.Describe()}：当前 {provider.Version}";

            return null;
        }

        private sealed class GraphNode
        {
            public string Id = "";
            public string Label = "";
            public string Package = "";
            public string Version = "";
            public PluginStatus Status;
            public bool Cyclic;
        }

        private sealed class GraphEdge
        {
            /// <summary>Dependent plugin (right side).</summary>
            public string From = "";

            /// <summary>Dependency it needs (left side).</summary>
            public string To = "";

            public string Kind = "hard";
        }

        /// <summary>
        /// Layered SVG graph: dependencies sit in the left-most columns, consumers drift right.
        /// Hard dependencies are solid arrows, soft dependencies dashed, ordering constraints dotted.
        /// Cyclic packages are pinned to column 0 and drawn with a warning stroke so the loop is visible.
        /// </summary>
        private static void AppendGraph(
            StringBuilder builder,
            IReadOnlyList<DiscoveredPlugin> rows,
            IReadOnlyDictionary<string, string> cycles)
        {
            if (rows.Count == 0)
                return;

            var nodes = new List<GraphNode>();
            var byName = new Dictionary<string, GraphNode>(StringComparer.OrdinalIgnoreCase);
            foreach (DiscoveredPlugin row in rows)
            {
                var node = new GraphNode
                {
                    Id = row.Name,
                    Label = row.Name,
                    Package = row.PackageName,
                    Version = row.Version,
                    Status = row.Status,
                    Cyclic = cycles.ContainsKey(row.PackageName)
                };
                nodes.Add(node);
                byName.TryAdd(row.Name, node);
                byName.TryAdd(row.PackageName, node);
            }

            var edges = new List<GraphEdge>();
            var edgeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DiscoveredPlugin row in rows)
            {
                GraphNode owner = byName[row.Name];
                PluginManifest manifest = row.Manifest ?? new PluginManifest { Name = row.Name };
                foreach (string spec in manifest.Dependencies)
                    AddEdge(edges, edgeKeys, byName, owner, spec, "hard", reverse: false);
                foreach (string spec in manifest.SoftDependencies)
                    AddEdge(edges, edgeKeys, byName, owner, spec, "soft", reverse: false);
                foreach (string spec in manifest.LoadAfter)
                    AddEdge(edges, edgeKeys, byName, owner, spec, "order", reverse: false);
                foreach (string spec in manifest.LoadBefore)
                    AddEdge(edges, edgeKeys, byName, owner, spec, "order", reverse: true);
            }

            // Longest-path depth over hard edges; cyclic packages stay in column 0 so the
            // graph cannot grow without bound on A -> B -> A.
            var depth = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (GraphNode node in nodes)
                depth[node.Id] = 0;
            var cyclicIds = new HashSet<string>(
                nodes.Where(node => node.Cyclic).Select(node => node.Id), StringComparer.OrdinalIgnoreCase);

            for (int iteration = 0; iteration < nodes.Count; iteration++)
            {
                bool changed = false;
                foreach (GraphEdge edge in edges)
                {
                    if (edge.Kind != "hard" || cyclicIds.Contains(edge.From) || cyclicIds.Contains(edge.To))
                        continue;
                    int candidate = depth[edge.To] + 1;
                    if (candidate > depth[edge.From])
                    {
                        depth[edge.From] = candidate;
                        changed = true;
                    }
                }
                if (!changed)
                    break;
            }

            const int nodeWidth = 158;
            const int nodeHeight = 38;
            const int gapX = 62;
            const int gapY = 14;
            const int margin = 14;

            var columns = nodes
                .GroupBy(node => depth[node.Id])
                .OrderBy(group => group.Key)
                .Select(group => group.OrderBy(node => node.Label, StringComparer.OrdinalIgnoreCase).ToList())
                .ToList();
            int rowsInTallest = columns.Max(column => column.Count);
            int width = margin * 2 + columns.Count * nodeWidth + (columns.Count - 1) * gapX;
            int height = margin * 2 + rowsInTallest * nodeHeight + (rowsInTallest - 1) * gapY;

            var positions = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
            for (int column = 0; column < columns.Count; column++)
            {
                for (int rowIndex = 0; rowIndex < columns[column].Count; rowIndex++)
                {
                    positions[columns[column][rowIndex].Id] = (
                        margin + column * (nodeWidth + gapX),
                        margin + rowIndex * (nodeHeight + gapY));
                }
            }

            builder.Append("<div class=\"panel-note\" style=\"margin-top:8px\">依赖图（左 = 被依赖，右 = 依赖方）：</div>");
            builder.Append("<div style=\"overflow:auto;border:1px solid var(--c-line);border-radius:10px;" +
                           "padding:6px;background:rgba(127,127,127,0.06)\">");
            builder.Append($"<svg viewBox=\"0 0 {width} {height}\" width=\"{width}\" height=\"{height}\" " +
                           "xmlns=\"http://www.w3.org/2000/svg\" role=\"img\" aria-label=\"plugin dependency graph\">");
            builder.Append("<defs>");
            AppendMarker(builder, "dep-hard", "var(--accent)");
            AppendMarker(builder, "dep-soft", "var(--c-line)");
            AppendMarker(builder, "dep-order", "var(--c-line)");
            builder.Append("</defs>");

            foreach (GraphEdge edge in edges)
            {
                if (!positions.TryGetValue(edge.From, out (int X, int Y) from) ||
                    !positions.TryGetValue(edge.To, out (int X, int Y) to))
                    continue;

                int x1 = to.X + nodeWidth;
                int y1 = to.Y + nodeHeight / 2;
                int x2 = from.X;
                int y2 = from.Y + nodeHeight / 2;

                string path = x1 <= x2
                    ? $"M {x1} {y1} C {x1 + 46} {y1 - 46}, {x2 - 46} {y2 - 46}, {x2} {y2}"
                    : $"M {x1} {y1} C {x1 + 40} {y1}, {x2 - 40} {y2}, {x2} {y2}";

                string style = edge.Kind switch
                {
                    "soft" => "stroke:var(--c-line);stroke-width:1.2;fill:none;stroke-dasharray:5 4;opacity:.9",
                    "order" => "stroke:var(--c-line);stroke-width:1;fill:none;stroke-dasharray:2 4;opacity:.8",
                    _ => "stroke:var(--accent);stroke-width:1.4;fill:none;opacity:.7"
                };

                builder.Append($"<path d=\"{path}\" style=\"{style}\" marker-end=\"url(#dep-{edge.Kind})\"/>");
            }

            foreach (GraphNode node in nodes)
            {
                if (!positions.TryGetValue(node.Id, out (int X, int Y) position))
                    continue;

                string stroke = node.Cyclic || node.Status == PluginStatus.Failed
                    ? "var(--warn)"
                    : node.Status == PluginStatus.Disabled ? "var(--c-line)" : "var(--accent)";
                string dash = node.Status == PluginStatus.Disabled ? " stroke-dasharray=\"4 4\"" : "";

                builder.Append($"<g><title>{Escape(node.Label)} v{Escape(node.Version)} · {Escape(node.Package)}</title>");
                builder.Append($"<rect x=\"{position.X}\" y=\"{position.Y}\" width=\"{nodeWidth}\" height=\"{nodeHeight}\" " +
                               $"rx=\"9\" fill=\"rgba(127,127,127,0.10)\" style=\"stroke:{stroke};stroke-width:1.3\"{dash}/>");
                builder.Append($"<text x=\"{position.X + 9}\" y=\"{position.Y + 16}\" font-size=\"12\" " +
                               $"style=\"fill:currentColor\">{Escape(Shorten(node.Label, 19))}</text>");
                builder.Append($"<text x=\"{position.X + 9}\" y=\"{position.Y + 31}\" font-size=\"10\" " +
                               $"style=\"fill:var(--c-line)\">{Escape(Shorten(node.Package, 22))} · v{Escape(node.Version)}</text>");
                builder.Append("</g>");
            }

            builder.Append("</svg></div>");
            builder.Append("<div class=\"hint\">实线 = 硬依赖 · 虚线 = 软依赖 · 点线 = LoadBefore/LoadAfter · " +
                           "黄色边框 = 加载失败或依赖循环</div>");
        }

        private static void AddEdge(
            List<GraphEdge> edges,
            HashSet<string> edgeKeys,
            IReadOnlyDictionary<string, GraphNode> byName,
            GraphNode owner,
            string spec,
            string kind,
            bool reverse)
        {
            PluginDependency dependency = PluginDependency.Parse(spec);
            if (string.IsNullOrWhiteSpace(dependency.Name))
                return;
            if (!byName.TryGetValue(dependency.Name, out GraphNode? target) ||
                string.Equals(target.Id, owner.Id, StringComparison.OrdinalIgnoreCase))
                return;

            GraphEdge edge = reverse
                ? new GraphEdge { From = target.Id, To = owner.Id, Kind = kind }
                : new GraphEdge { From = owner.Id, To = target.Id, Kind = kind };

            if (edgeKeys.Add($"{edge.From}|{edge.To}|{edge.Kind}"))
                edges.Add(edge);
        }

        private static void AppendMarker(StringBuilder builder, string id, string color)
        {
            builder.Append($"<marker id=\"{id}\" viewBox=\"0 0 8 8\" refX=\"7\" refY=\"4\" " +
                           "markerWidth=\"7\" markerHeight=\"7\" orient=\"auto-start-reverse\">" +
                           $"<path d=\"M0,0 L8,4 L0,8 z\" style=\"fill:{color}\"/></marker>");
        }

        private static string Shorten(string? text, int max)
        {
            string value = text ?? "";
            return value.Length <= max ? value : value[..(max - 1)] + "…";
        }

        private static void AppendTable(
            StringBuilder builder,
            IReadOnlyList<DiscoveredPlugin> rows,
            IReadOnlyDictionary<string, DiscoveredPlugin> providers,
            IReadOnlyDictionary<string, string> cycles)
        {
            builder.Append("<table style=\"margin-top:6px\"><thead><tr><th>插件</th><th>版本</th><th>包</th>" +
                           "<th>状态</th><th>硬依赖</th><th>软依赖 / 顺序</th><th>操作</th></tr></thead><tbody>");

            if (rows.Count == 0)
            {
                builder.Append("<tr><td colspan=\"7\" class=\"hint\">没有发现插件包。</td></tr>");
            }
            else
            {
                foreach (DiscoveredPlugin plugin in rows)
                {
                    PluginManifest manifest = plugin.Manifest ?? new PluginManifest { Name = plugin.Name };
                    builder.Append("<tr>");
                    builder.Append($"<td>{Escape(plugin.Name)}{(plugin.IsBundle ? " <span class=\"badge muted\">包</span>" : "")}</td>");
                    builder.Append($"<td>v{Escape(plugin.Version)}</td>");
                    builder.Append($"<td><code>{Escape(plugin.PackageName)}</code></td>");
                    builder.Append($"<td>{StatusLabel(plugin, cycles)}</td>");
                    builder.Append($"<td>{DescribeHard(manifest, providers)}</td>");
                    builder.Append($"<td class=\"hint\">{DescribeOrdering(manifest)}</td>");
                    builder.Append("<td><span class=\"row-inline\" style=\"gap:4px\">");
                    builder.Append($"<button class=\"btn sm\" data-plugin-action=\"dependencies-reload\" " +
                                   $"data-plugin-payload=\"{Escape(plugin.PackageName)}\">重载包</button>");
                    builder.Append("</span></td>");
                    builder.Append("</tr>");
                }
            }

            builder.Append("</tbody></table>");
        }

        private static string StatusLabel(DiscoveredPlugin plugin, IReadOnlyDictionary<string, string> cycles)
        {
            if (cycles.ContainsKey(plugin.PackageName))
                return "<span style=\"color:var(--warn)\">依赖循环</span>";

            return plugin.Status switch
            {
                PluginStatus.Loaded => "已加载",
                PluginStatus.Disabled => "已禁用",
                _ => "<span style=\"color:var(--warn)\">加载失败</span>"
            };
        }

        private static string DescribeHard(
            PluginManifest manifest,
            IReadOnlyDictionary<string, DiscoveredPlugin> providers)
        {
            if (manifest.Dependencies.Count == 0)
                return "<span class=\"hint\">—</span>";

            var builder = new StringBuilder();
            for (int i = 0; i < manifest.Dependencies.Count; i++)
            {
                string spec = manifest.Dependencies[i];
                PluginDependency dependency = PluginDependency.Parse(spec);
                if (i > 0)
                    builder.Append("<br>");

                if (providers.TryGetValue(dependency.Name, out DiscoveredPlugin? provider) &&
                    provider.Status == PluginStatus.Loaded &&
                    dependency.IsVersionSatisfied(provider.Version))
                {
                    builder.Append($"<code>{Escape(spec)}</code> <span class=\"hint\">v{Escape(provider.Version)}</span>");
                }
                else
                {
                    builder.Append($"<code style=\"color:var(--warn)\">{Escape(spec)}</code>");
                }
            }

            return builder.ToString();
        }

        private static string DescribeOrdering(PluginManifest manifest)
        {
            var parts = new List<string>();
            if (manifest.SoftDependencies.Count > 0)
                parts.Add("软 " + string.Join(", ", manifest.SoftDependencies));
            if (manifest.LoadBefore.Count > 0)
                parts.Add("先于 " + string.Join(", ", manifest.LoadBefore));
            if (manifest.LoadAfter.Count > 0)
                parts.Add("后于 " + string.Join(", ", manifest.LoadAfter));
            return parts.Count == 0 ? "—" : Escape(string.Join(" · ", parts));
        }

        private static void AppendProblems(
            StringBuilder builder,
            IReadOnlyDictionary<string, string> cycles,
            IReadOnlyDictionary<string, string> problems)
        {
            if (cycles.Count == 0 && problems.Count == 0)
                return;

            builder.Append("<div class=\"panel-note\" style=\"margin-top:6px\">依赖问题：</div>");
            builder.Append("<div class=\"stack\" style=\"gap:2px\">");
            foreach (KeyValuePair<string, string> cycle in cycles)
                builder.Append($"<div style=\"color:var(--warn)\"><code>{Escape(cycle.Key)}</code> 循环：{Escape(cycle.Value)}</div>");
            foreach (KeyValuePair<string, string> problem in problems)
                builder.Append($"<div><code>{Escape(problem.Key)}</code> {Escape(problem.Value)}</div>");
            builder.Append("</div>");
        }

        private static void AppendArbitration(StringBuilder builder)
        {
            DependencyReport report = PluginDependencyGraph.Analyze();
            if (report.Conflicts.Count == 0 && report.DuplicateProviders.Count == 0)
                return;

            builder.Append("<div class=\"panel-note\" style=\"margin-top:6px\">版本仲裁：</div>");
            builder.Append("<div class=\"stack\" style=\"gap:2px\">");
            foreach (DependencyConflict conflict in report.Conflicts)
                builder.Append($"<div style=\"color:var(--warn)\"><code>{Escape(conflict.Name)}</code> " +
                               $"{Escape(conflict.Detail)}</div>");
            foreach (string duplicate in report.DuplicateProviders)
                builder.Append($"<div style=\"color:var(--warn)\">同名提供方：{Escape(duplicate)}</div>");
            builder.Append("</div>");
        }

        private static string Escape(string? text) => WebUtility.HtmlEncode(text ?? "");
    }
}
