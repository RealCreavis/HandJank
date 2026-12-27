namespace HandBrakeWPF.Services
{
    using System;
    using System.IO;
    using System.Security.Cryptography;
    using System.Text.Json;

    internal sealed record MediaAutomationSettings
    {
        // Never include passwords or API keys in diagnostics.
        public override string ToString() => nameof(MediaAutomationSettings);

        public bool Enabled { get; set; }
        public bool AutoEncodeNew { get; set; }
        public DateTimeOffset? WatchSince { get; set; }
        public string ExistingEncodes { get; set; } = "";

        public MediaAutomationSettings ApplyWatch(MediaAutomationSettings previous, DateTimeOffset now)
        {
            bool reset = !previous.Enabled || previous.WatchSince == null ||
                this.AutoEncodeNew != previous.AutoEncodeNew || this.TorrentUrl != previous.TorrentUrl ||
                this.TorrentUser != previous.TorrentUser || this.MovieTag != previous.MovieTag || this.SeriesTag != previous.SeriesTag;
            return this with { WatchSince = !this.Enabled ? null : reset ? now : previous.WatchSince };
        }

        public bool IsNew(DateTimeOffset? added, DateTimeOffset? completed, DateTimeOffset now) =>
            this.Enabled && this.WatchSince is { } start && added > start && completed >= added && completed <= now;

        public string TorrentUrl { get; set; } = "http://localhost:8080";
        public string TorrentUser { get; set; } = "";
        public string TorrentSecret { get; set; } = "";
        public string MovieTag { get; set; } = "handjank-movie";
        public string SeriesTag { get; set; } = "handjank-series";
        public string TorrentRoot { get; set; } = "";
        public string DownloadsFolder { get; set; } = "";
        public string RadarrUrl { get; set; } = "http://localhost:7878";
        public string RadarrKey { get; set; } = "";
        public string RadarrRoot { get; set; } = "";
        public string MovieFolder { get; set; } = "";
        public string SonarrUrl { get; set; } = "http://localhost:8989";
        public string SonarrKey { get; set; } = "";
        public string SonarrRoot { get; set; } = "";
        public string ShowsFolder { get; set; } = "";

        public static MediaAutomationSettings Load(string path) => File.Exists(path)
            ? JsonSerializer.Deserialize<MediaAutomationSettings>(ProtectedData.Unprotect(
                File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser)) ?? throw new JsonException()
            : new MediaAutomationSettings();

        public void Save(string path) => WriteAtomically(path, ProtectedData.Protect(
            JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.CurrentUser));

        internal static void WriteAtomically(string path, byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, true);
        }
    }
}
