namespace HandBrakeWPF.Views
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Windows;
    using System.Windows.Automation;
    using System.Windows.Automation.Peers;
    using System.Windows.Controls;
    using System.Windows.Media.Imaging;

    using HandBrakeWPF.Helpers;
    using HandBrakeWPF.Services;

    public partial class DigitalAssetView : Window
    {
        private readonly string proposedFilename;
        private readonly bool canRename;

        internal DigitalAssetView(
            string source, string proposedFilename, IReadOnlyList<DigitalAssetMatch> matches, string status, bool canRename)
        {
            this.InitializeComponent();

            this.proposedFilename = proposedFilename;
            this.canRename = canRename;
            this.SourceName.Text = source;
            this.SourceName.ToolTip = source;
            this.StatusText.Text = status;
            this.CurrentFilename.Text = $"Current output filename: {proposedFilename}";
            this.CurrentFilename.ToolTip = proposedFilename;
            this.OutputFilename.Text = proposedFilename;
            if (!canRename)
            {
                this.FilenamePanel.Visibility = Visibility.Collapsed;
                this.ConfirmButton.Visibility = Visibility.Collapsed;
                this.DismissButton.Content = "_Close";
                this.DismissButton.IsDefault = true;
            }

            foreach (DigitalAssetMatch match in matches)
            {
                string label = $"{TitleWithYear(match)} · {match.Provider}";
                var item = new ListBoxItem
                {
                    Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                    Tag = match,
                };
                AutomationProperties.SetName(item, label);
                this.CandidateList.Items.Add(item);
            }

            if (matches.Count > 0)
            {
                this.CandidateList.SelectedIndex = 0;
            }
            else
            {
                this.CandidateList.IsTabStop = false;
                this.NoMatches.Visibility = Visibility.Visible;
            }
        }

        public string SelectedFilename { get; private set; }

        private static string TitleWithYear(DigitalAssetMatch match) =>
            match.Year > 0 ? $"{match.Title} ({match.Year})" : match.Title;

        private static string LibraryStatus(DigitalAssetMatch match) =>
            match switch
            {
                null => string.Empty,
                { Provider: "Filename" } => "Library status unconfirmed",
                { InLibrary: true } => $"In {match.Provider} library",
                _ => $"Outside {match.Provider} library",
            };

        private void CandidateChanged(object sender, SelectionChangedEventArgs e)
        {
            var match = (this.CandidateList.SelectedItem as ListBoxItem)?.Tag as DigitalAssetMatch;
            this.MatchTitle.Text = match == null ? string.Empty : TitleWithYear(match);
            this.MatchMembership.Text = LibraryStatus(match);
            this.MatchDetail.Text = match?.Detail;
            this.PosterImage.Source = DecodePoster(match?.Poster);
            this.PosterPlaceholder.Visibility = this.PosterImage.Source == null ? Visibility.Visible : Visibility.Collapsed;

            this.OutputFilename.Text = string.IsNullOrWhiteSpace(match?.Filename) ? this.proposedFilename : match.Filename;
            this.Feedback.Visibility = Visibility.Collapsed;
        }

        private static BitmapImage DecodePoster(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
            {
                return null;
            }

            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 312;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception error) when (error is IOException or FormatException or NotSupportedException
                                         or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        private void PosterFailed(object sender, ExceptionRoutedEventArgs e)
        {
            this.PosterImage.Source = null;
            this.PosterPlaceholder.Visibility = Visibility.Visible;
        }

        private void ConfirmFilename(object sender, RoutedEventArgs e)
        {
            if (!this.canRename)
            {
                return;
            }

            string filename = this.OutputFilename.Text;
            if (!EpisodeOutputNaming.IsFolderName(filename))
            {
                this.Feedback.Text = "Enter a valid Windows filename.";
                this.Feedback.Visibility = Visibility.Visible;
                this.OutputFilename.Focus();
                UIElementAutomationPeer.FromElement(this.Feedback)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                return;
            }

            this.SelectedFilename = filename;
            this.DialogResult = true;
        }
    }
}
