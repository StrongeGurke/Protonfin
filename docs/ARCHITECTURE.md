# Architecture

Protonfin is a Jellyfin plugin written in C#. It has three independent features that share the settings page and some infrastructure.

## Components

- **Plugin and settings page** (`Plugin.cs`, `Configuration/`): registers the plugin, stores settings, and serves the embedded administration page.
- **API controller** (`Api/ProtonfinController.cs`): administrator-only endpoints used by the settings page (status, sync, mount, tests, history, diagnostics).
- **Mirror** (`Services/SyncEngine.cs`, `ProtonDriveClient.cs`, `CliRunner.cs`, `ListingParser.cs`): walks the selected Proton Drive folders with the Proton Drive CLI, downloads new and changed files one at a time into a temporary folder, verifies them, and moves them into the mirror. A manifest tracks what was downloaded so deletion only affects tracked files.
- **Stream** (`Services/MountManager.cs`, `MountHostedService.cs`, `MountArguments.cs`, `MountProbe.cs`): starts and supervises a read-only `rclone mount`, removes stale mounts, retries with backoff, and unmounts on shutdown.
- **Native** (`bridge/`, `Services/Bridge*.cs`, `NativeSync*.cs`, `Api/NativeController.cs`, `Api/PlaybackInfoFilter.cs`): the bridge (TypeScript, compiled with Bun against the Proton Drive SDK) serves signed per file links with HTTP range support on the loopback interface. The plugin supervises it, writes .strm libraries, and tells players to have Jellyfin relay the stream. The bridge keeps a disk cache (`diskCache.ts`) that `InstantStartService` fills with the starts of files, and counts Proton Drive events so that `ChangeWatcherService` can update the libraries soon after an upload. Only events in folders that an update listed count (`changeFilter.ts`), and while there are none `UpdateState` lets the hourly update rest. `SeekIndexService` reads the key frame index of MKV files (`MatroskaIndex`) through the bridge and stores it with Jellyfin's `IKeyframeRepository`, because Jellyfin only reads it from local files. `StreamFileFilter` replaces a `.strm` that Jellyfin is about to send (music, downloads) with the file behind it, after Jellyfin's own permission checks. `RemovalGuard` keeps entries when unusually many vanish at once. Data flow: player, Jellyfin, bridge, Proton Drive.
- **Scheduling**: a Jellyfin scheduled task for the mirror sync and hosted services for the mount watchdog and the optional startup sync.
- **Safety helpers**: `PathSafety` (sanitising names, keeping writes inside the mirror), `LogRedactor`, `ProcessEnvironment` (filtered environment for child processes), `GlobMatcher`, `CacheCleaner`.

## Data flow

Mirror: Jellyfin scheduled task or button, then `SyncEngine`, then the Proton Drive CLI, then files in the mirror folder, then a Jellyfin library scan.

Stream: `MountHostedService` or button, then `MountManager`, then `rclone mount` (FUSE), then Jellyfin reads the mount folder like a local disk.

## State

Settings are stored by Jellyfin in the plugin configuration. Manifests and sync history are JSON files in the plugin's data folder. Nothing else is persisted. Credentials are never stored by the plugin; the Proton Drive CLI and rclone keep their own sessions.

## Compatibility

The project builds against Jellyfin 12 (.NET 10) and Jellyfin 10.11 (.NET 9). The plugin version has a different last number for each generation so that a server upgrading from 10.11 to 12 is offered the correct build.
