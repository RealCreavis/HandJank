<p align="center">
  <img src="graphics/Logo/HandJank.png" alt="HandJank logo" width="160">
</p>

# HandJank for Windows

HandJank is a Windows x64 fork of HandBrake 1.11.2 for encoding video and organizing finished files in a media library. Encode local videos, match titles against Radarr or Sonarr, review tagged qBittorrent downloads, and transfer finished encodes to a Jellyfin library over SFTP.

## Table of contents

- [Requirements](#requirements)
- [Build and install](#build-and-install)
- [Encode your first video](#encode-your-first-video)
- [Set up media integrations](#set-up-media-integrations)
- [Privacy and issue reports](#privacy-and-issue-reports)
- [HandBrake upstream and license](#handbrake-upstream-and-license)

## Requirements

- Windows x64, PowerShell, and Git
- The [.NET 10 SDK for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- An installed copy of [HandBrake 1.11.2 for Windows x64](https://github.com/HandBrake/HandBrake/releases/tag/1.11.2). The build script copies its native encoder, `hb.dll`.

The media integrations are optional. The merge workflow also needs `ffprobe` in the HandJank application folder or on `PATH`.

## Build and install

In PowerShell, run the following commands.

```powershell
git clone --branch handjank https://github.com/RealCreavis/HandJank.git
cd HandJank
.\scripts\Build-HandJank.ps1 -Install
```

Open **HandJank** from the Windows Start menu. The script installs it for your Windows account under `%LOCALAPPDATA%\Programs\HandJank`. If HandBrake is installed in a custom location, add `-InstalledHandBrake` followed by the path to that folder. See the [user guide](README-HandJank.md) for profile and development-build details.

## Encode your first video

1. Open a local video and choose a preset.
2. Choose a local output folder and select **Add to Queue**. Review the suggested filename, edit it, or keep the original name.
3. Open **Queue** and choose **Start Queue**. Check the finished file in your output folder.

See [movie and episode naming](README-HandJank.md#movie-and-episode-output-names), [quick source scans](README-HandJank.md#quick-source-scan), and [dual-GPU NVENC](README-HandJank.md#dual-gpu-encoding) for more options.

## Set up media integrations

Open **Tools → Preferences** and save the settings for the features you want to use. Open **Tools → Media checklist and transfers** to review downloads and transfers.

| Goal | Where to start |
| --- | --- |
| Match movie or series names | Save a Radarr or Sonarr URL and API key under **Connections**. See [queue library matches](README-HandJank.md#queue-library-matches). |
| Review tagged qBittorrent downloads | Set up **Connections**, then choose **Refresh** in the media checklist. See [qBittorrent and library automation](README-HandJank.md#qbittorrent-and-library-automation). |
| Copy a finished encode to a Jellyfin library | Configure **Jellyfin & SFTP**, then use **Preview destination** in **Transfers** before uploading. A copy keeps the local encode. See the [SFTP setup guide](README-HandJank.md#send-finished-encodes-to-jellyfin-over-sftp). |
| Move a finished encode to the library | Use **Merge Digital Item** on a completed job. A verified move removes the finished local encode. See the [merge guide](README-HandJank.md#merge-a-completed-queue-item). |

Automatic encoding and uploads are opt-in. Start with one manually reviewed job to verify your folder mappings and destination.

## Privacy and issue reports

Enter credentials and server addresses in the app’s Preferences. HandJank stores connection settings encrypted for your Windows account in its local profile. Keep that profile and any configuration exports out of Git. Before filing a public issue, redact credentials, API keys, private IPs and hostnames, usernames, and personal file paths from logs and screenshots.

## HandBrake upstream and license

HandJank is based on [HandBrake](https://github.com/HandBrake/HandBrake), the open-source video transcoder for Linux, macOS, and Windows. See the [upstream HandBrake documentation](https://handbrake.fr/docs) for general encoding help.

HandJank is licensed under the [GNU General Public License, version 2](LICENSE). See the [upstream authors](AUTHORS.markdown), [acknowledgments](THANKS.markdown), [contribution guide](CONTRIBUTING.md), and [artwork credit](README-HandJank.md#artwork).
