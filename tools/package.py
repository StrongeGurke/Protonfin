import argparse
import hashlib
import json
import os
import sys
import zipfile
from datetime import datetime, timezone

GUID = "c0ad8f38-0b15-459c-a423-acf8763534ce"
NAME = "Protonfin"
DLL = "Jellyfin.Plugin.Protonfin.dll"
DEVELOPER = "StrongeGurke"
REPO = "https://github.com/StrongeGurke/Protonfin"
ABIS = {
    "10.11": {"target_abi": "10.11.0.0", "revision": 0},
    "12": {"target_abi": "12.0.0.0", "revision": 1},
}
ICON = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "assets", "icon.png")
IMAGE_URL = "https://raw.githubusercontent.com/StrongeGurke/Protonfin/main/assets/icon.png"
OVERVIEW = "Watch your Proton Drive in Jellyfin, streamed natively in original quality."
DESCRIPTION = (
    "Streams films, series and music from Proton Drive natively through Proton's Drive SDK, without downloading them. "
    "Guided setup on one page. Unofficial third-party plugin, not affiliated with or endorsed by Proton AG or the Jellyfin project. "
    "For personal, non-commercial use."
)


def build_zip(abi, publish_dir, base_version, out_dir, changelog):
    info = ABIS[abi]
    version = "{}.{}".format(base_version, info["revision"])
    dll_path = os.path.join(publish_dir, DLL)
    if not os.path.isfile(dll_path):
        sys.exit("Missing {}".format(dll_path))
    timestamp = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    meta = {
        "category": "General",
        "changelog": changelog,
        "description": DESCRIPTION,
        "guid": GUID,
        "name": NAME,
        "overview": OVERVIEW,
        "owner": DEVELOPER,
        "targetAbi": info["target_abi"],
        "timestamp": timestamp,
        "version": version,
        "status": "Active",
        "autoUpdate": True,
        "imagePath": "icon.png",
        "assemblies": [DLL],
    }
    os.makedirs(out_dir, exist_ok=True)
    zip_name = "protonfin_{}_jellyfin-{}.zip".format(version, abi)
    zip_path = os.path.join(out_dir, zip_name)
    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.write(dll_path, DLL)
        archive.write(ICON, "icon.png")
        archive.writestr("meta.json", json.dumps(meta, indent=2))
    with open(zip_path, "rb") as handle:
        checksum = hashlib.md5(handle.read()).hexdigest()
    entry = {
        "version": version,
        "changelog": changelog,
        "targetAbi": info["target_abi"],
        "sourceUrl": "{}/releases/download/v{}/{}".format(REPO, base_version, zip_name),
        "checksum": checksum,
        "timestamp": timestamp,
    }
    with open(zip_path + ".json", "w") as handle:
        json.dump(entry, handle, indent=2)
    print(zip_path)
    print(checksum)


def update_manifest(manifest_path, entry_files):
    if os.path.isfile(manifest_path):
        with open(manifest_path) as handle:
            manifest = json.load(handle)
    else:
        manifest = []
    plugin = next((p for p in manifest if p.get("guid") == GUID), None)
    if plugin is None:
        plugin = {"guid": GUID, "versions": []}
        manifest.append(plugin)
    plugin.update(
        {
            "name": NAME,
            "description": DESCRIPTION,
            "overview": OVERVIEW,
            "owner": DEVELOPER,
            "category": "General",
            "imageUrl": IMAGE_URL,
        }
    )
    versions = plugin.setdefault("versions", [])
    for path in entry_files:
        with open(path) as handle:
            entry = json.load(handle)
        versions[:] = [v for v in versions if v["version"] != entry["version"]]
        versions.append(entry)
    versions.sort(key=lambda v: [int(x) for x in v["version"].split(".")], reverse=True)
    with open(manifest_path, "w") as handle:
        json.dump(manifest, handle, indent=2)
        handle.write("\n")


def main():
    parser = argparse.ArgumentParser()
    sub = parser.add_subparsers(dest="command", required=True)
    build = sub.add_parser("build")
    build.add_argument("--abi", required=True, choices=sorted(ABIS))
    build.add_argument("--publish-dir", required=True)
    build.add_argument("--version", required=True)
    build.add_argument("--out", required=True)
    build.add_argument("--changelog", default="")
    manifest = sub.add_parser("manifest")
    manifest.add_argument("--manifest", required=True)
    manifest.add_argument("entries", nargs="+")
    args = parser.parse_args()
    if args.command == "build":
        build_zip(args.abi, args.publish_dir, args.version, args.out, args.changelog)
    else:
        update_manifest(args.manifest, args.entries)


if __name__ == "__main__":
    main()
