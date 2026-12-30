using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Sgm.Core.Scanners;

/// <summary>Reads named values for every subkey of an HKLM path (both registry views).</summary>
public static class RegistryReader
{
    /// <summary>One HKLM string value from either registry view, or an empty string.</summary>
    [SupportedOSPlatform("windows")]
    public static string Value(string keyPath, string name)
    {
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = baseKey.OpenSubKey(keyPath);
                if (key?.GetValue(name) is string { Length: > 0 } value)
                    return value;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Unreadable key: try the other view.
            }
        }
        return "";
    }

    /// <summary>The executable registered for a URL protocol such as <c>com.epicgames.launcher</c>.</summary>
    [SupportedOSPlatform("windows")]
    public static string ProtocolHandler(string protocol)
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey($@"{protocol}\shell\open\command");
            var command = key?.GetValue(null)?.ToString()?.Trim() ?? "";
            var exe = command.StartsWith('"') ? command[1..].Split('"')[0] : command.Split(' ')[0];
            return File.Exists(exe) ? exe : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return "";
        }
    }

    [SupportedOSPlatform("windows")]
    public static List<Dictionary<string, string>> Values(string keyPath, params string[] names)
    {
        var rows = new List<Dictionary<string, string>>();
        if (!OperatingSystem.IsWindows())
            return rows;

        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            RegistryKey? baseKey;
            try
            {
                baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view).OpenSubKey(keyPath);
            }
            catch
            {
                continue;
            }

            if (baseKey == null)
                continue;

            using (baseKey)
            {
                foreach (var sub in baseKey.GetSubKeyNames())
                {
                    try
                    {
                        using var key = baseKey.OpenSubKey(sub);
                        if (key == null)
                            continue;
                        var row = new Dictionary<string, string> { ["_key"] = sub };
                        foreach (var n in names)
                            row[n] = key.GetValue(n)?.ToString() ?? "";
                        rows.Add(row);
                    }
                    catch
                    {
                        // skip unreadable subkey
                    }
                }
            }
        }

        return rows;
    }
}
