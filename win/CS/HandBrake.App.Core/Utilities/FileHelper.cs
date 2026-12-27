// --------------------------------------------------------------------------------------------------------------------
// <copyright file="FileHelper.cs" company="HandBrake Project (http://handbrake.fr)">
//   This file is part of the HandBrake source code - It may be used under the terms of the GNU General Public License.
// </copyright>
// <summary>
//   Helper methods for dealing with files.
// </summary>
// --------------------------------------------------------------------------------------------------------------------

namespace HandBrake.App.Core.Utilities
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;

    /// <summary>
    /// Helper methods for dealing with files.
    /// </summary>
    public class FileHelper
    {
        public static List<string> FileList(string path, bool recursive, List<string> excludedExtensions)
        {
            var excluded = new HashSet<string>(excludedExtensions, StringComparer.OrdinalIgnoreCase);
            var foundFiles = new List<string>();
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(path));

            while (pending.TryPop(out DirectoryInfo folder))
            {
                var children = new List<DirectoryInfo>();
                try
                {
                    // Use the attributes from a single directory listing, including on SMB.
                    foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos())
                    {
                        if (entry is DirectoryInfo child)
                        {
                            if (recursive)
                            {
                                children.Add(child);
                            }
                        }
                        else if (!excluded.Contains(entry.Extension.TrimStart('.')))
                        {
                            foundFiles.Add(entry.FullName);
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine(e);
                }

                // Preserve the original files-first depth-first title order.
                for (int i = children.Count - 1; i >= 0; i--)
                {
                    pending.Push(children[i]);
                }
            }

            return foundFiles;
        }

        public static bool IsDvdOrBluray(string path)
        {
            if (path.Contains("VIDEO_TS", StringComparison.InvariantCultureIgnoreCase) || path.Contains("BDMV", StringComparison.InvariantCultureIgnoreCase))
            {
                return true;
            }

            if (Directory.Exists(Path.Combine(path, "VIDEO_TS")))
            {
                return true;
            }

            if (Directory.Exists(Path.Combine(path, "BDMV")))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// The file path has invalid chars.
        /// </summary>
        /// <param name="path">
        /// The path.
        /// </param>
        /// <returns>
        /// The <see cref="bool"/>.
        /// </returns>
        public static bool FilePathHasInvalidChars(string path)
        {
            bool result = false;
            if (!string.IsNullOrEmpty(path))
            {
                try
                {
                    // These are not included by the below APIs
                    if (path.IndexOfAny(new[] { '*', '?' }) >= 0)
                    {
                        return true;
                    }

                    string file = Path.GetFileNameWithoutExtension(path);
                    string directory = Path.GetDirectoryName(path);

                    if (path.Split(':').Length - 1 > 1)
                    {
                        return true;
                    }

                    if (!string.IsNullOrEmpty(file) && file.Replace("\"", string.Empty).IndexOfAny(Path.GetInvalidFileNameChars()) != -1)
                    {
                        return true;
                    }

                    if (!string.IsNullOrEmpty(directory) && directory.Replace("\"", string.Empty).IndexOfAny(Path.GetInvalidPathChars()) != -1)
                    {
                        return true;
                    }
                }
                catch (ArgumentException)
                {
                    result = true;
                }
            }

            return result;
        }
    }
}
