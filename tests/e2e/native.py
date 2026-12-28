#!/usr/bin/env python3
"""End to end test of Native mode: a real Jellyfin in a throw away container, the real bridge server
and stream cache, and a local folder in place of Proton Drive. Needs Docker and Python only.

    python3 tests/e2e/native.py --abi 12
    python3 tests/e2e/native.py --abi 10.11
"""
import argparse
import hashlib
import json
import os
import pathlib
import secrets
import shutil
import sys
import time
import urllib.request

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from run import (DEFAULT_IMAGES, HERE, PLUGIN_GUID, PREFIX, REPORT, ROOT, Api, Env, check, install_plugin,
                 set_config, sh, wait_for)

FFMPEG = "/usr/lib/jellyfin-ffmpeg/ffmpeg"


def build(env, abi):
    """Builds the plugin and the test bridge inside containers, on a copy of the sources."""
    src = env.work / "src"
    shutil.copytree(ROOT, src, ignore=shutil.ignore_patterns(".git", "out", "bin", "obj", "dist", ".sdk"))
    sdk = "9.0" if abi == "10.11" else "10.0"
    sh(["docker", "run", "--rm", "--label", f"{PREFIX}=1", "-v", f"{src}:/src", "-w", "/src", f"mcr.microsoft.com/dotnet/sdk:{sdk}",
        "sh", "-c", f"dotnet publish src/Jellyfin.Plugin.Protonfin -c Release -p:JellyfinAbi={abi} -p:PluginBaseVersion=9.9.9 -o /src/publish"
                    " && chmod -R a+rwX /src"], timeout=900, check_rc=True)
    result = sh([sys.executable, str(src / "tools/package.py"), "build", "--abi", abi, "--publish-dir", str(src / "publish"),
                 "--version", "9.9.9", "--out", str(env.work / "pkg"), "--changelog", "e2e"], check_rc=True)
    sh(["docker", "run", "--rm", "--label", f"{PREFIX}=1", "-v", f"{src / 'bridge'}:/bridge", "-v", f"{env.work / 'bin'}:/out", "-w", "/bridge",
        "oven/bun:1.4.5", "bun", "build", "--compile", "--target=bun-linux-x64-baseline", "src/testMain.ts",
        "--outfile=/out/protonfin-bridge"], timeout=600, check_rc=True)
    return pathlib.Path(result.stdout.strip().splitlines()[0])


