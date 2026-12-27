namespace HandBrakeWPF.Services
{
    using System;
    using System.Linq;
    using System.Text.Json.Nodes;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;

    internal static class MovieRouting
    {
        // Query metadata only. Neither adding a movie nor searching for a release is part of routing.
        internal static async Task<string> FirstGenre(string titleWithYear, MediaAutomationSettings settings, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(settings?.RadarrKey))
            {
                throw new InvalidOperationException("Set up Radarr in Preferences or select a genre manually.");
            }

            // The title field is already canonical. Preserve punctuation such as
            // the full stop in "Mr. Nobody (2009)" when looking up the movie.
            var release = Regex.Match(titleWithYear ?? "", @"^(?<title>.+) \((?<year>(?:18|19|20)[0-9]{2})\)\z");
            if (!release.Success || string.IsNullOrWhiteSpace(release.Groups["title"].Value))
            {
                throw new InvalidOperationException("Include the release year for a precise Radarr lookup.");
            }

            string title = release.Groups["title"].Value.Trim();
            int year = int.Parse(release.Groups["year"].Value, System.Globalization.CultureInfo.InvariantCulture);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var client = new MediaServerClient(settings.RadarrUrl, settings.RadarrKey);
            var results = await client.LookupMovie(titleWithYear, timeout.Token);
            var matches = DigitalAssetLookup.InventoryMatches(results, title, year);
            if (matches.Length != 1 || (int?)matches[0]["tmdbId"] is not int id || id <= 0)
            {
                throw new InvalidOperationException("No unique movie and year match in Radarr. Review the title or choose a genre.");
            }

            var genres = matches[0]["genres"] as JsonArray;
            if (genres == null || genres.Count == 0)
            {
                var details = await client.MovieByTmdbId(id, timeout.Token);
                if ((int?)details["tmdbId"] != id || (int?)details["year"] != year)
                {
                    throw new InvalidOperationException("Radarr returned inconsistent movie details.");
                }

                genres = details["genres"] as JsonArray;
            }

            if (genres is not { Count: > 0 } || genres[0] is not JsonValue first ||
                !first.TryGetValue<string>(out var genre) || string.IsNullOrWhiteSpace(genre))
            {
                throw new InvalidOperationException("Radarr has no first genre for this movie.");
            }

            return genre.Trim();
        }

        internal static string MatchGenre(string genre, string[] folders)
        {
            static string Key(string name)
            {
                string key = Regex.Replace(name.ToLowerInvariant(), @"[ \-_]", "");
                return key is "sciencefiction" or "scfi" ? "scifi" : key;
            }

            string expected = Key(genre);
            var matches = folders.Where(name => Key(name) == expected).ToArray();
            if (matches.Length != 1)
            {
                throw new InvalidOperationException($"Radarr’s first genre is {genre}. Choose a folder manually because there is no unique server match.");
            }

            return matches[0];
        }
    }
}
