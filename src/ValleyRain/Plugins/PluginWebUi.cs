#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>Optional interface: a plugin can expose WebUI panels and handle panel actions.</summary>
    public interface IPluginWebUi
    {
        /// <summary>Panels rendered inside the dashboard's "扩展" page.</summary>
        IReadOnlyList<PluginWebPanel> GetWebPanels();

        /// <summary>
        /// Handles a panel action. Return a short string (plain text or JSON) shown to the operator.
        /// Returning a JSON object with <c>html</c> replaces the panel body; <c>reload: true</c>
        /// asks the WebUI to re-fetch all panels. Runs on the simulation thread.
        /// </summary>
        string? HandleWebAction(string action, string? payload);
    }

    /// <summary>One panel contributed by a plugin.</summary>
    public sealed class PluginWebPanel
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";

        /// <summary>Short emoji or text shown next to the tab title.</summary>
        public string Icon { get; set; } = "";

        /// <summary>Lower values appear first; equal values sort by title.</summary>
        public int Order { get; set; } = 100;

        /// <summary>
        /// Re-fetch this panel every N seconds while it is visible. 0 disables auto refresh;
        /// values below 5 are raised to 5 to protect the server.
        /// </summary>
        public int RefreshSeconds { get; set; }

        /// <summary>Trusted HTML fragment. Buttons/forms may use <c>data-plugin-action</c>.</summary>
        public string Html { get; set; } = "";

        /// <summary>False hides the action result area (read-only panel).</summary>
        public bool AllowActions { get; set; } = true;

        public void Normalize(string fallbackId)
        {
            if (string.IsNullOrWhiteSpace(Id))
                Id = fallbackId;
            Title = string.IsNullOrWhiteSpace(Title) ? Id : Title.Trim();
            Icon = Icon?.Trim() ?? "";
            if (RefreshSeconds < 0)
                RefreshSeconds = 0;
            if (RefreshSeconds > 0 && RefreshSeconds < 5)
                RefreshSeconds = 5;
        }
    }

    internal sealed class PluginPanelInfo
    {
        public string Plugin { get; init; } = "";
        public string Id { get; init; } = "";
        public string Title { get; init; } = "";
        public string Description { get; init; } = "";
        public string Icon { get; init; } = "";
        public int Order { get; init; }
        public int RefreshSeconds { get; init; }
        public string Html { get; init; } = "";
        public bool AllowActions { get; init; }
    }

    /// <summary>Collects plugin WebUI panels, serves embedded panel assets and validates config.</summary>
    internal static class PluginWebManager
    {
        public static List<PluginPanelInfo> GetPanels()
        {
            var result = new List<PluginPanelInfo>();

            // 服务端内置面板（性能剖析、插件服务）不依赖任何插件，始终排在最前。
            result.Add(PluginProfilerPanel.CreatePanel());
            result.Add(PluginServicesPanel.CreatePanel());
            result.Add(PluginDependencyPanel.CreatePanel());

            foreach (LoadedPlugin plugin in PluginHost.Loaded)
            {
                if (plugin.Instance is not IPluginWebUi webUi)
                    continue;
                if (plugin.Access != null && !plugin.Access.Has(PluginPermissions.Web))
                    continue;

                IReadOnlyList<PluginWebPanel>? panels;
                try
                {
                    panels = webUi.GetWebPanels();
                }
                catch (Exception ex)
                {
                    Log.Warn("PluginWeb", $"插件 '{plugin.Name}' 获取面板失败：{ex.Message}");
                    continue;
                }

                if (panels == null)
                    continue;
                foreach (PluginWebPanel panel in panels)
                {
                    if (panel == null)
                        continue;
                    panel.Normalize($"panel-{result.Count + 1}");
                    result.Add(new PluginPanelInfo
                    {
                        Plugin = plugin.Name,
                        Id = panel.Id,
                        Title = panel.Title,
                        Description = panel.Description,
                        Icon = panel.Icon,
                        Order = panel.Order,
                        RefreshSeconds = panel.RefreshSeconds,
                        Html = panel.Html,
                        AllowActions = panel.AllowActions
                    });
                }
            }

            return result
                .OrderBy(panel => panel.Order)
                .ThenBy(panel => panel.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static bool Invoke(string pluginName, string action, string? payload, out string result, out string error)
        {
            result = "";
            error = "";

            if (string.Equals(pluginName, PluginProfilerPanel.Owner, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string verb = (action ?? "").Trim().ToLowerInvariant();
                    if (verb.StartsWith("dependencies", StringComparison.Ordinal))
                        result = PluginDependencyPanel.Handle(verb, payload);
                    else if (verb.StartsWith("plugin", StringComparison.Ordinal) ||
                             verb.StartsWith("services", StringComparison.Ordinal))
                        result = PluginServicesPanel.Handle(verb, payload);
                    else
                        result = PluginProfilerPanel.Handle(action ?? "", payload);
                    return true;
                }
                catch (Exception ex)
                {
                    error = $"内置面板动作失败：{ex.Message}";
                    return false;
                }
            }

            LoadedPlugin? plugin = PluginHost.FindLoaded(pluginName);
            if (plugin == null)
            {
                error = $"插件 '{pluginName}' 未加载。";
                return false;
            }

            if (plugin.Access != null && !plugin.Access.Has(PluginPermissions.Web))
            {
                error = $"插件 '{pluginName}' 未声明 '{PluginPermissions.Web}' 权限。";
                return false;
            }

            if (plugin.Instance is not IPluginWebUi webUi)
            {
                error = $"插件 '{pluginName}' 未实现 IPluginWebUi。";
                return false;
            }

            try
            {
                result = webUi.HandleWebAction(action ?? "", payload) ?? "";
                return true;
            }
            catch (Exception ex)
            {
                error = $"插件动作失败：{ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// Reads a file embedded in the plugin assembly (use <c>Resources.List</c> to discover
        /// names). Panel HTML can reference it as
        /// <c>/api/plugins/web/resource?plugin=Name&amp;name=web/style.css</c>.
        /// </summary>
        public static byte[]? ReadResource(string pluginName, string path, out string contentType)
        {
            contentType = "application/octet-stream";
            LoadedPlugin? plugin = PluginHost.FindLoaded(pluginName);
            if (plugin == null || plugin.Context == null)
                return null;
            if (plugin.Access != null && !plugin.Access.Has(PluginPermissions.Web))
                return null;

            string name = (path ?? "").Trim();
            if (name.Length == 0)
                return null;

            byte[]? bytes;
            try
            {
                bytes = plugin.Context.Resources.ReadBytes(name);
            }
            catch (Exception ex)
            {
                Log.Warn("PluginWeb", $"插件 '{pluginName}' 读取资源 '{name}' 失败：{ex.Message}");
                return null;
            }

            if (bytes != null)
                contentType = ContentTypeFor(name);
            return bytes;
        }

        private static string ContentTypeFor(string path)
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".html" or ".htm" => "text/html; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".js" or ".mjs" => "application/javascript; charset=utf-8",
                ".json" => "application/json; charset=utf-8",
                ".svg" => "image/svg+xml",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".ico" => "image/x-icon",
                ".txt" or ".md" => "text/plain; charset=utf-8",
                ".woff" => "font/woff",
                ".woff2" => "font/woff2",
                ".ttf" => "font/ttf",
                _ => "application/octet-stream"
            };
        }
    }

    /// <summary>Lightweight validation of plugin config against the manifest's <c>configSchema</c>.</summary>
    internal static class PluginConfigSchemaValidator
    {
        public static string? Validate(string json, PluginManifest manifest)
        {
            if (manifest.ConfigSchema.Count == 0)
                return null;

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json);
            }
            catch (Exception ex)
            {
                return $"JSON 格式错误：{ex.Message}";
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return "插件配置必须是 JSON 对象。";

                foreach (PluginManifest.PluginConfigField field in manifest.ConfigSchema)
                {
                    bool exists = TryGet(root, field.Key, out JsonElement value);
                    if (!exists || value.ValueKind == JsonValueKind.Null)
                    {
                        if (field.Required)
                            return $"缺少必填配置项：{field.Key}";
                        continue;
                    }

                    string type = (field.Type ?? "text").Trim().ToLowerInvariant();
                    switch (type)
                    {
                        case "number":
                        case "integer":
                        {
                            double number;
                            if (value.ValueKind == JsonValueKind.Number)
                                number = value.GetDouble();
                            else if (value.ValueKind == JsonValueKind.String &&
                                     double.TryParse(value.GetString(), out double parsed))
                                number = parsed;
                            else
                                return $"配置项 {field.Key} 必须是数字。";

                            if (field.Min.HasValue && number < field.Min.Value)
                                return $"配置项 {field.Key} 不能小于 {field.Min.Value}。";
                            if (field.Max.HasValue && number > field.Max.Value)
                                return $"配置项 {field.Key} 不能大于 {field.Max.Value}。";
                            break;
                        }

                        case "boolean":
                            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) &&
                                !(value.ValueKind == JsonValueKind.String &&
                                  bool.TryParse(value.GetString(), out _)))
                            {
                                return $"配置项 {field.Key} 必须是布尔值。";
                            }
                            break;

                        case "choice":
                        {
                            string text = value.ValueKind == JsonValueKind.String
                                ? value.GetString() ?? ""
                                : value.ToString();
                            if (field.Choices.Count > 0 && !field.Choices.Contains(text, StringComparer.OrdinalIgnoreCase))
                                return $"配置项 {field.Key} 必须是以下之一：{string.Join(", ", field.Choices)}。";
                            break;
                        }
                    }
                }
            }

            return null;
        }

        private static bool TryGet(JsonElement root, string key, out JsonElement value)
        {
            if (root.TryGetProperty(key, out value))
                return true;

            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }
    }
}
