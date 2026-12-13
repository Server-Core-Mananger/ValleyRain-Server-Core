using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.GameData.Objects;

namespace SmapiTestMod
{
    /// <summary>Acceptance probe for the ValleyRain SMAPI host: logging, commands, config, i18n and game-loop events.</summary>
    public sealed class ModEntry : Mod
    {
        private ModConfig Config = new();
        private int _ticksSeen;
        private int _secondsSeen;

        public override void Entry(IModHelper helper)
        {
            Config = helper.ReadConfig<ModConfig>();

            Monitor.Log($"Entry 已执行（EnableGreeting={Config.EnableGreeting}, LogEveryTicks={Config.LogEveryTicks}）。", LogLevel.Info);
            Monitor.Log(helper.Translation.Get("greeting"), LogLevel.Info);

            bool hasTranslations = helper.ModContent.DoesAssetExist<Dictionary<string, string>>("i18n/default.json");
            Monitor.Log($"ModContent 读取 i18n/default.json：{(hasTranslations ? "存在" : "缺失")}。", LogLevel.Info);

            string rawJson = helper.ModContent.Load<string>("i18n/default.json");
            Monitor.Log($"ModContent 文本读取：{rawJson.Length} 字符。", LogLevel.Info);

            IAssetName internalName = helper.ModContent.GetInternalAssetName("i18n/default.json");
            Monitor.Log($"GetInternalAssetName：{internalName.Name}", LogLevel.Info);

            Dictionary<string, string> managed = helper.GameContent.Load<Dictionary<string, string>>(internalName);
            Monitor.Log($"托管资源回读：{managed.Count} 项。", LogLevel.Info);

            try
            {
                Texture2D gameTexture = helper.GameContent.Load<Texture2D>("Characters/Abigail");
                Monitor.Log($"GameContent 贴图 Characters/Abigail：{gameTexture.Width}x{gameTexture.Height}。", LogLevel.Info);
            }
            catch (Exception ex)
            {
                Monitor.Log($"GameContent 加载贴图失败：{ex.Message}", LogLevel.Warn);
            }

            try
            {
                IRawTextureData rawTexture = helper.ModContent.Load<IRawTextureData>("assets/probe.png");
                Monitor.Log($"IRawTextureData：{rawTexture.Width}x{rawTexture.Height}。", LogLevel.Info);
            }
            catch (Exception ex)
            {
                Monitor.Log($"ModContent 读取原始像素失败：{ex.Message}", LogLevel.Warn);
            }

            try
            {
                SpriteFont modFont = helper.ModContent.Load<SpriteFont>("assets/font.fnt");
                Monitor.Log($"SpriteFont（mod）：LineSpacing={modFont.LineSpacing}。", LogLevel.Info);
            }
            catch (Exception ex)
            {
                Monitor.Log($"ModContent 加载字体失败：{ex.Message}", LogLevel.Warn);
            }

            try
            {
                SpriteFont gameFont = helper.GameContent.Load<SpriteFont>("Fonts/Chinese");
                Monitor.Log($"SpriteFont（游戏）：LineSpacing={gameFont.LineSpacing}。", LogLevel.Info);
            }
            catch (Exception ex)
            {
                Monitor.Log($"GameContent 加载字体失败：{ex.Message}", LogLevel.Warn);
            }

            try
            {
                Texture2D modTexture = helper.ModContent.Load<Texture2D>("assets/probe.png");
                Monitor.Log($"ModContent 贴图 assets/probe.png：{modTexture.Width}x{modTexture.Height}。", LogLevel.Info);
            }
            catch (Exception ex)
            {
                Monitor.Log($"ModContent 加载贴图失败：{ex.Message}", LogLevel.Warn);
            }

            helper.ConsoleCommands.Add("hello", "输出一条来自 SMAPI mod 的问候（控制台与游戏内 /hello）。", OnHelloCommand);
            helper.ConsoleCommands.Add("smapitime", "输出当前游戏内日期与时间（验证 mod 能读世界状态）。", OnTimeCommand);

            helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
            helper.Events.GameLoop.DayStarted += OnDayStarted;
            helper.Events.GameLoop.DayEnding += (_, _) => Monitor.Log("DayEnding 已触发。", LogLevel.Info);
            helper.Events.GameLoop.Saving += (_, _) => Monitor.Log("Saving 已触发。", LogLevel.Info);
            helper.Events.GameLoop.Saved += (_, _) => Monitor.Log("Saved 已触发。", LogLevel.Info);
            helper.Events.GameLoop.SaveCreating += (_, _) => Monitor.Log("SaveCreating 已触发。", LogLevel.Info);
            helper.Events.GameLoop.SaveCreated += (_, _) => Monitor.Log("SaveCreated 已触发。", LogLevel.Info);
            helper.Events.GameLoop.TimeChanged += OnTimeChanged;
            helper.Events.GameLoop.OneSecondUpdateTicked += OnOneSecondUpdateTicked;
            helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;

            helper.Events.Multiplayer.PeerConnected += (_, e) =>
                Monitor.Log($"PeerConnected：玩家 {e.Peer.PlayerID}（HasSmapi={e.Peer.HasSmapi}）。", LogLevel.Info);
            helper.Events.Multiplayer.PeerDisconnected += (_, e) =>
                Monitor.Log($"PeerDisconnected：玩家 {e.Peer.PlayerID}。", LogLevel.Info);
            helper.Events.Multiplayer.ModMessageReceived += (_, e) =>
                Monitor.Log($"ModMessageReceived：from={e.FromModID} type={e.Type} player={e.FromPlayerID}。", LogLevel.Info);

            // Content pipeline probe: inject one object into Data/Objects. If the pipeline is active,
            // the catalog reload before world creation shows up in Game1.objectData.
            helper.Events.Content.AssetRequested += (_, e) =>
            {
                if (!e.Name.IsEquivalentTo("Data/Objects"))
                    return;

                e.Edit(asset =>
                {
                    var data = asset.AsDictionary<string, ObjectData>().Data;
                    data["ValleyRain.ProbeObject"] = new ObjectData
                    {
                        Name = "ValleyRain Probe",
                        DisplayName = "VR Probe",
                        Type = "Basic",
                        Category = -7,
                        Price = 1
                    };
                });
                Monitor.Log("AssetRequested：已向 Data/Objects 注入 ValleyRain.ProbeObject。", LogLevel.Info);
            };

            helper.Events.Player.Warped += (_, e) =>
                Monitor.Log($"Warped：{e.Player.Name} {e.OldLocation.NameOrUniqueName} -> {e.NewLocation.NameOrUniqueName}。", LogLevel.Info);
            helper.Events.Player.InventoryChanged += (_, e) =>
                Monitor.Log($"InventoryChanged：{e.Player.Name} 增加 {e.Added.Count()} 项，减少 {e.Removed.Count()} 项。", LogLevel.Info);
            helper.Events.Player.LevelChanged += (_, e) =>
                Monitor.Log($"LevelChanged：{e.Player.Name} {e.Skill} {e.OldLevel} -> {e.NewLevel}。", LogLevel.Info);
        }

