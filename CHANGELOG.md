# Changelog

All notable changes to this project are documented here.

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
