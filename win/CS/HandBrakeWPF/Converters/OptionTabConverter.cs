// --------------------------------------------------------------------------------------------------------------------
// <copyright file="OptionTabConverter.cs" company="HandBrake Project (http://handbrake.fr)">
//   This file is part of the HandBrake source code - It may be used under the terms of the GNU General Public License.
// </copyright>
// <summary>
//   Controls display of tab pages
// </summary>
// --------------------------------------------------------------------------------------------------------------------

namespace HandBrakeWPF.Converters
{
    using System;
    using System.Globalization;
    using System.Linq;
    using System.Windows.Data;

    using HandBrake.App.Core.Utilities;
    using HandBrakeWPF.Model;

    public class OptionTabConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not OptionsTab[] tabs)
            {
                return value;
            }

            // Keep persisted enum values stable while grouping destination settings together.
            bool updates = Portable.IsUpdateCheckEnabled();
            var pages = tabs.Where(tab => updates || tab != OptionsTab.Updates).ToList();
            pages.Remove(OptionsTab.Connections);
            pages.Remove(OptionsTab.Jellyfin);
            pages.InsertRange(pages.IndexOf(OptionsTab.OutputFiles) + 1, [OptionsTab.Connections, OptionsTab.Jellyfin]);
            return pages.ToArray();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
