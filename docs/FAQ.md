# FAQ

**Is this official?** No. Protonfin is an independent community project. It is not affiliated with Proton AG or the Jellyfin project.

**Does it download my films?** No. Only the parts a player asks for are read, decrypted in memory and passed to Jellyfin. Subtitles, NFO files and artwork are small and are stored next to the library entries.

**What quality do I get?** The original file. Jellyfin only transcodes when a player cannot play the format or you limit the bitrate.

**Does it upload or change anything in my Proton Drive?** No.

**I used an rclone mount before. Do I lose my watch history?** No. Add the streaming folder to the library, wait for the scan, then use **Switching from a mounted or downloaded folder** on the Start tab. Preview first. Afterwards remove the old folder from the library.

**Many entries "went missing" and were kept. What now?** Protonfin waits 6 hours before it removes more than 30 % of a folder at once. If you deleted them on purpose, click **Remove them now** on the plugin page.

**Is skipping exact?** For MKV files yes, as soon as their index has been read, which happens after an update or when you open a film's page. Other formats behave as before.

**Does music work?** Yes. Audio files are streamed like videos.

**Can Proton block me?** The bridge uses Proton's own SDK and identifies itself honestly, but third-party use is only supported for personal, non-commercial projects, and Proton can change its rules. Follow Proton's terms.

**Where is my data?** The sign-in session and the SDK cache are in the plugin data folder on your server. See [PRIVACY.md](PRIVACY.md).

**Does it work with Jellyfin 10.11?** Yes. Jellyfin 12.x and 10.11.x are supported.

**Where do I report a problem?** Open an issue and attach the diagnostics from the plugin page (Settings, Tools). Security problems go through [SECURITY.md](../SECURITY.md).
