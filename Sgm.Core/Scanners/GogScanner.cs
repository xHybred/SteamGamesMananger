using System.Collections.Generic;
using System.IO;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Sgm.Core.Models;
using Sgm.Core.Steam;

namespace Sgm.Core.Scanners;

/// <summary>
/// GOG games from the registry, then <c>galaxy-2.0.db</c>, with art from Galaxy's own cache.
/// Without Galaxy installed, games start from their own executable.
/// </summary>
public sealed class GogScanner : IScanner
{
    private readonly string? _client;
    private readonly string? _db;

    public string Name => GameSource.Gog;

    public GogScanner(string? client = null, string? db = null)
    {
        _client = client;
        _db = db;
    }

    public static string GalaxyClient(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return explicitPath;
        var pf86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
        var pf = Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files";
        foreach (var dir in new[] { pf86, pf })
        {
            var cand = Path.Combine(dir, "GOG Galaxy", "GalaxyClient.exe");
            if (File.Exists(cand))
                return cand;
        }
        if (OperatingSystem.IsWindows())
        {
            var dir = RegistryReader.Value(@"SOFTWARE\GOG.com\GalaxyClient\paths", "client");
            if (dir.Length > 0)
                return Path.Combine(dir, "GalaxyClient.exe");
        }
        return Path.Combine(pf86, "GOG Galaxy", "GalaxyClient.exe");
    }

