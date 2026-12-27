namespace HandBrakeWPF.Views
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Windows;
    using System.Windows.Controls;

    using HandBrakeWPF.Services;

    public partial class MovieGenrePicker : UserControl
    {
        private JellyfinSettings settings;
        private MediaAutomationSettings connections;
        private string title;
        private string source;
        private CancellationTokenSource pending;

        public MovieGenrePicker()
        {
            this.InitializeComponent();
        }

        internal event EventHandler Changed;

        internal string Genre => this.Visibility == Visibility.Visible ? this.Genres.SelectedItem as string : null;

        internal void Configure(JellyfinSettings current, MediaAutomationSettings media, string movieTitle, string file)
        {
            bool visible = current.MoviesByGenre && movieTitle != null;
            this.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (this.settings == current && this.connections == media && this.title == movieTitle && this.source == file)
            {
                return;
            }

            this.CancelLookup();
            this.settings = current;
            this.connections = media;
            this.title = movieTitle;
            this.source = file;
            this.Genres.ItemsSource = null;
            this.Genres.IsEnabled = false;
            this.Load.IsEnabled = true;
            this.Hint.Text = "HandJank will match the first Radarr genre to an existing server folder.";
        }

        internal void CancelLookup()
        {
            this.pending?.Cancel();
            this.pending = null;
        }

        internal async Task<bool> EnsureGenre()
        {
            if (this.Visibility != Visibility.Visible)
            {
                return true;
            }

            if (this.Genre == null && this.Genres.Items.Count == 0 && this.pending == null)
            {
                await this.RefreshGenres();
            }

            return this.Genre != null;
        }

        private async void LoadClick(object sender, RoutedEventArgs e) => await this.RefreshGenres();

        private async Task RefreshGenres()
        {
            this.CancelLookup();
            using var lookup = new CancellationTokenSource();
            this.pending = lookup;
            var current = this.settings;
            this.Genres.ItemsSource = null;
            this.Genres.IsEnabled = this.Load.IsEnabled = false;
            this.Hint.Text = "Reading movie folders…";
            try
            {
                var folders = await Task.Run(() => JellyfinSftp.ListMovieGenres(current, lookup.Token), lookup.Token);
                if (lookup.IsCancellationRequested)
                {
                    return;
                }

                if (folders.Length == 0)
                {
                    this.Hint.Text = "No genre folders found. Check Jellyfin preferences.";
                    return;
                }

                // Keep all existing folders available for a manual choice if the metadata is ambiguous.
                this.Genres.ItemsSource = folders;
                this.Hint.Text = "Looking up the first genre in Radarr…";
                string first = await MovieRouting.FirstGenre(this.title, this.connections, lookup.Token);
                if (!lookup.IsCancellationRequested)
                {
                    this.Genres.SelectedItem = MovieRouting.MatchGenre(first, folders);
                    this.Hint.Text = $"First genre from Radarr: {first}. You can choose a different server folder.";
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!lookup.IsCancellationRequested)
                {
                    this.Hint.Text = ex is InvalidOperationException ? ex.Message :
                        this.Genres.Items.Count > 0 ? "Radarr lookup failed. Select a genre manually." :
                        "Could not read movie folders. Check the SFTP connection.";
                }
            }
            finally
            {
                if (this.pending == lookup)
                {
                    this.pending = null;
                    this.Genres.IsEnabled = this.Genres.Items.Count > 0;
                    this.Load.IsEnabled = true;
                }
            }
        }

        private void OnSelected(object sender, SelectionChangedEventArgs e) => this.Changed?.Invoke(this, EventArgs.Empty);
    }
}
