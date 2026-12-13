using System;
using ValleyRain;
using ValleyRain.Samples.Contracts;

namespace ServiceProviderSample
{
    /// <summary>
    /// 提供者：把 <see cref="IGreetingService"/> 注册到类型化服务注册表。
    /// 消费方（ServiceConsumerPlugin）不需要知道实现类型，只认契约。
    /// </summary>
    public sealed class GreetingProviderPlugin : IValleyPlugin
    {
        private IPluginContext _context = null!;
        private GreetingService _service = null!;

        public string Name => "ServiceProviderPlugin";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            _service = new GreetingService();

            // 契约类型注册：内部键为 contract:ValleyRain.Samples.Contracts.IGreetingService。
            if (context.Services.Register<IGreetingService>(_service))
                context.Logger.Info("已注册类型化服务 IGreetingService。");
            else
                context.Logger.Warn("注册 IGreetingService 失败：同名服务已被其它插件占用。");

            context.RegisterCommand(
                "providercount",
                "providercount",
                "跨插件服务示例：查看提供者处理过的问候次数。",
                ctx => ctx.Reply($"提供者 {_service.Name} 已处理 {_service.InvocationCount} 次问候。"));
        }

        public void Shutdown()
        {
            // 卸载插件时宿主也会自动清理，这里显式移除更直观。
            _context?.Services.Remove<IGreetingService>();
        }

        private sealed class GreetingService : IGreetingService
        {
            private int _count;

            public string Name => "ServiceProviderPlugin";

            public int InvocationCount
            {
                get { lock (this) return _count; }
            }

            public string Greet(string player, string message)
            {
                lock (this)
                    _count++;

                return $"[跨插件服务] {player}：{message}";
            }
        }
    }
}
