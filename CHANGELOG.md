# Changelog

All notable changes to this project are documented here.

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
