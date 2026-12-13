using System;
using System.Threading;
using ValleyRain;

namespace BadProbe
{
    /// <summary>Custom event published on a timer to exercise the slow-listener circuit breaker.</summary>
    public sealed class SlowTickEvent
    {
    }

    /// <summary>
    /// Deliberately misbehaving plugin used to verify runtime safety:
    /// 1) a slow listener must be auto-disabled after repeated overruns;
    /// 2) a throwing command must not escape into the server loop;
    /// 3) calling an API without the manifest capability must be audited.
    /// </summary>
    public sealed class BadProbe : IValleyPlugin
    {
        private IPluginContext _context = null!;

        public string Name => "BadProbe";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;

            context.Events.Subscribe<SlowTickEvent>(_ => Thread.Sleep(700));

            context.Scheduler.Schedule(TimeSpan.FromMilliseconds(300), () => context.Events.Publish(new SlowTickEvent()));

            context.RegisterCommand(
                "badcmd",
                "badcmd",
                "故意抛出异常，验证命令隔离。",
                _ => throw new InvalidOperationException("badcmd boom"),
                CommandPermission.Operator);

            context.RegisterCommand(
                "badperm",
                "badperm",
                "故意调用未授权 API，验证权限拒绝审计。",
                ctx =>
                {
                    bool backedUp = context.Control.Backup("badprobe");
                    ctx.Reply($"BADPERM backup={backedUp} permission={context.HasPermission("world")}");
                },
                CommandPermission.Operator);
        }

        public void Shutdown()
        {
        }
    }
}
