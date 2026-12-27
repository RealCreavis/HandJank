using HandBrakeWPF.Helpers;
using HandBrakeWPF.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;

static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {label}");
}

var root = Directory.CreateTempSubdirectory("HandJank-Preferences-");
try
{
    const string nordic = "Little.Fockers.2010.NORDiC.1080p.WEB-DL.DDP5.1.H.264-PiTBULL";
    (string Release, string Expected)[] examples =
    [
        (nordic, "Little Fockers (2010)"),
        ("Little.Fockers.(2010).Nordic.1080p.BluRay", "Little Fockers (2010)"),
        ("Bonus.Track.2023.NORDiC.1080p.WEB-DL", "Bonus Track (2023)"),
        ("The.Hangover.Part.2.2011.NORDiC.1080p.WEB-DL", "The Hangover Part 2 (2011)"),
        ("1917.2019.NORDIC.MULTi.2160p.WEB-DL", "1917 (2019)"),
        ("2001.A.Space.Odyssey.1968.GERMAN.DL.1080p.BluRay", "2001 A Space Odyssey (1968)"),
        ("The.Matrix.1999.2160p.FAKEFLIX.WEB-DL.DDP5.1.Atmos.DV.HDR.H.265-MossByte", "The Matrix (1999)"),
        ("Inception.2010.1080p.NIMBUS.WEB-DL.DDP5.1.H.264-QuietFox", "Inception (2010)"),
        ("Interstellar.2014.2160p.ORBIT.WEB-DL.DDP5.1.HDR.HEVC-NullPigeon", "Interstellar (2014)"),
        ("The.Dark.Knight.2008.1080p.PLUMTV.WEB-DL.DDP5.1.H.264-TinCan", "The Dark Knight (2008)"),
        ("Parasite.2019.720p.MARMALADE.WEBRip.AAC2.0.x264-CopperOwl", "Parasite (2019)"),
        ("Dune.Part.Two.2024.2160p.NIMBUS.WEB-DL.DDP5.1.Atmos.HDR.H.265-SleepyKraken", "Dune Part Two (2024)"),
        ("Mad.Max.Fury.Road.2015.1080p.FAKEFLIX.WEB-DL.DD+5.1.H.264-RustLantern", "Mad Max Fury Road (2015)"),
        ("Blade.Runner.2049.2017.1080p.ORBIT.WEB-DL.DDP5.1.H.264-VaultMoth", "Blade Runner 2049 (2017)"),
        ("Spirited.Away.2001.REPACK.1080p.PLUMTV.WEB-DL.AAC2.0.H.264-OldReel", "Spirited Away (2001)"),
        ("Alien.1979.REMASTERED.1080p.MARMALADE.WEB-DL.DDP5.1.H.264-MossByte", "Alien (1979)")
    ];
    foreach (var (release, expected) in examples)
    {
        // The naming dialog sees both source file paths and extensionless title labels.
        foreach (string input in new[] { release, release + ".mkv", $@"C:\Downloads\{release}\{release}.mkv" })
        {
            var identity = DigitalAssetLookup.IdentifyFolder(input);
            Check(identity is { IsSeries: false, Provider: "Radarr" } && identity.FolderName == expected &&
                DigitalAssetLookup.IdentifyFolder(new[] { input }) == identity &&
                DigitalAssetLookup.FormatName(input, "test.mp4") == expected + ".mp4" &&
                EpisodeOutputNaming.MovieDestination(@"C:\Encoded\release\output.mp4", identity.FolderName, true, true) ==
                    $@"C:\Encoded\{expected}\{expected}.mp4", "Movie name and directory for " + input);
        }
    }
    Check(EpisodeOutputNaming.MovieDestination(@"C:\Encoded\File.mkv", "The Matrix (1999)", false, true) ==
        @"C:\Encoded\The Matrix (1999).mkv", "Flat movie rename keeps preset extension");
    Check(EpisodeOutputNaming.MovieDestination(@"C:\Encoded\The Matrix (1999)\test.mp4", "The Matrix (1999)", true, false) ==
        @"C:\Encoded\The Matrix (1999)\The Matrix (1999).mp4", "Existing named folder reused");
    const string episode = "Yellowjackets.S04E06.NORDiC.1080p.WEB-DL.DDP5.1.Atmos.H.264-BANDOLEROS.mkv";
    Check(DigitalAssetLookup.IdentifyFolder(episode) is { IsSeries: true, Provider: "Sonarr", Title: "Yellowjackets" } &&
        DigitalAssetLookup.FormatName(episode, "test.mp4") == "Yellowjackets S04E06.mp4", "Regional episode stays with Sonarr");
    Check(DigitalAssetLookup.IdentifyFolder("The.Institute.S02.NORDiC.1080p.WEB-DL.mkv") is { IsSeries: true } &&
        DigitalAssetLookup.IdentifyFolder("Series.2020.S02E06.NORDiC.1080p.WEB-DL.mkv") is { IsSeries: true, Year: 2020 },
        "Season and dated series are never classified as movies");
    Check(DigitalAssetLookup.IdentifyFolder(new[] { nordic, episode }) == null &&
        DigitalAssetLookup.IdentifyFolder(new[] { nordic, "The.Matrix.1999.2160p.mkv" }) == null,
        "Mixed media and unrelated movies have no common folder");
    string generic = $@"C:\Downloads\{nordic}\movie.mkv";
    Check(DigitalAssetLookup.IdentifyFolder(generic)?.FolderName == "Little Fockers (2010)" &&
        DigitalAssetLookup.FormatName(generic, "output.mkv") == "Little Fockers (2010).mkv",
        "Generic movie filename inherits one unambiguous release directory");
    Check(DigitalAssetLookup.IdentifyFolder($@"C:\Downloads\{nordic}\Alien.1979.720p.mkv")?.FolderName == "Alien (1979)",
        "A named video takes priority over its directory");
    foreach (string ambiguous in new[] { "No.Year.NORDiC.1080p.mkv", "Movie.2099.NORDiC.1080p.mkv",
        "Movie.1999.1080p.2001.720p.mkv", "S04E06.NORDiC.1080p.mkv",
        $@"C:\Downloads\{nordic}\sample.mkv", $@"C:\Downloads\{nordic}\S04E06.mp4",
        $@"C:\Downloads\{nordic}.Bonus\movie.mp4", @"C:\Downloads\Show.2010.1080p.S04E06\movie.mkv" })
    {
        Check(DigitalAssetLookup.IdentifyFolder(ambiguous) == null &&
            DigitalAssetLookup.FormatName(ambiguous, "keep.mp4") == "keep.mp4", "No guessed output for " + ambiguous);
    }
    foreach (string suffix in new[] { "Sample", "Extras", "Trailer", "CD1", "Disc.2", "Part.1", "Season.02", "Episode.6" })
    {
        string flagged = nordic + "." + suffix;
        Check(DigitalAssetLookup.IdentifyFolder(flagged + ".mkv") == null &&
            DigitalAssetLookup.IdentifyFolder($@"C:\Downloads\{flagged}\movie.mkv") == null &&
            DigitalAssetLookup.FormatName(flagged + ".mkv", "keep.mp4") == "keep.mp4",
            "Direct and parent-folder movie matches reject the suffix " + suffix);
    }
    Check(EpisodeOutputNaming.MakeDestination(@"C:\Encoded\test.mp4", "S02E06", "The Institute", false) ==
        @"C:\Encoded\The Institute\Season 2\S02E06.mp4", "Season routing retained");
    try
    {
        EpisodeOutputNaming.MovieDestination(@"C:\Encoded\test.mp4", @"..\escape", true, true);
        throw new Exception("Invalid movie name was accepted");
    }
    catch (ArgumentException) { Console.WriteLine("PASS invalid movie path blocked"); }
    var films = System.Text.Json.Nodes.JsonNode.Parse("""
        [{"id":1,"title":"The Matrix","year":1999},{"id":2,"title":"The Matrix","year":2001}]
        """).AsArray();
    var query = DigitalAssetLookup.IdentifyFolder("the.matrix.1999.1080p.mkv");
    Check(DigitalAssetLookup.SuggestFolder(query, films).Name == "The Matrix (1999)", "Radarr canonical spelling and release year");
    films.Add(films[0].DeepClone());
    Check(DigitalAssetLookup.SuggestFolder(query, films).Name == null, "Ambiguous movie matches stay editable");
    var builder = WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    await using var server = builder.Build();
    double torrentProgress = 1, fileProgress = 1;
    int priority = 1, size = 4, parses = 0, fileLists = 0;
    string tag = "handjank-movie";
    const string name = "Fixture.2024.mkv";
    var movie = new { title = "Fixture", year = 2024, id = 7, path = "/movies/Fixture", hasFile = false };
    server.MapGet("/api/v2/torrents/info", (string filter) =>
    {
        Check(filter == "completed", "Only completed torrents requested");
        return new[] { new { tags = tag, progress = torrentProgress, hash = "abcd", name, save_path = "/downloads", added_on = 1699999999, completion_on = 1700000000 } };
    });
    server.MapGet("/api/v2/torrents/files", () =>
    {
        fileLists++;
        return new[] { new { name, priority, progress = fileProgress, size } };
    });
    server.MapGet("/api/v3/parse", () =>
    {
        parses++;
        return new { parsedMovieInfo = new { movieTitle = "Fixture", year = 2024 }, movie };
    });
    server.MapGet("/api/v3/movie", () => new[]
    {
        movie,
        new { title = "Little Fockers", year = 2010, id = 8, path = "/movies/Little Fockers", hasFile = false }
    });
    int lookups = 0;
    server.MapGet("/api/v3/movie/lookup", (string term) =>
    {
        lookups++;
        object Entry(string title, int year, int tmdbId, params string[] genres) => new { title, year, tmdbId, genres };
        return term switch
        {
            "Fixture (2024)" => new[] { Entry("Fixture", 1990, 10, "Drama"), Entry("Fixture", 2024, 11, "Science Fiction", "Action") },
            "Mr. Nobody (2009)" => new[] { Entry("Mr. Nobody", 2009, 12, "Drama") },
            "Ambiguous (2024)" => new[] { Entry("Ambiguous", 2024, 13, "Drama"), Entry("Ambiguous", 2024, 23, "Action") },
            "Unknown First (2024)" => new[] { Entry("Unknown First", 2024, 14, "Music", "Action") },
            "Needs Details (2024)" => new[] { Entry("Needs Details", 2024, 15) },
            "Wrong Details (2024)" => new[] { Entry("Wrong Details", 2024, 16) },
            "Empty Genre (2024)" => new[] { Entry("Empty Genre", 2024, 17, "", "Action") },
            _ => Array.Empty<object>()
        };
    });
    server.MapGet("/api/v3/movie/lookup/tmdb", (int tmdbId) =>
        new { tmdbId = 15, title = "Needs Details", year = 2024, genres = new[] { "Drama", "Action" } });
    int jellyQueries = 0;
    server.MapGet("/Items", () =>
    {
        jellyQueries++;
        return Microsoft.AspNetCore.Http.Results.Json(new { Items = new[] { new { Name = "Fixture", ProductionYear = 2024, Path = "/Movies/Fixture.mp4" } } }, new System.Text.Json.JsonSerializerOptions());
    });
    server.Urls.Add("http://127.0.0.1:0");
    await server.StartAsync();
    var url = server.Urls.Single();
    var config = new MediaAutomationSettings
    {
        TorrentUrl = url, TorrentSecret = "fixture-torrent", TorrentRoot = "/downloads",
        DownloadsFolder = root.CreateSubdirectory("downloads").FullName,
        RadarrUrl = url, RadarrKey = "fixture-radarr", RadarrRoot = "/movies",
        MovieFolder = root.CreateSubdirectory("movies").FullName, SonarrKey = "fixture-sonarr"
    };
    var profile = Path.Combine(root.FullName, "media-connections.dat");
    config.Save(profile);
    var loaded = MediaAutomationSettings.Load(profile);
    Check(config == loaded && !loaded.Enabled && !loaded.ToString().Contains("fixture-"), "Protected connections round trip with automation off");
    var nordicIdentity = DigitalAssetLookup.IdentifyFolder(nordic.ToLowerInvariant() + ".mkv");
    var confirmed = await DigitalAssetLookup.SuggestFolder(nordicIdentity, loaded, default);
    var scanned = await DigitalAssetLookup.Search(nordic + ".mkv", "output.mp4", loaded, default);
    Check(confirmed.Name == "Little Fockers (2010)" &&
        scanned.Single() is { Provider: "Radarr", InLibrary: true, Filename: "Little Fockers (2010).mp4" },
        "Radarr folder suggestion and Scan Digital Asset agree on the Nordic release");
    Task<string> FirstGenre(string title) => MovieRouting.FirstGenre(title, loaded, default);
    async Task ExpectReview(string title)
    {
        try { await FirstGenre(title); }
        catch (InvalidOperationException) { Console.WriteLine("PASS manual review for " + title); return; }
        throw new Exception("Unexpected automatic match: " + title);
    }
    await ExpectReview("Fixture");
    Check(lookups == 0, "No yearless online guess");
    var first = await FirstGenre("Fixture (2024)");
    Check(first == "Science Fiction" && MovieRouting.MatchGenre(first, ["Action", "Scfi"]) == "Scfi",
        "Exact release and first metadata genre map to server spelling");
    Check(await FirstGenre("Mr. Nobody (2009)") == "Drama", "Punctuation preserved in online title and year query");
    Check(await FirstGenre("Needs Details (2024)") == "Drama", "Missing genres fetched by TMDB ID");
    await ExpectReview("Unknown (2024)");
    await ExpectReview("Ambiguous (2024)");
    await ExpectReview("Wrong Details (2024)");
    await ExpectReview("Empty Genre (2024)");
    var unavailable = await FirstGenre("Unknown First (2024)");
    Check(unavailable == "Music", "First genre retained when later genre has an available folder");
    void ExpectUnmapped(string genre, string[] folders)
    {
        try { MovieRouting.MatchGenre(genre, folders); }
        catch (InvalidOperationException) { Console.WriteLine("PASS no guessed destination for " + genre); return; }
        throw new Exception("Unexpected genre chosen for " + genre);
    }
    ExpectUnmapped(unavailable, ["Drama", "Action"]);
    ExpectUnmapped("Science Fiction", ["Scfi", "Sci-Fi"]);
    ExpectUnmapped("Animation", ["Anime"]);

    var jellyfin = new JellyfinSettings { Host = "127.0.0.1", Password = "fixture-password", ApiKey = "fixture-jellyfin", Movies = "/movies", Shows = "/shows", MoviesByGenre = true };
    using (var transfers = new JellyfinTransfers(root.FullName)) transfers.Save(jellyfin);
    using (var reopened = new JellyfinTransfers(root.FullName))
        Check(reopened.Settings == jellyfin && !reopened.Settings.Automatic, "Protected Jellyfin credentials and paths round trip with uploads off");
    using (var flat = new JellyfinTransfers(root.FullName)) flat.Save(jellyfin with { MoviesByGenre = false });
    using (var reopened = new JellyfinTransfers(root.FullName))
        Check(reopened.Settings == (jellyfin with { MoviesByGenre = false }), "Flat movie layout opt-out persisted");
    Check(root.GetFiles("*.dat").All(file => !File.ReadAllText(file.FullName).Contains("fixture-")), "Secrets absent from plaintext");
    var sftpPath = Path.Combine(root.FullName, "jellyfin-sftp.dat");
    File.WriteAllText(sftpPath, "damaged");
    using (var damaged = new JellyfinTransfers(root.FullName))
    {
        try { damaged.Save(jellyfin); }
        catch (InvalidOperationException) when (damaged.ProfileUnreadable) { }
        Check(damaged.ProfileUnreadable && File.ReadAllText(sftpPath) == "damaged", "Unreadable profile preserved");
    }

    using var torrent = new MediaServerClient(url, loaded.TorrentSecret, true);
    using var radarr = new MediaServerClient(url, loaded.RadarrKey);
    Task<IReadOnlyList<MediaDownload>> Discover() =>
        MediaDiscovery.Discover(loaded, torrent, radarr, null, [], ".mp4", CancellationToken.None);
    var source = Path.Combine(loaded.DownloadsFolder, name);
    File.WriteAllBytes(source, [1, 2, 3, 4]);
    torrentProgress = 0.9999;
    Check((await Discover()).Count == 0 && fileLists == 0, "Incomplete torrent ignored even with full-size preallocated file");
    torrentProgress = 1;
    tag = "unrelated";
    Check((await Discover()).Count == 0 && fileLists == 0, "Untagged torrent ignored");
    tag = loaded.MovieTag;
    fileProgress = 0.9999;
    Check((await Discover()).Single().Stage == "Needs review", "Incomplete file held despite complete torrent");
    fileProgress = 1;
    priority = 0;
    Check(!(await Discover()).Any(item => item.Stage == "Ready"), "Deselected file ignored");
    priority = 1;
    size = 5;
    Check((await Discover()).Single().Stage == "Needs review" && parses == 0, "Size mismatch held before library lookup");
    size = 4;
    var ready = (await Discover()).Single();
    Check(ready.Stage == "Ready" && ready.Source == source && ready.DownloadedAt?.ToUnixTimeSeconds() == 1700000000 &&
        ready.Output == Path.Combine(loaded.MovieFolder, "Fixture", "Fixture (2024).mp4"), "Complete tagged download matched and mapped");
    var start = DateTimeOffset.FromUnixTimeSeconds(1699999998);
    var now = start.AddMinutes(1);
    var watch = (loaded with { Enabled = true }).ApplyWatch(loaded, start);
    var auto = (watch with { AutoEncodeNew = true }).ApplyWatch(watch, start);
    var reenabled = auto.ApplyWatch(auto with { Enabled = false }, now);
    Check(!ready.CanAutoEncode(watch, now) && !ready.CanAutoEncode(auto with { WatchSince = null }, now),
        "Watch-only and legacy profiles cannot start encodes");
    Check(ready.CanAutoEncode(auto, now) && !ready.CanAutoEncode(reenabled, now) &&
        !ready.CanAutoEncode(auto.ApplyWatch(watch, now), now), "Only new additions qualify after enabling or re-enabling");
    Check(!auto.IsNew(start, start.AddSeconds(1), now) && !auto.IsNew(null, now, now) &&
        !auto.IsNew(now, null, now) && !auto.IsNew(now, now.AddMinutes(1), now) &&
        !auto.IsNew(now, start.AddSeconds(1), now), "Same-second, missing, future and reversed timestamps held");
    auto.Save(profile);
    Check(MediaAutomationSettings.Load(profile).WatchSince == start && auto.ApplyWatch(auto, now).WatchSince == start,
        "Watch cutoff survives restart and unrelated saves");
    int before = fileLists;
    var backlog = await MediaDiscovery.Discover(reenabled, torrent, radarr, null, [], ".mp4", default, newOnly: true);
    Check(backlog.Count == 0 && fileLists == before, "Timer skips backlog before fetching files");
    var current = await MediaDiscovery.Discover(auto, torrent, radarr, null, [], ".mp4", default, newOnly: true);
    Check(current.Single().CanAutoEncode(auto, now), "New complete tagged torrent reaches the automatic selection gate");
    var other = new MediaDownload { Key = "other", Stage = "Ready", AddedAt = ready.AddedAt, DownloadedAt = ready.DownloadedAt };
    var keys = new HashSet<string> { ready.Key, other.Key };
    Check(MediaInventory.SelectForQueue([other, ready], keys, auto, false, null, now).Length == 0,
        "Refresh cannot start jobs even with automatic encoding enabled");
    Check(MediaInventory.SelectForQueue([other, ready], keys, loaded, false, ready, now).Single() == ready,
        "Manual selection starts only one eligible item with watching off");
    Check(MediaInventory.SelectForQueue([other, ready], keys, reenabled, true, null, now).Length == 0 &&
        MediaInventory.SelectForQueue([other, ready], keys, watch, true, null, now).Length == 0,
        "Neither reactivation nor watching can drain the queue");
    keys.Remove(ready.Key);
    Check(MediaInventory.SelectForQueue([other, ready], keys, auto, false, ready, now).Length == 0 &&
        MediaInventory.SelectForQueue([other, ready], keys, auto, true, null, now).Single() == other,
        "A stale selection never substitutes another job");
    var local = root.CreateSubdirectory("encoded");
    var saved = Path.Combine(local.CreateSubdirectory("Fixture (2024)").FullName, "Fixture (2024).mp4");
    File.WriteAllBytes(saved, [5, 6, 7]);
    await MediaInventory.Review([ready], auto with { ExistingEncodes = local.FullName }, new(), default);
    Check(!ready.CanEncode && ready.DisplayStage == "Awaiting move" && ready.DisplayOutput == saved,
        "Existing local encode is held for transfer review");
    await MediaInventory.Review([ready, current.Single()], auto, new() { ApiUrl = url, ApiKey = "fixture" }, default);
    Check(!ready.CanAutoEncode(auto, now) && ready.JellyfinPath == "/Movies/Fixture.mp4" &&
        ready.DisplayStage == "In Jellyfin" && jellyQueries == 1, "Jellyfin matches suppressed and lookup cached per refresh");
    Check(File.ReadAllBytes(source).SequenceEqual(new byte[] { 1, 2, 3, 4 }) && !File.Exists(ready.Output), "Discovery left source and destination untouched");
}
finally
{
    root.Delete(recursive: true);
}
