// --------------------------------------------------------------------------------------------------------------------
// <copyright file="LibScan.cs" company="HandBrake Project (http://handbrake.fr)">
//   This file is part of the HandBrake source code - It may be used under the terms of the GNU General Public License.
// </copyright>
// <summary>
//   Scan a Source
// </summary>
// --------------------------------------------------------------------------------------------------------------------

namespace HandBrakeWPF.Services.Scan
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.IO;
    using System.Linq;
    using System.Windows.Media.Imaging;

    using HandBrake.Interop.Interop;
    using HandBrake.Interop.Interop.HbLib;
    using HandBrake.Interop.Interop.Interfaces;
    using HandBrake.Interop.Interop.Interfaces.Model.Preview;
    using HandBrake.Interop.Interop.Json.Encode;
    using HandBrake.Interop.Interop.Json.Scan;
    using HandBrake.Interop.Interop.Json.Shared;

    using HandBrakeWPF.Instance;
    using HandBrakeWPF.Services.Encode.Factories;
    using HandBrakeWPF.Services.Encode.Model;
    using HandBrakeWPF.Services.Interfaces;
    using HandBrakeWPF.Services.Logging.Interfaces;
    using HandBrakeWPF.Services.Scan.EventArgs;
    using HandBrakeWPF.Services.Scan.Factories;
    using HandBrakeWPF.Services.Scan.Interfaces;
    using HandBrakeWPF.Utilities;

    using ILog = Logging.Interfaces.ILog;
    using ScanProgressEventArgs = HandBrake.Interop.Interop.Interfaces.EventArgs.ScanProgressEventArgs;
    using Source = Model.Source;
    using Title = Model.Title;

    public class LibScan : IScan, IDisposable
    {
        private const int QuickFilePreviewLimit = 3;
        private const int QuickFallbackPreviewLimit = 6;

        private static readonly HashSet<string> VideoFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".m4v", ".mov", ".webm"
        };

        private readonly ILog log = null;
        private readonly IUserSettingService userSettingService;
        private readonly ILogInstanceManager logInstanceManager;

        private readonly TitleFactory titleFactory = new TitleFactory();
        private IScanInstance instance;
        private Action<bool, Source> postScanOperation;
        private bool isCancelled = false;
        private int previewCount;
        private ScanRequest currentRequest;
        private bool canReuseScan;

        private readonly record struct ScanOptions(int Title, int PreviewCount, TimeSpan MinDuration, TimeSpan MaxDuration,
            int HardwareDecode, bool DvdNav, bool KeepDuplicateTitles, int Verbosity);

        private sealed record ScanRequest(ScanOptions Options, ScanFileStamp[] Files, string[] ExcludedExtensions)
        {
            public bool Matches(ScanOptions options, List<string> paths, List<string> excludedExtensions) =>
                this.Options == options &&
                this.ExcludedExtensions.SequenceEqual((IEnumerable<string>)excludedExtensions ?? Array.Empty<string>()) &&
                ScanFileStamp.Matches(paths, this.Files);
        }

        internal bool Independent { get; init; }

        public LibScan(ILog logService, IUserSettingService userSettingService, ILogInstanceManager logInstanceManager)
        {
            this.log = logService;
            this.userSettingService = userSettingService;
            this.logInstanceManager = logInstanceManager;
            this.IsScanning = false;
        }
        
        public event EventHandler ScanStarted;

        public event ScanCompletedStatus ScanCompleted;

        public event ScanProgressStatus ScanStatusChanged;

        public bool IsScanning { get; private set; }

        /// <summary>
        /// Scan a Source Path.
        /// Title 0: scan all
        /// </summary>
        /// <param name="sourcePaths">
        /// Paths to the file to scan
        /// </param>
        /// <param name="title">
        /// int title number. 0 for scan all
        /// </param>
        /// <param name="postAction">
        /// The post Action.
        /// </param>
        public void Scan(List<string> sourcePaths, int title, Action<bool, Source> postAction)
        {
            if (this.IsScanning)
            {
                return;
            }

            this.isCancelled = false;
            this.postScanOperation = postAction;
            this.ScanSource(sourcePaths, title);
        }

        /// <summary>
        /// Kill the scan
        /// </summary>
        public void Stop()
        {
            try
            {
                this.ServiceLogMessage("Manually Stopping Scan ...");
                bool wasScanning = this.IsScanning;
                bool wasReusingScan = this.canReuseScan;
                this.currentRequest = null;
                this.canReuseScan = false;
                this.postScanOperation = null;

                var handBrakeInstance = this.instance;
                this.instance = null;
                if (handBrakeInstance != null)
                {
                    handBrakeInstance.ScanProgress -= this.InstanceScanProgress;
                    handBrakeInstance.ScanCompleted -= this.InstanceScanCompleted;
                    try
                    {
                        if (wasScanning && !wasReusingScan)
                        {
                            handBrakeInstance.StopScan();
                        }
                    }
                    finally
                    {
                        handBrakeInstance.Dispose();
                    }
                }
            }
            catch (Exception exc)
            {
                this.ServiceLogMessage(exc.ToString());
            }
            finally
            {
                this.IsScanning = false;
                this.ScanCompleted?.Invoke(this, new ScanCompletedEventArgs(this.isCancelled, null, null, null));
                this.ServiceLogMessage("Scan Stopped ...");
            }
        }

        /// <summary>
        /// Cancel the current scan.
        /// </summary>
        public void Cancel()
        {
            this.isCancelled = true;
            this.Stop();
        }

        /// <summary>
        /// Get a Preview image for the current job and preview number.
        /// </summary>
        /// <param name="job">
        /// The job.
        /// </param>
        /// <param name="preview">
        /// The preview.
        /// </param>
        /// <param name="showCropBoundaries">Render crop boundary borders on the preview image.</param>
        /// <returns>
        /// The <see cref="BitmapImage"/>.
        /// </returns>
        public BitmapImage GetPreview(EncodeTask job, int preview, bool showCropBoundaries)
        {
            if (this.instance == null)
            {
                return null;
            }

            BitmapImage bitmapImage = null;
            try
            {

                EncodeTaskFactory factory = new EncodeTaskFactory(this.userSettingService, false);
                JsonEncodeObject jobDict = factory.Create(job);

                if (showCropBoundaries)
                {
                    // We want uncropped image so we can render an overlay on top.
                    var cropFilter = jobDict.Filters.FilterList.FirstOrDefault(s => s.ID == (int)hb_filter_ids.HB_FILTER_CROP_SCALE);
                    if (cropFilter != null)
                    {
                        jobDict.Filters.FilterList.Remove(cropFilter);
                    }
                }


                RawPreviewData bitmapData = this.instance.GetPreview(jobDict, preview);
                if (bitmapData != null)
                {
                    Bitmap image = BitmapUtilities.ConvertByteArrayToBitmap(bitmapData);
                    if (showCropBoundaries)
                    {
                        image = PreviewManager.RenderCropBorder(image, job.Cropping);
                    }

                    bitmapImage = BitmapUtilities.ConvertToBitmapImage(image);
                }
            }
            catch (AccessViolationException e)
            {
                Debug.WriteLine(e);
            }

            return bitmapImage;
        }

        public BitmapImage GetCoverArt(CoverArt artwork, int title)
        {
            RawCoverArtData rawImageData = this.instance.GetCoverArt(title, artwork.ID);
            if (rawImageData != null)
            {
                try
                {
                    // File.WriteAllBytes("test.jpg", rawImageData.RawBitmapData); // Debug
                    using (MemoryStream ms = new MemoryStream(rawImageData.RawBitmapData))
                    {
                        return BitmapUtilities.ConvertToBitmapImage(ms);
                    }
                }
                catch (Exception exc)
                {
                    Debug.WriteLine(exc);
                }
            }

            return null;
        }

        /// <summary>
        /// The service log message.
        /// </summary>
        /// <param name="message">
        /// The message.
        /// </param>
        protected void ServiceLogMessage(string message)
        {
            this.log.LogMessage(string.Format("{1} # {0}{1}", message, Environment.NewLine));
        }

        /// <summary>
        /// Start a scan for a given source path and title
        /// </summary>
        /// <param name="sourcePaths">
        /// Path to the source file
        /// </param>
        /// <param name="title">
        /// the title number to look at
        /// </param>
        private void ScanSource(List<string> sourcePaths, int title, bool allowParallelScan = true)
        {
            try
            {
                this.IsScanning = true;

                TimeSpan minDuration = TimeSpan.FromSeconds(this.userSettingService.GetUserSetting<int>(UserSettingConstants.MinScanDuration));
                TimeSpan maxDuration = TimeSpan.FromSeconds(this.userSettingService.GetUserSetting<int>(UserSettingConstants.MaxScanDuration));
                bool dvdNav = !this.userSettingService.GetUserSetting<bool>(UserSettingConstants.DisableLibDvdNav);
                List<string> excludedExtensions = this.userSettingService.GetUserSetting<List<string>>(UserSettingConstants.ExcludedExtensions);
                int verbosity = this.userSettingService.GetUserSetting<int>(UserSettingConstants.Verbosity);

                bool nvdec = this.userSettingService.GetUserSetting<bool>(UserSettingConstants.EnableNvDecSupport);
                bool directx = this.userSettingService.GetUserSetting<bool>(UserSettingConstants.EnableDirectXDecoding);

                int hwDecode = 0;
                if (nvdec && HandBrakeHardwareEncoderHelper.IsNVDecAvailable)
                {
                    hwDecode = (int)NativeConstants.HB_DECODE_NVDEC;
                }
                if (directx && HandBrakeHardwareEncoderHelper.IsDirectXAvailable)
                {
                    hwDecode = (int)NativeConstants.HB_DECODE_MF;
                }

                bool keepDuplicateTitles = this.userSettingService.GetUserSetting<bool>(UserSettingConstants.KeepDuplicateTitles);
                int configuredPreviews = this.userSettingService.GetUserSetting<int>(UserSettingConstants.PreviewScanCount);
                bool quickScan = this.userSettingService.GetUserSetting<bool>(UserSettingConstants.QuickSourceScan);
                bool hasCommonVideo = sourcePaths.Any(path => VideoFileExtensions.Contains(Path.GetExtension(path)));
                int quickLimit = hasCommonVideo ? QuickFilePreviewLimit : QuickFallbackPreviewLimit;
                int filePreviewCount = quickScan ? Math.Min(configuredPreviews, quickLimit) : configuredPreviews;
                var options = new ScanOptions(title, filePreviewCount, minDuration, maxDuration,
                    hwDecode, dvdNav, keepDuplicateTitles, verbosity);

                if (this.canReuseScan && this.instance != null &&
                    this.currentRequest.Matches(options, sourcePaths, excludedExtensions))
                {
                    this.CompleteScan(this.instance, reused: true);
                    return;
                }

                // A multi-file request goes through libhb's file batch scanner, even if it contains sidecars.
                ScanFileStamp[] files = sourcePaths.Count > 0 && (!this.Independent || (quickScan && hasCommonVideo))
                    ? ScanFileStamp.Capture(sourcePaths)
                    : null;
                this.previewCount = quickScan && files == null
                    ? Math.Min(configuredPreviews, QuickFallbackPreviewLimit)
                    : filePreviewCount;

                this.canReuseScan = false;
                this.currentRequest = !this.Independent && files != null
                    ? new ScanRequest(options, files, excludedExtensions?.ToArray() ?? Array.Empty<string>())
                    : null;
                this.DisposeInstance();

                if (!this.Independent)
                {
                    this.logInstanceManager.ResetApplicationLog();
                }

                int workers = 1;
                if (allowParallelScan && !this.Independent && quickScan && hasCommonVideo &&
                    title == 0 && hwDecode == 0 && files is { Length: >= ParallelScanInstance.MinimumFiles })
                {
                    // Overlap remote seeks. Keep local batches small to limit decoder contention.
                    if (ScanFileStamp.IsNetworkPath(files[0].FullPath))
                    {
                        workers = Math.Min(files.Length, ParallelScanInstance.MaximumWorkers);
                    }
                    else if (files.Length >= 6)
                    {
                        workers = 3;
                    }
                }

                this.instance = workers > 1
                    ? new ParallelScanInstance(() => HandBrakeInstanceManager.GetScanInstance(verbosity, independent: true), workers)
                    : HandBrakeInstanceManager.GetScanInstance(verbosity, this.Independent);
                this.instance.ScanProgress += this.InstanceScanProgress;
                this.instance.ScanCompleted += this.InstanceScanCompleted;

                HandBrakeUtils.SetDvdNav(dvdNav);
                string scanMode = workers > 1 ? $"parallel scan ({workers} workers)" : "scan";
                this.ServiceLogMessage($"Starting {scanMode} with {this.previewCount} preview samples per title ...");
                var scan = this.instance;
                this.ScanStarted?.Invoke(this, System.EventArgs.Empty);
                if (ReferenceEquals(scan, this.instance))
                {
                    try
                    {
                        scan.StartScan(sourcePaths, this.previewCount, minDuration, maxDuration, title, excludedExtensions, hwDecode, keepDuplicateTitles);
                    }
                    catch (Exception exc) when (workers > 1)
                    {
                        this.ScanSource(sourcePaths, title, allowParallelScan: false);
                        this.ServiceLogMessage("Retried parallel scan serially after startup failed." + Environment.NewLine + exc);
                    }
                }
            }
            catch (Exception exc)
            {
                this.ServiceLogMessage("Scan Failed ..." + Environment.NewLine + exc);
                this.Stop();
            }
        }
        
        /// <summary>
        /// Scan Completed Event Handler
        /// </summary>
        /// <param name="sender">
        /// The sender.
        /// </param>
        /// <param name="e">
        /// The EventArgs.
        /// </param>
        private void InstanceScanCompleted(object sender, System.EventArgs e)
        {
            this.CompleteScan(sender as IScanInstance, reused: false);
        }

        private void CompleteScan(IScanInstance scan, bool reused)
        {
            if (scan == null || !ReferenceEquals(scan, this.instance) || !this.IsScanning)
            {
                return;
            }

            if (!reused)
            {
                scan.ScanProgress -= this.InstanceScanProgress;
                scan.ScanCompleted -= this.InstanceScanCompleted;
            }

            ScanRequest request = this.currentRequest;
            if (scan is ParallelScanInstance && scan.Titles == null && request != null)
            {
                this.ScanSource(request.Files.Select(file => file.Path).ToList(), request.Options.Title, allowParallelScan: false);
                this.ServiceLogMessage("Retried scan serially after a parallel scan failed.");
                return;
            }

            Source sourceData;
            try
            {
                sourceData = scan.Titles == null ? null : new Source(this.ConvertTitles(scan.Titles));
            }
            catch (Exception exc)
            {
                this.ServiceLogMessage("Unable to read scan results." + Environment.NewLine + exc);
                this.Stop();
                return;
            }

            if (!ReferenceEquals(scan, this.instance))
            {
                return;
            }

            bool cancelled = this.isCancelled;
            this.isCancelled = false;
            this.canReuseScan = !cancelled && request != null &&
                sourceData?.Titles.Count == request.Files.Length &&
                sourceData.Titles.All(title => title.Type is 2 or 3); // HB_STREAM_TYPE or HB_FF_STREAM_TYPE

            Action<bool, Source> postAction = this.postScanOperation;
            this.postScanOperation = null;
            this.IsScanning = false;

            if (postAction != null)
            {
                try
                {
                    postAction(true, sourceData);
                }
                catch (Exception exc)
                {
                    Debug.WriteLine(exc);
                }

                this.ServiceLogMessage("Scan Finished for Queue Edit ...");
            }
            else
            {
                this.ScanCompleted?.Invoke(this, new ScanCompletedEventArgs(cancelled, null, string.Empty, sourceData));
                this.ServiceLogMessage(reused ? "Reused scan for unchanged video files." : "Scan Finished ...");
            }
        }

        /// <summary>
        /// Scan Progress Event Handler
        /// </summary>
        /// <param name="sender">
        /// The sender.
        /// </param>
        /// <param name="e">
        /// The EventArgs.
        /// </param>
        private void InstanceScanProgress(object sender, ScanProgressEventArgs e)
        {
            if (ReferenceEquals(sender, this.instance) && this.IsScanning && this.ScanStatusChanged != null)
            {
                EventArgs.ScanProgressEventArgs eventArgs =
                    new EventArgs.ScanProgressEventArgs
                        {
                            CurrentTitle = e.CurrentTitle,
                            Titles = e.Titles,
                            Percentage = Math.Round((decimal)e.Progress * 100, 0)
                        };

                this.ScanStatusChanged(this, eventArgs);
            }
        }

        /// <summary>
        /// Convert Interop Title objects to App Services Title object
        /// </summary>
        /// <param name="titles">
        /// The titles.
        /// </param>
        /// <returns>
        /// The convert titles.
        /// </returns>
        private List<Title> ConvertTitles(JsonScanObject titles)
        {
            List<Title> titleList = new List<Title>(titles.TitleList.Count);
            foreach (SourceTitle title in titles.TitleList)
            {
                Title converted = this.titleFactory.CreateTitle(title, titles.MainFeature);
                converted.ScanPreviewCount = this.previewCount;
                titleList.Add(converted);
            }

            return titleList;
        }

        public void Dispose()
        {
            this.canReuseScan = false;
            this.currentRequest = null;
            this.DisposeInstance();
        }

        private void DisposeInstance()
        {
            if (this.instance != null)
            {
                try
                {
                    this.instance.Dispose();
                    this.instance = null;
                }
                catch (Exception e)
                {
                    this.ServiceLogMessage("Unable to Dispose of LibScan: " + e);
                }            
            }
        }
    }
}
