# Running Protonfin with Docker

The official Jellyfin image contains neither the Proton Drive CLI, nor rclone, nor FUSE. This page shows an example setup. Adapt paths and versions to your system. Examples assume an x86-64 host; for ARM use the matching rclone download.

## Native mode

Works with the official Jellyfin image (glibc based). No FUSE and no extra privileges are needed. Put the bridge on the config volume, for example `./config/protonfin-bridge`, make it executable, and enter `/config/protonfin-bridge` on the plugin page.

## Stream mode (rclone)

Stream mode needs rclone, FUSE inside the container, and permission to mount. Build a small image on top of Jellyfin.

`Dockerfile`:

```
FROM jellyfin/jellyfin:latest

ARG RCLONE_VERSION=1.76.1

RUN apt-get update \
 && apt-get install -y --no-install-recommends fuse3 curl unzip ca-certificates \
 && curl -fsSL -o /tmp/rclone.zip https://github.com/rclone/rclone/releases/download/v${RCLONE_VERSION}/rclone-v${RCLONE_VERSION}-linux-amd64.zip \
 && unzip -q /tmp/rclone.zip -d /tmp \
 && install -m 0755 /tmp/rclone-v${RCLONE_VERSION}-linux-amd64/rclone /usr/local/bin/rclone \
 && rm -rf /tmp/rclone* /var/lib/apt/lists/*
```

`compose.yaml`:

```
services:
  jellyfin:
    build: .
    ports:
      - "8096:8096"
    devices:
      - /dev/fuse:/dev/fuse
    cap_add:
      - SYS_ADMIN
    security_opt:
      - apparmor:unconfined
    volumes:
      - ./config:/config
      - ./cache:/cache
      - ./rclone:/rclone
```

Create the rclone remote once. This is interactive and asks for your Proton login:

```
docker compose run --rm --entrypoint rclone jellyfin config --config /rclone/rclone.conf
```

Then in the plugin page set:

- rclone config file: `/rclone/rclone.conf`
- rclone remote: for example `proton:Media`
- Cache folder: `/cache/protonfin` (so the cache is on a volume you control)

Keep the default mount folder or choose another empty folder inside the container. The mount lives inside the container, so only Jellyfin sees it. Add folders inside it as libraries.

Notes:

- `SYS_ADMIN` and the FUSE device are required for mounting inside a container. This widens the container's privileges, so only do it on a server you control.
- The `rclone` folder contains your Proton login. Restrict access to it.
- If the container runs as a non root user, make sure that user may use FUSE, or keep the default (root).

## Mirror mode (Proton Drive CLI)

1. Download the Linux CLI binary from [Proton](https://proton.me/support/drive-cli) and make it executable.
2. Mount it into the container, for example `./proton-drive:/usr/local/bin/proton-drive:ro`.
3. Check that it runs inside the container: `docker compose exec jellyfin proton-drive version`.
4. In Protonfin choose **Plain file** as the credential store (containers rarely provide a keychain) and set **Where the CLI keeps its cache and session files** to **Plugin data folder**. The session then lives on Jellyfin's persistent config volume. Restrict access to that volume, because the plain file store is not encrypted.
5. The default mirror folder is inside Jellyfin's data folder, which is normally persistent.

Mirror mode does not need FUSE or extra privileges.
