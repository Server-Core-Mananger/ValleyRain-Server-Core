#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using ValleyRain;

namespace ExamplePlugin
{
    /// <summary>插件配置示例：首次运行会自动生成 plugins/ExamplePlugin/config.json。</summary>
    public sealed class ExampleSettings
    {
        public string Greeting { get; set; } = "欢迎 {player}！";
        public bool AnnounceDays { get; set; } = true;
        public int StartingWood { get; set; } = 5;
    }

    /// <summary>
    /// 插件系统示例：命令注册、事件订阅、独立配置、玩家/世界 API、存储、插件间通信、
    /// 定时任务与热重载。把打包好的 ExamplePlugin.vsp 放进 plugins/ 即可。
    /// </summary>
    public sealed class ExamplePlugin : IValleyPlugin
    {
        private IPluginContext _context = null!;
        private ExampleSettings _settings = null!;

        public string Name => "ExamplePlugin";
        public string Version => "1.3.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            _settings = context.GetConfig<ExampleSettings>();

            // 所有玩家可用：/ping
            context.RegisterCommand(
                "ping",
                "ping",
                "插件示例：返回 pong 与当前在线人数。",
                ctx => ctx.Reply($"pong！{ctx.Server.Calendar}，在线 {ctx.Server.PlayerCount} 人，" +
                                 $"插件 {string.Join(", ", context.LoadedPlugins)}。"));

            // 仅 OP 可用：/broadcast <text>
            context.RegisterCommand(
                "broadcast",
                "broadcast <text>",
                "插件示例：以插件名义广播一条消息。",
                Broadcast,
                CommandPermission.Operator);

            // 演示物品 + 玩家 API：给自己发放木头
            context.RegisterCommand(
                "kit",
                "kit",
                "插件示例：给自己发放初始木头（数量可在 config.json 改）。",
                Kit);

            // 演示只读玩家状态：位置、体力、金钱、技能
            context.RegisterCommand(
                "mystatus",
                "mystatus",
                "插件示例：显示自己的位置、体力、金钱与技能等级。",
                MyStatus);

            // 演示世界 API：/exampleweather rain
            context.RegisterCommand(
                "exampleweather",
                "exampleweather <sunny|rain|storm|snow|wind|greenrain>",
                "插件示例：切换当前天气。",
                SetWeather,
                CommandPermission.Operator);

            // 演示插件间通信
            context.RegisterCommand(
                "bus",
                "bus <text>",
                "插件示例：向 example.notice 频道发布一条消息。",
                PublishBus,
                CommandPermission.Operator);

            // 演示农场 API：作物 / 种植 / 收获 / 动物 / 邮件
            context.RegisterCommand(
                "crops",
                "crops",
                "插件示例：列出脚下地点的作物数量与首条信息。",
                ListCrops);

            context.RegisterCommand(
                "plant",
                "plant <种子ID>",
                "插件示例：在脚下耕地种植（如 (O)472 防风草种子）。",
                Plant,
                CommandPermission.Operator);

            context.RegisterCommand(
                "harvest",
                "harvest",
                "插件示例：收获脚下的作物到背包。",
                Harvest,
                CommandPermission.Operator);

            context.RegisterCommand(
                "petall",
                "petall",
                "插件示例：抚摸所有动物。",
                PetAll,
                CommandPermission.Operator);

            context.RegisterCommand(
                "mailme",
                "mailme <邮件ID>",
                "插件示例：给自己标记一封邮件。",
                MailMe,
                CommandPermission.Operator);

            // 演示 NPC / 任务 / 配方 / 物品搜索 API
            context.RegisterCommand(
                "npcs",
                "npcs [名字]",
                "插件示例：列出 NPC，或查看单个 NPC 的生日与礼物喜好。",
                Npcs);

            context.RegisterCommand(
                "quests",
                "quests",
                "插件示例：列出自己的任务日志。",
                Quests);

            context.RegisterCommand(
                "recipes",
                "recipes [craft|cook]",
                "插件示例：列出已学会的制作/烹饪配方。",
                Recipes);

            context.RegisterCommand(
                "finditem",
                "finditem <关键词>",
                "插件示例：搜索物品元数据。",
                FindItem);

            // 演示跨插件服务注册：别的插件可以 Services.Get<Func<string>>("example.greeting")
            context.Services.Register("example.greeting", new Func<string>(() => "来自 ExamplePlugin 的问候"));

