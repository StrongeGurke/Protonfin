# Privacy

Protonfin is a plugin that runs on your own server. It has no telemetry, no analytics, and no accounts. It does not contact any server of its own.

## What the plugin stores

- Your settings, in Jellyfin's plugin configuration.
- Mirror manifests and sync history (file paths and sizes, timestamps, counts) in the plugin's data folder.
- Mirrored files in the mirror folder and cached files in the cache folder. These are decrypted copies of your Proton Drive content.

## What the plugin does not store

- Your Proton password, session, or tokens. The Proton Drive CLI and rclone keep their own sessions in their own locations.

## Network traffic

All traffic to Proton is made by the Proton Drive CLI or by rclone. Protonfin itself makes no network requests. The settings page links to this project's pages on GitHub only if you click those links.

## Logs and diagnostics

Links, tokens, and passwords are hidden in plugin logs and reports by default. The diagnostics you can create from the plugin page contain versions and non-sensitive settings only. Review them before sharing.

## Your responsibilities

Mirrored and cached files are unencrypted on your server's disk. Protect the server, use disk encryption where appropriate, and restrict access to the mirror, cache, and rclone config folders.
