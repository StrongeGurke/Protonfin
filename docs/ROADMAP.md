# Roadmap and Proton tooling status

This page records what Proton's official tools offer today, what that means for Protonfin, and what could change. It is a snapshot from December 2026 and may be outdated.

## Proton Drive CLI

- The official CLI was released in June 2026. The current version at the time of writing is 0.9.0 (October 2026). Its version number is below 1.0, so commands and options can still change.
- It signs in through the browser, keeps the session in the system keychain or in `pass` (or in a plain file when explicitly selected), and offers `filesystem list`, `download`, `upload`, and more, with JSON output for scripts.
- `filesystem download` accepts several paths and whole folders in one call. Protonfin uses this to download files from the same folder in one call.
- The CLI downloads whole files. It has no command to read part of a file, no mount, and no local server.
- Proton states that the CLI is subject to the same fair use policy as its other clients.

## Proton Drive SDK

- The SDK is the library behind the CLI and the official apps. It is available for personal, non-commercial projects, but Proton says it is not yet ready for commercial or production third-party use.
- It deliberately contains no sign-in and no session management. An application has to bring an authenticated session, and Proton does not offer a public sign-in flow for third parties. The CLI, which signs in through the browser, is the route Proton itself provides for tools that need a session.
- Proton plans a change to its cryptographic model around the end of 2026 or early 2027. Clients that only implement the old model will stop working until they are updated.
- The SDK recently gained a seekable stream for reading part of a file, intended for playing video without downloading the whole file. At the time of writing this is not available through the CLI.
- Proton asks apps to avoid polling and frequent recursive traversal and to use event based sync.

## What this means for Protonfin

- **Mirror** uses only the official CLI and stays the robust, supported-by-Proton path.
- **Stream** needs ranged reads and a way to sign in. Today only rclone's unofficial Proton Drive backend provides this.
- Embedding the SDK in the plugin would require an authenticated session that Proton does not provide to third parties, and it would break when the cryptographic change arrives. It is therefore not planned.

## What could change

- If a future CLI exposes ranged reads or a local streaming server, Protonfin can add a native streaming mode that needs no rclone and no FUSE. This is the most promising path, because it keeps sign-in in the official tool.
- If Proton publishes a supported sign-in flow for third parties, direct SDK use becomes an option.
- If the CLI exposes Drive events, Protonfin can replace full folder scans with event based change detection and reduce load on Proton even further.

Protonfin follows the CLI and SDK changelogs and will adopt these features when they become available.
