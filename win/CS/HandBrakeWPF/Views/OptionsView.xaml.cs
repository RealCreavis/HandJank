// --------------------------------------------------------------------------------------------------------------------
// <copyright file="OptionsView.xaml.cs" company="HandBrake Project (http://handbrake.fr)">
//   This file is part of the HandBrake source code - It may be used under the terms of the GNU General Public License.
// </copyright>
// <summary>
//   Interaction logic for OptionsView.xaml
// </summary>
// --------------------------------------------------------------------------------------------------------------------

namespace HandBrakeWPF.Views
{
    using System.Windows;
    using System.Windows.Controls;

    using HandBrakeWPF.Helpers;
    using HandBrakeWPF.Model;
    using HandBrakeWPF.ViewModels;
    using HandBrakeWPF.ViewModels.Interfaces;
    using HandBrakeWPF.Views.Options;

    /// <summary>
    /// Interaction logic for OptionsView.xaml
    /// </summary>
    public partial class OptionsView : UserControl
    {
        private bool profilesLoaded;

        public OptionsView()
        {
            this.InitializeComponent();
            this.IsVisibleChanged += this.PreferencesVisibilityChanged;
        }

        private void PreferencesVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            // Preserve drafts when the whole shell is hidden in the tray.
            if (this.Visibility != Visibility.Visible)
            {
                this.profilesLoaded = false;
                this.Connections.ClearProfile();
                this.Jellyfin.ClearProfile();
                return;
            }

            if (!this.IsVisible || this.profilesLoaded)
            {
                return;
            }

            var automation = (IoCHelper.Get<IMainViewModel>() as MainViewModel)?.MediaConnections;
            this.Connections.IsEnabled = this.Jellyfin.IsEnabled = automation != null;
            if (automation != null)
            {
                this.profilesLoaded = true;
                this.Connections.LoadProfile(automation);
                this.Jellyfin.LoadProfile(automation.Transfers);
            }
        }

        private void CategoryChanged(object sender, SelectionChangedEventArgs e) => this.PageScroll?.ScrollToTop();

        internal bool CanLeave()
        {
            bool connections = this.Connections.HasChanges;
            bool jellyfin = this.Jellyfin.HasChanges;
            if (!connections && !jellyfin)
            {
                return true;
            }

            string section = connections
                ? (jellyfin ? "Connections and Jellyfin" : "Connections")
                : "Jellyfin";
            if (MediaPreferences.ConfirmDiscard(Window.GetWindow(this), section))
            {
                return true;
            }

            ((IOptionsViewModel)this.DataContext).GotoTab(connections ? OptionsTab.Connections : OptionsTab.Jellyfin);
            return false;
        }

        private void Back(object sender, RoutedEventArgs e)
        {
            if (this.CanLeave())
            {
                ((IOptionsViewModel)this.DataContext).Close();
            }
        }
    }
}
