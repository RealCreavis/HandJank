namespace HandBrakeWPF.Services
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    internal sealed class MediaServerClient : IDisposable
    {
        private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        private readonly Uri server;
        private readonly string key;
        private readonly string username;
        private readonly bool torrent;

        public MediaServerClient(string address, string key, bool torrent = false, string username = null)
        {
            if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out Uri parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp) ||
                parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0)
            {
                throw new ArgumentException("Enter the server’s HTTP or HTTPS base URL.");
            }

            if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
            {
                throw new ArgumentException("Enter the server’s API key or Web UI password.");
            }

            this.server = new Uri(parsed.AbsoluteUri.TrimEnd('/') + "/");
            this.key = torrent && !string.IsNullOrWhiteSpace(username) ? key : key.Trim();
            this.torrent = torrent;
            this.username = username?.Trim();
        }

        public async Task<JsonArray> CompletedTorrents(CancellationToken token)
        {
            const string route = "torrents/info?filter=completed";
            if (!string.IsNullOrEmpty(this.username))
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, this.Endpoint(route));
                using HttpResponseMessage first = await this.http.SendAsync(request, token);
                if (first.IsSuccessStatusCode)
                {
                    return await first.Content.ReadFromJsonAsync<JsonArray>(cancellationToken: token);
                }

                if (first.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized))
                {
                    throw new HttpRequestException($"qBittorrent returned HTTP {(int)first.StatusCode}.", null, first.StatusCode);
                }

                using var login = new HttpRequestMessage(HttpMethod.Post, this.Endpoint("auth/login"))
                {
                    Content = new FormUrlEncodedContent(new[]
                    {
                        new System.Collections.Generic.KeyValuePair<string, string>("username", this.username),
                        new System.Collections.Generic.KeyValuePair<string, string>("password", this.key)
                    })
                };
                login.Headers.Referrer = this.server;
                using HttpResponseMessage response = await this.http.SendAsync(login, token);
                if (response.StatusCode != HttpStatusCode.NoContent &&
                    (!response.IsSuccessStatusCode || (await response.Content.ReadAsStringAsync(token)).Trim() != "Ok."))
                {
                    throw new InvalidOperationException("qBittorrent rejected the Web UI login.");
                }
            }

            return (await this.Send(route, null, token)).AsArray();
        }

        public async Task<JsonArray> TorrentFiles(string hash, CancellationToken token) =>
            (await this.Send($"torrents/files?hash={Uri.EscapeDataString(hash)}", null, token)).AsArray();

        public Task<JsonNode> ParseTitle(string name, CancellationToken token) =>
            this.Send($"parse?title={Uri.EscapeDataString(name)}", null, token);

        public async Task<JsonArray> LookupMovie(string title, CancellationToken token) =>
            await this.Send("movie/lookup?term=" + Uri.EscapeDataString(title), null, token) as JsonArray ??
                throw new JsonException("Radarr did not return movie candidates.");

        public Task<JsonNode> MovieByTmdbId(int id, CancellationToken token) =>
            this.Send("movie/lookup/tmdb?tmdbId=" + id.ToString(CultureInfo.InvariantCulture), null, token);

        public async Task<JsonArray> Titles(bool tv, CancellationToken token) =>
            await this.Send(tv ? "series" : "movie", null, token) as JsonArray ??
                throw new JsonException("The library server did not return a list of titles.");

        public async Task<JsonArray> Episodes(int seriesId, CancellationToken token) =>
            await this.Send($"episode?seriesId={seriesId}", null, token) as JsonArray ??
                throw new JsonException("The library server did not return a list of episodes.");

        public async Task<byte[]> Poster(int titleId, CancellationToken token)
        {
            const int maxBytes = 4 * 1024 * 1024;
            if (this.torrent || titleId <= 0)
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var request = new HttpRequestMessage(HttpMethod.Get,
                this.Endpoint("MediaCover/" + titleId.ToString(CultureInfo.InvariantCulture) + "/poster.jpg"));
            request.Headers.Add("X-Api-Key", this.key);
            using HttpResponseMessage response = await this.http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            string mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is 0 or > maxBytes ||
                (!string.Equals(mediaType, "image/jpeg", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(mediaType, "image/png", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            using Stream content = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var image = new MemoryStream();
            byte[] buffer = new byte[8192];
            int count;
            while ((count = await content.ReadAsync(buffer, timeout.Token)) != 0)
            {
                if (image.Length + count > maxBytes)
                {
                    return null;
                }

                image.Write(buffer, 0, count);
            }

            return image.Length == 0 ? null : image.ToArray();
        }

        public Task<JsonNode> FileStatus(bool tv, int id, CancellationToken token) =>
            this.Send($"{(tv ? "episodefile" : "moviefile")}/{id}", null, token);

        public Task<JsonNode> TitleStatus(bool tv, int id, CancellationToken token) =>
            this.Send($"{(tv ? "series" : "movie")}/{id}", null, token);

        public Task<JsonNode> EpisodeStatus(int id, CancellationToken token) =>
            this.Send($"episode/{id}", null, token);

        public Task<JsonNode> RequestRescan(bool tv, int id, CancellationToken token) =>
            this.Send("command", new JsonObject
            {
                ["name"] = tv ? "RescanSeries" : "RescanMovie",
                [tv ? "seriesId" : "movieId"] = id
            }, token);

        public void Dispose() => this.http.Dispose();

        private Uri Endpoint(string route) => new(this.server, (this.torrent ? "api/v2/" : "api/v3/") + route);

        private async Task<JsonNode> Send(string route, JsonNode body, CancellationToken token)
        {
            using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, this.Endpoint(route));
            if (!this.torrent)
            {
                request.Headers.Add("X-Api-Key", this.key);
            }
            else if (string.IsNullOrEmpty(this.username))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", this.key);
            }

            if (body != null)
            {
                request.Content = JsonContent.Create(body);
            }

            using HttpResponseMessage response = await this.http.SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"{(this.torrent ? "qBittorrent" : "Library server")} returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
            }
            return await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: token);
        }
    }
}