def make_media(env):
    movies = env.work / "remote" / "Movies"
    for folder in ("Test Movie (2020)", "Long: Film (2021)"):
        (movies / folder).mkdir(parents=True, exist_ok=True)

    def make(path, seconds, extra):
        rel = path.relative_to(env.work / "remote")
        sh(["docker", "run", "--rm", "--label", f"{PREFIX}=1", "--entrypoint", FFMPEG, "-v", f"{env.work / 'remote'}:/out", env.image,
            "-y", "-loglevel", "error", "-f", "lavfi", "-i", f"testsrc=duration={seconds}:size=640x360:rate=24",
            "-f", "lavfi", "-i", f"sine=duration={seconds}", "-c:v", "libx264", "-preset", "ultrafast", *extra,
            "-c:a", "aac", "-shortest", f"/out/{rel.as_posix()}"], timeout=300, check_rc=True)

    make(movies / "Test Movie (2020)" / "Test Movie (2020).mp4", 5, ["-pix_fmt", "yuv420p", "-movflags", "+faststart"])
    # Several 4 MiB blocks, so that seeking and read ahead are really exercised.
    make(movies / "Long: Film (2021)" / "Long Film (2021).mkv", 120, ["-pix_fmt", "yuv420p", "-b:v", "1500k", "-minrate", "1500k",
                                                              "-maxrate", "1500k", "-bufsize", "3000k", "-x264-params", "nal-hrd=cbr"])
    (movies / "Test Movie (2020)" / "Test Movie (2020).en.srt").write_text("1\n00:00:00,000 --> 00:00:01,000\nHello\n")
    (movies / "Long: Film (2021)" / "notes.txt").write_bytes(b"x" * 100)
    album = env.work / "remote" / "Music" / "Test Artist" / "Test Album"
    album.mkdir(parents=True, exist_ok=True)
    sh(["docker", "run", "--rm", "--label", f"{PREFIX}=1", "--entrypoint", FFMPEG, "-v", f"{album}:/out", env.image,
        "-y", "-loglevel", "error", "-f", "lavfi", "-i", "sine=duration=8", "-metadata", "artist=Test Artist",
        "-metadata", "album=Test Album", "-metadata", "title=Test Song", "/out/01 - Test Song.flac"], timeout=300, check_rc=True)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--abi", choices=["12", "10.11"], default="12")
    parser.add_argument("--image")
    parser.add_argument("--keep", action="store_true")
    args = parser.parse_args()

    env = Env()
    run_id = secrets.token_hex(4)
    env.work = HERE / "out" / f"native-{run_id}"
    env.container = f"{PREFIX}-native-{run_id}"
    env.image = args.image or DEFAULT_IMAGES[args.abi]
    env.port = 20000 + secrets.randbelow(20000)
    env.admin_pw = secrets.token_urlsafe(18)
    for name in ("config", "cache", "remote", "bin"):
        (env.work / name).mkdir(parents=True, exist_ok=True)
    native_root = "/config/data/protonfin/native"

    def login():
        auth = env.api.json("POST", "/Users/AuthenticateByName", {"Username": "e2eadmin", "Pw": env.admin_pw})
        env.api.token = auth["AccessToken"]
        env.user_id = auth["User"]["Id"]

    def status():
        return env.api.json("GET", "/Protonfin/Native/Status")

    def update():
        before = (status().get("lastUpdate") or {}).get("finishedAt")
        env.api.json("POST", "/Protonfin/Native/Update", expect=(200, 202))
        return wait_for(lambda: (lambda s: not s.get("updating") and (s.get("lastUpdate") or {}).get("finishedAt") != before
                                 and s.get("lastUpdate"))(status()), 180, 2, "the library update")

    def dexec(*cmd):
        return sh(["docker", "exec", env.container, *cmd], timeout=60)

    def movies():
        data = env.api.json("GET", f"/Items?userId={env.user_id}&Recursive=true&IncludeItemTypes=Movie&Fields=Path")
        return {i["Name"]: i for i in data.get("Items", [])}

    def movie(folder):
        found = [i for i in movies().values() if folder in i.get("Path", "")]
        assert found, f"{folder} not among {[(n, i.get('Path')) for n, i in movies().items()]}"
        return found[0]

    def source_file(name):
        return next((env.work / "remote" / "Movies" / name).glob("*.m[kp][v4]"))

    def stream(item_id, headers=None):
        code, hdrs, body = env.api.request("GET", f"/Videos/{item_id}/stream?static=true&mediaSourceId={item_id}",
                                           headers=headers, timeout=120)
        return code, {k.lower(): v for k, v in hdrs.items()}, body

    try:
        def setup():
            zip_path = build(env, args.abi)
            install_plugin(env, zip_path)
            make_media(env)
            sh(["docker", "run", "-d", "--name", env.container, "--label", f"{PREFIX}=1", "-p", f"127.0.0.1:{env.port}:8096",
                "--memory", "2g", "--cpus", "2", "-e", "PROTONFIN_TEST_ROOT=/remote",
                "-v", f"{env.work / 'config'}:/config", "-v", f"{env.work / 'cache'}:/cache",
                "-v", f"{env.work / 'remote'}:/remote:ro", "-v", f"{env.work / 'bin'}:/opt/bridge:ro", env.image], check_rc=True)
            env.api = Api(f"http://127.0.0.1:{env.port}")

            def version():
                code, _, body = env.api.request("GET", "/System/Info/Public", auth=False)
                return code == 200 and json.loads(body).get("Version")

            REPORT.info["jellyfin_version"] = wait_for(version, 180, 3, "Jellyfin")

            def post(path, body=None):
                def once():
                    code, _, payload = env.api.request("POST", path, body)
                    return code in (200, 204)
                wait_for(once, 120, 2, path)

            post("/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
            env.api.request("GET", "/Startup/User")
            post("/Startup/User", {"Name": "e2eadmin", "Password": env.admin_pw})
            post("/Startup/Complete")
            login()
            entry = next(p for p in env.api.json("GET", "/Plugins") if p.get("Name") == "Protonfin")
            assert entry.get("Status") == "Active", entry.get("Status")
            return REPORT.info["jellyfin_version"]
        if not check("Build, start Jellyfin, load plugin", setup):
            return finish(args)

        def configure():
            set_config(env, NativeEnabled=True, BridgePath="/opt/bridge/protonfin-bridge", EnvironmentMode="inherit",
                       RefreshLibrariesAfterSync=True, NativeReadAhead=4, AutoUpdate=False,
                       Mappings=[{"Name": "Movies", "RemotePath": "/my-files/Movies", "Enabled": True}])
            s = wait_for(lambda: (lambda x: x.get("running") and x.get("signedIn") and x)(status()), 60, 2, "the bridge")
            assert s.get("signedIn"), s
            listing = env.api.json("GET", "/Protonfin/Native/Browse?path=/my-files/Movies")
            assert len(listing["entries"]) == 2, listing
            return f"bridge {s.get('version')} running"
        if not check("Bridge starts and lists folders", configure):
            return finish(args)

        def access():
            anonymous = Api(env.api.base)
            for method, path in (("GET", "Status"), ("POST", "Update"), ("POST", "Logout"), ("GET", "Browse"), ("GET", "Stats"), ("POST", "ClearCache")):
                code, _, _ = anonymous.request(method, f"/Protonfin/Native/{path}", auth=False)
                assert code in (401, 403), f"{path}: {code}"
            secret = dexec("sh", "-c", "find /config -name bridge-secrets -exec stat -c %a {} \\;").stdout.strip()
            assert secret == "600", f"secret file mode {secret!r}"
            ports = dexec("sh", "-c", "cat /proc/net/tcp").stdout
            assert "0100007F:223D" in ports and "00000000:223D" not in ports, "bridge must only listen on 127.0.0.1"
            return "admin only, secrets 600, loopback only"
        check("Access is restricted", access)

        def library():
            report = update()
            assert report["failed"] == 0 and report["added"] == 3, report
            strm = dexec("cat", f"{native_root}/Movies/Long_ Film (2021)/Long Film (2021).strm").stdout.strip()
            assert strm.startswith("http://127.0.0.1:8765/s/"), "unexpected link"
            files = dexec("sh", "-c", f"find {native_root} -type f | wc -l; du -sk {native_root} | cut -f1").stdout.split()
            assert files[0] == "3" and int(files[1]) < 100, f"library holds {files}"
            again = update()
            assert again["added"] == 0 and again["unchanged"] == 3, again
            return "2 .strm and 1 subtitle, no video data on disk, second update changes nothing"
        if not check("Library is built without downloading videos", library):
            return finish(args)

        def indexed():
            env.api.json("POST", "/Protonfin/Native/Libraries?folder=Movies&library=Proton&type=movies")
            found = wait_for(lambda: len(movies()) == 2 and movies(), 240, 5, "both movies")
            listing = env.api.json("GET", "/Protonfin/Native/Libraries")
            assert listing["folders"][0]["library"] == "Proton", listing
            return ", ".join(sorted(found))
        if not check("One call adds the folder as a library", indexed):
            return finish(args)

        def media_info():
            def ready():
                data = env.api.json("GET", f"/Items?userId={env.user_id}&Recursive=true&IncludeItemTypes=Movie")["Items"]
                return len(data) == 2 and all(i.get("RunTimeTicks", 0) > 0 for i in data) and data
            data = wait_for(ready, 180, 3, "durations without playing")
            return ", ".join(f"{i['RunTimeTicks'] // 10_000_000}s" for i in data)
        check("Duration and tracks are known before first play", media_info)

        def migration():
            body = {"LibraryOptions": {"PathInfos": [{"Path": "/remote/Movies"}], "EnableRealtimeMonitor": False,
                                       "EnableTrickplayImageExtraction": False}}
            code, _, payload = env.api.request("POST", "/Library/VirtualFolders?name=Old&collectionType=movies&refreshLibrary=true", body)
            assert code in (200, 204), payload[:200]

            def both():
                data = env.api.json("GET", f"/Items?userId={env.user_id}&Recursive=true&IncludeItemTypes=Movie&Fields=Path")["Items"]
                old = [i for i in data if i["Path"].startswith("/remote/") and "Test Movie" in i["Path"]]
                new = [i for i in data if i["Path"].startswith(native_root) and "Test Movie" in i["Path"]]
                return len(data) >= 4 and old and new and (old[0], new[0])
            old, new = wait_for(both, 240, 5, "old and new items")
            env.api.json("POST", f"/UserItems/{old['Id']}/UserData?userId={env.user_id}", {"Played": True, "IsFavorite": True, "PlayCount": 3})
            def scanned():
                tasks = env.api.json("GET", "/ScheduledTasks")
                return all(t["State"] == "Idle" for t in tasks if t.get("Key") == "RefreshLibrary")
            wait_for(scanned, 180, 3, "the end of the library scan")
            box = env.api.json("POST", f"/Collections?name=Box&ids={old['Id']}")

            def filled():
                members = env.api.json("GET", f"/Items?userId={env.user_id}&ParentId={box['Id']}")["Items"]
                if not members:
                    # Jellyfin can lose the first entry while it is still setting up its collections.
                    env.api.request("POST", f"/Collections/{box['Id']}/Items?ids={old['Id']}")
                return members
            wait_for(filled, 90, 5, "the collection")
            # Jellyfin still refreshes a new collection for a moment and would write the old list again.
            time.sleep(15)
            query = "/Protonfin/Native/Migrate?oldFolder=/remote/Movies&folder=Movies&apply="
            preview = wait_for(lambda: (lambda p: p["collections"] and p)(env.api.json("POST", query + "false")), 60, 2, "the collection in the preview")
            assert preview["matched"] == 2 and preview["watchStates"] >= 1 and preview["collections"] == 1 and not preview["unmatched"], preview
            done = env.api.json("POST", query + "true")
            assert done["applied"], done
            item = env.api.json("GET", f"/Items/{new['Id']}?userId={env.user_id}")
            data = item["UserData"]
            assert data["Played"] and data["IsFavorite"], data
            members = env.api.json("GET", f"/Items?userId={env.user_id}&ParentId={box['Id']}")["Items"]
            assert [m["Id"] for m in members] == [new["Id"]], f"members {[m['Id'][:6] for m in members]} old {old['Id'][:6]} new {new['Id'][:6]}"
            code, _, _ = env.api.request("DELETE", "/Library/VirtualFolders?name=Old&refreshLibrary=true")
            assert code in (200, 204)
            wait_for(lambda: len(movies()) == 2 and all(i["Path"].startswith(native_root) for i in movies().values()), 180, 5, "old library gone")
            data = env.api.json("GET", f"/Items/{new['Id']}?userId={env.user_id}")["UserData"]
            assert data["Played"] and data["IsFavorite"], f"lost after removing the old library: {data}"
            assert (env.work / "remote" / "Movies" / "Test Movie (2020)" / "Test Movie (2020).mp4").exists()
            return "watched, favorite and collection moved; old library removed, files untouched"
        check("History is migrated from an old library", migration)

        def music():
            set_config(env, Mappings=[{"Name": "Movies", "RemotePath": "/my-files/Movies", "Enabled": True},
                                      {"Name": "Music", "RemotePath": "/my-files/Music", "Enabled": True}])
            report = update()
            assert report["failed"] == 0 and report["added"] == 1, report
            env.api.json("POST", "/Protonfin/Native/Libraries?folder=Music&library=Songs&type=music")

            def song():
                data = env.api.json("GET", f"/Items?userId={env.user_id}&Recursive=true&IncludeItemTypes=Audio&Fields=Path")["Items"]
                return data and data[0].get("RunTimeTicks", 0) > 0 and data[0]
            item = wait_for(song, 180, 3, "the song with its duration")
            code, _, body = env.api.request("GET", f"/Audio/{item['Id']}/stream?static=true&mediaSourceId={item['Id']}", timeout=120)
            original = (env.work / "remote" / "Music" / "Test Artist" / "Test Album" / "01 - Test Song.flac").read_bytes()
            assert code == 200 and digest(body) == digest(original), f"{code}, {len(body)} of {len(original)} bytes"
            code, headers, part = env.api.request("GET", f"/Audio/{item['Id']}/stream?static=true&mediaSourceId={item['Id']}",
                                                  headers={"Range": "bytes=1000-1999"}, timeout=120)
            assert code == 206 and part == original[1000:2000], f"range: {code}"
            code, _, body = env.api.request("GET", f"/Audio/{item['Id']}/universal?userId={env.user_id}&container=flac&audioCodec=aac"
                                            "&transcodingContainer=ts&transcodingProtocol=hls&deviceId=e2e", timeout=120)
            assert code == 200 and digest(body) == digest(original), f"universal: {code}, {len(body)} bytes {body[:80]!r}"
            album = item.get("Album")
            set_config(env, Mappings=[{"Name": "Movies", "RemotePath": "/my-files/Movies", "Enabled": True}])
            env.api.request("DELETE", "/Library/VirtualFolders?name=Songs&refreshLibrary=false")
            return f"{item['Name']!r}, album {album!r}, byte identical"
        check("Music streams too", music)

        def speed():
            result = env.api.json("POST", "/Protonfin/Native/SpeedTest", timeout=180)
            assert result["bytes"] > 0, result
            return f"{result['bytes']} bytes, {result['megabitPerSecond']} Mbit/s"
        check("Speed test", speed)

        def playback_info():
            item = movie("Test Movie")
            profile = {"DeviceProfile": {"MaxStreamingBitrate": 120000000,
                                         "DirectPlayProfiles": [{"Container": "mp4,mkv", "Type": "Video", "VideoCodec": "h264", "AudioCodec": "aac"}],
                                         "TranscodingProfiles": [{"Container": "ts", "Type": "Video", "VideoCodec": "h264", "AudioCodec": "aac",
                                                                  "Protocol": "hls", "Context": "Streaming"}],
                                         "SubtitleProfiles": [{"Format": "srt", "Method": "External"}]},
                       "UserId": env.user_id, "EnableDirectPlay": True, "EnableDirectStream": True, "AutoOpenLiveStream": True}
            info = env.api.json("POST", f"/Items/{item['Id']}/PlaybackInfo", profile, timeout=120)
            source = info["MediaSources"][0]
            assert source.get("Protocol") == "File" and source.get("IsRemote") is False, "players must not open the local link themselves"
            assert source.get("SupportsDirectPlay") is True, "Android TV cannot start a source without it"
            assert source.get("SupportsDirectStream") is True and not source.get("TranscodingUrl"), source.get("TranscodingUrl")
            streams = [s.get("Codec") for s in source.get("MediaStreams", [])]
            assert "h264" in streams and "subrip" in streams, f"probe found {streams}"
            return f"relayed by Jellyfin without transcoding, streams {streams}"
        check("Playback info: probed, served by Jellyfin", playback_info)

        def whole_and_seek():
            details = []
            for name, item in movies().items():
                folder = "Test Movie (2020)" if "Test Movie" in item["Path"] else "Long: Film (2021)"
                data = source_file(folder).read_bytes()
                code, _, body = stream(item["Id"])
                assert code == 200 and digest(body) == digest(data), f"{name}: {code}, {len(body)} of {len(data)} bytes differ"
                size = len(data)
                for spec, start, end in (("bytes=0-99", 0, 99), (f"bytes={size // 2}-{size // 2 + 70000}", size // 2, min(size // 2 + 70000, size - 1)),
                                         ("bytes=-500", size - 500, size - 1)):
                    code, headers, body = stream(item["Id"], {"Range": spec})
                    assert code == 206, f"{name} {spec}: status {code}, {len(body)} bytes"
                    assert body == data[start:end + 1], f"{name} {spec}: wrong bytes"
                details.append(f"{name}: {size // 1048576} MiB")
            return "byte identical, seeking works; " + ", ".join(details)
        check("Streaming through Jellyfin is exact and seekable", whole_and_seek)

        def transcode():
            item = movie("Long Film")
            profile = {"UserId": env.user_id, "EnableDirectPlay": False, "EnableDirectStream": False, "AllowVideoStreamCopy": False,
                       "MaxStreamingBitrate": 500000,
                       "DeviceProfile": {"MaxStreamingBitrate": 500000, "DirectPlayProfiles": [],
                                         "TranscodingProfiles": [{"Container": "ts", "Type": "Video", "VideoCodec": "h264",
                                                                  "AudioCodec": "aac", "Protocol": "hls", "Context": "Streaming"}]}}
            info = env.api.json("POST", f"/Items/{item['Id']}/PlaybackInfo", profile, timeout=120)
            url = info["MediaSources"][0]["TranscodingUrl"]
            code, _, master = env.api.request("GET", url, timeout=120)
            assert code == 200, code
            base = url.split("?")[0].rsplit("/", 1)[0]
            lines = master.decode("utf-8-sig", errors="replace").splitlines()
            variant = next((line for line in lines if line.strip() and not line.startswith("#")), None)
            assert variant, f"{url.split(chr(63))[0]} returned {master[:300]!r}"
            code, _, playlist = env.api.request("GET", f"{base}/{variant}", timeout=120)
            assert code == 200, code
            segments = [line for line in playlist.decode().splitlines() if line and not line.startswith("#")]
            # A segment from the middle makes ffmpeg seek inside the cloud stream.
            code, _, segment = env.api.request("GET", f"{base}/{segments[len(segments) // 2]}", timeout=180)
            assert code == 200 and len(segment) > 1000 and segment[0] == 0x47, f"{code}, {len(segment)} bytes"
            return f"HLS segment from the middle: {len(segment)} bytes"
        check("Transcoding reads from the cloud stream", transcode)

        def seek_index():
            item = movie("Long Film")
            film = "/remote/Movies/Long: Film (2021)/Long Film (2021).mkv"
            probe = sh(["docker", "exec", env.container, "/usr/lib/jellyfin-ffmpeg/ffprobe", "-v", "error", "-select_streams", "v:0",
                        "-skip_frame", "nokey", "-show_entries", "frame=pts_time", "-of", "csv=p=0", film], check_rc=True)
            keyframes = [float(line.strip(",")) for line in probe.stdout.split()]
            code, _, body = env.api.request("GET", f"/Videos/{item['Id']}/main.m3u8?mediaSourceId={item['Id']}&VideoCodec=copy&AudioCodec=copy"
                                            "&SegmentContainer=ts&PlaySessionId=seek&DeviceId=e2e", timeout=60)
            assert code == 200, code
            at, cuts = 0.0, []
            for line in body.decode().splitlines():
                if line.startswith("#EXTINF:"):
                    at += float(line[8:].split(",")[0])
                    cuts.append(at)
            assert len(cuts) > 3, cuts
            off = [c for c in cuts[:-1] if min(abs(c - k) for k in keyframes) > 0.002]
            assert not off, f"segments start between key frames at {off[:5]}, key frames {keyframes[:5]}"
            return f"{len(cuts)} segments, each starts at one of {len(keyframes)} key frames"
        check("Skipping is exact when a film is repackaged", seek_index)

        def downloads():
            item = movie("Long Film")
            original = source_file("Long: Film (2021)").read_bytes()
            path = f"/Items/{item['Id']}/Download"
            code, headers, body = env.api.request("GET", path, timeout=120)
            headers = {k.lower(): v for k, v in headers.items()}
            assert code == 200 and digest(body) == digest(original), f"{code}, {len(body)} bytes"
            assert "Long Film (2021).mkv" in headers.get("content-disposition", ""), headers.get("content-disposition")
            code, _, part = env.api.request("GET", path, headers={"Range": "bytes=5000-5999"}, timeout=120)
            assert code == 206 and part == original[5000:6000], f"resuming: {code}"
            assert Api(env.api.base).request("GET", path, auth=False)[0] == 401, "a download without login"
            guest = env.api.json("POST", "/Users/New", {"Name": "guest", "Password": env.admin_pw})
            policy = dict(guest["Policy"], EnableAllFolders=False, EnabledFolders=[], EnableContentDownloading=True)
            code, _, _ = env.api.request("POST", f"/Users/{guest['Id']}/Policy", policy)
            assert code == 204, code
            other = Api(env.api.base)
            other.token = other.json("POST", "/Users/AuthenticateByName", {"Username": "guest", "Pw": env.admin_pw})["AccessToken"]
            code, _, body = other.request("GET", path)
            assert code in (401, 403, 404), f"a user without the library got {code}, {len(body)} bytes"
            return "the film instead of the link, resumable, only for users who may see it"
        check("Downloads give the film", downloads)

        def recovery():
            dexec("sh", "-c", "for p in /proc/[0-9]*; do grep -q '^protonfin-bridg' $p/comm 2>/dev/null && kill -9 ${p#/proc/}; done")
            wait_for(lambda: (lambda s: s.get("running") and s.get("signedIn"))(status()), 90, 3, "the restart")
            item = next(iter(movies().values()))
            assert stream(item["Id"], {"Range": "bytes=0-9"})[0] == 206
            sh(["docker", "restart", env.container], timeout=180, check_rc=True)
            wait_for(lambda: env.api.request("GET", "/System/Info/Public", auth=False)[0] == 200, 180, 3, "Jellyfin")
            login()
            wait_for(lambda: status().get("running"), 90, 3, "the bridge after restart")
            assert stream(item["Id"], {"Range": "bytes=0-9"})[0] == 206
            count = dexec("sh", "-c", "grep -l '^protonfin-bridg' /proc/[0-9]*/comm 2>/dev/null | wc -l").stdout.strip()
            assert count == "1", f"{count} bridge processes"
            return "restarted after a crash and after a Jellyfin restart, old links still work"
        check("Recovery after crash and restart", recovery)

        def instant_start():
            def stats():
                return env.api.json("GET", "/Protonfin/Native/Stats")

            item = movie("Long Film")
            env.api.json("POST", "/Protonfin/Native/ClearCache")
            assert stats()["disk"]["bytes"] == 0, stats()
            before = stats()["warm"]["done"]
            # Opening the page of a film is enough to prepare it.
            env.api.json("GET", f"/Items/{item['Id']}?userId={env.user_id}")
            s = wait_for(lambda: (lambda x: x["warm"]["done"] > before and x["disk"]["bytes"] > 0 and x)(stats()), 90, 2, "the prepared film")
            modes = dexec("sh", "-c", "stat -c %a /cache/protonfin; stat -c %a /cache/protonfin/* | sort -u").stdout.split()
            assert modes == ["700", "600"], f"cache permissions {modes}"
            code, _, _ = stream(item["Id"], {"Range": "bytes=0-99999"})
            assert code == 206
            after = stats()
            assert after["traffic"]["fromProton"] == s["traffic"]["fromProton"], "the start must come from the cache"
            assert any(x["name"] == "Long Film (2021).mkv" for x in after["streams"]), after["streams"]
            return f"{s['disk']['blocks']} blocks prepared, start served from the cache, shown as streaming"
        check("Instant start and live activity", instant_start)

        def auto_update():
            set_config(env, AutoUpdate=True)
            assert wait_for(lambda: status().get("watching"), 60, 2, "change events")
            folder = env.work / "remote" / "Movies" / "New Arrival (2024)"
            folder.mkdir()
            shutil.copy(source_file("Test Movie (2020)"), folder / "New Arrival (2024).mp4")
            started = time.time()
            wait_for(lambda: any("New Arrival" in i["Path"] and i.get("RunTimeTicks", 1) for i in movies().values()), 240, 3, "the new film")
            added = time.time() - started

            def timed():
                data = env.api.json("GET", f"/Items?userId={env.user_id}&Recursive=true&IncludeItemTypes=Movie&Fields=Path")["Items"]
                return any("New Arrival" in i["Path"] and i.get("RunTimeTicks", 0) > 0 for i in data)
            wait_for(timed, 180, 3, "its duration")
            finished = update()["finishedAt"]
            task = next(t for t in env.api.json("GET", "/ScheduledTasks") if t["Key"] == "ProtonfinNativeSync")

            def run_task():
                env.api.request("POST", f"/ScheduledTasks/Running/{task['Id']}")
                time.sleep(4)
                return status()["lastUpdate"]["finishedAt"]
            # The hourly task has nothing to do while no change was reported.
            assert run_task() == finished, "an update without changes was not skipped"
            set_config(env, FullCheckHours=0)
            assert run_task() != finished, "the update must run when skipping is switched off"
            set_config(env, FullCheckHours=6)
            shutil.rmtree(folder)
            wait_for(lambda: not any("New Arrival" in i["Path"] for i in movies().values()), 240, 3, "the removal")
            set_config(env, AutoUpdate=False)
            return f"new film in Jellyfin after {added:.0f}s without a manual update, removal followed"
        check("Changes appear by themselves", auto_update)

        def removal():
            shutil.rmtree(env.work / "remote" / "Movies" / "Test Movie (2020)")
            report = update()
            assert report["removed"] == 2, report
            left = dexec("find", native_root, "-type", "f").stdout
            assert "Test Movie" not in left and "Long Film" in left, left
            shutil.rmtree(env.work / "remote" / "Movies" / "Long: Film (2021)")
            report = update()
            assert report["removed"] == 0, f"an empty listing must not wipe the library: {report}"
            return "removed entries follow Proton Drive; an empty account does not wipe the library"
        check("Deletions are followed safely", removal)

        def sign_out():
            env.api.json("POST", "/Protonfin/Native/Logout")
            report = update()
            assert report["failed"] == 1 and "signed in" in report["errors"][0].lower(), report
            env.api.json("POST", "/Protonfin/Native/Login")
            wait_for(lambda: status().get("signedIn"), 30, 1, "sign-in")
            return "sign out and sign in"
        check("Sign out and sign in", sign_out)

        def log_clean():
            logs = sh(["docker", "logs", env.container]).stdout
            bad = [l for l in logs.splitlines() if "Protonfin" in l and ("[ERR]" in l or "[FTL]" in l)]
            assert not bad, bad[:3]
            assert "/s/" not in "".join(l for l in logs.splitlines() if "Protonfin" in l), "signed link in plugin log"
            return "no errors"
        check("Server log is clean", log_clean)
        return finish(args)
    finally:
        if args.keep:
            (env.work / "kept.json").write_text(json.dumps({"url": env.api.base, "user": "e2eadmin", "password": env.admin_pw}))
            os.chmod(env.work / "kept.json", 0o600)
            print(f"Kept {env.container} and {env.work}")
        else:
            sh(["docker", "rm", "-f", env.container], timeout=120)
            sh(["docker", "run", "--rm", "--label", f"{PREFIX}=1", "--entrypoint", "sh", "-v", f"{env.work}:/w", env.image,
                "-c", "rm -rf /w/* /w/.[!.]*"], timeout=120)
            shutil.rmtree(env.work, ignore_errors=True)


def finish(args):
    passed = sum(1 for i in REPORT.items if i["status"] == "PASS")
    print(f"\nNative mode, Jellyfin {REPORT.info.get('jellyfin_version', args.abi)}: {passed} passed, {len(REPORT.failed)} failed")
    return 1 if REPORT.failed else 0


if __name__ == "__main__":
    sys.exit(main())
