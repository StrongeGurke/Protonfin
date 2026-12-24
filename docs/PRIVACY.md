# Privacy

Protonfin is a plugin that runs on your own server. It has no telemetry, no analytics, and no accounts. It does not contact any server of its own.

## What the plugin stores

- Your settings, in Jellyfin's plugin configuration.
- Mirror manifests and sync history (file paths and sizes, timestamps, counts) in the plugin's data folder.
- Mirrored files in the mirror folder and cached files in the cache folder. These are decrypted copies of your Proton Drive content.
- Native mode keeps a disk cache of parts of your files in `protonfin` inside Jellyfin's cache folder, decrypted and readable only by the Jellyfin user. File names there are hashes. Signing out empties it, and a size of 0 switches it off.

## What the plugin does not store

- Your Proton password. The Proton Drive CLI and rclone keep their own sessions in their own locations. The Native mode bridge keeps its session and encrypted caches in the plugin data folder (`bridge-data`), next to `bridge-secrets`, which holds the random keys that protect the local bridge.

## Network traffic

All traffic to Proton is made by the Protonfin bridge, the Proton Drive CLI, or rclone. The plugin only talks to the bridge on the same machine. The bridge sends no metrics or crash reports. The settings page links to this project's pages on GitHub only if you click those links.

## Logs and diagnostics

Links, tokens, and passwords are hidden in plugin logs and reports by default. The diagnostics you can create from the plugin page contain versions and non-sensitive settings only. Review them before sharing.

## Your responsibilities

Mirrored and cached files, including the disk cache of Native mode, are unencrypted on your server's disk. Protect the server, use disk encryption where appropriate, and restrict access to the mirror, cache, and rclone config folders.
