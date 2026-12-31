using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sgm.Core.Models;

namespace Sgm.Core.Configuration;

/// <summary>
/// JSON settings persistence: next to a portable exe or in the working directory,
/// with a %APPDATA% fallback. Tolerant of missing/corrupt files and unknown values.
/// </summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.json";

    private static readonly string[] ValidViews = { "list", "grid" };
    private static readonly string[] ValidThemes = { "steam", "gray" };
    private static readonly string[] ValidDensities = { "compact", "normal", "large" };

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public string Path { get; }

    public SettingsStore(string? path = null) => Path = path ?? DefaultPath();

    public static string DefaultPath()
    {
        // Installed copies live in Program Files, which must not hold per-user state
        // even when the process happens to be elevated. A portable exe keeps its
        // settings beside itself; the working directory is the next fallback.
        var exeDir = AppContext.BaseDirectory;
        if (!AppPaths.IsUnderProgramFiles(exeDir) && IsWritable(exeDir))
            return System.IO.Path.Combine(exeDir, FileName);

        var cwd = Directory.GetCurrentDirectory();
        if (!AppPaths.IsUnderProgramFiles(cwd) && IsWritable(cwd))
            return System.IO.Path.Combine(cwd, FileName);

        return System.IO.Path.Combine(AppPaths.UserDataDir(), FileName);
    }

    private static bool IsWritable(string dir)
    {
        try
        {
            var probe = System.IO.Path.Combine(dir, ".sgm_write_test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public AppSettings Load(AppSettings? defaults = null)
    {
        var state = defaults?.Clone() ?? new AppSettings();
        string text;
        try
        {
            text = File.ReadAllText(Path);
        }
        catch (IOException)
        {
            return state;
        }
        catch (UnauthorizedAccessException)
        {
            return state;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return state;
        }

        if (root is not JsonObject obj)
            return state;

        if (obj["sources"] is JsonObject sources)
        {
            foreach (var key in AppSettings.DefaultSources().Keys)
            {
                if (sources[key] is JsonValue sv && sv.TryGetValue(out bool val))
                    state.Sources[key] = val;
            }
        }

        state.View = ReadString(obj, "view", state.View);
        state.Density = ReadString(obj, "density", state.Density);
        state.ApiKey = ReadString(obj, "api_key", state.ApiKey);
        state.Theme = ReadString(obj, "theme", state.Theme);
        state.LastVersion = ReadString(obj, "last_version", state.LastVersion);

        if (obj["window_width"] is JsonValue ww && ww.TryGetValue(out double windowWidth)) state.WindowWidth = windowWidth;
        if (obj["window_height"] is JsonValue wh && wh.TryGetValue(out double windowHeight)) state.WindowHeight = windowHeight;
        if (obj["window_left"] is JsonValue wl && wl.TryGetValue(out double windowLeft)) state.WindowLeft = windowLeft;
        if (obj["window_top"] is JsonValue wt && wt.TryGetValue(out double windowTop)) state.WindowTop = windowTop;
        if (obj["window_maximized"] is JsonValue wm && wm.TryGetValue(out bool windowMaximized)) state.WindowMaximized = windowMaximized;

        if (obj["artwork"] is JsonValue av && av.TryGetValue(out bool artwork)) state.Artwork = artwork;
        if (obj["overwrite"] is JsonValue ov && ov.TryGetValue(out bool overwrite)) state.Overwrite = overwrite;
        if (obj["force"] is JsonValue fv && fv.TryGetValue(out bool force)) state.Force = force;
        if (obj["check_for_updates_on_launch"] is JsonValue cv && cv.TryGetValue(out bool checkForUpdates))
            state.CheckForUpdatesOnLaunch = checkForUpdates;

        if (!ValidViews.Contains(state.View)) state.View = "grid";
        if (!ValidThemes.Contains(state.Theme)) state.Theme = "steam";
        if (!ValidDensities.Contains(state.Density)) state.Density = "compact"; // legacy "roomy" maps here

        if (obj["hidden"] is JsonArray hidden)
        {
            state.Hidden = hidden
                .OfType<JsonArray>()
                .Where(a => a.Count == 3)
                .Select(a => a.Select(n => n?.ToString() ?? "").ToArray())
                .ToList();
        }

        return state;
    }

    /// <summary>
    /// Stores the running version. Returns true on the first start after an update.
    /// Has to run before the first <see cref="Save"/>, because a missing file means a fresh install.
    /// </summary>
    public bool RecordRunningVersion(AppSettings state, Version current)
    {
        var hadSettings = File.Exists(Path);
        var known = Version.TryParse(state.LastVersion, out var last);
        if (known && last == current)
            return false;

        state.LastVersion = current.ToString();
        Save(state);

        // A file that can't be written would bring the message back on every start.
        return hadSettings && (!known || last < current) && Load().LastVersion == state.LastVersion;
    }

    private static string ReadString(JsonObject obj, string key, string fallback)
        => obj[key] is JsonValue v && v.TryGetValue(out string? s) && s != null ? s : fallback;

    public void Save(AppSettings state)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(Path)!;
            Directory.CreateDirectory(dir);

            // Preserve unknown/extra keys already present, then overlay known state.
            JsonObject merged = new();
            if (File.Exists(Path))
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(Path)) is JsonObject current)
                        merged = current;
                }
                catch (JsonException)
                {
                    // ignore, overwrite
                }
            }

            merged["sources"] = new JsonObject(state.Sources.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value))));
            merged["view"] = state.View;
            merged["density"] = state.Density;
            merged["artwork"] = state.Artwork;
            merged["overwrite"] = state.Overwrite;
            merged["force"] = state.Force;
            merged["check_for_updates_on_launch"] = JsonValue.Create(state.CheckForUpdatesOnLaunch);
            merged["api_key"] = state.ApiKey;
            merged["theme"] = state.Theme;
            merged["last_version"] = state.LastVersion;
            merged["window_width"] = JsonValue.Create(state.WindowWidth);
            merged["window_height"] = JsonValue.Create(state.WindowHeight);
            merged["window_left"] = state.WindowLeft is double left ? JsonValue.Create(left) : null;
            merged["window_top"] = state.WindowTop is double top ? JsonValue.Create(top) : null;
            merged["window_maximized"] = JsonValue.Create(state.WindowMaximized);
            merged["hidden"] = new JsonArray(state.Hidden
                .Select(h => (JsonNode)new JsonArray(h.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()))
                .ToArray());

            File.WriteAllText(Path, merged.ToJsonString(WriteOptions));
        }
        catch (IOException)
        {
            // Best-effort; the GUI surfaces failures elsewhere.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
