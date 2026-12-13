using System.Net;
using System.Text;
using System.Text.Json;
using ValleyRain;

namespace WebPanelSample;

public sealed class WebPanelSettings
{
    public string Greeting { get; set; } = "欢迎 {player}！";
    public bool AnnounceJoin { get; set; } = true;
    public int PanelRefreshSeconds { get; set; } = 30;
    public string Theme { get; set; } = "默认";
    public string ApiToken { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Extra { get; set; } = "{}";
}

public sealed class ProbeRecord
{
    public string When { get; set; } = "";
    public string Note { get; set; } = "";
}

/// <summary>
/// Demonstrates the plugin WebUI contract: panels, actions, auto refresh, config schema and
/// the control / museum / bundle APIs. Every value shown comes from the live server.
/// </summary>
public sealed class WebPanelSamplePlugin : IValleyPlugin, IPluginWebUi
{
    private IPluginContext _context = null!;
    private WebPanelSettings _settings = new();

    public string Name => "WebPanelSample";
    public string Version => "1.0.0";
    public string Author => "ValleyRain";

    public void Initialize(IPluginContext context)
    {
        _context = context;
        _settings = context.GetConfig<WebPanelSettings>();

        // Declares a node so the WebUI permission editor has something to manage.
        context.PermissionService.Register("webpanel.admin", "允许使用运行面板的运维动作", false);

        context.Events.PlayerJoined += args =>
        {
            if (!_settings.AnnounceJoin)
                return;
            IPlayer? player = context.Players.Find(args.PlayerId);
            if (player == null)
                return;
            context.BroadcastChat((_settings.Greeting ?? "欢迎 {player}！").Replace("{player}", player.Name));
        };
    }

    public void Shutdown()
    {
    }

    public IReadOnlyList<PluginWebPanel> GetWebPanels()
    {
        return new[]
        {
            new PluginWebPanel
            {
                Id = "status",
                Title = "运行面板",
                Icon = "📊",
                Description = "服务端状态、收藏统计与常用操作",
                Order = 10,
                RefreshSeconds = _settings.PanelRefreshSeconds,
                Html = BuildHtml()
            }
        };
    }

    public string? HandleWebAction(string action, string? payload)
    {
        switch ((action ?? "").Trim().ToLowerInvariant())
        {
            case "refresh":
                return Json(new { text = "面板已刷新", html = BuildHtml() });

            case "save":
                return Json(new { text = _context.Control.Save() ? "世界已保存" : "保存失败，请查看日志" });

            case "backup":
                return Json(new
                {
                    text = _context.Control.Backup("WebPanelSample")
                        ? "备份已创建"
                        : "备份失败，请查看日志"
                });

            case "broadcast":
            {
                string text = ReadField(payload, "text");
                if (string.IsNullOrWhiteSpace(text))
                    return Json(new { text = "广播内容不能为空" });
                _context.Control.Broadcast(text);
                return Json(new { text = $"已广播：{text}" });
            }

            case "set-greeting":
            {
                string text = ReadField(payload, "text");
                if (string.IsNullOrWhiteSpace(text))
                    return Json(new { text = "欢迎语不能为空" });
                _settings.Greeting = text;
                _context.SaveConfig(_settings);
                return Json(new { text = "欢迎语已保存", html = BuildHtml() });
            }

            case "bundle-report":
            {
                var bundles = _context.Bundles;
                var completed = bundles.All.Where(bundle => bundle.Complete).Select(bundle => bundle.Name);
                string detail = string.Join("、", completed.Take(12));
                return Json(new
                {
                    text = $"社区中心：{bundles.CompletedCount}/{bundles.TotalCount} 完成"
                           + (detail.Length > 0 ? $"（{detail}）" : "")
                });
            }

            case "v5-probe":
            {
                IPlayer? player = _context.Players.Find("Host") ?? _context.Players.All.FirstOrDefault();
                bool modDataOk = false;
                if (player != null)
                {
                    modDataOk = _context.ModData.Set(player, "WebPanelSample:probe", "ok") &&
                                _context.ModData.Get(player, "WebPanelSample:probe") == "ok";
                }

                bool saveOk = _context.SaveData.Write("web-panel-probe", new ProbeRecord
                {
                    When = DateTime.Now.ToString("O"),
                    Note = "WebPanelSample"
                });
                ProbeRecord? record = _context.SaveData.Read<ProbeRecord>("web-panel-probe");

                return Json(new
                {
                    text = $"v5 自检：Mods={_context.ModRegistry.All.Count}，" +
                           $"Data={_context.Data.Objects.Count} 物品，" +
                           $"Shops={_context.Shops.Count}，Monsters={_context.Monsters.Count()}，" +
                           $"Orders={_context.SpecialOrders.Active.Count}，" +
                           $"ModData={(modDataOk ? "PASS" : "FAIL")}，" +
                           $"SaveData={(saveOk && record?.Note == "WebPanelSample" ? "PASS" : "FAIL")}"
                });
            }

            default:
                return Json(new { text = "未知动作。可用：refresh / save / backup / broadcast / set-greeting / bundle-report" });
        }
    }