            context.RegisterCommand(
                "services",
                "services",
                "插件示例：列出跨插件服务并读取自己的服务。",
                Services);

            // 事件示例（插件卸载时会自动取消订阅，热重载不会重复触发）
            context.Events.PlayerJoining += args =>
            {
                int joins = (context.Storage.GetJson<int?>("joins") ?? 0) + 1;
                context.Storage.SetJson("joins", joins);
                context.Logger.Info($"玩家 {args.PlayerName}（{args.PlayerId}）正在加入，累计加入 {joins} 次。");
            };

            context.Events.PlayerJoined += args =>
            {
                IPlayer? player = context.Players.Find(args.PlayerId);
                if (player != null)
                {
                    context.Logger.Info($"玩家 {player.Name} 加入，位置 {player.LocationName} ({player.TileX:0},{player.TileY:0})。");
                    player.Message(_settings.Greeting.Replace("{player}", player.Name));
                }
            };

            context.Events.DayStarted += args =>
            {
                context.Storage.Set("lastDay", $"{args.Year}-{args.Season}-{args.DayOfMonth}");
                if (_settings.AnnounceDays)
                    context.BroadcastChat($"[ExamplePlugin] 新的一天：Y{args.Year} {args.Season} {args.DayOfMonth}");

                context.Messaging.Publish("example.notice", $"新的一天 {args.Season} {args.DayOfMonth}");
            };

            context.Events.DayEnding += args =>
                context.Logger.Info($"第 {args.DayOfMonth} 天结束，准备过夜（强制={args.Forced}）。");

            context.Events.FestivalStarted += args =>
                context.BroadcastChat($"[ExamplePlugin] 节日开始：{args.FestivalName}（{args.Location}）");

            context.Events.Saving += args =>
                context.Logger.Info($"世界即将保存：{args.SavePath}");

            context.Events.CommandExecuted += args =>
            {
                if (!args.Succeeded)
                    context.Logger.Warn($"命令执行失败：{args.RawLine}");
            };

            context.Events.PlayerLocationChanged += args =>
                context.Logger.Info($"{args.PlayerName} 从 {args.FromLocation} 走到 {args.ToLocation} ({args.TileX},{args.TileY})。");

            context.Events.MoneyChanged += args =>
                context.Logger.Info($"团队金钱 {args.OldMoney} → {args.NewMoney}（{args.Delta:+0;-0;0}）。");

            context.Events.QuestCompleted += args =>
                context.Logger.Info($"{args.PlayerName} 完成任务 {args.Title}（{args.QuestId}），奖励 {args.MoneyReward}g。");

            context.Events.MachineReady += args =>
                context.Logger.Info($"{args.Location} ({args.TileX},{args.TileY}) 的机器完成：{args.ItemName}。");

            context.Events.BuildingCompleted += args =>
                context.Logger.Info($"{args.Location} 建成 {args.BuildingType} ({args.TileX},{args.TileY})。");

            context.Events.FestivalEnded += args =>
                context.Logger.Info($"节日结束：{args.FestivalName}。");

            // 插件间通信：监听 example.notice
            context.Messaging.Subscribe("example.notice", message =>
                context.Logger.Info($"收到来自 {message.SenderPlugin} 的消息：{message.Payload}"));

            // 定时任务示例
            context.Game.Schedule(TimeSpan.FromMinutes(5),
                () => context.Logger.Info($"定时任务：当前游戏时间 {context.Game.Calendar}，在线 {context.Server.PlayerCount} 人。"));
            context.Game.ScheduleDaily(
                () => context.Logger.Info("每日任务已执行。"));
            context.Game.ScheduleOnce(TimeSpan.FromSeconds(30),
                () => context.Logger.Info("服务器启动 30 秒了，这条只执行一次。"));
        }

        private void Broadcast(PluginCommandContext ctx)
        {
            string text = ctx.ArgumentsText;
            if (string.IsNullOrWhiteSpace(text))
            {
                ctx.ReplyError("用法：/broadcast <text>");
                return;
            }

            _context.BroadcastChat("[ExamplePlugin] " + text);
            ctx.Reply("已广播。");
        }

        private void Kit(PluginCommandContext ctx)
        {
            int count = Math.Max(1, _settings.StartingWood);
            string? error = _context.Game.GiveItem(ctx.SenderId, "(O)388", count);
            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply($"已发放 {count} 个木头。");
        }

