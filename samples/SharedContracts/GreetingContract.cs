namespace ValleyRain.Samples.Contracts
{
    /// <summary>
    /// 跨插件服务契约示例。
    ///
    /// 契约程序集不要打进各自的 .vsp，而是放到 <c>plugins/.shared/SharedContracts.dll</c>。
    /// 服务端会把该目录载入一个不可回收的共享上下文，两个插件解析到同一份类型，
    /// <c>Register&lt;IGreetingService&gt;</c> / <c>Get&lt;IGreetingService&gt;</c> 才能真正命中。
    /// </summary>
    public interface IGreetingService
    {
        /// <summary>提供者名称，用于日志。</summary>
        string Name { get; }

        /// <summary>已处理的问候次数。</summary>
        int InvocationCount { get; }

        string Greet(string player, string message);
    }
}
