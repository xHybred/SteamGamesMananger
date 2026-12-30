using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Http;
using System.Text.Json;
using Sgm.Core.Logging;
using Sgm.Core.Models;
using Sgm.Core.Text;
using Sgm.Core.Utilities;

namespace Sgm.Core.Artwork;

internal interface IArtProvider
{
    string Name { get; }

    /// <summary>
    /// Image URLs per kind, best first, or null when the store has no such game. "thumbs" holds small
    /// covers and "squares" app-icon style images.
    /// </summary>
    Dictionary<string, List<string>>? Resolve(GameInfo game);
}

public static class AutoArtwork
{
    private static readonly IArtProvider Gog = new GogProvider();
    private static readonly IArtProvider Microsoft = new MicrosoftProvider();
    private static readonly IArtProvider Steam = new SteamProvider();

    private static IArtProvider[] ProvidersFor(string source) => source switch
    {
        GameSource.Gog => new[] { Gog, Steam },
        GameSource.Xbox => new[] { Microsoft, Steam },
        _ => new[] { Steam },
    };

    private static readonly ConcurrentDictionary<(string Provider, string Title, string StoreId), Dictionary<string, List<string>>?> Resolved = new();

    /// <summary>A provider's answer, remembered for the session. A failed request isn't remembered.</summary>
    private static Dictionary<string, List<string>>? Resolve(IArtProvider provider, GameInfo game)
    {
        var key = (provider.Name, TitleNormalizer.Normalize(game.Name), game.StoreId);
        if (Resolved.TryGetValue(key, out var known))
            return known;
        try
        {
            return Resolved[key] = provider.Resolve(game);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
                                       or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            AppLog.Info($"{provider.Name} lookup failed for '{game.Name}': {ex.Message}");
            return null;
        }
    }

    public static Dictionary<string, byte[]> Fetch(GameInfo game, IReadOnlySet<string> wanted)
    {
        var saved = new ConcurrentDictionary<string, byte[]>();
        var origins = new List<string>();
        var spare = new Dictionary<string, List<string>>(); // usable when nothing better turns up
        var downloads = new ConcurrentDictionary<string, Lazy<byte[]?>>();

        byte[]? Read(string url) => downloads.GetOrAdd(url, u => new Lazy<byte[]?>(() => ImageService.Read(u))).Value;

        byte[]? FirstUsable(string kind, IEnumerable<string> urls)
            => urls.Select(url => Read(url) is { } bytes ? ImageService.Encode(kind, bytes) : null)
                .FirstOrDefault(bytes => bytes != null);

        void Take(string origin, Dictionary<string, List<string>> urls, bool cleanHeroes)
        {
            Parallel.ForEach(ArtKinds.All.Where(kind => wanted.Contains(kind) && !saved.ContainsKey(kind)), kind =>
            {
                if (urls.TryGetValue(kind, out var candidates) && (kind != ArtKinds.Hero || cleanHeroes)
                    && FirstUsable(kind, candidates) is { } image)
                    saved[kind] = image;
            });
            foreach (var (kind, candidates) in urls)
            {
                if (!spare.TryGetValue(kind, out var list))
                    spare[kind] = list = new List<string>();
                list.AddRange(candidates);
            }
            origins.Add(origin);
        }

        var local = game.ArtUrls.Where(a => a.Value.Length > 0)
            .ToDictionary(a => a.Key, a => new List<string> { a.Value });
        var splash = game.Source == GameSource.Xbox ? local.GetValueOrDefault(ArtKinds.Cover) : null;
        if (splash != null)
            local.Remove(ArtKinds.Cover); // a cropped splash screen, only for when no store has a cover
        if (local.Count > 0)
            Take("local", local, cleanHeroes: game.Source == GameSource.Gog);

        if (wanted.Contains(ArtKinds.Icon) && !saved.ContainsKey(ArtKinds.Icon))
        {
            using var icon = ExeIconExtractor.Extract(game.IconExe);
            if (icon != null && ImageService.Encode(ArtKinds.Icon, icon) is { } bytes)
                saved[ArtKinds.Icon] = bytes;
        }

        foreach (var provider in ProvidersFor(game.Source))
        {
            var missing = wanted.Where(kind => !saved.ContainsKey(kind) && kind != ArtKinds.Icon).ToList();
            if (missing.Count == 0)
                break;
            if (Resolve(provider, game) is { } urls)
                Take(provider.Name, urls, cleanHeroes: true);
        }

        void Fill(string kind, Func<byte[]?> make)
        {
            if (wanted.Contains(kind) && !saved.ContainsKey(kind) && make() is { } bytes)
                saved[kind] = bytes;
        }

        var heroes = spare.GetValueOrDefault(ArtKinds.Hero) ?? new List<string>();
        var squares = spare.GetValueOrDefault("squares") ?? new List<string>();
        Fill(ArtKinds.Hero, () => FirstUsable(ArtKinds.Hero, heroes));
        Fill(ArtKinds.Wide, () => FirstUsable(ArtKinds.Wide, heroes));
        Fill(ArtKinds.Cover, () => SquareCover(squares, heroes, Read) is { } cover ? EncodeAndDispose(cover) : null);
        Fill(ArtKinds.Cover, () => splash == null ? null : FirstUsable(ArtKinds.Cover, splash));
        Fill(ArtKinds.Icon, () => FirstUsable(ArtKinds.Icon,
            squares.Concat(spare.GetValueOrDefault(ArtKinds.Cover) ?? new List<string>())));

        AppLog.Info(saved.IsEmpty
            ? $"Auto-art: nothing found for '{game.Name}'"
            : $"Auto-art: '{game.Name}' <- {string.Join(", ", origins.DefaultIfEmpty("exe icon"))} ({string.Join(", ", saved.Keys.Order())})");
        return new Dictionary<string, byte[]>(saved);
    }

