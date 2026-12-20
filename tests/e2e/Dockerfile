ARG BASE=jellyfin/jellyfin:latest
FROM ${BASE}

ARG RCLONE_VERSION=1.76.1

RUN apt-get update \
 && apt-get install -y --no-install-recommends fuse3 curl unzip ca-certificates bash procps \
 && arch="$(dpkg --print-architecture)" \
 && curl -fsSL -o /tmp/rclone.zip "https://github.com/rclone/rclone/releases/download/v${RCLONE_VERSION}/rclone-v${RCLONE_VERSION}-linux-${arch}.zip" \
 && unzip -q /tmp/rclone.zip -d /tmp \
 && install -m 0755 "/tmp/rclone-v${RCLONE_VERSION}-linux-${arch}/rclone" /usr/local/bin/rclone \
 && rm -rf /tmp/rclone* /var/lib/apt/lists/*
