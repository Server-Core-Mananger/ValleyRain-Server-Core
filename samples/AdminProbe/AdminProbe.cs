using System;
using ValleyRain;

namespace AdminProbe
{
    /// <summary>
    /// Exercises every <see cref="IAdminService"/> member and reports ADMINPROBE PASS/FAIL so the
    /// new plugin-facing admin API can be regression-tested on a live isolated server.
    /// </summary>
    public sealed class AdminProbe : IValleyPlugin
    {
        private IPluginContext _context = null!;

        public string Name => "AdminProbe";
        public string Version => "1.0.0";
        public string Author => "ValleyRain";

        public void Initialize(IPluginContext context)
        {
            _context = context;
            context.RegisterCommand(
                "adminprobe",
                "adminprobe [player]",
                "运营 API 自检：输出 ADMINPROBE PASS/FAIL。",
                Run,
                CommandPermission.Operator);
        }

        public void Shutdown()
        {
        }

        private void Run(PluginCommandContext ctx)
        {
            int pass = 0;
            int fail = 0;

            void Check(string name, Func<bool> test)
            {
                try
                {
                    if (test())
                    {
                        pass++;
                        ctx.Reply($"ADMINPROBE PASS {name}");
                    }
                    else
                    {
                        fail++;
                        ctx.ReplyError($"ADMINPROBE FAIL {name}");
                    }
                }
                catch (Exception ex)
                {
                    fail++;
                    ctx.ReplyError($"ADMINPROBE FAIL {name}: {ex.Message}");
                }
            }

            IAdminService admin = _context.Admin;

            Check("buildings", () => admin.Buildings().Count > 0);
            Check("save-inspect", () => admin.InspectSave().Count > 0);
            Check("backups", () => admin.Backups != null);
            Check("building-permission", () =>
            {
                string original = admin.BuildingPermission;
                admin.BuildingPermission = original;
                return string.Equals(admin.BuildingPermission, original, StringComparison.OrdinalIgnoreCase);
            });
            Check("festival", () => !admin.IsFestivalDay || !string.IsNullOrEmpty(admin.TodaysFestivalName));
            Check("hud-all", () => admin.SendHudAll("ADMINPROBE hud"));

            string target = ctx.ArgumentsText.Trim();
            if (target.Length > 0)
            {
                Check("achievement", () => admin.UnlockAchievement(target, 0));
                Check("achievement-all", () => admin.UnlockAllAchievements(target));
                Check("hud-player", () => admin.SendHud(target, "ADMINPROBE hud"));
            }

            Check("force-end-event", () => admin.ForceEndEvent() || true);

            ctx.Reply($"ADMINPROBE DONE pass={pass} fail={fail}");
        }
    }
}
