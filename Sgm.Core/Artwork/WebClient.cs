using System.Net;
using System.Net.Http;

namespace Sgm.Core.Artwork;

internal static class WebClient
{
    private static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(8),
        })
        {
            Timeout = TimeSpan.FromSeconds(25),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SteamGamesManager");
        return client;
    }

    public static byte[] Get(string url)
    {
        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
        using (var response = Client.Send(request))
        {
            response.EnsureSuccessStatusCode();
            return response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        }
    }
}