    private static byte[]? EncodeAndDispose(Bitmap cover)
    {
        using (cover)
            return ImageService.Encode(ArtKinds.Cover, cover);
    }

    private static Bitmap? SquareCover(IEnumerable<string> squares, IEnumerable<string> heroes, Func<string, byte[]?> read)
    {
        Bitmap? First(IEnumerable<string> urls)
            => urls.Select(url => read(url) is { } bytes ? ImageService.Decode(bytes) : null).FirstOrDefault(img => img != null);

        using var square = First(squares);
        if (square == null)
            return null;
        using var backdrop = First(heroes);
        return ImageService.ComposeSquareCover(square, backdrop, ImageService.GridSize);
    }

    /// <summary>One-line description of the automatic match (for the GUI dialog).</summary>
    public static string MatchLabel(GameInfo game)
    {
        var match = ProvidersFor(game.Source).FirstOrDefault(p => Resolve(p, game) != null);
        return match != null ? $"Auto ({match.Name}): match found" : "Auto: no exact match found";
    }

    public static Bitmap? Thumbnail(GameInfo game)
    {
        var isSplash = game.Source == GameSource.Xbox;
        if (!isSplash && game.ArtUrls.TryGetValue(ArtKinds.Cover, out var cover) && ImageService.Download(Small(cover)) is { } own)
            return own;

        foreach (var provider in ProvidersFor(game.Source))
        {
            if (Resolve(provider, game) is not { } urls)
                continue;
            var thumb = (urls.GetValueOrDefault("thumbs") ?? new List<string>())
                .Concat((urls.GetValueOrDefault(ArtKinds.Cover) ?? new List<string>()).Select(Small))
                .Select(ImageService.Download)
                .FirstOrDefault(img => img != null);
            if (thumb != null)
                return thumb;
        }

        IEnumerable<string> Local(string kind) => game.ArtUrls.TryGetValue(kind, out var url) ? new[] { url } : Array.Empty<string>();
        if (SquareCover(Local("squares"), Local(ArtKinds.Hero), ImageService.Read) is { } composed)
            return composed;
        using var icon = ExeIconExtractor.Extract(game.IconExe);
        return icon == null ? null : ImageService.ComposeSquareCover(icon, null, ImageService.GridSize);
    }

