<p align="center"><img src="assets/icon.svg" alt="Protonfin icon" width="112"></p>

# Protonfin

**Watch your Proton Drive in Jellyfin. Streamed natively, in original quality, without downloading your films.**

[![Build](https://github.com/StrongeGurke/Protonfin/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/StrongeGurke/Protonfin/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/StrongeGurke/Protonfin)](https://github.com/StrongeGurke/Protonfin/releases/latest)
[![License: GPL v3](https://img.shields.io/badge/license-GPL--3.0-blue.svg)](LICENSE)
![Jellyfin 12.x and 10.11.x](https://img.shields.io/badge/Jellyfin-12.x%20%7C%2010.11.x-6d4aff.svg)

<p align="center"><img src="assets/screenshot.png" alt="The Protonfin page in Jellyfin with its four setup steps" width="760"></p>

> **Unofficial project.** Protonfin is not affiliated with, endorsed by, or supported by Proton AG or the Jellyfin project. Proton supports third-party use of its Drive SDK only for **personal, non-commercial** projects.

## Setup in four steps

1. **Install the plugin.** In Jellyfin open **Dashboard > Plugins > Repositories**, add `https://raw.githubusercontent.com/StrongeGurke/Protonfin/main/manifest.json`, install **Protonfin** from the catalog, and restart Jellyfin.
2. Open **Protonfin** in the dashboard menu and click **Install now**. This downloads the streaming helper that belongs to your plugin version and checks its checksum.
3. Click **Sign in with Proton** and sign in on Proton's own website. Protonfin never sees your password.
4. **Browse Proton Drive**, click **Add** next to your folders, then **Add to library**.

That is all. New files appear by themselves, usually within about a minute.

## Features

- **Original quality.** Jellyfin gets your files byte for byte. It only converts when a player cannot play a format.
- **Instant start.** The first seconds of films and episodes are already on your server, the ones you are watching first.
- **Fast and exact seeking.** Files are read in 4 MiB blocks, in parallel, with read ahead, a memory cache and a disk cache. Jellyfin gets the key frame index of every MKV film, so skipping is as exact as with a local file.
- **Downloads work.** "Download" in Jellyfin gives the original film, not a link.
- **Up to date by itself.** Upload to Proton Drive and it shows up in Jellyfin. If a lot vanishes at once, your library is kept for a while in case it was only a fault.
- **Now streaming.** See what plays, how fast it arrives and how much the cache saved.
- **Ready before you press play.** Duration, resolution and audio tracks are read after each update, so quality badges, progress bars and resume work from the start.
- **Next episode preload.** While an episode plays, the next one is already loading.
- **Films, series and music**, with your subtitles, NFO files and artwork next to them.
- **Keeps your history.** Moving from an rclone mount or downloaded copies? Watched marks, resume points, favorites, date added and collections can be carried over, with a preview first.
- **Speed test** on the plugin page, German and English interface, light and dark.
- **No rclone, no FUSE, no extra privileges.** Works in the official Jellyfin Docker images.

## How it works

Proton Drive is end-to-end encrypted, so something on your server has to decrypt. The **Protonfin bridge** is a small program built on [Proton's Drive SDK](https://github.com/ProtonDriveApps/sdk). The plugin starts it, it listens on `127.0.0.1` only, decrypts just the blocks a player asks for, and Jellyfin passes them on. Your libraries contain tiny `.strm` files that point to it. Protonfin never uploads, changes or deletes anything in your Proton Drive.

## Requirements

- Jellyfin 12.x or 10.11.x on **Linux** (x86-64 or ARM64)
- A Proton account with Proton Drive
- For the first playback of each film a connection to Proton that is faster than the film's bitrate

## Good to know

- Want subtitles only for foreign audio? In Jellyfin open **Profile > Subtitles**, set the preferred language and choose **Smart**.
- The disk cache (5 GB by default) holds decrypted parts of your files. Change its size or set it to 0 under **Settings > Playback**.
- Keep **trickplay images** and **chapter image extraction** off for these libraries: they read whole films. The **Add to library** button does this for you.
- The sign-in session is stored on your server, readable only by the Jellyfin user. Choose `pass` in the expert settings to encrypt it.
- While seeking, block checksums and the uploader signature are not verified (an SDK limitation). The data is still decrypted with your keys.
- Very old uploads without recorded block sizes cannot be streamed. Upload them again.
- Proton has announced a new cryptographic model around the turn of 2026/2027. After that change, update Protonfin.

## Troubleshooting

| Problem | What to do |
| --- | --- |
| The helper cannot be installed | Your server must reach github.com. Otherwise download `protonfin-bridge-linux-…` from the [releases](https://github.com/StrongeGurke/Protonfin/releases), `chmod +x` it, and set its path under **Settings > Expert settings**. |
| "Needs attention" at the top | Open **Settings > Expert settings > Log**. |
| Port 8765 is already used | Change the local port in the expert settings, then **Update now**. |
| Playback stutters | Run **Test speed**. If it is below the film's bitrate, the connection to Proton is the limit. |
| A film shows no duration | Run the scheduled task **Read media info of Proton Drive files**. |

## Other modes (not recommended)

Under **Other modes** the plugin still offers **Mirror** (download copies with the official Proton Drive CLI) and an **rclone mount** (rclone's Proton backend is unofficial and in beta). See [docs/OTHER_MODES.md](docs/OTHER_MODES.md).

## Security and privacy

No telemetry. The plugin only talks to Proton, and to this GitHub repository to download the helper. All plugin endpoints require a Jellyfin administrator. See [SECURITY.md](SECURITY.md) and [docs/PRIVACY.md](docs/PRIVACY.md).

## More

[FAQ](docs/FAQ.md) · [Docker](docs/DOCKER.md) · [Architecture](docs/ARCHITECTURE.md) · [Testing](docs/TESTING.md) · [Roadmap](docs/ROADMAP.md) · [Contributing and building](CONTRIBUTING.md)

## License

[GNU General Public License v3.0](LICENSE). Provided "as is", without warranty. Third party components are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). "Proton" and "Proton Drive" are trademarks of Proton AG.