    public static string DbPath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return SteamPaths.ExpandPath(explicitPath);
        var baseDir = Environment.GetEnvironmentVariable("PROGRAMDATA") ?? @"C:\ProgramData";
        return Path.Combine(baseDir, "GOG.com", "Galaxy", "storage", "galaxy-2.0.db");
    }

    private sealed record Install(string Id, string Name, string Folder, string Exe = "", string Arguments = "", string WorkingDir = "");

    [SupportedOSPlatform("windows")]
    private static List<Install> ScanRegistry()
        => RegistryReader.Values(@"SOFTWARE\GOG.com\Games",
                "gameID", "gameName", "path", "dependsOn", "exe", "launchParam", "workingDir")
            .Where(row => string.IsNullOrWhiteSpace(row["dependsOn"])) // DLC names its base game here
            .Select(row => new Install(
                row["gameID"].Length > 0 ? row["gameID"] : row["_key"],
                row["gameName"].Trim(), row["path"].Trim(), row["exe"].Trim(), row["launchParam"].Trim(), row["workingDir"].Trim()))
            .Where(i => i.Folder.Length > 0 && Directory.Exists(i.Folder))
            .ToList();

    private static string CopyDbToTemp(string db)
    {
        try
        {
            var temp = Path.Combine(Path.GetTempPath(), $"sgm-gog-{Guid.NewGuid():N}.db");
            using var src = new FileStream(db, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var dst = new FileStream(temp, FileMode.Create, FileAccess.Write);
            src.CopyTo(dst);
            return temp;
        }
        catch
        {
            return db;
        }
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            DefaultTimeout = 5,
            Pooling = false,
        }.ToString();
        var con = new SqliteConnection(cs);
        con.Open();
        return con;
    }

    /// <summary>
    /// Runs <paramref name="read"/> on the database, or on a copy when Galaxy holds a lock on it.
    /// </summary>
    private static T ReadDb<T>(string db, T fallback, Func<SqliteConnection, T> read)
    {
        if (!File.Exists(db))
            return fallback;
        try
        {
            using var con = OpenReadOnly(db);
            return read(con);
        }
        catch (SqliteException)
        {
            // Locked or needs recovery.
        }

        var copy = CopyDbToTemp(db);
        try
        {
            using var con = OpenReadOnly(copy);
            return read(con);
        }
        catch (SqliteException)
        {
            return fallback;
        }
        finally
        {
            if (copy != db)
                try { File.Delete(copy); } catch (IOException) { }
        }
    }

    private static HashSet<string> Tables(SqliteConnection con)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            tables.Add(reader.GetString(0));
        return tables;
    }

    /// <summary>Installed games Galaxy knows about, for installs without a registry entry.</summary>
    private static List<Install> InstalledProducts(SqliteConnection con)
    {
        var rows = new List<Install>();
        var tables = Tables(con);
        if (!tables.Contains("InstalledBaseProducts"))
            return rows;

        var titles = tables.Contains("GamePieces") && tables.Contains("GamePieceTypes")
            ? GamePieces(con, "originalTitle", "title")
            : new Dictionary<string, string>();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT productId, installationPath FROM InstalledBaseProducts";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetValue(0).ToString() ?? "";
            var folder = reader.IsDBNull(1) ? "" : reader.GetString(1).Trim();
            if (folder.Length > 0 && Directory.Exists(folder))
                rows.Add(new Install(id, titles.GetValueOrDefault(id, Path.GetFileName(folder.TrimEnd('\\', '/'))), folder));
        }
        return rows;
    }

    private static Dictionary<string, string> GamePieces(SqliteConnection con, string type, string property)
    {
        var values = new Dictionary<string, string>();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT p.releaseKey, p.value FROM GamePieces p JOIN GamePieceTypes t ON t.id = p.gamePieceTypeId "
                          + "WHERE t.type = $type AND p.releaseKey LIKE 'gog\\_%' ESCAPE '\\'";
        cmd.Parameters.AddWithValue("$type", type);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            if (!reader.IsDBNull(1) && JsonValue(reader.GetString(1), property) is { Length: > 0 } value)
                values.TryAdd(GameId(reader.GetString(0)), value);
        return values;
    }

    private static string JsonValue(string json, string property)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty(property, out var el) && el.ValueKind == JsonValueKind.String
                ? el.GetString()!.Trim()
                : "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>"gog_1207658924" -> "1207658924".</summary>
    private static string GameId(string releaseKey) => releaseKey[(releaseKey.IndexOf('_') + 1)..];

    private static readonly (string Property, string Kind)[] ImageKinds =
    {
        ("verticalCover", "grids"), ("background", "heroes"), ("squareIcon", "squares"),
    };

    /// <summary>Artwork per game id: the cached cover from the Galaxy webcache, then the image URLs.</summary>
    public static Dictionary<string, Dictionary<string, string>> GalaxyArt(string db)
        => ReadDb(db, new Dictionary<string, Dictionary<string, string>>(), con => ReadArt(con, db));

    private static Dictionary<string, Dictionary<string, string>> ReadArt(SqliteConnection con, string db)
    {
        var art = new Dictionary<string, Dictionary<string, string>>();
        var tables = Tables(con);

        void Add(string releaseKey, string kind, string source)
        {
            var id = GameId(releaseKey);
            if (!art.TryGetValue(id, out var kinds))
                art[id] = kinds = new Dictionary<string, string>();
            kinds.TryAdd(kind, source);
        }

        if (tables.Contains("WebCache") && tables.Contains("WebCacheResources") && tables.Contains("WebCacheResourceTypes"))
        {
            var webcache = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(db)!)!, "webcache");
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT w.releaseKey, w.userId, r.filename FROM WebCache w "
                              + "JOIN WebCacheResources r ON r.webCacheId = w.id "
                              + "JOIN WebCacheResourceTypes t ON t.id = r.webCacheResourceTypeId "
                              + "WHERE t.type = 'verticalCover'";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var key = reader.GetString(0);
                var path = Path.Combine(webcache, reader.GetValue(1).ToString() ?? "", "gog", GameId(key), reader.GetString(2));
                if (File.Exists(path))
                    Add(key, "grids", path);
            }
        }

        if (tables.Contains("GamePieces") && tables.Contains("GamePieceTypes"))
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT p.releaseKey, p.value FROM GamePieces p "
                              + "JOIN GamePieceTypes t ON t.id = p.gamePieceTypeId WHERE t.type = 'originalImages'";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(1))
                    continue;
                var json = reader.GetString(1);
                foreach (var (property, kind) in ImageKinds)
                    if (JsonValue(json, property) is { } url && url.StartsWith("http", StringComparison.Ordinal))
                        Add(reader.GetString(0), kind, url);
            }
        }

        return art;
    }

    public IReadOnlyList<GameInfo> Scan()
    {
        if (!OperatingSystem.IsWindows())
            return Array.Empty<GameInfo>();

        var db = DbPath(_db);
        var installs = ScanRegistry()
            .Concat(ReadDb(db, new List<Install>(), InstalledProducts))
            .DistinctBy(i => i.Id)
            .ToList();
        if (installs.Count == 0)
            return Array.Empty<GameInfo>();

        var client = GalaxyClient(_client);
        var hasClient = File.Exists(client);
        var art = GalaxyArt(db);
        var result = new List<GameInfo>();
        foreach (var install in installs)
        {
            var exe = install.Exe.Length > 0 && File.Exists(install.Exe) ? install.Exe : MainExe.Find(install.Folder) ?? "";
            if (!hasClient && exe.Length == 0)
                continue;

            var game = new GameInfo
            {
                Name = install.Name.Length > 0 ? install.Name : $"GOG {install.Id}",
                Exe = hasClient ? client : exe,
                StartDir = hasClient || install.WorkingDir.Length == 0 ? install.Folder : install.WorkingDir,
                LaunchOptions = hasClient
                    ? $"/command=runGame /gameId={install.Id} /path=\"{install.Folder}\""
                    : install.Arguments,
                Source = GameSource.Gog,
                SourceId = install.Id,
                IconExe = exe,
                Tags = { "GOG" },
            };
            if (art.TryGetValue(install.Id, out var images))
                foreach (var (kind, source) in images)
                    game.ArtUrls[kind] = source;
            result.Add(game);
        }
        return result;
    }
}