        private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
        {
            Monitor.Log("SaveLoaded 已触发。", LogLevel.Info);

            var packs = Helper.ContentPacks.GetOwned().ToList();
            Monitor.Log($"内容包：{packs.Count} 个。", LogLevel.Info);
            foreach (IContentPack pack in packs)
            {
                Monitor.Log($"内容包 {pack.Manifest.UniqueID}：HasFile(content.json)={pack.HasFile("content.json")}。", LogLevel.Info);
            }

            if (Config.EnableGreeting)
                Monitor.Log(Helper.Translation.Get("greeting"), LogLevel.Info);

            bool hasProbe = Game1.objectData.ContainsKey("ValleyRain.ProbeObject");
            Monitor.Log($"内容管线校验：Game1.objectData 含 ValleyRain.ProbeObject = {hasProbe}。", LogLevel.Info);

            Helper.Multiplayer.SendMessage(new { text = "probe" }, "probe", modIDs: new[] { "ValleyRain.SmapiTestMod" });
            Monitor.Log("已发送 mod 消息（probe）。", LogLevel.Info);
        }

        private void OnDayStarted(object? sender, DayStartedEventArgs e)
        {
            Monitor.Log($"DayStarted 已触发：第 {Game1.year} 年 {Game1.currentSeason} {Game1.dayOfMonth} 日。", LogLevel.Info);
        }

        private void OnTimeChanged(object? sender, TimeChangedEventArgs e)
        {
            Monitor.Log($"TimeChanged：{e.OldTime} -> {e.NewTime}。", LogLevel.Trace);
        }

        private void OnOneSecondUpdateTicked(object? sender, OneSecondUpdateTickedEventArgs e)
        {
            _secondsSeen++;
            if (_secondsSeen % 10 == 0)
                Monitor.Log($"OneSecondUpdateTicked 已运行 {_secondsSeen} 秒。", LogLevel.Info);
        }

        private void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
        {
            _ticksSeen++;
            if (Config.LogEveryTicks > 0 && _ticksSeen % Config.LogEveryTicks == 0)
                Monitor.Log($"UpdateTicked 累计 {_ticksSeen}（Ticks={e.Ticks}）。", LogLevel.Info);
        }

        private void OnHelloCommand(string command, string[] args)
        {
            string who = args.Length > 0 ? string.Join(" ", args) : "世界";
            Monitor.Log($"hello 命令被调用，参数：{string.Join(" ", args)}。", LogLevel.Info);
            Monitor.Log(Helper.Translation.Get("greeting", new { target = who }), LogLevel.Info);
        }

        private void OnTimeCommand(string command, string[] args)
        {
            Monitor.Log($"当前时间：第 {Game1.year} 年 {Game1.currentSeason} {Game1.dayOfMonth} 日 {Game1.timeOfDay}。", LogLevel.Info);
        }

        /// <summary>Persisted settings, read/written through <c>helper.Data</c>.</summary>
        private sealed class ModConfig
        {
            public bool EnableGreeting { get; set; } = true;

            /// <summary>Log a tick counter line every N ticks; 0 disables it.</summary>
            public int LogEveryTicks { get; set; } = 600;
        }
    }
}