        private void MyStatus(PluginCommandContext ctx)
        {
            IPlayer? player = _context.Players.Find(ctx.SenderId);
            if (player == null)
            {
                ctx.ReplyError("找不到你的角色。");
                return;
            }

            ctx.Reply($"{player.Name} @ {player.LocationName} ({player.TileX:0},{player.TileY:0})");
            ctx.Reply($"体力 {player.Stamina}/{player.MaxStamina}，生命 {player.Health}/{player.MaxHealth}" +
                      $"{(player.IsExhausted ? "（力竭）" : "")}，金钱 {player.Money}，等级 {player.Level}");
            ctx.Reply($"背包 {player.InventoryItems.Count} 格有物品");
            ctx.Reply($"耕种 {player.SkillLevel("farming")} · 采矿 {player.SkillLevel("mining")} · " +
                      $"觅食 {player.SkillLevel("foraging")} · 钓鱼 {player.SkillLevel("fishing")} · " +
                      $"战斗 {player.SkillLevel("combat")}");
        }

        private void SetWeather(PluginCommandContext ctx)
        {
            string value = ctx.ArgumentsText;
            if (string.IsNullOrWhiteSpace(value))
            {
                ctx.ReplyError("用法：/exampleweather <sunny|rain|storm|snow|wind|greenrain>");
                return;
            }

            _context.World.Weather = value;
            ctx.Reply($"天气已切换为 {_context.World.Weather}，明日天气 {_context.World.WeatherForTomorrow}。");
        }

        private void PublishBus(PluginCommandContext ctx)
        {
            if (string.IsNullOrWhiteSpace(ctx.ArgumentsText))
            {
                ctx.ReplyError("用法：/bus <text>");
                return;
            }

            int listeners = _context.Messaging.Publish("example.notice", ctx.ArgumentsText);
            ctx.Reply($"已发布到 example.notice，{listeners} 个监听者。");
        }

        private void ListCrops(PluginCommandContext ctx)
        {
            IPlayer? player = _context.Players.Find(ctx.SenderId);
            if (player == null)
            {
                ctx.ReplyError("找不到你的角色。");
                return;
            }

            IReadOnlyList<CropInfo> crops = _context.Farm.Crops(player.LocationName);
            ctx.Reply($"{player.LocationName} 共有 {crops.Count} 块作物地。");
            foreach (CropInfo crop in crops.Take(5))
            {
                ctx.Reply($"  ({crop.TileX},{crop.TileY}) {crop.HarvestItemName}｜阶段 {crop.Phase}/{crop.MaxPhase}" +
                          $"{(crop.ReadyForHarvest ? "｜可收获" : "")}{(crop.Watered ? "｜已浇水" : "")}");
            }
        }

        private void Plant(PluginCommandContext ctx)
        {
            IPlayer? player = _context.Players.Find(ctx.SenderId);
            if (player == null)
            {
                ctx.ReplyError("找不到你的角色。");
                return;
            }
            if (string.IsNullOrWhiteSpace(ctx.ArgumentsText))
            {
                ctx.ReplyError("用法：/plant <种子ID>，例如 /plant (O)472");
                return;
            }

            string? error = _context.Farm.Plant(
                player.LocationName,
                (int)player.TileX,
                (int)player.TileY,
                ctx.ArgumentsText.Trim());
            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply("已种植。");
        }

        private void Harvest(PluginCommandContext ctx)
        {
            IPlayer? player = _context.Players.Find(ctx.SenderId);
            if (player == null)
            {
                ctx.ReplyError("找不到你的角色。");
                return;
            }

            HarvestResult result = _context.Farm.Harvest(
                player.LocationName,
                (int)player.TileX,
                (int)player.TileY,
                player.Name);
            if (!result.Success)
            {
                ctx.ReplyError(result.Error ?? "收获失败。");
                return;
            }

            ctx.Reply(result.Count == 0
                ? "已清理该作物。"
                : $"收获 {result.ItemName} ×{result.Count}（品质 {result.Quality}）" +
                  (result.Regrows ? "，作物会继续生长。" : "。"));
        }

        private void PetAll(PluginCommandContext ctx)
        {
            IReadOnlyList<AnimalInfo> animals = _context.Farm.Animals();
            int petted = 0;
            foreach (AnimalInfo animal in animals)
            {
                if (_context.Farm.PetAnimal(animal.Id, ctx.SenderName) == null)
                    petted++;
            }
            ctx.Reply($"共 {animals.Count} 只动物，已抚摸 {petted} 只。");
        }

