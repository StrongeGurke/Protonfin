# Changelog

All notable changes to this project are documented here.

## [1.3.1]

- Fixed: on Android TV, pressing play did nothing: no picture and no error message. Players now get every file that needs no repackaging the same way as a file on the server.

## [1.3.0]

Quieter when nobody is watching.

- **Only your library counts.** Uploads elsewhere in Proton Drive, such as backups, no longer start a library update. Until now every change in the account did.
- **No needless updates.** While Proton Drive is followed and reports no change, the hourly update is skipped. A full check still runs every 6 hours, and **Update now** always runs.
- **Memory is given back.** After 10 minutes without playback the helper empties its memory cache. Starts stay fast because of the disk cache.
- **New settings** under Settings, Resource use: when memory is freed, how often a full check runs, and how many new files are inspected at the same time. The defaults are the recommended values.

## [1.2.0]

Exact skipping, real downloads and safer updates.

- **Skipping lands where you want it.** Browsers and some TVs get MKV films repackaged by Jellyfin. For cloud files Jellyfin used to guess where a segment may start. Protonfin now reads the key frame index of each film (usually less than a megabyte) and hands it to Jellyfin, as if the file were local. Films that are already in your library are indexed in the background.
- **Downloads give you the film.** "Download" in Jellyfin used to hand out the tiny `.strm` file. It is now the original file, resumable, with its real name and only for users who may see it.
- **Protection against mass removals.** When more than 30 % of a folder goes missing at once, the entries stay for 6 hours, in case Proton Drive only had a hiccup. One click removes them right away.
- **Replaced videos are noticed.** Upload a better version under the same name and Jellyfin reads its duration, resolution and tracks again.
- **Faster updates.** Folders are listed and media info is read in parallel, with room left for whoever is watching.
- Library files are written in one step, so an interrupted update never leaves half a file behind.
- The plugin page no longer loads the whole library from the database every few seconds.
- If the helper is interrupted in the middle of a relayed file, players notice and continue instead of taking the rest for the end.

## [1.1.0]

Faster to start, and it keeps itself up to date.

- **Instant start.** The first seconds of films and episodes are kept on your server: what you are in the middle of first, then favorites and new arrivals. Opening a film's page prepares it too.
- **Disk cache** (5 GB by default, set it to 0 to switch it off). Rewinding, rewatching and resuming are served from your server, also after a restart. It is stored unencrypted in Jellyfin's cache folder.
- **New files appear by themselves**, usually within about a minute. The bridge follows Proton Drive events; the hourly update stays as a safety net.
- **Faster updates.** Only new and removed files are looked at instead of scanning every library.
- **Now streaming** on the plugin page: what plays, at what speed, and how much came from the cache.
- **Alerts** in Jellyfin's activity log when Protonfin is signed out of Proton or the helper is not running.
- Fixed: a failed "Proton Drive CLI not found" sync every night on servers that only stream.
- Fixed: an update no longer fails when the helper restarts while folders are being listed.

## [1.0.3]

- The dashboard shows the plugin image and the developer, also after installing from a zip file.

## [1.0.2]

- Fix a CodeQL code scanning alert about path escaping in the folder browser.
- English only README, and release notes taken from this changelog.

## [1.0.1]

- Watch history migration also matches folders whose names contain characters such as a colon.

## [1.0.0]

First stable release. Native streaming is now the recommended way.

- New guided setup in four steps, in German and English, with a new design.
- One click installation of the bridge with a checksum pinned in the plugin; it is updated together with the plugin.
- Folders are added to existing or new libraries from the plugin page, with cloud friendly options.
- Duration, resolution and tracks are read after each update.
- Watch history, favorites, date added and collections can be migrated from mounted or downloaded folders.
- Music streams natively.
- The next episode is preloaded while one plays.
- Faster bridge: open readers are reused between blocks, more read ahead.
- Speed test on the plugin page.
- Mirror and the rclone mount moved to "Other modes (not recommended)".

## [0.5.0] - Beta

- New Native mode: plays directly from Proton Drive through the Protonfin bridge, a small local service built on Proton's own Drive SDK and the sign-in code of the official CLI. No rclone, no FUSE, no full downloads.
- The bridge reads 4 MiB blocks on demand, reads ahead in parallel, keeps a memory cache, supports seeking, and follows Proton Drive events instead of rescanning.
- Libraries contain .strm files plus real copies of subtitles, NFO files, and artwork. Jellyfin relays the stream, so the bridge never needs to be reachable from the network.
- New scheduled task "Update Proton Drive streaming library" (hourly).
- New end to end test for Native mode (tests/e2e/native.py) and unit tests for the stream server.

## [0.4.0] - Beta

- Much faster mirroring: files from the same Proton Drive folder are downloaded in one Proton Drive CLI call instead of one call per file. Failed files are retried one by one. The batch size is configurable.
- New option for where the Proton Drive CLI keeps its cache and session files (CLI default, plugin data folder, or a custom folder). The plugin data folder makes Docker setups simpler because everything stays on one persistent volume.
- The CLI check now recommends version 0.9.0 or newer.
- Documentation: current status of the Proton Drive CLI and SDK, and what it means for streaming (see docs/ROADMAP.md).

## [0.3.2] - Beta

- Fixed: every download took up to 5 seconds longer than needed because the watchdog kept running after the Proton Drive CLI had finished. Small files, subtitles, and artwork now download without that delay.
- Test kit: new checks for browsing, the sign-in flow, a missing CLI, and the sync speed.

## [0.3.1] - Beta

- The settings page now works whatever letter case the Jellyfin server uses for JSON property names (needed for Jellyfin 12).
- Test kit: tolerant of JSON letter case, setup wizard retries, `--dotnet` and `--label` options, and a single command (`tests/e2e/agent-run.sh`) that tests everything and prints one summary.

## [0.3.0] - Beta

- Tabbed settings page with overview, live status, sync history, activity logs, and diagnostics.
- Design options: theme, accent color, density, corner radius, layout, first tab, help texts, size units, time format, refresh interval, log size.
- More options: exclude patterns, minimum file size, keep modification time, retries, sync after startup, history length, mount permissions, mount retries, clear cache.
- Security: filtered environment for child processes, hidden secrets in logs and reports, extra rclone arguments can no longer weaken the read-only mount, warning for readable rclone config files.
- Export and import of settings.
- Plugin icon, release checksums, build provenance attestations, least privilege release workflow.
- Isolated end to end test kit and documentation (FAQ, privacy, architecture, testing).

## [0.2.0] - Beta

- New Stream mode: mounts Proton Drive read only through rclone so Jellyfin can play directly from the cloud.
- Cache options for Stream mode: full, minimal, or no cache, with size, age, read ahead, buffer, folder listing cache, and request rate limit.
- Managed mount: automatic mount at startup, remount with backoff, cleanup of stale mounts, unmount on shutdown.
- Plugin page: rclone check, remote test, mount controls, status and log.
- Docker guide with an example image and compose file for both modes.
- Repository hardening: grouped Dependabot updates, workflow timeouts and concurrency, manifest validation, support and ownership files.

## [0.1.0] - Beta

- First public beta release.
- Mirror selected Proton Drive folders into local folders that can be used as Jellyfin libraries.
- Sign in, browse Proton Drive, and configure folders from the Jellyfin dashboard.
- Scheduled and manual sync, dry run, cancel, extension filter, size limit, optional deletion of removed files.
- Support for Jellyfin 12.x and 10.11.x.
