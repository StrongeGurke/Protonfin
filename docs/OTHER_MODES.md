# Other modes (not recommended)

Native streaming (see the [README](../README.md)) replaces these. They are kept for offline copies and existing setups.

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

### About rclone's Proton Drive backend

Stream mode relies on rclone's Proton Drive backend. rclone documents it as beta and notes that it is built from the open source clients and observed traffic because Proton does not publish a Drive API for it. It is not supported by Proton. Proton's developer guidelines for third party apps require third party apps to identify themselves honestly and not pose as official clients. Check rclone's current behavior and Proton's terms before relying on Stream mode. Proton may rate limit or block accounts at any time, and the backend may stop working after changes on Proton's side. Mirror mode, which uses Proton's own CLI, does not have this particular risk.

## Troubleshooting

### Mirror

**"Proton Drive CLI not found"**: check the path on the plugin page and that the Jellyfin user can execute the file. In Docker, make sure the binary is mounted and compatible with the container.

**"Not signed in" after signing in**: the CLI could not save the session. Choose a different credential store, and make sure its storage location is writable and persistent.

**Sign-in link does not appear**: run `proton-drive auth login` manually as the Jellyfin user to see the CLI's own output, then check the Jellyfin log.

**Downloads stall or fail repeatedly**: increase the pause between requests, check your network, and update the CLI.

### Stream

**"FUSE was not found"**: install FUSE (`fuse3`) and make sure `/dev/fuse` exists. In Docker, add the device and capability described in [docs/DOCKER.md](DOCKER.md).

**"The mount folder is not empty"**: choose a dedicated empty folder as the mount folder.

**Mount fails with a remote or config error**: run `rclone lsd <remote>` as the user that runs Jellyfin. If it fails there, fix the rclone config first (a Proton login with 2FA must be done in `rclone config`). If rclone uses a different config file, set it on the plugin page.

**Mount keeps failing**: after a few automatic retries the plugin stops trying. Fix the problem, then click **Mount now**.

**Playback is slow to start or stutters**: use the full cache, increase read ahead, make sure the cache folder is on a fast disk with enough space, and check your connection.

**Files are visible but a library scan finds nothing**: add folders inside the mount as libraries and run a scan. Make sure the mount shows as **Mounted**.

### General

**Plugin shows as not supported after a Jellyfin upgrade**: Jellyfin 12 needs the Jellyfin 12 build. Update Protonfin from the catalog.

When asking for help, include the Protonfin, Jellyfin, and CLI or rclone versions and the log from the plugin page. Remove anything private first.
