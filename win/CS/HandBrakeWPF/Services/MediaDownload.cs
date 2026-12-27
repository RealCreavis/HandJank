namespace HandBrakeWPF.Services
{
    using System;
    using System.IO;
    using System.Text.Json.Serialization;

    internal sealed class MediaDownload
    {
        public string Key { get; set; }
        public string TorrentServer { get; set; }
        public string TorrentHash { get; set; }
        public string TorrentName { get; set; }
        public bool TorrentLevel { get; set; }
        public string Source { get; set; }
        public string ServerSource { get; set; }
        public DateTimeOffset? AddedAt { get; set; }
        public string ExistingFile { get; set; }
        public string JellyfinPath { get; set; }

        [JsonIgnore]
        public string DisplayOutput => this.ExistingFile ?? this.Output;

        [JsonIgnore]
        public string DisplayTitle => string.IsNullOrWhiteSpace(this.Output)
            ? Path.GetFileName(this.Source ?? this.ServerSource) ?? this.TorrentName
            : this.Sonarr ? $"{Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(this.Output)))}  {Path.GetFileNameWithoutExtension(this.Output)}"
                          : Path.GetFileNameWithoutExtension(this.Output);

        [JsonIgnore]
        public bool AwaitingMove => this.JellyfinPath == null && (this.ExistingFile != null || this.Stage == "Encoded");

        [JsonIgnore]
        public string DisplayStage => this.JellyfinPath != null ? "In Jellyfin" :
            this.AwaitingMove ? "Awaiting move" :
            this.Stage == "Ready" ? "Needs encode" : this.Stage;

        [JsonIgnore]
        public bool CanEncode => this.Stage == "Ready" && this.JellyfinPath == null && this.ExistingFile == null;

        public bool CanAutoEncode(MediaAutomationSettings settings, DateTimeOffset now) =>
            this.CanEncode && settings.AutoEncodeNew && settings.IsNew(this.AddedAt, this.DownloadedAt, now);

        public DateTimeOffset? DownloadedAt { get; set; }
        public string Stage { get; set; }
        public string Message { get; set; }
        public string Output { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        public string LibraryStatus { get; set; }
        public string TemporaryOutput { get; set; }
        public bool Sonarr { get; set; }
        public int LibraryId { get; set; }
        public int[] EpisodeIds { get; set; } = Array.Empty<int>();
        public string LibraryUrl { get; set; }
        public bool OverdueNotified { get; set; }
        public bool CleanupNotified { get; set; }
        public bool RescanRequested { get; set; }
    }
}
