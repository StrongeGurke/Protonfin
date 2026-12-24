# Testing

## Unit style checks

```
dotnet test tests/Unit
cd bridge && bun test
```

`tests/Unit` covers the Matroska index reader (including damaged files) and library updates against a fake Drive. CI builds both Jellyfin generations and runs these tests and the Native mode end to end test on every push (`.github/workflows/build.yml`).

## End to end tests

`tests/e2e` contains an isolated end to end test that starts a real Jellyfin server in Docker, installs the plugin, and exercises it with a fake Proton Drive CLI and a local rclone remote. It needs no Proton account and never touches real credentials or your own Jellyfin.

### What is isolated

- A throw away Docker network, container, and image, all labeled `protonfin-e2e`, removed at the end.
- The Jellyfin web port is published on `127.0.0.1` only, on a random port.
- Memory and CPU limits for the container.
- Only a temporary work folder under `tests/e2e/out` is mounted. The Docker socket and your own folders are never mounted.
- The Proton Drive CLI is a fake script. The rclone "remote" is a local folder.
- The container receives `SYS_ADMIN` and `/dev/fuse` only for the stream tests (skip them with `--skip-stream`).

### Requirements

- Docker
- Python 3
- .NET SDK 10 (Jellyfin 12) or 9 (Jellyfin 10.11) when building from source. Alternatively test a released package with `--source release` or your own zip with `--zip`.

### Run

```
bash tests/e2e/run.sh --abi 12
bash tests/e2e/run.sh --abi 10.11
```

Options:

| Option | Meaning |
| --- | --- |
| `--abi 12` or `--abi 10.11` | Jellyfin generation to test |
| `--source build` | Build the plugin from this checkout (default) |
| `--source release [--tag v0.2.0]` | Test the published release package and verify its checksum |
| `--zip path` | Test an existing plugin zip |
| `--image name` | Use a different Jellyfin base image |
| `--skip-stream` | Skip rclone and FUSE tests |
| `--dotnet path` | Use a specific dotnet executable for building |
| `--label name` | Name for the report files |
| `--keep` | Keep the container and files for debugging |

### Native mode

```
python3 tests/e2e/native.py --abi 12
python3 tests/e2e/native.py --abi 10.11
cd bridge && bun test
```

`native.py` needs only Docker and Python. It runs a real Jellyfin and the real stream server, with a local folder in place of Proton Drive. The Proton side of the bridge (`bridge/src/protonBackend.ts`) is type checked and compiled, but only a real account can exercise it.

### One command for everything

```
bash tests/e2e/agent-run.sh
```

This builds and tests both Jellyfin generations, tests the published release packages, checks that nothing was left behind, and prints one combined summary (also saved in `tests/e2e/out/SUMMARY.md`). Links are replaced in the summary.

A report is written to `tests/e2e/out/report-<abi>-<time>.md` and `.json`.

### What is checked

- Package contents and `meta.json`
- Plugin loads and is Active, settings page is served
- API is restricted to administrators
- Environment filtering for child processes
- Mirror: dry run, sync, exclusion rules, secret redaction in errors, incremental sync, deletion, history, diagnostics
- Jellyfin indexes and serves mirrored media
- Stream: rclone and FUSE checks, mount, read only, ignored unsafe arguments, playback with cache, crash recovery, unmount, cache clearing, automatic mount after restart
- Plugin survives a restart, server log has no unhandled Protonfin exceptions

The run can also be started manually in GitHub Actions (workflow **End to end**).
