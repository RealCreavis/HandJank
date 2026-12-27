using HandBrakeWPF.Services;
using System.Security.Cryptography;
var root = Path.GetFullPath(args[0]);
var remote = Path.Combine(root, "remote");
string Read(string f) => File.ReadAllText(Path.Combine(root, f)).Trim();
var cfg = new JellyfinSettings { Host = "127.0.0.1", Port = int.Parse(Read("port")), User = "sample", Password = Read("password"), Fingerprint = Read("fingerprint"), Movies = "/Movies", MoviesByGenre = false, Shows = "/Shows", ApiUrl = "http://127.0.0.1:" + Read("apiport") + "/test", ApiKey = "fixture-token" };
var source = Path.Combine(root, "input", "The.Institute.S02E06.mkv");
var seconds = TimeSpan.FromSeconds(45);
void Assert(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }
var show = new JellyfinTarget("The Institute", "S02E06");
var film = new JellyfinTarget("Existing Film (2024)", "");
{
    var meta = await VideoDetails.Probe(source, default);
    Assert(meta.Height == 720 && meta.Description(meta.Length).Contains("⚠") && meta.Matches(TimeSpan.FromSeconds(18)), "actual 720p video with correct runtime and warning");
    Assert(!meta.Matches(TimeSpan.FromSeconds(60)), "duration mismatch");
    Assert(new VideoDetails(1920, 1080, seconds).Description(seconds).Contains("✓ 1080"), "1080p");
    Assert(show.SuggestPath(cfg, source) == "/Shows/The Institute/Season 2/S02E06.mkv", "episode");
    Assert(film.SuggestPath(cfg, source) == "/Movies/Existing Film (2024)/Existing Film (2024).mkv", "movie");
    foreach (var input in new[] { new JellyfinTarget("../x", "S02E06"), new JellyfinTarget("Movie", ""), new JellyfinTarget("Series", "E2"), new JellyfinTarget("Series", "S02E00") }) { try { input.Validate(); throw new Exception("validation"); } catch (InvalidOperationException) { } }
    Console.WriteLine("PASS invalid titles");
}
{
    var a = await JellyfinReview.Check(cfg, show, seconds, default);
    Assert(!a.Conflict && a.Detail.Contains("/srv/Shows/The Institute"), "new episode existing show");
    var b = await JellyfinReview.Check(cfg, show with { Title = "Existing Show" }, seconds, default);
    Assert(b.Conflict && b.Detail.Contains("/srv/Shows/Existing Show/Season 2/S02E05E06.mkv") && b.Detail.Contains("⚠ Below 1080") && b.Detail.Contains("Runtime matches"), "multi-episode duplicate and 720p");
    var c = await JellyfinReview.Check(cfg, film, seconds, default);
    Assert(c.Conflict && c.Detail.Contains("/srv/Movies/Existing Film/file.mkv") && c.Detail.Contains("1920 × 1080") && c.Detail.Contains("Runtime differs"), "existing 1080p movie path and mismatched duration");
    Assert((await JellyfinReview.Check(cfg, show with { Title = "Ambiguous" }, seconds, default)).Conflict, "ambiguous show");
    try { await JellyfinReview.Check(cfg with { ApiKey = "wrong" }, show, seconds, default); throw new Exception("wrong key accepted"); } catch (HttpRequestException ex) when ((int?)ex.StatusCode == 401) { Console.WriteLine("PASS wrong API key"); }
}
{
    var id = DateTime.UtcNow.Ticks;
    var path = Path.Combine(root, $"test-{id}.mkv");
    var orig = SHA256.HashData(File.ReadAllBytes(source));
    File.Copy(source, path);
    JellyfinPlan Run(JellyfinTarget target, JellyfinPlan plan = null) => JellyfinSftp.Run(cfg, path, plan != null, plan, _ => { }, default, target);
    var target = new JellyfinTarget($"New Film {id} (2021)", "");
    var first = Run(target);
    Assert(File.Exists(path) && !Directory.Exists(Path.GetDirectoryName(remote + first.Destination)), "preview makes no writes");
    Run(target, first);
    Assert(!File.Exists(path) && File.Exists(source) && SHA256.HashData(File.ReadAllBytes(remote + first.Destination)).SequenceEqual(orig), "verified local-only removal, server copy intact");
    File.Copy(source, path);
    try { Run(target); throw new Exception("duplicate"); } catch (InvalidOperationException) { }
    Assert(File.Exists(path) && SHA256.HashData(File.ReadAllBytes(remote + first.Destination)).SequenceEqual(orig), "duplicate preserved");
    var race = target with { Title = $"Race Movie {id} (2020)" };
    var racePlan = Run(race);
    try { Run(race, racePlan); throw new Exception("race"); } catch (Renci.SshNet.Common.SshException) { }
    Assert(File.Exists(path) && File.ReadAllText(remote + racePlan.Destination) == "other", "late conflict preserved both");
    var corrupt = target with { Title = $"Corrupt Movie {id} (2020)" };
    var bad = Run(corrupt);
    try { Run(corrupt, bad); throw new Exception("corrupt"); } catch (IOException) { }
    Assert(File.Exists(path) && !File.Exists(remote + bad.Destination), "readback mismatch prevented publish and local removal");
    var next = show with { Title = $"New Show {id}" };
    var snapshot = Run(next);
    File.AppendAllText(path, "changed");
    try { Run(next, snapshot); throw new Exception("changed"); } catch (InvalidOperationException) { }
    Assert(File.Exists(path) && !File.Exists(remote + snapshot.Destination), "changed file blocked");
    Assert(SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(orig), "original source unchanged");
}

