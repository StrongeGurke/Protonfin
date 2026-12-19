# Protonfin

[![Build](https://github.com/StrongeGurke/Protonfin/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/StrongeGurke/Protonfin/actions/workflows/build.yml)
[![License: GPL v3](https://img.shields.io/badge/license-GPL--3.0-blue.svg)](LICENSE)
![Status: beta](https://img.shields.io/badge/status-beta-orange.svg)
![Jellyfin 12.x and 10.11.x](https://img.shields.io/badge/Jellyfin-12.x%20%7C%2010.11.x-00a4dc.svg)

> **Beta software.** Protonfin is in an early beta. Expect rough edges, back up anything that matters, and please report problems in the issue tracker.

Protonfin is a Jellyfin plugin that mirrors the Proton Drive folders you choose onto your Jellyfin server, so Jellyfin can index and stream them like any other library. It uses the official Proton Drive CLI for all communication with Proton.

> **Unofficial project.** Protonfin is an independent, community-made plugin. It is not affiliated with, endorsed by, or supported by Proton AG or the Jellyfin project. "Proton" and "Proton Drive" are trademarks of Proton AG. "Jellyfin" is a trademark of its respective owners. These names are used only to describe what the plugin works with.

## Features

- Configure everything in the Jellyfin dashboard, no config files needed
- Sign in with Proton from the plugin page (browser based, the plugin never sees your password)
- Browse your Proton Drive from the settings page and pick folders to mirror with one click
- Incremental sync: only new or changed files are downloaded
- Scheduled sync through Jellyfin's Scheduled Tasks (daily at 03:00 by default), plus "Sync now", "Dry run" and "Cancel"
- Filter by file extension (video, audio, subtitles, artwork and NFO files by default)
- Optional removal of local files that were deleted in Proton Drive, with safety checks against mass deletion
- Optional size limit for the local mirror
- Gentle on Proton: sequential downloads with a configurable pause between requests
- Automatic library scan after a sync that changed files
- Stalled downloads are detected and retried
- Works with Jellyfin 12.x and 10.11.x

## How it works

Proton Drive is end-to-end encrypted, so Jellyfin cannot read it directly. Protonfin runs the official Proton Drive CLI on your server, downloads the selected folders (decrypted by the CLI) into a local mirror folder, and keeps that mirror up to date. You then add the mirrored folders as normal Jellyfin libraries.

This means:

- Mirrored files use disk space on your Jellyfin server.
- Mirrored files are stored **unencrypted** on that disk. Protect the server and the mirror folder accordingly.
- Protonfin is one-way (Proton Drive to Jellyfin). It never uploads or changes anything in your Proton Drive.

## Requirements

- Jellyfin 12.x or 10.11.x
- The official Proton Drive CLI installed on the Jellyfin server, see [Proton's CLI page](https://proton.me/support/drive-cli)
- A Proton account with access to Proton Drive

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

## Setup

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

## Credential storage

The CLI stores its sign-in session itself. Protonfin never stores your Proton password or session.

| Setting | Meaning |
| --- | --- |
| System keychain | The CLI default. Needs a desktop keychain, which most servers and containers do not have. |
| pass | Uses the `pass` password manager with GPG. Needs `pass` and `gpg` installed and initialised for the Jellyfin user. |
| Plain file | Stores the session in an unencrypted file. Easiest on headless servers and containers, but anyone who can read that file can access your Proton Drive. Restrict its permissions. |

You can pass additional environment variables to the CLI on the plugin page, one `NAME=value` per line.

## Docker

The official Jellyfin image does not contain the Proton Drive CLI. Typical approach:

1. Download the Linux CLI binary from Proton and make it executable.
2. Mount it into the container, for example `/usr/local/bin/proton-drive:/usr/local/bin/proton-drive:ro`.
3. Make sure the CLI can run inside the container: `docker exec <container> proton-drive version`.
4. In Protonfin, choose **Plain file** as the credential store (containers rarely provide a keychain) and set an extra environment variable such as `HOME=/config/protonfin-home` so the session lives on a persistent volume. Create that folder and make sure the Jellyfin user can write to it.
5. Mount the mirror folder on persistent storage. The default is inside Jellyfin's data folder, which is normally already persistent.

## Configuration reference

| Option | Description |
| --- | --- |
| Path to the proton-drive executable | Full path or a name on the `PATH`. |
| Credential store | Where the CLI keeps its session. |
| Extra environment variables | Passed to every CLI call. |
| Mirror folder | Where files are mirrored. Empty uses a folder inside Jellyfin's data folder. |
| Folders to mirror | Pairs of local folder name and Proton Drive path. Entries can be disabled without deleting them. |
| File extensions | Comma separated list, or `*` for everything. |
| Delete removed files | Removes local files that no longer exist in Proton Drive. Only files downloaded by Protonfin are ever deleted. |
| Scan libraries after sync | Starts a Jellyfin library scan when a sync changed files. |
| Pause between requests | Milliseconds to wait between CLI calls. |
| Stall timeout | Stops a download that makes no progress for this many minutes. |
| Maximum mirror size | Stops downloading once the mirror reaches this size (GB). |

Changing the extension list affects deletion: if you remove an extension and deletion is enabled, previously mirrored files with that extension are removed on the next sync.

## Security and privacy

- Protonfin has no telemetry and sends no data anywhere except through the official Proton Drive CLI to Proton.
- The plugin API endpoints and settings page require a Jellyfin administrator. The path of the CLI executable and the extra environment variables are run on the server with the permissions of the Jellyfin process, so only trust administrators with this plugin.
- Folder names coming from Proton Drive are sanitised and files can never be written outside the mirror folder.
- Mirrored files are decrypted on disk. Use disk encryption and proper permissions if that matters to you.
- The sign-in link shown on the plugin page is sensitive. Only open it yourself and never share it.

To report a vulnerability, see [SECURITY.md](SECURITY.md). For general help, see [SUPPORT.md](SUPPORT.md).

## Fair use of Proton's services

Protonfin makes one CLI call per Proton Drive folder and one per downloaded file, one at a time, with a configurable pause. Please keep your sync set reasonable, avoid running syncs more often than necessary, and follow Proton's terms of service. You are responsible for how you use your Proton account and for having the rights to the media you stream.

## Limitations

- One-way sync only. No uploads, no write back.
- Mirrored files take up local disk space.
- Only regular Proton Drive folders are supported (not Proton Photos albums or the trash).
- The first sync of a large library takes a while because every file is downloaded.
- Proton may change the CLI or its protocol at any time. If sync suddenly fails after a Proton update, update the CLI.
- The plugin has been tested mainly on Linux.

## Troubleshooting

**"Proton Drive CLI not found"**: check the path on the plugin page and that the Jellyfin user can execute the file. In Docker, make sure the binary is mounted and compatible with the container.

**"Not signed in" after signing in**: the CLI could not save the session. Choose a different credential store, and make sure its storage location is writable and persistent.

**Sign-in link does not appear**: run `proton-drive auth login` manually as the Jellyfin user to see the CLI's own output, then check the Jellyfin log.

**Files are mirrored but not visible in Jellyfin**: add the mirrored sub folders as libraries and run a library scan.

**Downloads stall or fail repeatedly**: increase the pause between requests, check your network, and update the CLI.

**Plugin shows as not supported after a Jellyfin upgrade**: Jellyfin 12 needs the Jellyfin 12 build. Update Protonfin from the catalog.

When asking for help, include the Protonfin, Jellyfin and CLI versions and the sync log from the plugin page. Remove anything private first.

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
