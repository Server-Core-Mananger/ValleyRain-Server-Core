#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;

namespace ValleyRain
{
    /// <summary>一条依赖边（硬依赖 / 软依赖 / 顺序约束）的解析结果。</summary>
    internal sealed class DependencyLink
    {
        public string Owner { get; init; } = "";
        public string OwnerPackage { get; init; } = "";
        public string Target { get; init; } = "";
        public string Spec { get; init; } = "";
        public string Kind { get; init; } = "hard";
        public string? ProviderPackage { get; init; }
        public string? ProviderVersion { get; init; }
        public bool Satisfied { get; init; }
    }

    /// <summary>一条未满足的依赖，附带可读的传递链（A → B → C）。</summary>
    internal sealed class DependencyIssue
    {
        public string Owner { get; init; } = "";
        public string Spec { get; init; } = "";
        public string Chain { get; init; } = "";
    }

    /// <summary>多个依赖方对同一插件的版本约束无法同时满足。</summary>
    internal sealed class DependencyConflict
    {
        public string Name { get; init; } = "";
        public string Installed { get; init; } = "";
        public string Detail { get; init; } = "";
    }

    internal sealed class DependencyReport
    {
        public IReadOnlyList<DiscoveredPlugin> Plugins { get; init; } = Array.Empty<DiscoveredPlugin>();
        public IReadOnlyList<DependencyLink> Links { get; init; } = Array.Empty<DependencyLink>();
        public IReadOnlyList<DependencyIssue> Issues { get; init; } = Array.Empty<DependencyIssue>();
        public IReadOnlyList<DependencyConflict> Conflicts { get; init; } = Array.Empty<DependencyConflict>();
        public IReadOnlyList<string> DuplicateProviders { get; init; } = Array.Empty<string>();
        public int Hard { get; init; }
        public int Soft { get; init; }
        public int Order { get; init; }
    }

    /// <summary>
    /// 跨插件的依赖图解析：把每个插件声明的硬/软依赖与顺序约束解析到实际提供方，
    /// 生成传递链（A → B → C 未安装）、多依赖方版本仲裁（区间求交）与重复提供方提示。
    ///
    /// 纯只读分析，不改变加载行为；供 <c>plugins deps</c>、<c>plugins doctor</c> 与
    /// WebUI 依赖面板共用。
    /// </summary>
    internal static class PluginDependencyGraph
    {
        public static DependencyReport Analyze() =>
            Analyze(PluginHost.Discovered, PluginHost.GetDependencyDiagnostics().Problems);