{
    // The genre picker must only offer existing, unlinked folders. Keep flat-library coverage above.
    var config = cfg with { Movies = "/GenreMovies", MoviesByGenre = true };
    var genres = Path.Combine(remote, "GenreMovies");
    foreach (string sub in new[] { "Action", "Drama", "Scfi", ".hidden" })
        Directory.CreateDirectory(Path.Combine(genres, sub));
    Assert(JellyfinSftp.ListMovieGenres(config, default).SequenceEqual(new[] { "Action", "Drama", "Scfi" }),
        "server genre names and spelling");
    var unique = DateTime.UtcNow.Ticks;
    var movie = new JellyfinTarget($"Sample {unique} (2026)", "", "Scfi");
    var input = Path.Combine(root, movie.Title + ".mkv");
    File.Copy(source, input);
    var expected = $"/GenreMovies/Scfi/Sample {unique}/Sample {unique}.mkv";
    Assert(movie.SuggestPath(config, input) == expected, "yearless movie folder and filename");
    Assert(show.SuggestPath(config, input) == "/Shows/The Institute/Season 2/S02E06.mkv", "genre mode leaves TV unchanged");
    var alias = movie with { Genre = "Action", MovieName = "Marvel - Endgames" };
    Assert(alias.SuggestPath(config, "input.mp4") == "/GenreMovies/Action/Marvel - Endgames/Marvel - Endgames.mp4",
        "movie alias independent of metadata identity");
    var aliasedConflict = await JellyfinReview.Check(config, film with { MovieName = "Other Name", Genre = "Drama" }, seconds, default);
    Assert(aliasedConflict.Conflict, "alias does not bypass the Jellyfin identity check");
    JellyfinPlan Transfer(JellyfinTarget item, JellyfinPlan plan = null) =>
        JellyfinSftp.Run(config, input, plan != null, plan, _ => { }, default, item);
    void Blocked(JellyfinTarget item, string reason, JellyfinPlan plan = null)
    {
        try { Transfer(item, plan); throw new Exception("Unsafe genre accepted: " + reason); }
        catch (InvalidOperationException) { Assert(File.Exists(input), reason); }
    }
    foreach (string invalid in new[] { null, "", "../Drama", ".hidden", "Missing", "scfi" })
        Blocked(movie with { Genre = invalid }, "reject missing, invalid or mismatched genre: " + invalid);
    foreach (string invalid in new[] { "../x", "CON", ".hidden" })
        Blocked(movie with { MovieName = invalid }, "unsafe display title: " + invalid);
    Blocked(movie with { Title = "CON (2026)" }, "invalid title after removing year");
    var preview = Transfer(movie);
    Assert(preview.Destination == expected && !Directory.Exists(Path.GetDirectoryName(remote + expected)), "genre preview read-only");
    Blocked(movie with { Genre = "Action" }, "genre changed since preview", preview);
    var elsewhere = Path.Combine(genres, "Drama", movie.Title);
    Directory.CreateDirectory(elsewhere);
    Blocked(movie, "cross-genre conflict during acceptance", preview);
    Blocked(alias, "alias cannot hide cross-genre conflict");
    var oldLayout = movie with { Title = $"Legacy {unique} (2000)" };
    Directory.CreateDirectory(Path.Combine(genres, oldLayout.Title));
    Blocked(oldLayout, "existing flat title preserved");
    Assert(!Directory.Exists(Path.GetDirectoryName(remote + expected)), "conflict creates no title directory");
    var clean = movie with { Title = $"Second {unique} (2026)", MovieName = $"My Movie {unique}", Genre = "Action" };
    var publish = Transfer(clean);
    Assert(publish.Destination == $"/GenreMovies/Action/My Movie {unique}/My Movie {unique}.mkv", "alias used in real SFTP plan");
    Transfer(clean, publish);
    Assert(!File.Exists(input) && File.Exists(remote + publish.Destination) && File.Exists(source),
        "new genre movie verified and only local encode removed");
    File.Copy(source, input);
    Blocked(clean, "same-genre conflict");
    Blocked(clean with { Genre = "Drama", Title = $"Another {unique} (2022)" }, "alias already exists in another genre");
    var manualFile = Path.Combine(root, $"Copy {unique} (2026).mkv");
    File.Copy(source, manualFile);
    var manual = JellyfinSftp.Run(config, manualFile, false, null, _ => { }, default, movieGenre: "Drama");
    JellyfinSftp.Run(config, manualFile, true, manual, _ => { }, default, movieGenre: "Drama");
    Assert(manual.Destination == $"/GenreMovies/Drama/Copy {unique}/Copy {unique}.mkv" && File.Exists(remote + manual.Destination) &&
        File.Exists(manualFile), "manual genre copy keeps local encode");

    // Exercise automatic routing from the first Radarr genre, independently of local folder names.
    string autoRoot = Path.Combine(root, $"auto-{unique}");
    string automaticSource = Directory.CreateDirectory(Path.Combine(autoRoot, "Movies", "Action")).FullName;
    string library = $"/AutoMovies-{unique}";
    foreach (string genre in new[] { "Adventure", "Scfi", "Action" })
        Directory.CreateDirectory(Path.Combine(remote + library, genre));
    var automatic = config with { Automatic = true, LocalRoot = autoRoot, Movies = library };
    var metadata = new MediaAutomationSettings { RadarrUrl = "http://127.0.0.1:" + Read("apiport"), RadarrKey = "fixture-radarr" };
    using var transfers = new JellyfinTransfers(autoRoot);
    var avengers = Path.Combine(automaticSource, "Avengers Endgame (2019).mkv");
    File.Copy(source, avengers);
    var autoPlan = await transfers.Run(automatic, avengers, true, media: metadata);
    Assert(autoPlan?.Destination == library + "/Adventure/Avengers Endgame/Avengers Endgame.mkv" &&
        File.Exists(remote + autoPlan.Destination) && File.Exists(avengers),
        "automatic copy chooses Adventure ahead of Science Fiction and Action and keeps the local encode");
    var missing = Path.Combine(automaticSource, "No Folder (2025).mkv");
    File.Copy(source, missing);
    var skipped = await transfers.Run(automatic, missing, true, media: metadata);
    Assert(skipped == null && File.Exists(missing) && !Directory.EnumerateFileSystemEntries(remote + library + "/Action").Any(),
        "unmapped first genre blocks automatic upload instead of using a second genre or the local folder");
}