    private string BuildHtml()
    {
        ServerConfigView config = _context.Control.Config;
        IMuseumService museum = _context.Museum;
        IBundleService bundles = _context.Bundles;
        StringBuilder sb = new();

        sb.Append("<div class=\"stack\">");
        sb.Append($"<link rel=\"stylesheet\" href=\"/api/plugins/web/resource?plugin={E(_context.PluginName)}&amp;name=web/panel.css\">");
        sb.Append("<div class=\"panel-note\">面板示例：数据全部来自实时服务端；点“刷新面板”会通过动作返回新的 HTML 片段。</div>");

        sb.Append("<div class=\"row-inline\" style=\"flex-wrap:wrap;gap:6px\">");
        sb.Append("<button class=\"btn sm\" data-plugin-action=\"refresh\">刷新面板</button>");
        sb.Append("<button class=\"btn sm\" data-plugin-action=\"save\">保存世界</button>");
        sb.Append("<button class=\"btn sm\" data-plugin-action=\"backup\">立即备份</button>");
        sb.Append("<button class=\"btn sm\" data-plugin-action=\"bundle-report\">收集包报告</button>");
        sb.Append("<button class=\"btn sm\" data-plugin-action=\"v5-probe\">v5 自检</button>");
        sb.Append("</div>");

        sb.Append("<table><tbody>");
        Row(sb, "服务器", $"{config.HostName} · Port {config.Port} · 最多 {config.MaxConnections} 人");
        Row(sb, "世界", $"{config.FarmName} · {config.WorldSave}");
        Row(sb, "农场主上限", config.MaxFarmhands.ToString());
        Row(sb, "博物馆", $"{museum.DonatedCount}/{museum.TotalArtifacts} 件已捐赠");
        Row(sb, "社区中心", $"{bundles.CompletedCount}/{bundles.TotalCount} 个收集包完成"
                            + (bundles.AreAllAreasComplete ? "（全部完成）" : ""));
        Row(sb, "v5 服务", $"Mods={_context.ModRegistry.All.Count} · 商店={_context.Shops.Count} · "
                            + $"怪物={_context.Monsters.Count()} · 活动订单={_context.SpecialOrders.Active.Count}");
        Row(sb, "数据目录", $"物品={_context.Data.Objects.Count} · NPC={_context.Data.Characters.Count} · "
                            + $"作物={_context.Data.Crops.Count}");
        sb.Append("</tbody></table>");

        IReadOnlyList<IPlayer> online = _context.Players.Online;
        if (online.Count == 0)
        {
            sb.Append("<div class=\"hint\">当前没有在线玩家。</div>");
        }
        else
        {
            sb.Append("<table><thead><tr><th>玩家</th><th>位置</th><th>钓鱼</th><th>矿物</th><th>食谱</th><th>好友</th><th>成就</th></tr></thead><tbody>");
            foreach (IPlayer player in online)
            {
                sb.Append("<tr>");
                sb.Append($"<td>{E(player.Name)}</td>");
                sb.Append($"<td>{E(player.LocationName)} ({player.TileX:0},{player.TileY:0})</td>");
                sb.Append($"<td>{player.FishCaught.Count}</td>");
                sb.Append($"<td>{player.MineralsFound.Count}</td>");
                sb.Append($"<td>{player.RecipesCooked.Count}</td>");
                sb.Append($"<td>{player.Friendships.Count}</td>");
                sb.Append($"<td>{player.Achievements.Count}</td>");
                sb.Append("</tr>");
            }
            sb.Append("</tbody></table>");
        }

        sb.Append("<form class=\"row-inline\" data-plugin-action=\"set-greeting\">");
        sb.Append($"<input class=\"input\" name=\"text\" value=\"{E(_settings.Greeting)}\" placeholder=\"欢迎 {{player}}\">");
        sb.Append("<button class=\"btn sm primary\" type=\"submit\">更新欢迎语</button>");
        sb.Append("</form>");

        sb.Append("<form class=\"row-inline\" data-plugin-action=\"broadcast\">");
        sb.Append("<input class=\"input\" name=\"text\" placeholder=\"广播内容\">");
        sb.Append("<button class=\"btn sm\" type=\"submit\">广播</button>");
        sb.Append("</form>");

        sb.Append("<div class=\"hint\">");
        sb.Append($"自动刷新：{( _settings.PanelRefreshSeconds > 0 ? _settings.PanelRefreshSeconds + " 秒" : "关闭")}");
        sb.Append($" · 风格：{E(_settings.Theme)}");
        sb.Append("</div>");
        sb.Append("</div>");
        return sb.ToString();
    }

    private static void Row(StringBuilder sb, string key, string value)
    {
        sb.Append($"<tr><th>{E(key)}</th><td>{E(value)}</td></tr>");
    }

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? "");

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static string ReadField(string? payload, string name)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return "";
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(name, out JsonElement value))
            {
                return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
            }
        }
        catch
        {
            // Non-JSON payload is used verbatim.
        }
        return payload.Trim();
    }
}
