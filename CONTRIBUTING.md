# Contributing

Thanks for helping improve Protonfin. Please read the [Code of Conduct](CODE_OF_CONDUCT.md) first.

## Reporting bugs and ideas

Use the issue templates. Include versions and the sync log, and remove private information before posting.

## Development

1. Install the .NET SDK 10 (and SDK 9 if you want to build for Jellyfin 10.11).
2. Build:

   ```
   dotnet build src/Jellyfin.Plugin.Protonfin -c Release -p:JellyfinAbi=12
   dotnet build src/Jellyfin.Plugin.Protonfin -c Release -p:JellyfinAbi=10.11
   ```

3. To test the mount code you need rclone and FUSE. A plain local folder works as the remote, for example `/tmp/source`.
4. To test, copy `Jellyfin.Plugin.Protonfin.dll` from the build output into a `Protonfin` folder inside your Jellyfin `plugins` directory and restart Jellyfin.

## Tests

See [docs/TESTING.md](docs/TESTING.md) for the isolated end to end test.

## Pull requests

- Keep changes focused and describe them clearly.
- Code must build for both Jellyfin ABIs.
- Never commit credentials, session files, tokens, or personal data.
- By contributing you agree that your work is licensed under the GPL-3.0, the same license as the project.

## Releasing (maintainers)

1. Update `CHANGELOG.md`.
2. Create and push a tag named `vMAJOR.MINOR.PATCH`, for example `v0.1.1`.
3. The release workflow builds the bridge and both ABIs, pins the bridge checksums into the plugin, publishes a GitHub release, and updates `manifest.json`, which is what Jellyfin's plugin repository reads.

Each release produces two plugin versions: `MAJOR.MINOR.PATCH.0` for Jellyfin 10.11 and `MAJOR.MINOR.PATCH.1` for Jellyfin 12. The Jellyfin 12 build always has the higher number so servers upgrading from 10.11 to 12 are offered the correct build.
