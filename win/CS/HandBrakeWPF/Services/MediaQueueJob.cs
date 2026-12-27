namespace HandBrakeWPF.Services
{
    using System;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;

    using HandBrakeWPF.Helpers;
    using HandBrakeWPF.Services.Encode.Model;
    using HandBrakeWPF.Services.Encode.Model.Models;
    using HandBrakeWPF.Services.Interfaces;
    using HandBrakeWPF.Services.Logging.Interfaces;
    using HandBrakeWPF.Services.Presets.Model;
    using HandBrakeWPF.Services.Queue.Model;
    using HandBrakeWPF.Services.Scan;
    using HandBrakeWPF.Services.Scan.Model;
    using HandBrakeWPF.ViewModels;

    internal static class MediaQueueJob
    {
        public static string Extension(Preset preset) => preset.Task.OutputFormat switch
        {
            OutputFormat.Mkv => ".mkv",
            OutputFormat.WebM => ".webm",
            OutputFormat.Mov => ".mov",
            _ => ".mp4"
        };

        public static async Task<QueueTask> Build(MediaDownload download, Preset preset, CancellationToken token)
        {
            IUserSettingService settings = IoCHelper.Get<IUserSettingService>();
            IWindowManager windows = IoCHelper.Get<IWindowManager>();
            IErrorService errors = IoCHelper.Get<IErrorService>();
            using var scan = new LibScan(IoCHelper.Get<ILog>(), settings, IoCHelper.Get<ILogInstanceManager>()) { Independent = true };

            var result = new TaskCompletionSource<Source>(TaskCreationOptions.RunContinuationsAsynchronously);
            scan.ScanCompleted += (_, e) => result.TrySetResult(e.Successful ? e.ScannedSource : null);
            scan.Scan(new() { download.Source }, 0, null);
            Source source = await result.Task.WaitAsync(TimeSpan.FromMinutes(3), token);
            Title title = source?.Titles.FirstOrDefault(item => item.MainTitle) ?? source?.Titles.FirstOrDefault();
            if (title == null)
            {
                throw new InvalidOperationException("HandJank did not find an encodable title.");
            }

            string directory = Path.GetDirectoryName(download.Output);
            Directory.CreateDirectory(directory);
            if (File.Exists(download.Output))
            {
                throw new IOException("The library output already exists.");
            }

            download.TemporaryOutput = Path.Combine(directory, $"HandJank-{Guid.NewGuid():N}.part");
            var task = new EncodeTask(preset.Task)
            {
                Source = title.SourcePath,
                Destination = download.TemporaryOutput,
                Title = title.TitleNumber,
                Angle = 1,
                PointToPointMode = PointToPointMode.Chapters,
                StartPoint = 1,
                EndPoint = Math.Max(1, title.Chapters.Count)
            };
            var picture = new PictureSettingsViewModel(null, windows);
            picture.SetPreset(preset, task);
            picture.SetSource(source, title, preset, task);
            var audio = new AudioViewModel(windows, settings);
            audio.SetPreset(preset, task);
            audio.SetSource(source, title, preset, task);
            var subtitles = new SubtitlesViewModel(errors, windows);
            subtitles.SetPreset(preset, task);
            subtitles.SetSource(source, title, preset, task);
            new ChaptersViewModel(windows, settings, errors).SetSource(source, title, preset, task);
            return new QueueTask(task, title.SourcePath, preset, false, title);
        }
    }
}
