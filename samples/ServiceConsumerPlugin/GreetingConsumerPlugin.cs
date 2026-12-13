using System;
using ValleyRain;
using ValleyRain.Samples.Contracts;

namespace ServiceConsumerSample
{
    /// <summary>
    /// 消费者：只依赖契约程序集，用 <c>Get&lt;T&gt;()</c> 解析别的插件提供的服务。
    ///
    /// 服务可能比本插件更晚加载（插件包按名称排序），所以初始化时解析不到不算错误，
    /// 这里用 <c>ScheduleOnce</c> 延迟重试，命令每次也重新解析。
    /// </summary>
    public sealed class GreetingConsumerPlugin : IValleyPlugin
    {
        private IPluginContext _context = null!;
        private IGreetingService? _service;

        public string Name => "ServiceConsumerPlugin";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;

            context.RegisterCommand(
                "greet",
                "greet <消息>",
                "跨插件服务示例：通过 IGreetingService 契约打招呼。",
                Greet);

            Resolve("初始化");
            context.Scheduler.ScheduleOnce(TimeSpan.FromSeconds(3), () => Resolve("3 秒后重试"));
        }

        public void Shutdown() { }

        private void Resolve(string phase)
        {
            if (_context.Services.TryGet<IGreetingService>(out IGreetingService? service))
            {
                _service = service;
                _context.Logger.Info($"契约解析成功（{phase}）：提供者 {service!.Name}。");
            }
            else
            {
                _service = null;
                _context.Logger.Warn($"未解析到 IGreetingService（{phase}）：提供者未加载或未注册。");
            }
        }

        private void Greet(PluginCommandContext ctx)
        {
            IGreetingService? service = _context.Services.Get<IGreetingService>();
            if (service == null)
            {
                ctx.ReplyError("当前没有可用的 IGreetingService（ServiceProviderPlugin 是否已加载？）。");
                return;
            }

            string message = string.IsNullOrWhiteSpace(ctx.ArgumentsText) ? "你好！" : ctx.ArgumentsText;
            ctx.Reply(service.Greet(ctx.SenderName, message));
        }
    }
}
