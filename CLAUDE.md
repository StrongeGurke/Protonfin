# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Protonfin is a Jellyfin plugin (C#) plus a small streaming server, the "bridge" (TypeScript, Bun), that plays films, series and music from Proton Drive in Jellyfin without downloading them. The repository is public, and `main` serves the plugin manifest that installed servers read.

## Commands

The .NET 10 SDK builds both Jellyfin generations. Bun is pinned to 1.4.5 in CI.

```
# Plugin: must build for both generations
dotnet build src/Jellyfin.Plugin.Protonfin -c Release -p:JellyfinAbi=12
dotnet build src/Jellyfin.Plugin.Protonfin -c Release -p:JellyfinAbi=10.11

# Unit tests (Jellyfin 12 only), all or one class
dotnet test tests/Unit
dotnet test tests/Unit --filter "FullyQualifiedName~MatroskaIndexTests"

# Bridge tests, all, one file or one test name; no install step needed
(cd bridge && bun test)
(cd bridge && bun test test/pool.test.ts)
(cd bridge && bun test -t "part of a test name")

# Real bridge binary: fetches the pinned Proton Drive SDK into bridge/.sdk, output in bridge/dist
bridge/build.sh bun-linux-x64-baseline

# End to end with a real Jellyfin in Docker, no Proton account needed
python3 tests/e2e/native.py --abi 12          # Native mode, also run by CI for both ABIs
bash tests/e2e/run.sh --abi 12 --skip-stream  # Mirror mode; without the flag also the rclone mount (needs FUSE)
```

There is no separate linter; `.editorconfig` holds the formatting rules. `docs/TESTING.md` lists the end to end options.

## Architecture

There are three independent modes. **Native** is the recommended one and where development happens. **Mirror** (`SyncEngine`, downloads through the Proton Drive CLI) and **Stream** (`MountManager`, an rclone mount) are kept as "Other modes".

Native mode spans both languages:

1. `BridgeManager` starts the bridge as a child process and configures it only through `PROTONFIN_*` and `PROTON_DRIVE_*` environment variables, read in `bridge/src/serve.ts`. A setting that affects the bridge must also be part of the `signature` in `EnsureRunningAsync`, otherwise changing it does not restart the process.
2. `NativeSync` lists Drive folders and writes one `.strm` file per video plus real copies of subtitles, NFO files and artwork. `ManifestStore` records what Protonfin created, so foreign files are never overwritten or removed. It talks to Drive through `INativeSource`, which the unit tests replace with a fake.
3. The `.strm` links have the form `http://127.0.0.1:<port>/s/<signature>/<id>/<name>`. The signature is an HMAC of the file id, computed in both `BridgeManager.StreamUrl` and `sign()` in `bridge/src/server.ts`; the two must stay identical. All other bridge routes need the bearer token.
4. Players cannot reach the loopback address, so MVC result filters rewrite Jellyfin's answers: `PlaybackInfoFilter` makes Jellyfin relay video, and `StreamFileFilter` replaces a `.strm` or redirect with the real file for music and downloads.
5. In the bridge, `server.ts` handles HTTP and ranges, and `ChunkStore` in `stream.ts` handles 4 MiB blocks, priorities, read ahead and the memory cache, on top of `diskCache.ts`.
6. The `Backend` interface has two implementations. `protonBackend.ts` imports from the SDK's CLI and only compiles inside the SDK checkout that `build.sh` creates. `localBackend.ts` serves a local folder and is what all tests use, so changes to `protonBackend.ts` are only type checked and compiled, never exercised without a real account.

Background work around this: `ChangeWatcherService` polls the bridge's change counter and starts updates, `InstantStartService` tells the bridge which files to cache in advance, and `SeekIndexService` gives Jellyfin the key frame index of MKV files. `PluginServiceRegistrator` is the full list of services and filters.

## Things to know

- Differences between Jellyfin generations are handled with `#if JELLYFIN_1011`. The last part of the plugin version is 0 for Jellyfin 10.11 and 1 for Jellyfin 12.
- `RemovalGuard` and the `complete` flag in `NativeSync` keep a fault in Proton Drive from emptying a library. A failed listing must never lead to removals.
- Protonfin only ever reads from Proton Drive.
- The settings page is one file, `Configuration/configPage.html`, in English and German. Text is translated through `data-i18n` keys with the `DE` object, `MSG` for messages from scripts, and `TEXT` for plain labels on the settings tab. New text needs both languages.
- The SDK commit is pinned in `bridge/build.sh`. Update it deliberately, because the bridge relies on internal modules of Proton's CLI.

## Releases

A new `PluginBaseVersion` in `Jellyfin.Plugin.Protonfin.csproj` is released as soon as it reaches `main`: the workflow tests, builds, creates the tag and release, and commits the new `manifest.json`, which offers the update to every installed server. So raise the version only when it should ship. The same change needs a `## [x.y.z]` section in `CHANGELOG.md`, which becomes the release notes (the workflow fails without it), and the default version in `bridge/build.sh`. Merges that keep the version release nothing. Do not edit `manifest.json` by hand and do not push tags.
