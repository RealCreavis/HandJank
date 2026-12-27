namespace HandBrakeWPF.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;

    internal sealed record VideoDetails(int Width, int Height, TimeSpan Length)
    {
        public bool Matches(TimeSpan reference) => this.Length > TimeSpan.Zero && reference > TimeSpan.Zero &&
            Math.Abs((this.Length - reference).TotalSeconds) <= Math.Clamp(reference.TotalSeconds * 0.01, 2, 10);

        public string Description(TimeSpan reference)
        {
            string resolution = this.Height <= 0 ? "⚠ Unknown resolution" :
                $"{this.Width} × {this.Height}" + (this.Height < 720 ? "   ⚠ Below 720p" :
                    this.Height < 1080 ? "   ⚠ Below 1080p" : "   ✓ 1080p or higher");
            string length = this.Length <= TimeSpan.Zero ? "⚠ Unknown runtime" :
                $@"{this.Length:hh\:mm\:ss}" + (reference <= TimeSpan.Zero ? "   ⚠ No reference duration" :
                    this.Matches(reference) ? "   ✓ Runtime matches" : "   ⚠ Runtime differs");
            return $"{resolution}     •     {length}";
        }

        public static async Task<VideoDetails> Probe(string path, CancellationToken token)
        {
            var probe = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Prepend(AppContext.BaseDirectory).Where(Path.IsPathFullyQualified)
                .Select(dir => Path.Combine(dir, "ffprobe.exe")).FirstOrDefault(File.Exists);
            if (probe == null)
            {
                throw new InvalidOperationException("Install ffprobe on PATH to verify the finished video before merging.");
            }

            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(probe)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                    ArgumentList = { "-v", "error", "-protocol_whitelist", "file", "-select_streams", "V:0",
                        "-show_entries", "stream=width,height,duration:format=duration", "-of", "json", Path.GetFullPath(path) }
                }
            };
            process.Start();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            string result;
            try
            {
                result = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }

            var json = JsonNode.Parse(result);
            var stream = (json?["streams"] as JsonArray)?.FirstOrDefault();
            if (process.ExitCode != 0 || stream == null ||
                !double.TryParse((stream["duration"] ?? json["format"]?["duration"])?.ToString(),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) || seconds <= 0)
            {
                throw new InvalidOperationException("The finished file has no readable video runtime.");
            }

            return new VideoDetails((int?)stream["width"] ?? 0, (int?)stream["height"] ?? 0, TimeSpan.FromSeconds(seconds));
        }
    }

    internal sealed record JellyfinReview(bool Conflict, string Detail, string ExistingPath = null)
    {
        private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 8 * 1024 * 1024
        };

        public static async Task<JellyfinReview> Check(JellyfinSettings settings, JellyfinTarget target, TimeSpan localLength, CancellationToken token,
            Dictionary<string, JsonObject[]> cache = null)
        {
            target.Validate();
            if (string.IsNullOrWhiteSpace(settings.ApiUrl) && string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                return new(false, "⚠ Jellyfin API not configured. Only SFTP conflicts will be checked.");
            }

            if (!Uri.TryCreate(settings.ApiUrl.TrimEnd('/') + "/", UriKind.Absolute, out var url) ||
                url.Scheme is not ("http" or "https") || url.UserInfo != "" || url.Query != "" || url.Fragment != "" ||
                string.IsNullOrWhiteSpace(settings.ApiKey))
            {
                throw new InvalidOperationException("Check the Jellyfin server URL and API key in Preferences → Jellyfin & SFTP.");
            }

            async Task<JsonObject[]> Read(string relative)
            {
                if (cache != null && cache.TryGetValue(relative, out var cached))
                {
                    return cached;
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url, relative));
                // Jellyfin 12 disables the legacy X-Emby-Token header by default.
                request.Headers.Authorization = new AuthenticationHeaderValue("MediaBrowser",
                    "Client=\"HandJank\", Device=\"Windows\", DeviceId=\"HandJank-Desktop\", " +
                    $"Version=\"1.0\", Token=\"{Uri.EscapeDataString(settings.ApiKey.Trim())}\"");
                using var response = await Http.SendAsync(request, token);
                response.EnsureSuccessStatusCode();
                var data = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
                if (data?["Items"] is not JsonArray items || items.Any(i => i is not JsonObject) ||
                    (int?)data["TotalRecordCount"] > items.Count)
                {
                    throw new InvalidOperationException("Jellyfin returned an incomplete result. Check the title and server settings.");
                }

                var result = items.Cast<JsonObject>().ToArray();
                cache?.Add(relative, result);
                return result;
            }

            var yearSuffix = Regex.Match(target.Title, @" \(([0-9]{4})\)$");
            int year = yearSuffix.Success ? int.Parse(yearSuffix.Groups[1].Value) : 0;
            string title = yearSuffix.Success ? target.Title[..yearSuffix.Index] : target.Title;
            string type = target.IsEpisode ? "Series" : "Movie";
            const string fields = "Fields=Path,MediaSources,MediaStreams";
            var results = await Read($"Items?Recursive=true&IncludeItemTypes={type}&SearchTerm={Uri.EscapeDataString(title)}&{fields}");
            static string Key(string name) => string.Concat((name ?? "").Where(char.IsLetterOrDigit)).ToUpperInvariant();
            var matches = results.Where(item =>
                (Key((string)item["Name"]) == Key(title) || Key((string)item["OriginalTitle"]) == Key(title)) &&
                (year == 0 || (int?)item["ProductionYear"] is not int release || release == year)).ToArray();
            if (matches.Length == 0)
            {
                return new(false, $"No matching {type.ToLowerInvariant()} returned by Jellyfin.");
            }

            if (target.IsEpisode)
            {
                if (matches.Length != 1 || !Guid.TryParse((string)matches[0]["Id"], out var id))
                {
                    return new(true, "⚠ Ambiguous series. Add a year or correct the title.\n" +
                        string.Join("\n", matches.Select(m => $"{m["Name"]}   {m["Path"]}")));
                }

                var episodes = await Read($"Shows/{id:N}/Episodes?season={target.Season}&{fields}");
                if (episodes.Any(item => item["IndexNumber"] == null))
                {
                    return new(true, "⚠ Jellyfin returned unnumbered episodes. Review this season before merging.");
                }

                var seriesPath = (string)matches[0]["Path"];
                matches = episodes.Where(item => ((int?)item["ParentIndexNumber"] ?? target.Season) == target.Season &&
                    (int)item["IndexNumber"] <= target.Number &&
                    ((int?)item["IndexNumberEnd"] ?? (int)item["IndexNumber"]) >= target.Number).ToArray();
                if (matches.Length == 0)
                {
                    return new(false, $"Series found  •  {seriesPath}\n{target.EpisodeId} was not listed in Jellyfin.");
                }
            }

            string path = null;
            var lines = new List<string>();
            foreach (var item in matches)
            {
                var sources = (item["MediaSources"] as JsonArray)?.OfType<JsonObject>().ToArray();
                foreach (var media in sources is { Length: > 0 } ? sources : new[] { item })
                {
                    if (matches.Length == 1 && (year == 0 || (int?)item["ProductionYear"] == year))
                    {
                        path ??= (string)(media["Path"] ?? item["Path"]);
                    }
                    var streams = (media["MediaStreams"] ?? item["MediaStreams"]) as JsonArray;
                    var stream = streams?.OfType<JsonObject>().FirstOrDefault(s => (string)s["Type"] == "Video");
                    var video = new VideoDetails((int?)stream?["Width"] ?? 0, (int?)stream?["Height"] ?? 0,
                        TimeSpan.FromTicks((long?)(media["RunTimeTicks"] ?? item["RunTimeTicks"]) ?? 0));
                    lines.Add($"{item["Name"]}   •   {media["Path"] ?? item["Path"] ?? "Path unavailable"}\n{video.Description(localLength)}");
                }
            }

            return new(true, "Already listed in Jellyfin. Existing items cannot be replaced.\n" + string.Join("\n", lines), path);
        }
    }
}