        private void MailMe(PluginCommandContext ctx)
        {
            if (string.IsNullOrWhiteSpace(ctx.ArgumentsText))
            {
                ctx.ReplyError("用法：/mailme <邮件ID>");
                return;
            }

            string? error = _context.Farm.SendMail(ctx.ArgumentsText.Trim(), ctx.SenderName);
            if (error != null)
                ctx.ReplyError(error);
            else
                ctx.Reply($"已标记邮件 {ctx.ArgumentsText.Trim()}。");
        }

        private void Npcs(PluginCommandContext ctx)
        {
            string query = ctx.ArgumentsText.Trim();
            if (query.Length == 0)
            {
                IReadOnlyList<NpcInfo> all = _context.Npcs.All;
                ctx.Reply($"已加载 {all.Count} 个 NPC：{string.Join("、", all.Take(10).Select(npc => npc.Name))}" +
                          (all.Count > 10 ? " …" : ""));
                return;
            }

            NpcInfo? npc = _context.Npcs.Find(query);
            if (npc == null)
            {
                ctx.ReplyError($"找不到 NPC '{query}'。");
                return;
            }

            ctx.Reply($"{npc.DisplayName}（{npc.Name}）@ {npc.Location}，生日 {npc.BirthdaySeason} {npc.BirthdayDay} 日，" +
                      $"村民={npc.IsVillager}，可收礼={npc.CanReceiveGifts}");
            string taste = _context.Npcs.GetGiftTaste(npc.Name, "(O)388");
            ctx.Reply($"对木材的礼物喜好：{taste}");
        }

        private void Quests(PluginCommandContext ctx)
        {
            IReadOnlyList<QuestInfo> quests = _context.Quests.ForPlayer(ctx.SenderName);
            ctx.Reply($"任务日志：{quests.Count} 条");
            foreach (QuestInfo quest in quests.Take(8))
            {
                ctx.Reply($"  {quest.Title}（{quest.Id}）{(quest.Completed ? "✓" : "")}" +
                          $"{(quest.Timed ? $" 剩余 {quest.DaysLeft} 天" : "")}" +
                          $"{(quest.MoneyReward > 0 ? $" 奖励 {quest.MoneyReward}g" : "")}");
            }
        }

        private void Recipes(PluginCommandContext ctx)
        {
            string mode = ctx.ArgumentsText.Trim().ToLowerInvariant();
            bool includeCooking = mode != "craft";
            bool includeCrafting = mode != "cook";
            IReadOnlyList<RecipeInfo> recipes = _context.Recipes.Known(ctx.SenderName, includeCooking, includeCrafting);
            ctx.Reply($"已学会配方：{recipes.Count} 条");
            foreach (RecipeInfo recipe in recipes.Take(8))
            {
                string ingredients = string.Join("、", recipe.Ingredients.Select(item => $"{item.Name} x{item.Count}"));
                ctx.Reply($"  {recipe.DisplayName} → {recipe.OutputName} x{recipe.OutputCount}｜{ingredients}");
            }
        }

        private void FindItem(PluginCommandContext ctx)
        {
            string query = ctx.ArgumentsText.Trim();
            if (query.Length == 0)
            {
                ctx.ReplyError("用法：/finditem <关键词>");
                return;
            }

            IReadOnlyList<IItemInfo> items = _context.Items.Search(query, 5);
            ctx.Reply($"匹配 {items.Count} 个物品");
            foreach (IItemInfo item in items)
                ctx.Reply($"  {item.QualifiedId} {item.Name}｜{item.Description}");
        }

        private void Services(PluginCommandContext ctx)
        {
            ctx.Reply("已注册服务：" + (_context.Services.Names.Count == 0
                ? "无"
                : string.Join(", ", _context.Services.Names)));
            Func<string>? greeting = _context.Services.Get<Func<string>>("example.greeting");
            if (greeting != null)
                ctx.Reply("example.greeting：" + greeting());

            IPluginMetrics metrics = _context.Metrics;
            ctx.Reply($"本插件统计：事件 {metrics.EventCount}（错误 {metrics.EventErrors}）、" +
                      $"命令 {metrics.CommandCount}（错误 {metrics.CommandErrors}）、任务 {metrics.TaskRuns}（错误 {metrics.TaskErrors}）");
        }

        public void Shutdown()
        {
            _context?.Storage.Flush();
            _context?.Logger.Info("ExamplePlugin 已卸载。");
        }
    }
}
