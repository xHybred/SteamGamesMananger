using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Sgm.Launch;

/// <summary>
/// Runs until the game closes, so Steam shows it as running and counts the play time.
/// </summary>
public static class Program
{
    private static readonly TimeSpan SignInLimit = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ResendAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GameLimit = TimeSpan.FromMinutes(30);

    /// <summary>The client closes and reopens to update itself, and some games restart once.</summary>
    private static readonly TimeSpan RestartGrace = TimeSpan.FromSeconds(15);

    public static int Main(string[] args)
    {
        if (args.Length < 2 || args[0] != "battlenet")
            return 2;

        var client = BattleNetClient.Find();
        if (client == null)
        {
            MessageBox(IntPtr.Zero, "Install the Battle.net app to play this game.", "Steam Games Manager", 0x40);
            return 1;
        }

        var uid = args[1];
        var code = args.Length > 2 ? args[2] : "";
        var folder = Environment.CurrentDirectory;

        // Shared by all running launchers, so whichever game closes last also closes a client that one of them opened.
        using var openedClient = new EventWaitHandle(false, EventResetMode.ManualReset, "SgmLaunch.OpenedBattleNet");
        if (!client.IsRunning)
        {
            openedClient.Set();
            client.Start();
        }

        var log = WaitForSignIn(client);
        if (log == null)
            return 1;

        if (!SendLaunch(client, log, folder, uid, $"launch_uid {uid}"))
            SendLaunch(client, log, folder, uid, code.Length > 0 ? $"launch {code}" : $"launch_uid {uid}");

        // The client shows an update or a prompt when the game can't start yet, so the player still gets time.
        if (!WaitForGame(client, folder))
            return 1;
        WaitWhile(() => IsPlaying(folder));

        if (openedClient.WaitOne(0) && !GameProcesses.IsAnotherLauncherRunning())
            client.Close();
        return 0;
    }

    private static string? WaitForSignIn(BattleNetClient client)
    {
        var limit = DateTime.UtcNow + SignInLimit;
        var lastSeen = DateTime.UtcNow;
        while (DateTime.UtcNow < limit && DateTime.UtcNow - lastSeen < RestartGrace)
        {
            if (client.IsRunning)
                lastSeen = DateTime.UtcNow;
            if (client.CurrentLog() is { } log && BattleNetLog.IsReady(BattleNetClient.Read(log, 0)))
                return log;
            Thread.Sleep(500);
        }
        return null;
    }

    private static bool SendLaunch(BattleNetClient client, string log, string folder, string uid, string command)
    {
        var from = new FileInfo(log).Length;
        client.Send(command);
        var limit = DateTime.UtcNow + ResendAfter;
        while (DateTime.UtcNow < limit)
        {
            Thread.Sleep(500);
            if (BattleNetLog.IsLaunching(BattleNetClient.Read(log, from), uid) || IsPlaying(folder))
                return true;
        }
        return false;
    }

    private static bool WaitForGame(BattleNetClient client, string folder)
    {
        var limit = DateTime.UtcNow + GameLimit;
        var lastSeen = DateTime.UtcNow;
        while (DateTime.UtcNow < limit && DateTime.UtcNow - lastSeen < RestartGrace)
        {
            if (IsPlaying(folder))
                return true;
            if (client.IsRunning)
                lastSeen = DateTime.UtcNow;
            Thread.Sleep(1000);
        }
        return false;
    }

    private static void WaitWhile(Func<bool> condition)
    {
        var lastSeen = DateTime.UtcNow;
        while (DateTime.UtcNow - lastSeen < RestartGrace)
        {
            if (condition())
                lastSeen = DateTime.UtcNow;
            Thread.Sleep(2000);
        }
    }

    private static bool IsPlaying(string folder) => GameProcesses.In(folder).Count > 0;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
