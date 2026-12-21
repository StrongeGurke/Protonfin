# FAQ

**Is this official?** No. Protonfin is an independent community project. It is not affiliated with Proton AG, the rclone project, or the Jellyfin project.

**Why does it not stream natively without rclone?** Proton Drive is end-to-end encrypted. Proton's own CLI can only download whole files, and Proton's SDK does not provide a way for third parties to sign in. Stream mode therefore uses rclone, which can read files on demand. Proton's SDK recently gained seekable reads for video playback, so native streaming may become possible in the future. See the [roadmap](ROADMAP.md).

**Does it upload or change anything in my Proton Drive?** No. Mirror only downloads, and the Stream mount is read only.

**Which mode should I use?** Mirror is the safer and more robust choice if you have the disk space. Use Stream if you do not want a full copy on your server.

**Where are my files stored?** In the mirror folder (Mirror) or the cache folder (Stream), on your server, unencrypted. See [PRIVACY.md](PRIVACY.md).

**Can Proton block me?** Stream mode uses an unofficial integration. Proton may rate limit or block it. Mirror uses Proton's own CLI. Keep request rates low and follow Proton's terms.

**Does it work with Jellyfin 10.11?** Yes. Jellyfin 12.x and 10.11.x are supported.

**Where do I report a problem?** Open an issue and attach the diagnostics from the plugin page (Overview, Tools). Security problems go through [SECURITY.md](../SECURITY.md).