    /// <summary>The same image at thumbnail size, for hosts that resize on request.</summary>
    private static string Small(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.IsFile || uri.Query.Length > 0 && !IsMicrosoft(uri))
            return url;
        if (uri.Host.EndsWith("epicgames.com", StringComparison.OrdinalIgnoreCase))
            return $"{url}?h=600&resize=1&w=450";
        return IsMicrosoft(uri) ? $"{url.Split('?')[0]}?w=300&h=450&q=90" : url;
    }

    private static bool IsMicrosoft(Uri uri)
        => uri.Host.EndsWith("microsoft.com", StringComparison.OrdinalIgnoreCase);

    // ---- Providers -----------------------------------------------------------------

    private static string Text(JsonElement el, string key)
        => el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static void Add(Dictionary<string, List<string>> urls, string kind, params IEnumerable<string> candidates)
    {
        var list = candidates.Where(u => u.Length > 0).ToList();
        if (list.Count > 0)
            urls[kind] = list;
    }

    private sealed class SteamProvider : IArtProvider
    {
        private const string Cdn = "https://shared.akamai.steamstatic.com/store_item_assets/";

        public string Name => "steam";

        public Dictionary<string, List<string>>? Resolve(GameInfo game)
        {
            var term = TitleNormalizer.SearchTerm(game.Name);
            var appid = Search(game.Name, term);
            if (appid == null)
            {
                // The store search needs every word to match.
                var plain = TitleNormalizer.WithoutEdition(game.Name);
                if (plain != TitleNormalizer.Normalize(term))
                    appid = Search(game.Name, plain);
            }
            return appid == null ? null : Assets(appid.Value);
        }

        private static long? Search(string title, string term)
        {
            var url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(term)}&l=english&cc=US";
            using var doc = JsonDocument.Parse(WebClient.Get(url));
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return null;
            var apps = items.EnumerateArray().Where(item => Text(item, "type") == "app").ToList();
            var match = TitleNormalizer.FindMatch(title, apps.Select(item => Text(item, "name")).ToList());
            return match < 0 ? null : apps[match].GetProperty("id").GetInt64();
        }

        private static Dictionary<string, List<string>> Assets(long appid)
        {
            var files = new Dictionary<string, string>();
            var format = "";
            try
            {
                var request = JsonSerializer.Serialize(new
                {
                    ids = new[] { new { appid } },
                    context = new { language = "english", country_code = "US" },
                    data_request = new { include_assets = true, include_assets_without_overrides = true },
                });
                using var doc = JsonDocument.Parse(WebClient.Get(
                    "https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(request)));
                var item = doc.RootElement.GetProperty("response").GetProperty("store_items")[0];
                // The regular list has sale and event banners in place of the game's own images.
                if (!item.TryGetProperty("assets_without_overrides", out var assets))
                    assets = item.GetProperty("assets");
                format = Text(assets, "asset_url_format");
                foreach (var asset in assets.EnumerateObject().Where(a => a.Value.ValueKind == JsonValueKind.String))
                    files[asset.Name] = asset.Value.GetString()!;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException
                                           or InvalidOperationException or IndexOutOfRangeException)
            {
                // Older games also answer at the fixed names below.
            }

            string Asset(string name)
                => files.TryGetValue(name, out var file) && format.Length > 0 ? Cdn + format.Replace("${FILENAME}", file) : "";

            var app = $"{Cdn}steam/apps/{appid}";
            var result = new Dictionary<string, List<string>>();
            Add(result, ArtKinds.Cover, Asset("library_capsule_2x"), $"{app}/library_600x900_2x.jpg", Asset("library_capsule"), $"{app}/library_600x900.jpg");
            Add(result, ArtKinds.Wide, Asset("header_2x"), Asset("header"), $"{app}/header.jpg");
            Add(result, ArtKinds.Hero, Asset("library_hero"), $"{app}/library_hero.jpg");
            Add(result, ArtKinds.Logo, Asset("library_logo_2x"), Asset("library_logo"), $"{app}/logo_2x.png", $"{app}/logo.png");
            Add(result, "thumbs", Asset("library_capsule"), $"{app}/library_600x900.jpg");
            return result;
        }
    }

    private sealed class GogProvider : IArtProvider
    {
        public string Name => "gog";

        public Dictionary<string, List<string>>? Resolve(GameInfo game)
        {
            var url = "https://catalog.gog.com/v1/catalog?limit=10&order=desc%3Ascore&query="
                      + Uri.EscapeDataString(TitleNormalizer.SearchTerm(game.Name));
            using var doc = JsonDocument.Parse(WebClient.Get(url));
            if (!doc.RootElement.TryGetProperty("products", out var list) || list.ValueKind != JsonValueKind.Array)
                return null;

            var products = list.EnumerateArray().ToList();
            var match = products.FindIndex(p => Text(p, "id") is { Length: > 0 } id && id == game.SourceId);
            if (match < 0)
                match = TitleNormalizer.FindMatch(game.Name, products.Select(p => Text(p, "title")).ToList());
            if (match < 0)
                return null;

            var product = products[match];
            var result = new Dictionary<string, List<string>>();
            Add(result, ArtKinds.Cover, Text(product, "coverVertical"));
            Add(result, ArtKinds.Wide, Text(product, "coverHorizontal"));
            Add(result, ArtKinds.Hero, Text(product, "galaxyBackgroundImage"));
            Add(result, ArtKinds.Logo, Text(product, "logo"));
            return result.Count > 0 ? result : null;
        }
    }

    private sealed class MicrosoftProvider : IArtProvider
    {
        private const string Catalog = "https://displaycatalog.mp.microsoft.com/v7.0/products";

        public string Name => "microsoft";

        public Dictionary<string, List<string>>? Resolve(GameInfo game)
        {
            if (game.StoreId.Length == 0)
                return null;
            var id = Uri.EscapeDataString(game.StoreId);
            var lookup = game.StoreId.Contains('_')
                ? $"/lookup?alternateId=PackageFamilyName&value={id}"
                : $"?bigIds={id}";
            using var doc = JsonDocument.Parse(WebClient.Get($"{Catalog}{lookup}&market=US&languages=en-us&fieldsTemplate=details"));
            var products = doc.RootElement.GetProperty("Products");
            if (products.GetArrayLength() == 0)
                return null;
            var images = products[0].GetProperty("LocalizedProperties")[0].GetProperty("Images").EnumerateArray()
                .Select(image => (Purpose: Text(image, "ImagePurpose"), Url: Text(image, "Uri")))
                .Where(image => image.Url.Length > 0)
                .ToList();

            IEnumerable<string> Of(string purpose, string size)
                => images.Where(i => i.Purpose.Equals(purpose, StringComparison.OrdinalIgnoreCase))
                    .Select(i => (i.Url.StartsWith("//", StringComparison.Ordinal) ? "https:" + i.Url : i.Url) + size);

            var result = new Dictionary<string, List<string>>();
            Add(result, ArtKinds.Cover, Of("Poster", "?w=600&h=900&q=90"));
            Add(result, ArtKinds.Wide, Of("TitledHeroArt", "?w=1280&h=720&q=90"));
            Add(result, ArtKinds.Hero, Of("SuperHeroArt", "?w=1920&h=1080&q=90"));
            Add(result, "squares", Of("BoxArt", "?w=600&h=600&q=90").Concat(Of("Logo", "")));
            return result.Count > 0 ? result : null;
        }
    }
}
