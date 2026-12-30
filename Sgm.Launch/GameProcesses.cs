using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Sgm.Launch;

public static class GameProcesses
{
    private const uint QueryLimitedInformation = 0x1000;

    public static List<int> In(string folder)
    {
        var prefix = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        var ids = new List<int>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (PathOf(process.Id).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    ids.Add(process.Id);
            }
        }
        return ids;
    }

    public static bool IsAnotherLauncherRunning()
    {
        using var self = Process.GetCurrentProcess();
        return Process.GetProcessesByName(self.ProcessName).Length > 1;
    }

    public static DateTime StartTime(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.StartTime;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return DateTime.MaxValue;
        }
    }

    public static void Kill(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            process.Kill();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
        }
    }

    /// <summary>Process.MainModule is denied for games with anti-cheat; this query isn't.</summary>
    private static string PathOf(int id)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, id);
        if (handle == IntPtr.Zero)
            return "";
        try
        {
            var path = new StringBuilder(1024);
            var length = path.Capacity;
            return QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString() : "";
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
