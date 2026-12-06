#pragma warning disable SYSLIB0050

using System;
using System.Threading;
using ValleyRain.Cli.Tui;

namespace ValleyRain
{
    partial class Program
    {
        private static readonly CancellationTokenSource ShutdownRequest = new CancellationTokenSource();
        private static volatile bool _gracefulShutdownRequested;
        private static string _gracefulShutdownReason = "";

        internal static void RequestGracefulShutdown(string reason)
        {
            if (_gracefulShutdownRequested)
                return;

            _gracefulShutdownRequested = true;
            _gracefulShutdownReason = reason;
            Log.Info("Shutdown", $"Requested by {reason}.");

            try
            {
                ShutdownRequest.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private static void PerformGracefulShutdown(HeadlessGameServer gameServer)
        {
            // Leave the alternate screen first so the shutdown sequence is visible in scrollback.
            TuiApp.Stop();
            Terminal.HidePrompt();
            Log.Info("Shutdown", $"Shutting down gracefully ({_gracefulShutdownReason})...");

            ServerEvents.RaiseServerStopping(new ServerStoppingEventArgs
            {
                Reason = _gracefulShutdownReason
            });

            try
            {
                if (!SaveManager.WriteWorldSave())
                    Log.Error("Shutdown", "World save failed during shutdown!");
            }
            catch (Exception ex)
            {
                Log.Error("Shutdown", $"Exception while saving world", ex);
            }

            // Drain any background save commits (e.g. from an async manual save) before exit.
            SaveManager.FlushPendingCommits(TimeSpan.FromSeconds(20));

            RemoteApi.Stop();
            try { FrpManager.Stop(out _); } catch { }
            gameServer.stopServer();
            PluginHost.ShutdownAll();
            Log.Info("Shutdown", "Done. Goodbye!");
        }
    }
}
