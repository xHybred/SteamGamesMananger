using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace Sgm.Launch;

public sealed class BattleNetClient
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Battle.net";

    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Battle.net", "Logs");

    private readonly string _exe;

    private BattleNetClient(string exe) => _exe = exe;

    public static BattleNetClient? Find()
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var key = root.OpenSubKey(UninstallKey);
        if (key?.GetValue("InstallLocation") is not string folder)
            return null;
        var exe = Path.Combine(folder.Trim().Trim('"'), "Battle.net.exe");
        return File.Exists(exe) ? new BattleNetClient(exe) : null;
    }

    public bool IsRunning => Processes().Count > 0;

    public void Start() => Run("--autostarted");

    public void Send(string command) => Run($"--exec=\"{command}\"");

    public void Close()
    {
        foreach (var id in Processes())
            GameProcesses.Kill(id);
    }

    public string? CurrentLog()
    {
        if (!Directory.Exists(LogDir))
            return null;
        var started = Processes().Select(GameProcesses.StartTime).DefaultIfEmpty(DateTime.MaxValue).Min();
        return new DirectoryInfo(LogDir).GetFiles("battle.net-*.log")
            .Where(f => f.CreationTime > started.AddSeconds(-5))
            .OrderByDescending(f => f.CreationTime)
            .Select(f => f.FullName)
            .FirstOrDefault(path => BattleNetLog.IsMainClient(Read(path, 0)));
    }

    public static string Read(string path, long from)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(Math.Min(from, stream.Length), SeekOrigin.Begin);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (IOException)
        {
            return "";
        }
    }

    private List<int> Processes() => GameProcesses.In(Path.GetDirectoryName(_exe)!);

    private void Run(string arguments)
        => Process.Start(new ProcessStartInfo(_exe, arguments)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(_exe)!,
        })?.Dispose();
}