        public static DependencyReport Analyze(
            IReadOnlyList<DiscoveredPlugin> plugins,
            IReadOnlyDictionary<string, string> packageProblems)
        {
            var links = new List<DependencyLink>();
            var issues = new List<DependencyIssue>();
            var conflicts = new List<DependencyConflict>();
            int hard = 0, soft = 0, order = 0;

            var providers = new Dictionary<string, DiscoveredPlugin>(StringComparer.OrdinalIgnoreCase);
            var duplicates = new List<string>();

            // 加载器已按版本约束/版本高低选好同名插件的提供方，这里沿用同一结果；
            // 没有选择结果时（例如只做静态分析）退回按包名排序。
            var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PluginHost.ProviderChoice choice in PluginHost.GetProviderChoices())
            {
                DiscoveredPlugin? selected = plugins.FirstOrDefault(plugin =>
                    string.Equals(plugin.Name, choice.Name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(plugin.PackageName, choice.Package, StringComparison.OrdinalIgnoreCase));
                selected ??= plugins.FirstOrDefault(plugin =>
                    string.Equals(plugin.Name, choice.Name, StringComparison.OrdinalIgnoreCase));
                if (selected != null)
                    providers[choice.Name] = selected;
                chosen.Add(choice.Name);

                if (choice.Ignored.Count > 0)
                {
                    duplicates.Add($"{choice.Name}：已选择 {choice.Package}(v{choice.Version})" +
                                   $"（{choice.Reason}），忽略 {string.Join("、", choice.Ignored)}");
                }
            }

            foreach (IGrouping<string, DiscoveredPlugin> group in plugins
                         .GroupBy(plugin => plugin.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (chosen.Contains(group.Key))
                    continue;

                DiscoveredPlugin[] candidates = group
                    .OrderBy(plugin => plugin.PackageName, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                providers[group.Key] = candidates[0];
                if (candidates.Length > 1)
                {
                    duplicates.Add($"{group.Key} 由 {candidates.Length} 个包提供：" +
                                   string.Join("、", candidates.Select(candidate =>
                                       $"{candidate.PackageName}(v{candidate.Version})")));
                }
            }

            foreach (DiscoveredPlugin plugin in plugins)
            {
                PluginManifest manifest = plugin.Manifest ?? new PluginManifest { Name = plugin.Name };

                foreach (string spec in manifest.Dependencies)
                {
                    hard++;
                    AddLink(plugin, spec, "hard", providers, links, issues, packageProblems);
                }

                foreach (string spec in manifest.SoftDependencies)
                {
                    soft++;
                    AddLink(plugin, spec, "soft", providers, links, issues: null, packageProblems);
                }

                foreach (string spec in manifest.LoadAfter)
                {
                    order++;
                    AddLink(plugin, spec, "order", providers, links, issues: null, packageProblems);
                }

                foreach (string spec in manifest.LoadBefore)
                {
                    order++;
                    AddLink(plugin, spec, "order", providers, links, issues: null, packageProblems);
                }
            }

            conflicts.AddRange(FindConflicts(plugins, providers));

            return new DependencyReport
            {
                Plugins = plugins,
                Links = links,
                Issues = issues,
                Conflicts = conflicts,
                DuplicateProviders = duplicates,
                Hard = hard,
                Soft = soft,
                Order = order
            };
        }

        private static void AddLink(
            DiscoveredPlugin owner,
            string spec,
            string kind,
            IReadOnlyDictionary<string, DiscoveredPlugin> providers,
            List<DependencyLink> links,
            List<DependencyIssue>? issues,
            IReadOnlyDictionary<string, string> packageProblems)
        {
            PluginDependency dependency = PluginDependency.Parse(spec);
            if (string.IsNullOrWhiteSpace(dependency.Name))
                return;

            providers.TryGetValue(dependency.Name, out DiscoveredPlugin? provider);
            bool satisfied = provider != null &&
                             provider.Status == PluginStatus.Loaded &&
                             dependency.IsVersionSatisfied(provider.Version);

            links.Add(new DependencyLink
            {
                Owner = owner.Name,
                OwnerPackage = owner.PackageName,
                Target = dependency.Name,
                Spec = spec,
                Kind = kind,
                ProviderPackage = provider?.PackageName,
                ProviderVersion = provider?.Version,
                Satisfied = satisfied
            });

            // Only hard dependencies decide whether the dependent can load.
            if (issues == null || kind != "hard" || satisfied)
                return;

            string chain = provider == null
                ? $"{owner.Name} → {dependency.Name}（未安装）"
                : $"{owner.Name} → {DescribeChain(dependency.Name, providers, packageProblems,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase))}";

            issues.Add(new DependencyIssue
            {
                Owner = owner.Name,
                Spec = spec,
                Chain = chain
            });
        }

        /// <summary>
        /// 解析一个依赖名的失败原因；提供方自身加载失败时继续沿它的第一个未安装依赖向下走，
        /// 所以 A → B → C 会显示完整链而不是只报“B 加载失败”。
        /// </summary>
        private static string DescribeChain(
            string name,
            IReadOnlyDictionary<string, DiscoveredPlugin> providers,
            IReadOnlyDictionary<string, string> packageProblems,
            HashSet<string> seen)
        {
            if (!providers.TryGetValue(name, out DiscoveredPlugin? provider))
                return $"{name}（未安装）";

            if (provider.Status == PluginStatus.Disabled)
                return $"{name}（包 {provider.PackageName} 已禁用）";

            if (provider.Status == PluginStatus.Failed)
            {
                string reason = provider.Error
                                ?? (packageProblems.TryGetValue(provider.PackageName, out string? problem)
                                    ? problem
                                    : "加载失败");

                if (seen.Add(name))
                {
                    string? nested = (provider.Manifest?.Dependencies ?? new List<string>())
                        .Select(PluginDependency.Parse)
                        .Where(dependency => !string.IsNullOrWhiteSpace(dependency.Name))
                        .Select(dependency => dependency.Name)
                        .FirstOrDefault(dependency => !providers.ContainsKey(dependency));
                    if (nested != null)
                        return $"{name} → {DescribeChain(nested, providers, packageProblems, seen)}";
                }

                return $"{name}（加载失败：{Shorten(reason, 60)}）";
            }

            return $"{name}（v{provider.Version}）";
        }

        /// <summary>
        /// 对同一依赖名的所有版本约束求交：无交集、或已安装版本落在交集外时生成一条冲突说明。
        /// 只有一个依赖方时不算冲突（普通的版本不满足已由未满足列表覆盖）。
        /// </summary>
        private static IEnumerable<DependencyConflict> FindConflicts(
            IReadOnlyList<DiscoveredPlugin> plugins,
            IReadOnlyDictionary<string, DiscoveredPlugin> providers)
        {
            var specs = new Dictionary<string, List<(string Owner, string Spec, PluginDependency Dependency)>>(
                StringComparer.OrdinalIgnoreCase);

            foreach (DiscoveredPlugin plugin in plugins)
            {
                PluginManifest manifest = plugin.Manifest ?? new PluginManifest { Name = plugin.Name };
                foreach (string spec in manifest.Dependencies)
                {
                    PluginDependency parsed = PluginDependency.Parse(spec);
                    if (string.IsNullOrWhiteSpace(parsed.Name))
                        continue;
                    if (parsed.MinimumVersion == null && parsed.MaximumVersion == null)
                        continue;

                    if (!specs.TryGetValue(parsed.Name, out List<(string, string, PluginDependency)>? list))
                        specs[parsed.Name] = list = new();
                    list.Add((plugin.Name, spec, parsed));
                }
            }

            foreach (KeyValuePair<string, List<(string Owner, string Spec, PluginDependency Dependency)>> pair in specs)
            {
                List<(string Owner, string Spec, PluginDependency Dependency)> list = pair.Value
                    .GroupBy(item => $"{item.Owner}|{item.Spec}", StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.First())
                    .ToList();
                if (list.Count < 2)
                    continue;

                string? minVersion = null;
                bool minExclusive = false;
                string? maxVersion = null;
                bool maxExclusive = false;

                foreach ((string _, string _, PluginDependency dependency) in list)
                {
                    if (dependency.MinimumVersion != null)
                    {
                        if (minVersion == null || PluginVersion.Compare(dependency.MinimumVersion, minVersion) > 0)
                        {
                            minVersion = dependency.MinimumVersion;
                            minExclusive = dependency.MinimumExclusive;
                        }
                        else if (PluginVersion.Compare(dependency.MinimumVersion, minVersion) == 0)
                        {
                            minExclusive |= dependency.MinimumExclusive;
                        }
                    }

                    if (dependency.MaximumVersion != null)
                    {
                        if (maxVersion == null || PluginVersion.Compare(dependency.MaximumVersion, maxVersion) < 0)
                        {
                            maxVersion = dependency.MaximumVersion;
                            maxExclusive = dependency.MaximumExclusive;
                        }
                        else if (PluginVersion.Compare(dependency.MaximumVersion, maxVersion) == 0)
                        {
                            maxExclusive |= dependency.MaximumExclusive;
                        }
                    }
                }

                bool empty = minVersion != null && maxVersion != null &&
                             (PluginVersion.Compare(minVersion, maxVersion) > 0 ||
                              (PluginVersion.Compare(minVersion, maxVersion) == 0 && (minExclusive || maxExclusive)));

                providers.TryGetValue(pair.Key, out DiscoveredPlugin? provider);
                string demand = string.Join("，", list.Select(item => $"{item.Owner} 需要 {item.Spec}"));

                if (empty)
                {
                    yield return new DependencyConflict
                    {
                        Name = pair.Key,
                        Installed = provider?.Version ?? "",
                        Detail = $"{demand}；约束无交集" +
                                 (provider == null ? "" : $"，已安装 v{provider.Version}")
                    };
                    continue;
                }

                if (provider == null || provider.Status != PluginStatus.Loaded)
                    continue;

                bool installedOk = IsInRange(provider.Version, minVersion, minExclusive, maxVersion, maxExclusive);
                if (!installedOk)
                {
                    yield return new DependencyConflict
                    {
                        Name = pair.Key,
                        Installed = provider.Version,
                        Detail = $"{demand}；已安装 v{provider.Version} 不在共同区间内"
                    };
                }
            }
        }

        private static bool IsInRange(string version, string? min, bool minExclusive, string? max, bool maxExclusive)
        {
            if (min != null)
            {
                int compare = PluginVersion.Compare(version, min);
                if (compare < 0 || (compare == 0 && minExclusive))
                    return false;
            }

            if (max != null)
            {
                int compare = PluginVersion.Compare(version, max);
                if (compare > 0 || (compare == 0 && maxExclusive))
                    return false;
            }

            return true;
        }

        /// <summary>供 <c>plugins deps</c> 输出的只读文本行。</summary>
        public static IReadOnlyList<string> Describe(DependencyReport report, string? filter = null)
        {
            var lines = new List<string>();
            string target = (filter ?? "").Trim();
            bool Matches(string? value) =>
                target.Length == 0 || string.Equals(value, target, StringComparison.OrdinalIgnoreCase);

            lines.Add($"插件依赖解析：{report.Plugins.Count} 个插件 · 硬依赖 {report.Hard} · " +
                      $"软依赖 {report.Soft} · 顺序约束 {report.Order} · 未满足 {report.Issues.Count} · " +
                      $"版本冲突 {report.Conflicts.Count} · 同名提供方 {report.DuplicateProviders.Count}");

            IGrouping<string, DependencyLink>[] providerRows = report.Links
                .Where(link => link.Kind == "hard" && link.ProviderVersion != null)
                .Where(link => target.Length == 0 ||
                               Matches(link.Target) || Matches(link.Owner) || Matches(link.OwnerPackage) ||
                               Matches(link.ProviderPackage))
                .GroupBy(link => link.Target, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (providerRows.Length > 0)
            {
                lines.Add("  依赖提供方（被依赖 ← 依赖方）：");
                foreach (IGrouping<string, DependencyLink> group in providerRows)
                {
                    DependencyLink first = group.First();
                    string dependents = string.Join(" · ", group
                        .Select(link => $"{link.Owner}（{link.Spec}）")
                        .Distinct(StringComparer.OrdinalIgnoreCase));
                    lines.Add($"   {group.Key} v{first.ProviderVersion}（包 {first.ProviderPackage}）← {dependents}");
                }
            }
            else if (target.Length > 0)
            {
                lines.Add($"  没有与 '{target}' 匹配的硬依赖。");
            }

            DependencyIssue[] issues = report.Issues
                .Where(issue => target.Length == 0 ||
                                Matches(issue.Owner) || Matches(issue.Spec))
                .ToArray();
            if (issues.Length > 0)
            {
                lines.Add("  未满足：");
                foreach (DependencyIssue issue in issues)
                    lines.Add($"   ⚠ {issue.Chain}");
            }

            DependencyConflict[] conflicts = report.Conflicts
                .Where(conflict => target.Length == 0 || Matches(conflict.Name))
                .ToArray();
            if (conflicts.Length > 0)
            {
                lines.Add("  版本仲裁：");
                foreach (DependencyConflict conflict in conflicts)
                    lines.Add($"   ✖ {conflict.Name}：{conflict.Detail}");
            }

            string[] duplicates = report.DuplicateProviders
                .Where(item => target.Length == 0 || item.Contains(target, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (duplicates.Length > 0)
            {
                lines.Add("  同名提供方：");
                foreach (string duplicate in duplicates)
                    lines.Add($"   ⚠ {duplicate}");
            }

            return lines;
        }

        private static string Shorten(string text, int max)
        {
            string value = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return value.Length <= max ? value : value[..(max - 1)] + "…";
        }
    }
}
