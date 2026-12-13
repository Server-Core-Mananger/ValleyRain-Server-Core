using System.Linq;
using System.Reflection;

namespace ValleyRain
{
    /// <summary>
    /// API keys baked in at build time for the mod market. The values come from
    /// <c>-p:CurseForgeApiKey=…</c> / <c>-p:NexusApiKey=…</c> or from <c>curseforge.key</c> /
    /// <c>nexus.key</c> beside the project (gitignored); a key configured in <c>config.json</c>
    /// always takes precedence over these.
    /// </summary>
    internal static class BuiltInKeys
    {
        internal static string CurseForgeApiKey { get; } = Read("CurseForgeApiKey");

        internal static string NexusApiKey { get; } = Read("NexusApiKey");

        private static string Read(string name)
        {
            try
            {
                return typeof(BuiltInKeys).Assembly
                    .GetCustomAttributes<AssemblyMetadataAttribute>()
                    .FirstOrDefault(attribute => attribute.Key == name)?.Value?.Trim() ?? "";
            }
            catch
            {
                return "";
            }
        }
    }
}
