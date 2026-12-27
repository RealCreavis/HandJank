namespace HandBrakeWPF.Views
{
    using System;
    using System.ComponentModel;
    using System.Globalization;
    using System.IO;

    using HandBrakeWPF.Helpers;
    using HandBrakeWPF.Services;
    using HandBrakeWPF.Services.Scan.Model;

    internal sealed class OutputNameRow : INotifyPropertyChanged
    {
        private const string Movie = "Movie";
        private const string Episode = "Episode";
        private const string Unknown = "Choose type";
        private string kind;
        private string name;
        private string movieStatus;
        private string preview;

        public OutputNameRow(Title title, bool shared)
        {
            this.Title = title;
            var (id, series) = EpisodeOutputNaming.ParseSource(title.DisplaySourceName);
            if (shared)
            {
                this.kind = Episode;
                this.name = "E" + title.TitleNumber.ToString("D2", CultureInfo.InvariantCulture);
                return;
            }

            this.Identity = DigitalAssetLookup.IdentifyFolder(title.SourcePath ?? title.DisplaySourceName);
            if (id != null || series != null || this.Identity?.IsSeries == true)
            {
                this.kind = Episode;
                this.name = id;
            }
            else if (this.Identity != null)
            {
                this.kind = Movie;
                this.name = this.Identity.FolderName;
            }
            else
            {
                this.kind = Unknown;
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public Title Title { get; }
        public DigitalAssetLookup.FolderIdentity Identity { get; }
        public override string ToString() => this.Source;
        public string Source => $"{Path.GetFileName(this.Title.SourcePath) ?? this.Title.DisplaySourceName}  (title {this.Title.TitleNumber})";
        public string[] Kinds { get; } = new[] { Unknown, Movie, Episode };
        public bool IsMovie => this.kind == Movie;
        public bool IsEpisode => this.kind == Episode;
        public bool Edited { get; private set; }
        public string NameLabel => this.IsMovie ? "Movie title (year)" : this.IsEpisode ? "Episode ID" : "Output name";
        public string PreviewLabel { get; init; }
        public string Status => this.IsMovie
            ? this.movieStatus ?? (this.Identity is { IsSeries: false } ? "Suggested from the filename." : "Enter the title and year, for example Arrival (2016).")
            : this.IsEpisode ? "Use an ID such as S04E06 or E06." : "No confident match. Choose Movie or Episode, or keep the original name.";

        public string Kind
        {
            get => this.kind;
            set
            {
                if (value == null || value == this.kind)
                {
                    return;
                }

                this.kind = value;
                if (!this.Edited)
                {
                    this.name = this.IsMovie && this.Identity is { IsSeries: false } ? this.Identity.FolderName :
                        this.IsEpisode ? EpisodeOutputNaming.ParseSource(this.Title.DisplaySourceName).Id : null;
                }
                this.Edited = true;
                this.Changed(nameof(this.Kind));
                this.Changed(nameof(this.Name));
                this.Changed(nameof(this.NameLabel));
                this.Changed(nameof(this.Status));
            }
        }

        public string Name
        {
            get => this.name;
            set
            {
                if (value != this.name)
                {
                    this.name = value;
                    this.Edited = true;
                    this.Changed(nameof(this.Name));
                }
            }
        }

        public string Preview
        {
            get => this.preview;
            set
            {
                if (this.preview != value)
                {
                    this.preview = value;
                    this.Changed(nameof(this.Preview));
                }
            }
        }

        public void SetMovieSuggestion(string status, string suggestedName = null)
        {
            this.movieStatus = status;
            if (!this.Edited && this.IsMovie && suggestedName != null)
            {
                this.name = suggestedName;
                this.Changed(nameof(this.Name));
            }
            this.Changed(nameof(this.Status));
        }

        public string ValidatedName(string extension)
        {
            string value = this.name?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }
            if (this.IsMovie)
            {
                if (extension.Length > 0 && value.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    value = value[..^extension.Length].TrimEnd();
                }

                if (!EpisodeOutputNaming.IsFolderName(value) || value.StartsWith('.') ||
                    !EpisodeOutputNaming.IsFolderName(value + extension))
                {
                    throw new ArgumentException("Enter a valid Windows movie name without a path.");
                }
                return value;
            }
            if (!this.IsEpisode)
            {
                throw new ArgumentException("Choose Movie or Episode before renaming this item.");
            }

            return EpisodeOutputNaming.NormalizeId(value) ??
                throw new ArgumentException($"Invalid episode ID “{value}”. Use E06 or S04E06.");
        }

        private void Changed(string property) => this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
