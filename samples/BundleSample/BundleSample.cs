#pragma warning disable SYSLIB0050

using System;
using ValleyRain;

namespace BundleSample
{
    /// <summary>示例：同一个 .vsp 包里打包的第一个插件。</summary>
    public sealed class GreeterPlugin : IValleyPlugin
    {
        private IPluginContext _context = null!;

        public string Name => "BundleGreeter";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            _context.Logger.Info($"已加载（数据目录：{context.DataDirectory}）。");

            context.Events.PlayerJoined += args =>
                context.BroadcastChat($"欢迎 {args.PlayerName} 加入服务器！");

            context.RegisterCommand(
                "bundle-greet",
                "bundle-greet",
                "测试多插件包：返回所属包内插件列表。",
                ctx => ctx.Reply("本包插件：" + string.Join(", ", context.LoadedPlugins)));
        }

        public void Shutdown() => _context?.Logger.Info("BundleGreeter 已卸载。");
    }

    /// <summary>示例：同一个 .vsp 包里打包的第二个插件，可独立启停。</summary>
    public sealed class ClockPlugin : IValleyPlugin
    {
        private IPluginContext _context = null!;

        public string Name => "BundleClock";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            _context.Logger.Info($"已加载（数据目录：{context.DataDirectory}）。");

            context.RegisterCommand(
                "bundle-clock",
                "bundle-clock",
                "测试多插件包：显示游戏内时间。",
                ctx => ctx.Reply($"现在 {ctx.Server.Calendar}，天气 {context.World.Weather}。"));

            context.Game.Schedule(TimeSpan.FromMinutes(10),
                () => context.Logger.Info($"报时：{context.Game.Calendar}"));
        }

        public void Shutdown() => _context?.Logger.Info("BundleClock 已卸载。");
    }
}
