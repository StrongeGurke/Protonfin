<p align="center"><img src="assets/icon.svg" alt="Protonfin icon" width="112"></p>

# Protonfin

[![Build](https://github.com/StrongeGurke/Protonfin/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/StrongeGurke/Protonfin/actions/workflows/build.yml)
[![License: GPL v3](https://img.shields.io/badge/license-GPL--3.0-blue.svg)](LICENSE)
![Status: beta](https://img.shields.io/badge/status-beta-orange.svg)
![Jellyfin 12.x and 10.11.x](https://img.shields.io/badge/Jellyfin-12.x%20%7C%2010.11.x-00a4dc.svg)

> **Beta software.** Protonfin is in an early beta. Expect rough edges, back up anything that matters, and please report problems in the issue tracker.

Protonfin is a Jellyfin plugin that brings Proton Drive into Jellyfin. It offers three ways to do it:

- **Native streaming (new in 0.5.0):** plays directly from Proton Drive through the Protonfin bridge, built on Proton's own Drive SDK. No rclone, no FUSE, no full downloads.
- **Mirror:** downloads the Proton Drive folders you choose to your server with the official Proton Drive CLI and keeps them in sync.
- **Stream:** mounts Proton Drive through rclone so Jellyfin plays files directly from the cloud, with an optional local cache.

> **Unofficial project.** Protonfin is an independent, community-made plugin. It is not affiliated with, endorsed by, or supported by Proton AG, the rclone project, or the Jellyfin project. "Proton" and "Proton Drive" are trademarks of Proton AG. "Jellyfin" and "rclone" are trademarks of their respective owners. These names are used only to describe what the plugin works with.

## Features

- Everything is configured in the Jellyfin dashboard, no config files needed
- **Mirror:** sign in with Proton from the plugin page (browser based, the plugin never sees your password), browse your Proton Drive and pick folders with one click, incremental sync, scheduled sync, optional sync after startup, dry run, extension filter, exclude patterns, minimum file size, size limit, retries, optional removal of deleted files with safety checks
- **Stream:** managed read-only rclone mount, mounted automatically when Jellyfin starts, remounted if it stops, cleaned up on shutdown, stale mounts removed automatically
- **Cache options:** full disk cache (recommended), minimal cache, or no cache, with size limit, age limit, read ahead, buffer, folder listing cache, request rate limit, and a button to clear the cache
- **Security:** administrator-only API, read-only mount that extra arguments cannot weaken, filtered environment for child processes, hidden links and secrets in logs, path sanitising, safe deletion rules
- **Insight:** overview with live status, sync history, activity logs, test buttons for the CLI, rclone and your remote, one click diagnostics without secrets
- **Design options:** tabbed or single page layout, light, dark, or Jellyfin theme, accent color, density, corner radius, optional help texts, size units, time format, log size, refresh interval
- **Settings tools:** export and import your settings (without environment variables)
- Works with Jellyfin 12.x and 10.11.x

## Setup: Native mode

Native mode runs a small program next to Jellyfin, the **Protonfin bridge**. It signs in to Proton in your browser, decrypts only the blocks a player asks for, and serves them to Jellyfin on `127.0.0.1`.

1. **Get the bridge.** Download `protonfin-bridge-linux-x64-baseline` (or `-arm64`) from the [releases page](https://github.com/StrongeGurke/Protonfin/releases) and check it against `SHA256SUMS.txt`, or build it yourself with Docker: `bridge/build-docker.sh bun-linux-x64-baseline`.
2. Put it somewhere Jellyfin can run it, for example `/config/protonfin-bridge`, and `chmod +x` it.
3. Open **Dashboard > Plugins > Protonfin > Native streaming**, tick **Enable native streaming**, enter the path, and save.
4. Click **Sign in with Proton** and open the link.
5. Browse to your media folders, click **[add this folder]**, save, then **Update library now**.
6. Add each sub folder of the library folder shown on the page as a Jellyfin library.

For these libraries turn off **real-time monitoring**, **trickplay** and **chapter image extraction**: they read whole files from the cloud.

What to know:

- Proton does not yet support third-party use of its SDK beyond **personal, non-commercial** projects. The bridge identifies itself honestly as `external-drive-protonfin`.
- Proton has announced a new cryptographic model around the turn of 2026/2027. A bridge built before that change will stop working until it is rebuilt against a newer SDK.
- Block checksums and the uploader signature are not verified while seeking (an SDK limitation). The data is still decrypted with your keys.
- Very old uploads without recorded block sizes cannot be streamed. Upload them again.
- Music is not supported in Native mode. Use Mirror for it.
- The sign-in session is stored unencrypted (readable only by the Jellyfin user) unless you choose `pass`.

## Which mode should I use?

| | Mirror (Proton Drive CLI) | Stream (rclone mount) |
| --- | --- | --- |
| Official Proton tool | Yes | No, rclone's Proton backend is unofficial |
| Disk space | Full copy of selected folders | Only the cache (size is configurable) |
| Playback starts | Immediately, files are local | After the first data arrives from Proton |
| Needs FUSE | No | Yes |
| Works offline | Yes | No |
| Load on Proton | Low (daily sync) | Higher (every playback and library scan) |

If you can spare the disk space, Mirror is the safer and more robust choice. Use Stream when you do not want to keep a full copy on your server.

## How it works

Proton Drive is end-to-end encrypted, so Jellyfin cannot read it directly. Something has to decrypt the files on your server:

- In **Mirror** mode the Proton Drive CLI downloads and decrypts the selected folders into a local mirror folder. You add the mirrored folders as normal Jellyfin libraries.
- In **Stream** mode rclone decrypts files on demand and presents Proton Drive as a read-only folder through FUSE. Jellyfin reads it like a local disk. With the full cache enabled, files are cached on disk while they play so seeking is fast and Proton is asked as little as possible.

Both modes are one way (Proton Drive to Jellyfin). Protonfin never uploads or changes anything in your Proton Drive. Mirrored files and cached files are stored **unencrypted** on your server's disk, so protect it accordingly.

## Requirements

- Jellyfin 12.x or 10.11.x
- A Proton account with access to Proton Drive
- For Mirror: the official Proton Drive CLI (version 0.9.0 or newer recommended), see [Proton's CLI page](https://proton.me/support/drive-cli)
- For Stream: [rclone](https://rclone.org) with a configured Proton Drive remote, plus FUSE on the server (Linux: `/dev/fuse` and `fusermount3`; Docker needs extra settings, see [docs/DOCKER.md](docs/DOCKER.md))

## Installation

1. In Jellyfin, open **Dashboard > Plugins > Repositories** and click **+**.
2. Enter any name (for example `Protonfin`) and this URL:

   ```
   https://raw.githubusercontent.com/StrongeGurke/Protonfin/main/manifest.json
   ```

3. Open **Dashboard > Plugins > Catalog**, find **Protonfin**, and click **Install**.
4. Restart Jellyfin.

Manual installation: download the zip that matches your Jellyfin version from the [releases page](https://github.com/StrongeGurke/Protonfin/releases), extract it into a new folder named `Protonfin` inside Jellyfin's `plugins` directory, and restart Jellyfin.

| Your Jellyfin | Use the build for |
| --- | --- |
| 12.x | `jellyfin-12` |
| 10.11.x | `jellyfin-10.11` |

The plugin repository picks the right build automatically.

## Setup: Stream mode (rclone)

1. **Install rclone** on the machine that runs Jellyfin and make sure FUSE works there.
2. **Create a Proton Drive remote** as the user that runs Jellyfin:

   ```
   rclone config
   ```

   Choose `n` for a new remote, give it a name such as `proton`, pick the `protondrive` storage type, and follow the prompts (username, password, and your 2FA code if enabled). The Proton Drive encryption keys must already exist from a regular login in the browser, otherwise rclone cannot use the account.

   Check that it works: `rclone lsd proton:`
3. Open **Dashboard > Plugins > Protonfin** and scroll to **Stream**.
4. Fill in the path to rclone and the remote to stream, for example `proton:Media`. Pick a cache mode (leave **Full cache** unless you have a reason not to) and set the cache size.
5. Tick **Enable streaming**, click **Save**, then **Check rclone** and **Test remote**.
6. Click **Mount now**. Once it says **Mounted**, add folders inside the mount folder as libraries: **Dashboard > Libraries > Add Media Library**.

With **Mount automatically** enabled the plugin mounts when Jellyfin starts and remounts if rclone stops. If it keeps failing it gives up after a few tries so your Proton account is not hammered with logins. Use **Mount now** to try again.

### Tips for Jellyfin libraries on a cloud mount

Library scans read many files, and every read goes to Proton. To keep the load low:

- Turn off **real-time monitoring** for these libraries.
- Turn off **trickplay image extraction** and **chapter image extraction** for these libraries (they read entire files).
- Keep the scan schedule modest (for example once a day).
- Prefer clean file names so Jellyfin does not need to probe files to identify them.
- Leave the request limit on its default so Proton is not flooded.

The first playback of a file with the full cache downloads the file in the background while you watch. High bitrate files need a fast connection to Proton.

## Setup: Mirror mode (Proton Drive CLI)

1. **Install the Proton Drive CLI** on the machine that runs Jellyfin and make sure the user running Jellyfin can execute it.
2. Open **Dashboard > Plugins > Protonfin**.
3. Enter the path to the `proton-drive` executable (leave the default if it is on the `PATH`).
4. Choose where the CLI keeps its session (see [Credential storage](#credential-storage)).
5. Click **Save**, then **Sign in with Proton** and follow the link that appears.
6. Click **Check CLI and sign-in**. You should see a connected message.
7. Use **Browse Proton Drive** to find your folders, click **[mirror this folder]**, and adjust the local folder name if you like. Click **Save**.
8. Click **Dry run** to see what would be downloaded, then **Sync now**.
9. Add the mirrored sub folders as libraries: **Dashboard > Libraries > Add Media Library**, and choose the folder shown on the plugin page, for example `<mirror folder>/Movies`. Add each sub folder as its own library. Do not add the mirror folder itself.

From then on the scheduled task keeps the mirror up to date. You can change the schedule under **Dashboard > Scheduled Tasks > Protonfin**.

### Credential storage

The CLI stores its sign-in session itself. Protonfin never stores your Proton password or session.

| Setting | Meaning |
| --- | --- |
| System keychain | The CLI default. Needs a desktop keychain, which most servers and containers do not have. |
| pass | Uses the `pass` password manager with GPG. Needs `pass` and `gpg` installed and initialised for the Jellyfin user. |
| Plain file | Stores the session in an unencrypted file. Easiest on headless servers and containers, but anyone who can read that file can access your Proton Drive. Restrict its permissions. |

You can pass additional environment variables to the CLI on the plugin page, one `NAME=value` per line. With the **plugin data folder** option for the CLI data, the cache and (for the plain file store) the session live in one folder managed by the plugin, which is the simplest choice for servers and Docker.

## Docker

The official Jellyfin image contains neither the Proton Drive CLI, nor rclone, nor FUSE. See [docs/DOCKER.md](docs/DOCKER.md) for a ready to use example for both modes.

## Configuration reference

### Mirror

| Option | Description |
| --- | --- |
| Path to the proton-drive executable | Full path or a name on the `PATH`. |
| Credential store | Where the CLI keeps its session. |
| CLI data folder | Where the CLI keeps its cache and session files: its own default, the plugin data folder (recommended for Docker), or a custom folder. |
| Extra environment variables | Passed to every CLI call. |
| Mirror folder | Where files are mirrored. Empty uses a folder inside Jellyfin's data folder. |
| Folders to mirror | Pairs of local folder name and Proton Drive path. Entries can be disabled without deleting them. |
| File extensions | Comma separated list, or `*` for everything. |
| Delete removed files | Removes local files that no longer exist in Proton Drive. Only files downloaded by Protonfin are ever deleted. |
| Scan libraries after sync | Starts a Jellyfin library scan when a sync changed files. |
| Exclude patterns | Wildcard rules for files and folders that should not be mirrored. |
| Minimum file size | Skips files smaller than this, for example samples. |
| Keep modification time | Sets the original modification time on downloaded files. |
| Sync after startup | Runs a sync a few minutes after Jellyfin starts. |
| Pause between requests | Milliseconds to wait between CLI calls. |
| Batch size | How many files from the same folder are downloaded in one CLI call. Use 1 to download file by file. |
| Retries | How often a failed download is retried. |
| Stall timeout | Stops a download that makes no progress for this many minutes. |
| Maximum mirror size | Stops downloading once the mirror reaches this size (GB). |

Changing the extension list affects deletion: if you remove an extension and deletion is enabled, previously mirrored files with that extension are removed on the next sync.

### Advanced

| Option | Description |
| --- | --- |
| Environment for child processes | Filtered (default) passes only what the tools need and keeps other Jellyfin secrets out. |
| Hide secrets in logs | Hides links, tokens, and passwords in logs and reports. |
| Sync reports to keep | Length of the sync history. |

### Appearance

Theme, accent color, density, corner radius, layout (tabs or one long page), first tab, help texts, confirmations, size units, time format, refresh interval, and log size can be changed on the Appearance tab. Changes preview live and are saved with the other settings.

### Stream

| Option | Description |
| --- | --- |
| Enable streaming | Turns the Stream feature on. |
| rclone executable and config file | Path to rclone and, optionally, a specific rclone config file. |
| rclone remote | The remote and folder to stream, for example `proton:Media`. |
| Mount folder | Empty folder where Proton Drive appears. Empty uses a folder inside Jellyfin's data folder. |
| Mount automatically | Mount on startup and remount after failures. |
| Cache mode | Full (recommended), minimal, or none. |
| Cache folder, size, age | Where the cache lives, how large it may grow, and how long files are kept. |
| Read ahead and buffer | How much data rclone fetches ahead of playback. |
| Folder listing cache | How long folder listings are remembered, which reduces requests to Proton. |
| Requests per second | Upper limit for requests to Proton (0 means unlimited). |
| Allow other users, umask | Mount permissions. |
| Automatic retries | How often a failed mount is retried before the plugin waits for you. |
| Extra environment variables and arguments | Advanced rclone settings. The mount always stays read only, and arguments that would change that, enable remote control, or daemonize are ignored. |

## Security and privacy

- Protonfin has no telemetry and sends no data anywhere except through the Proton Drive CLI or rclone to Proton.
- The plugin API endpoints and settings page require a Jellyfin administrator. The paths of the CLI and rclone and the extra environment variables and arguments are run on the server with the permissions of the Jellyfin process, so only trust administrators with this plugin.
- Folder names coming from Proton Drive are sanitised and Mirror can never write outside the mirror folder. The Stream mount is read only.
- Mirrored files and cached files are decrypted on disk. Use disk encryption and proper permissions if that matters to you.
- rclone keeps your Proton login in its config file. Its password obfuscation is not encryption, so protect that file (for example with rclone's config password feature) and never share it.
- The sign-in link shown for Mirror is sensitive. Only open it yourself and never share it.

To report a vulnerability, see [SECURITY.md](SECURITY.md). For general help, see [SUPPORT.md](SUPPORT.md).

## Fair use of Proton's services

Proton asks third party tools to be gentle: avoid polling and frequent recursive traversals, respect rate limits, and identify honestly.

- Mirror makes one CLI call per Proton Drive folder and one per downloaded file, one at a time, with a configurable pause. Keep your sync set reasonable and avoid syncing more often than necessary.
- Stream limits requests per second and caches folder listings and file data. Follow the library tips above so scans do not create unnecessary traffic.
- You are responsible for how you use your Proton account, for following Proton's terms of service, and for having the rights to the media you stream.

### About rclone's Proton Drive backend

Stream mode relies on rclone's Proton Drive backend. rclone documents it as beta and notes that it is built from the open source clients and observed traffic because Proton does not publish a Drive API for it. It is not supported by Proton. Proton's developer guidelines for third party apps require third party apps to identify themselves honestly and not pose as official clients. Check rclone's current behavior and Proton's terms before relying on Stream mode. Proton may rate limit or block accounts at any time, and the backend may stop working after changes on Proton's side. Mirror mode, which uses Proton's own CLI, does not have this particular risk.

## Limitations

- One-way only. No uploads, no write back.
- Mirror needs disk space for the selected folders. Stream needs disk space for the cache.
- Stream needs FUSE, and playback depends on your connection to Proton. Files that are not cached yet start slower than local files.
- Only regular Proton Drive folders are supported (not Proton Photos albums or the trash).
- The first mirror sync of a large library takes a while because every file is downloaded.
- Proton may change the CLI or its protocol at any time. Proton has announced a change to its cryptographic model, and clients may stop working until they are updated. If something suddenly fails after a Proton update, update the CLI or rclone.
- Mainly tested on Linux.

## Troubleshooting

### Mirror

**"Proton Drive CLI not found"**: check the path on the plugin page and that the Jellyfin user can execute the file. In Docker, make sure the binary is mounted and compatible with the container.

**"Not signed in" after signing in**: the CLI could not save the session. Choose a different credential store, and make sure its storage location is writable and persistent.

**Sign-in link does not appear**: run `proton-drive auth login` manually as the Jellyfin user to see the CLI's own output, then check the Jellyfin log.

**Downloads stall or fail repeatedly**: increase the pause between requests, check your network, and update the CLI.

### Stream

**"FUSE was not found"**: install FUSE (`fuse3`) and make sure `/dev/fuse` exists. In Docker, add the device and capability described in [docs/DOCKER.md](docs/DOCKER.md).

**"The mount folder is not empty"**: choose a dedicated empty folder as the mount folder.

**Mount fails with a remote or config error**: run `rclone lsd <remote>` as the user that runs Jellyfin. If it fails there, fix the rclone config first (a Proton login with 2FA must be done in `rclone config`). If rclone uses a different config file, set it on the plugin page.

**Mount keeps failing**: after a few automatic retries the plugin stops trying. Fix the problem, then click **Mount now**.

**Playback is slow to start or stutters**: use the full cache, increase read ahead, make sure the cache folder is on a fast disk with enough space, and check your connection.

**Files are visible but a library scan finds nothing**: add folders inside the mount as libraries and run a scan. Make sure the mount shows as **Mounted**.

### General

**Plugin shows as not supported after a Jellyfin upgrade**: Jellyfin 12 needs the Jellyfin 12 build. Update Protonfin from the catalog.

When asking for help, include the Protonfin, Jellyfin, and CLI or rclone versions and the log from the plugin page. Remove anything private first.

## More documentation

- [FAQ](docs/FAQ.md)
- [Privacy](docs/PRIVACY.md)
- [Architecture](docs/ARCHITECTURE.md)
- [Docker setup](docs/DOCKER.md)
- [Roadmap and Proton tooling status](docs/ROADMAP.md)
- [Testing](docs/TESTING.md)

## Building from source

Requirements: .NET SDK 10 (for Jellyfin 12) or .NET SDK 9 (for Jellyfin 10.11).

```
dotnet build src/Jellyfin.Plugin.Protonfin -c Release -p:JellyfinAbi=12
dotnet build src/Jellyfin.Plugin.Protonfin -c Release -p:JellyfinAbi=10.11
```

See [CONTRIBUTING.md](CONTRIBUTING.md) for the release process.

## License

Protonfin is licensed under the [GNU General Public License v3.0](LICENSE). Jellyfin plugins link against GPL licensed Jellyfin libraries, so the compiled plugin is distributed under the GPL as well.

The software is provided "as is", without warranty of any kind. See the license for details. Third party components are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
