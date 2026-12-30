using System;

namespace Sgm.Launch;

public static class BattleNetLog
{
    /// <summary>A second client only passes its command on to the first one, and writes a log of its own.</summary>
    public static bool IsMainClient(string log) => Has(log, "IPC ShMem mode=server");

    /// <summary>The client drops launch commands that arrive before this point.</summary>
    public static bool IsReady(string log)
        => Has(log, "Logged into Battle.net successfully") && Has(log, "GameController initialization complete");

    public static bool IsLaunching(string log, string uid)
    {
        foreach (var line in log.Split('\n'))
        {
            if (Has(line, $"InstallState ({uid}):") && Has(line, "GameLaunching=1"))
                return true;
        }
        return false;
    }

    private static bool Has(string text, string part) => text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
}
