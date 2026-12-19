# Third Party Notices

## Compiled against

- Jellyfin libraries (`Jellyfin.Controller`, `Jellyfin.Model`, `Jellyfin.Common`) from the [Jellyfin project](https://github.com/jellyfin/jellyfin). They are referenced at build time and are not redistributed in the plugin package. Because the plugin links against them, it is distributed under the GPL.

## Used at runtime, not included

- [rclone](https://rclone.org), licensed under the MIT license, used for Stream mode. Protonfin does not bundle, modify, or redistribute it. You install it yourself. Its Proton Drive backend is a community integration that is not supported by Proton.
- The official [Proton Drive CLI](https://proton.me/support/drive-cli) published by Proton AG. Protonfin does not bundle, modify, or redistribute it. You install it yourself and use it under its own license and Proton's terms of service.

## Trademarks

"Proton", "Proton Drive", and related names and logos are trademarks of Proton AG. "Jellyfin", "rclone", and their logos belong to their respective owners. Protonfin is an independent project and is not affiliated with or endorsed by them. No logos or branding of Proton, rclone, or Jellyfin are used in this project.
