using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Sgm.Core.Logging;
using Sgm.Core.Text;

namespace Sgm.Core.Artwork;

public sealed class SteamGridDbException : Exception
{
    public SteamGridDbException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class SteamGridDbClient
{
    private const string Base = "https://www.steamgriddb.com/api/v2";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _client;

    public string ApiKey { get; }

    public SteamGridDbClient(string apiKey, HttpClient? http = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new ArgumentException("SteamGridDB API key is required", nameof(apiKey));
        ApiKey = apiKey.Trim();
        _client = http ?? new HttpClient { Timeout = Timeout };
        _client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiKey);
    }

    private List<JsonElement> Get(string path, IReadOnlyDictionary<string, string>? query = null)
    {
        var url = Base + path;
        if (query is { Count: > 0 })
        {
            var parts = query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}");
            url += "?" + string.Join("&", parts);
        }

        HttpResponseMessage response;
        try
        {
            response = _client.GetAsync(url).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            throw new SteamGridDbException($"Network error calling {path}: {ex.Message}", ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new SteamGridDbException("SteamGridDB rejected the API key (401 Unauthorized)");
            if ((int)response.StatusCode == 429)
                throw new SteamGridDbException("SteamGridDB rate limit hit (429); retry later");

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            }
            catch (JsonException ex)
            {
                throw new SteamGridDbException($"Non-JSON response from {path}: HTTP {(int)response.StatusCode}", ex);
            }

            using (doc)
            {
                var root = doc.RootElement;
                var success = root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
                if (!response.IsSuccessStatusCode || !success)
                {
                    var errors = root.TryGetProperty("errors", out var e) ? e.ToString() : $"HTTP {(int)response.StatusCode}";
                    throw new SteamGridDbException($"SteamGridDB {path} failed: {errors}");
                }

                if (!root.TryGetProperty("data", out var data))
                    return new List<JsonElement>();
                if (data.ValueKind == JsonValueKind.Array)
                    return data.EnumerateArray().Select(x => x.Clone()).ToList();
                return new List<JsonElement> { data.Clone() };
            }
        }
    }

    public List<JsonElement> SearchGame(string name)
        => Get($"/search/autocomplete/{Uri.EscapeDataString(name)}");

    /// <summary>Cheap key check: any authenticated call works; 401/429 raise.</summary>
    public bool Validate()
    {
        Get("/search/autocomplete/steam");
        return true;
    }

    /// <summary>The candidate with the same title; the first result only when fuzzy matches are allowed.</summary>
    public JsonElement? PickGame(string name, bool exactOnly = false)
    {
        var candidates = SearchGame(TitleNormalizer.SearchTerm(name));
        var match = TitleNormalizer.FindMatch(name,
            candidates.Select(c => c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "").ToList());
        if (match >= 0)
            return candidates[match];
        return exactOnly || candidates.Count == 0 ? null : candidates[0];
    }

    /// <summary>Images for a kind, best rated first. Covers in other portrait sizes are the fallback.</summary>
    public List<JsonElement> Assets(int sgdbId, string kind)
    {
        // The wide capsule is a grid image in a landscape size.
        var endpoint = kind == ArtKinds.Wide ? ArtKinds.Cover : kind;
        List<JsonElement> Query(string? dimensions)
        {
            var query = new Dictionary<string, string>
            {
                ["types"] = "static", ["limit"] = "10", ["nsfw"] = "false", ["humor"] = "false",
            };
            if (dimensions != null)
                query["dimensions"] = dimensions;
            return Get($"/{endpoint}/game/{sgdbId}", query);
        }

        switch (kind)
        {
            case ArtKinds.Cover:
                var covers = Query("600x900");
                return covers.Count > 0 ? covers : Query("660x930,342x482");
            case ArtKinds.Wide:
                return Query("920x430,460x215");
            case ArtKinds.Hero:
                return Query("1920x620,3840x1240,1600x650");
            default:
                return Query(null);
        }
    }
}

public static class SteamGridDbArtwork
{
    private const int MaxTries = 3;

    public static Dictionary<string, byte[]> Fetch(SteamGridDbClient client, string gameName,
        IReadOnlySet<string> kinds, int? sgdbId = null)
    {
        var saved = new ConcurrentDictionary<string, byte[]>();
        try
        {
            var id = sgdbId;
            if (id == null && client.PickGame(gameName, exactOnly: true) is { } picked
                && picked.TryGetProperty("id", out var idEl))
                id = idEl.GetInt32();
            if (id == null)
            {
                AppLog.Info($"SteamGridDB: no exact match for '{gameName}'");
                return new Dictionary<string, byte[]>();
            }

            Parallel.ForEach(kinds, kind =>
            {
                try
                {
                    var image = client.Assets(id.Value, kind)
                        .Select(item => item.TryGetProperty("url", out var url) ? url.GetString() ?? "" : "")
                        .Where(url => url.Length > 0)
                        .Take(MaxTries)
                        .Select(url => ImageService.Read(url) is { } bytes ? ImageService.Encode(kind, bytes) : null)
                        .FirstOrDefault(bytes => bytes != null);
                    if (image != null)
                        saved[kind] = image;
                }
                catch (SteamGridDbException ex)
                {
                    AppLog.Warn($"SteamGridDB {kind} for '{gameName}' failed: {ex.Message}");
                }
            });
        }
        catch (SteamGridDbException ex)
        {
            AppLog.Warn($"SteamGridDB lookup for '{gameName}' failed: {ex.Message}");
        }
        return new Dictionary<string, byte[]>(saved);
    }
}
