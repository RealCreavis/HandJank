# HandJank for Windows

[Start with the installation and first encode](README.markdown#build-and-install).

## Table of contents

- [Build and profile](#build-and-profile)
- [Preferences](#preferences)
- [Dual-GPU encoding](#dual-gpu-encoding)
- [Movie and episode output names](#movie-and-episode-output-names)
- [Queue library matches](#queue-library-matches)
- [Quick source scan](#quick-source-scan)
- [Merge a completed queue item](#merge-a-completed-queue-item)
- [Send finished encodes to Jellyfin over SFTP](#send-finished-encodes-to-jellyfin-over-sftp)
  - [Movie genre folders](#movie-genre-folders)
- [qBittorrent and library automation](#qbittorrent-and-library-automation)
- [Artwork](#artwork)

## Build and profile

Run `.\scripts\Build-HandJank.ps1 -Install` to build and install HandJank under `%LOCALAPPDATA%\Programs\HandJank`. Run the same command again after updating your checkout to update the installed copy. On a machine without a HandJank shortcut, omitting `-Install` builds `win/CS/HandBrakeWPF/bin/Release/HandJank.exe` in the checkout. The script gets the native encoder from an installed copy of HandBrake 1.11.2. Use `-InstalledHandBrake` for a custom installation folder.

On first launch, HandJank can copy your existing HandBrake settings and presets into its own profile. If you have a custom default preset, HandJank also adds **HandJank English AAC Stereo**, a copy of that preset with a single 192 kbps AAC stereo track.

## Preferences

Open **Tools → Preferences** or use the Preferences link on the source picker.

| Page | What it controls |
| --- | --- |
| General | Quick source scan |
| Output Files | Default Windows output path, filenames and the movie and episode naming prompt |
| Connections | qBittorrent tags and downloads, Radarr movies, Sonarr series, and the Windows folders for automatic jobs |
| Jellyfin & SFTP | Server folders, the optional Jellyfin library check and automatic copies from a dedicated Windows folder |
| Video | Hardware encoding and dual-GPU NVENC |

Use the Save button on each connection page. Opening a page or pressing Back does not enable a service. HandJank keeps its Windows-encrypted connection files under `%APPDATA%\HandJank`. Keep that profile outside the source checkout. For manual title matching, save the Radarr or Sonarr URL and API key with automatic encoding off. See **Tools → Media checklist and transfers** for status, retries and manual uploads.

## Dual-GPU encoding

Turn on **Preferences → Video → Dual-GPU NVENC** before starting a queue. Choose H.264 or H.265 NVENC and queue at least two files. HandJank runs up to two isolated workers, one per NVIDIA GPU. Each row in the Queue shows its assigned card. A free card takes the next eligible job. A single file uses one card.

The switch is off by default. It overrides any preset `gpu=` selection for routed jobs only and leaves your stored preset and worker-count settings intact. If two CUDA devices or isolated workers are unavailable, HandJank logs the reason and uses the normal queue settings. Both cards need to support the chosen encoder and profile. AV1 uses standard device selection.

With this option enabled and a compatible default preset, the checklist can submit two matched downloads together when the queue is idle. It prepares the sources one at a time so concurrent scans don't compete for disk access.

## Movie and episode output names

**Add to Queue**, **Add All**, and **Add Selection** open an editable list. HandJank detects the media type and shows a live preview. For unrecognized names, choose **Movie** and enter a title with its release year. A film such as `The.Matrix.1999.2160p.WEB-DL.mkv` can become `The Matrix (1999)/The Matrix (1999).mp4` with an MP4 preset. Clear **Put each movie in a folder with the same name** for a filename-only change. Each film in a batch has its own name. Language tags such as NORDiC before the resolution are recognized. Radarr can confirm unique title and year matches. If it cannot verify a title, HandJank keeps the editable filename suggestion.

For TV, choose **Episode**. Review the episode IDs and optional shared series folder. Sonarr can suggest the series name. Clear an ID to keep that filename. **Keep names** skips all naming changes. Configure the prompt in **Preferences → Output Files → Ask to rename movies and episodes on Add to Queue**. Source files stay untouched.

For example, `The.Institute.S02E06.1080p.WEB-DL.mkv` with an MP4 preset becomes `The Institute/Season 2/S02E06.mp4`. An existing `Season 02` folder is reused if there is no `Season 2`. An ID without a season, such as `E06`, stays in the selected output folder. Source files and folders are unchanged.

## Queue library matches

Right-click a waiting encode in the queue and choose **Format Name** to clean up a recognizable filename. **Scan Digital Asset** checks the configured Radarr or Sonarr inventory. Confirm the title and poster when available, then apply or edit the suggested output name. Finished jobs support inspection. The name actions operate on queued output paths.

The manual queue workflow was tested with video-only public-domain copies of [The Great Train Robbery (1903)](https://commons.wikimedia.org/wiki/File:The_Great_Train_Robbery_(1903)_-_yt.webm) and [The Perils of Pauline, Episode 1 (1914)](https://commons.wikimedia.org/wiki/File:Perils_of_Pauline_Episode_1_(1914).webm). Radarr and Sonarr responses were provided by local test fixtures.

## Quick source scan

**Quick source scan** is on by default. It samples up to three previews per title for regular-file selections containing MKV, MP4, M4V, MOV, or WebM video, and up to six for other sources. Quick software scans on mapped network drives and UNC shares use up to nine parallel workers for supported file batches. Local selections of six or more files use three workers. Turn it off in **Preferences → General** to use the configured preview count. A full scan samples more of each title for automatic cropping, which helps when the borders change.

HandJank can reuse the last completed scan and its previews when you reopen the same supported files in the same order with matching settings during the current session. File changes trigger a fresh scan.

## Merge a completed queue item

Configure **Preferences → Jellyfin & SFTP** first. To approve every move yourself, leave automatic copies off and keep completed jobs in the queue. The optional Jellyfin URL and API key enable read-only library checks. Use HTTPS when available. The Jellyfin paths shown for existing files can differ from the SFTP paths.

1. Click **Merge Digital Item…** on a completed job or use its right-click menu. The dialog shows the local output, suggested server path, and measured video details.
2. Correct the title or episode ID if needed, then click **Check again**. A movie needs a year, such as `Arrival (2016)`. A series needs a single ID such as `S02E06`. HandJank keeps the destination inside the configured Movies or Shows folder.
3. **Cancel** leaves the files untouched. **Accept and move** uploads a new file, checks its SHA-256 digest and confirms the published server file. It removes only the finished local encode after verification. This is a permanent removal of the local output. The source and existing server media are preserved. Merging from mapped network drives or linked folders is blocked.

Merge uses ffprobe from the application directory or PATH. It measures video height and compares runtime against the selected encode range. The tolerance is 1% of runtime, with a minimum of 2 seconds and a maximum of 10 seconds. Heights from 720 through 1079 pixels show a warning. Lower resolutions, unknown or mismatched runtimes, existing items and ambiguous library results block the move. Existing Jellyfin runtimes are compared against the finished encode. An unconfigured API leaves only SFTP conflict checks. An unreachable configured API blocks the move.

On Windows, run `python scripts/merge-tests/verify.py 4` to repeat the merge tests four times. The tests use temporary files and local SFTP and Jellyfin test servers. They require .NET 10, Python with AsyncSSH, ffmpeg and ffprobe. No live connection settings are read.

## Send finished encodes to Jellyfin over SFTP

Open **Preferences → Jellyfin & SFTP**. This works independently of the qBittorrent switch. Automatic uploads start off. HandJank keeps the local encode and the original source.

1. Connect to the server in WinSCP using your trusted session. Copy the server’s SHA-256 fingerprint from [Tabs → Server/protocol Information → Protocol](https://winscp.net/eng/docs/ui_fsinfo). In HandJank enter the same server address, port, username, password, and fingerprint. Saved connection settings are encrypted for the current Windows account.
2. Enter both existing server folders as seen in WinSCP. Use the actual SFTP paths, which may differ from the paths in a Jellyfin container. The account needs directory listing access along the path and permission to create, read and rename new uploads inside the destination. Avoid pointing both the local encode output and SFTP destination at the same share.
3. Leave automatic uploads off and click **Save Jellyfin settings**. In **Tools → Media checklist and transfers → Transfers**, browse to a finished video and select **Preview destination**. Preview checks the server without writing anything there. **Upload reviewed file** asks you to confirm the server address and final path, then rechecks for conflicts.
4. To automate it, select a dedicated Windows output folder above your movie and series folders, enable automatic uploads and click **Save Jellyfin settings**. Only new successful queue completions under that folder are eligible. HandJank does not sweep old files. Keep the app open until the transfer history shows a verified upload. Check the first file in Jellyfin after its next library scan.

### Movie genre folders

**Organize movies by genre** is on by default. Point the Movies setting to the folder above your genres, such as `/example/library/movies`. Save your Radarr URL and key under **Preferences → Connections**. HandJank sends the title and year to Radarr’s movie metadata lookup, which works even for a title outside your tracked library. This lookup does not add the movie or request a download.

Keep the year in the local filename, such as `Example (2024).mp4`. HandJank requires one matching movie and release year, uses the first genre returned by Radarr and matches it to an existing server folder. For example, `Science Fiction` can match `Scfi`. If the title or folder is ambiguous or absent, automatic copying stops. Choose a folder manually in **Merge Digital Item** or **Transfers** and review the destination. HandJank never creates genre folders or substitutes a later genre. Merge also lets you edit the displayed movie name while keeping the original title and year for identification.

| Local output | Layout | SFTP destination |
| --- | --- | --- |
| `Example (2024).mp4` | First genre is Action | `<Movies>/Action/Example/Example.mp4` |
| `Example (2024).mp4` | Genre folders turned off | `<Movies>/Example (2024)/Example (2024).mp4` |
| `The Institute/Season 2/S02E06.mp4` | TV | `<Shows>/The Institute/Season 2/S02E06.mp4` |

HandJank checks for movie duplicates across genres and at the movie root. It skips existing movie folders, linked folders, conflicting episodes and seasons with unfamiliar media names. It can use a single existing padded season folder. Only single-episode IDs are eligible. Inspect skipped entries in the transfer history. There is no force-overwrite command.

Uploads run one at a time. HandJank writes a hidden file ending in .part and reads it back for a SHA-256 comparison. This uses roughly one upload and one download of the file. It checks the directory again and publishes with a standard non-replacing SFTP v3 rename. Interrupted or rejected transfers can leave hidden partial files or new empty directories for review. HandJank never removes remote files. It does not change Jellyfin metadata or trigger a Jellyfin API scan.

## qBittorrent and library automation

1. Open **Preferences → Connections** and enter the qBittorrent Web UI base URL, including any proxy prefix. Use the Web UI username and password, or leave the username blank and enter a qBittorrent 5.2+ Web API key.
2. Enter the download root as qBittorrent sees it and the Windows folder that maps to it. Enter the base URL, API key, and equivalent library roots for Radarr and/or Sonarr. For example, Sonarr might see `/tv` while HandJank sees `Z:\Shows`. Jellyfin should watch that same library. Secrets are encrypted for the current Windows user.
3. Set **Existing encodes folder** to check for files already organized as **Series/Season N/SxxExx.mp4** or **Movie (Year)/Movie (Year).mp4**. This folder is checked by filename only. It is separate from the output folders. Tag films with **handjank-movie** or episodes with **handjank-series** and track the title in Radarr or Sonarr.
4. Use **Tools → Media checklist and transfers → Refresh** to review completed tagged downloads, including older ones. Refresh never starts an encode or transfer. Select **Encode selected** to confirm one job, or **Review transfer** to prepare an existing file for preview. Verify the video before uploading. The Transfers tab keeps the local copy. Confirmed Jellyfin matches and verified uploads are hidden unless **Show items in Jellyfin** is checked.
5. **Watch new tagged qBittorrent downloads** polls once per minute while open. Watching alone only lists new items. **Automatically encode new downloads** is a separate opt-in. Only torrents added after enabling qualify. Re-enabling or changing tags restarts the cutoff. Retagging an old torrent does not qualify it. Missing or inconsistent timestamps require manual review.
6. The queue requires a completed torrent, 100% progress on the selected video, a matching file size, and a confirmed library match. Eligible jobs use the default preset when the queue is idle. HandJank can remind you about new downloads awaiting encoding after one day and recognized encodes after three days. Cleanup in qBittorrent remains manual.

Run `dotnet run --project scripts/preferences-tests` on Windows to test encrypted profile round trips, incomplete downloads and path mappings with temporary files and a loopback server.

[HandBrake source](https://github.com/HandBrake/HandBrake) · [qBittorrent Web API](https://github.com/qbittorrent/qBittorrent/wiki/WebUI-API-%28qBittorrent-5.0%29) · [Radarr API](https://radarr.video/docs/api/) · [Sonarr API](https://sonarr.tv/docs/api/) · [Jellyfin TV naming](https://jellyfin.org/docs/general/server/media/shows/)

## Artwork

The [HandJank icon](graphics/Logo/HandJank.png) adapts the classic HandBrake artwork with a blue cocktail and coconut. Original artwork copyright [HandBrake Team](https://handbrake.fr). The artwork and adaptation are available under [CC BY-SA 4.0](graphics/CC_BY-SA_4.0_INT).
