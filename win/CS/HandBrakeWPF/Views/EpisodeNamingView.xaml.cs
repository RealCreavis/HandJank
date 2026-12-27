namespace HandBrakeWPF.Views
{
    using System;
    using System.Collections.Generic;
    using System.ComponentModel;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Windows;
    using System.Windows.Controls;

    using HandBrakeWPF.Helpers;
    using HandBrakeWPF.Services;
    using HandBrakeWPF.Services.Scan.Model;

    public partial class EpisodeNamingView : Window
    {
        private readonly List<OutputNameRow> rows;
        private readonly DigitalAssetLookup.FolderIdentity series;
        private readonly MediaAutomationSettings settings;
        private readonly string extension;
        private readonly string singleDestination;
        private readonly bool replaceFolder;
        private readonly Dictionary<Title, OutputChoice> choices = new();
        private CancellationTokenSource folderLookup;
        private string libraryName;
        private bool folderWasEdited;

        internal EpisodeNamingView(IReadOnlyList<Title> titles, IEnumerable<Title> scannedTitles,
            MediaAutomationSettings settings, string destination, bool exactDestination, bool replaceFolder)
        {
            this.InitializeComponent();
            this.settings = settings;
            this.extension = Path.GetExtension(destination) ?? string.Empty;
            this.singleDestination = exactDestination ? destination : null;
            this.replaceFolder = replaceFolder;
            this.Episodes.MaxHeight = Math.Max(170, Math.Min(510, SystemParameters.WorkArea.Height - 345));
            this.Heading.Text = titles.Count == 1 ? "Choose output name" : $"Choose output names for {titles.Count} titles";
            this.Hint.Text = "Only the encoded output changes. Leave a name blank to keep its current filename.";

            var sharedSources = scannedTitles.GroupBy(title => title.SourcePath, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            this.rows = titles.Select(title => new OutputNameRow(title, sharedSources.Contains(title.SourcePath))
            {
                PreviewLabel = string.IsNullOrWhiteSpace(this.singleDestination) ? "Output name" : "Save as"
            }).ToList();

            this.series = DigitalAssetLookup.IdentifyFolder(this.rows.Where(row => row.IsEpisode)
                .Select(row => row.Title.DisplaySourceName ?? row.Title.SourcePath));
            this.SeriesName.Text = this.series is { IsSeries: true } ? this.series.FolderName : string.Empty;
            this.folderWasEdited = false;
            foreach (var row in this.rows)
            {
                row.PropertyChanged += this.RowChanged;
            }
            this.Episodes.ItemsSource = this.rows;
            this.UpdateLayoutOptions();
        }

        internal bool RenameRequested { get; private set; }

        private sealed record OutputChoice(bool Movie, string Name, string Series, bool MovieFolder)
        {
            public string Build(string destination, bool replace) => this.Movie
                ? this.Name == null ? destination : EpisodeOutputNaming.MovieDestination(destination, this.Name, this.MovieFolder, replace)
                : EpisodeOutputNaming.MakeDestination(destination, this.Name, this.Series, replace);

            public string RelativeName(string extension)
            {
                if (this.Name == null)
                {
                    return string.IsNullOrEmpty(this.Series) ? "Keep original filename" : Path.Combine(this.Series, "Original filename");
                }

                string filename = this.Name + extension;
                if (this.Movie)
                {
                    return this.MovieFolder ? Path.Combine(this.Name, filename) : filename;
                }
                if (string.IsNullOrEmpty(this.Series))
                {
                    return filename;
                }
                return Path.Combine(EpisodeOutputNaming.SeasonDirectory(this.Series, this.Name, false), filename);
            }
        }

        internal string Destination(Title title, string destination, bool replace) =>
            this.choices[title].Build(destination, replace);

        private OutputChoice ReadChoice(OutputNameRow row)
        {
            string folder = row.IsEpisode ? this.SeriesName.Text.Trim() : string.Empty;
            if (folder.Length > 0 && !EpisodeOutputNaming.IsFolderName(folder))
            {
                throw new ArgumentException("Enter a valid series folder name.");
            }
            return new OutputChoice(row.IsMovie, row.ValidatedName(this.extension), folder, this.MovieFolders.IsChecked == true);
        }

        private void UpdatePreview(OutputNameRow row)
        {
            try
            {
                var choice = this.ReadChoice(row);
                row.Preview = string.IsNullOrWhiteSpace(this.singleDestination)
                    ? choice.RelativeName(this.extension)
                    : choice.Build(this.singleDestination, this.replaceFolder);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                row.Preview = ex.Message;
            }
        }

        private void UpdateLayoutOptions()
        {
            if (this.rows == null)
            {
                return;
            }

            this.Feedback.Visibility = Visibility.Collapsed;
            this.MovieFolders.Visibility = this.rows.Any(row => row.IsMovie) ? Visibility.Visible : Visibility.Collapsed;
            this.SeriesPanel.Visibility = this.rows.Any(row => row.IsEpisode) ? Visibility.Visible : Visibility.Collapsed;
            foreach (var row in this.rows)
            {
                this.UpdatePreview(row);
            }
        }

        private void RowChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(OutputNameRow.Kind))
            {
                this.UpdateLayoutOptions();
            }
            else if (e.PropertyName == nameof(OutputNameRow.Name))
            {
                this.Feedback.Visibility = Visibility.Collapsed;
                this.UpdatePreview((OutputNameRow)sender);
            }
        }

        private void LayoutChanged(object sender, RoutedEventArgs e) => this.UpdateLayoutOptions();

        private void FolderNameEdited(object sender, TextChangedEventArgs e)
        {
            this.folderWasEdited = true;
            this.UpdateLayoutOptions();
        }

        private void ApplyLibraryName(object sender, RoutedEventArgs e) => this.SeriesName.Text = this.libraryName;

        protected override void OnClosed(EventArgs e)
        {
            this.folderLookup?.Cancel();
            base.OnClosed(e);
        }

        private async void LoadFolderSuggestion(object sender, RoutedEventArgs e)
        {
            this.Loaded -= this.LoadFolderSuggestion;
            using var lookup = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            this.folderLookup = lookup;
            try
            {
                await Task.WhenAll(this.SuggestMovies(lookup.Token), this.SuggestSeries(lookup.Token));
            }
            finally
            {
                this.folderLookup = null;
            }
        }

        private static bool LookupFailed(Exception error) => error is HttpRequestException or OperationCanceledException
            or ArgumentException or JsonException or InvalidOperationException or IOException or FormatException;

        private async Task SuggestMovies(CancellationToken token)
        {
            var films = this.rows.Where(row => row.IsMovie && row.Identity?.IsConfigured(this.settings) == true).ToArray();
            if (films.Length == 0)
            {
                return;
            }

            foreach (var row in films)
            {
                row.SetMovieSuggestion("Checking Radarr…");
            }
            try
            {
                using var client = new MediaServerClient(this.settings.RadarrUrl, this.settings.RadarrKey);
                var library = await client.Titles(false, token);
                token.ThrowIfCancellationRequested();
                foreach (var row in films)
                {
                    var match = DigitalAssetLookup.SuggestFolder(row.Identity, library);
                    row.SetMovieSuggestion(match.Status, match.Name);
                }
            }
            catch (Exception ex) when (LookupFailed(ex))
            {
                if (this.IsVisible)
                {
                    foreach (var row in films)
                    {
                        row.SetMovieSuggestion("Radarr unavailable. Review the filename suggestion.");
                    }
                }
            }
        }

        private async Task SuggestSeries(CancellationToken token)
        {
            if (this.series is not { IsSeries: true } || !this.series.IsConfigured(this.settings))
            {
                return;
            }

            this.SeriesStatus.Visibility = Visibility.Visible;
            this.SeriesStatus.Text = "Checking Sonarr…";
            try
            {
                var match = await DigitalAssetLookup.SuggestFolder(this.series, this.settings, token);
                token.ThrowIfCancellationRequested();
                this.SeriesStatus.Text = match.Status;
                this.libraryName = match.Name;
                if (match.Name != null)
                {
                    if (!this.folderWasEdited)
                    {
                        this.SeriesName.Text = match.Name;
                    }
                    this.UseLibraryName.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex) when (LookupFailed(ex))
            {
                if (this.IsVisible)
                {
                    this.SeriesStatus.Text = "Sonarr unavailable. Review the series folder.";
                }
            }
        }

        private void KeepNames(object sender, RoutedEventArgs e) => this.DialogResult = true;

        private void RenameAndQueue(object sender, RoutedEventArgs e)
        {
            this.choices.Clear();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in this.rows)
            {
                try
                {
                    var choice = this.ReadChoice(row);
                    if (choice.Name != null && !used.Add(choice.RelativeName(this.extension)))
                    {
                        throw new ArgumentException($"Duplicate output “{choice.Name}”. Choose a different name.");
                    }
                    this.choices.Add(row.Title, choice);
                }
                catch (ArgumentException error)
                {
                    this.Episodes.ScrollIntoView(row);
                    this.ShowFeedback(error.Message);
                    return;
                }
            }

            if (this.choices.Values.All(choice => choice.Name == null && choice.Series.Length == 0))
            {
                this.ShowFeedback("Enter a name, episode ID or series folder, or choose Keep names.");
                return;
            }

            this.RenameRequested = true;
            this.DialogResult = true;
        }

        private void ShowFeedback(string text)
        {
            this.Feedback.Text = text;
            this.Feedback.Visibility = Visibility.Visible;
        }
    }
}
