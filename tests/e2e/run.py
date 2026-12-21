#!/usr/bin/env python3
import argparse
import hashlib
import json
import os
import pathlib
import platform
import re
import secrets
import shutil
import subprocess
import sys
import time
import urllib.error
import urllib.request
import uuid
import zipfile

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent.parent
PLUGIN_GUID = "c0ad8f38-0b15-459c-a423-acf8763534ce"
PREFIX = "protonfin-e2e"
DEFAULT_IMAGES = {"12": "jellyfin/jellyfin:latest", "10.11": "jellyfin/jellyfin:10.11.11"}
TARGET_FRAMEWORK = {"12": "net10.0", "10.11": "net9.0"}


class Skip(Exception):
    pass


class Report:
    def __init__(self):
        self.items = []
        self.info = {}
        self.notes = []

    def add(self, name, status, detail="", seconds=0.0):
        self.items.append({"name": name, "status": status, "detail": detail, "seconds": round(seconds, 1)})
        marker = {"PASS": "PASS", "FAIL": "FAIL", "SKIP": "SKIP"}[status]
        print(f"[{marker}] {name}" + (f" - {detail}" if detail and status != "PASS" else ""), flush=True)

    @property
    def failed(self):
        return [i for i in self.items if i["status"] == "FAIL"]


REPORT = Report()


def check(name, fn):
    started = time.time()
    try:
        detail = fn()
        REPORT.add(name, "PASS", detail or "", time.time() - started)
        return True
    except Skip as ex:
        REPORT.add(name, "SKIP", str(ex), time.time() - started)
    except AssertionError as ex:
        REPORT.add(name, "FAIL", str(ex) or "assertion failed", time.time() - started)
    except Exception as ex:
        REPORT.add(name, "FAIL", f"{type(ex).__name__}: {ex}", time.time() - started)
    return False


def sh(args, timeout=300, check_rc=False, cwd=None, env=None):
    result = subprocess.run(args, capture_output=True, text=True, timeout=timeout, cwd=cwd, env=env)
    if check_rc and result.returncode != 0:
        raise RuntimeError(f"{' '.join(args[:4])} failed ({result.returncode}): {result.stderr.strip()[:400]}")
    return result


class Api:
    def __init__(self, base):
        self.base = base
        self.token = None
        self.device = "e2e-" + uuid.uuid4().hex[:8]

    def header(self):
        value = f'MediaBrowser Client="Protonfin E2E", Device="e2e", DeviceId="{self.device}", Version="1.0.0"'
        if self.token:
            value += f', Token="{self.token}"'
        return value

    def request(self, method, path, body=None, headers=None, timeout=60, auth=True):
        data = None
        hdrs = {"Accept": "application/json"}
        if auth:
            hdrs["Authorization"] = self.header()
        if body is not None:
            data = json.dumps(body).encode()
            hdrs["Content-Type"] = "application/json"
        if headers:
            hdrs.update(headers)
        req = urllib.request.Request(self.base + path, data=data, method=method, headers=hdrs)
        try:
            with urllib.request.urlopen(req, timeout=timeout) as response:
                return response.status, dict(response.headers), response.read()
        except urllib.error.HTTPError as ex:
            return ex.code, dict(ex.headers), ex.read()
        except (urllib.error.URLError, ConnectionError, TimeoutError) as ex:
            return 0, {}, str(ex).encode()

    def json(self, method, path, body=None, expect=(200,), **kw):
        status, _, payload = self.request(method, path, body, **kw)
        if status not in expect:
            raise AssertionError(f"{method} {path} returned {status}: {payload[:300]!r}")
        if not payload:
            return {}
        try:
            return ci(json.loads(payload))
        except ValueError:
            return {"raw": payload.decode(errors="replace")}


class CIDict(dict):
    def _find(self, key):
        if dict.__contains__(self, key):
            return key
        lowered = str(key).lower()
        for existing in dict.keys(self):
            if str(existing).lower() == lowered:
                return existing
        return None

    def __getitem__(self, key):
        actual = self._find(key)
        if actual is None:
            raise KeyError(key)
        return dict.__getitem__(self, actual)

    def get(self, key, default=None):
        actual = self._find(key)
        return default if actual is None else dict.__getitem__(self, actual)

    def __contains__(self, key):
        return self._find(key) is not None


def ci(value):
    if isinstance(value, dict):
        return CIDict({k: ci(v) for k, v in value.items()})
    if isinstance(value, list):
        return [ci(v) for v in value]
    return value


def is_camel(config):
    return any(str(key)[:1].islower() for key in config)


def convert_key(name, camel):
    return name[:1].lower() + name[1:] if camel else name


def merge_config(current, changes):
    camel = is_camel(current)
    existing = {str(key).lower(): key for key in current}
    body = dict(current)
    for key, value in changes.items():
        if key == "Mappings":
            value = [{convert_key(k, camel): v for k, v in item.items()} for item in value]
        body[existing.get(key.lower(), convert_key(key, camel))] = value
    return body


class Env:
    pass


def wait_for(fn, timeout, interval=2.0, message="condition"):
    deadline = time.time() + timeout
    last = None
    while time.time() < deadline:
        try:
            last = fn()
            if last:
                return last
        except AssertionError:
            pass
        time.sleep(interval)
    raise AssertionError(f"Timed out after {timeout}s waiting for {message} (last: {last})")


def build_zip(env, args):
    abi = args.abi
    out = env.work / "pkg"
    publish = env.work / "publish"
    out.mkdir(parents=True, exist_ok=True)
    version = "9.9.9"
    sh([args.dotnet or "dotnet", "publish", str(ROOT / "src/Jellyfin.Plugin.Protonfin"), "-c", "Release", f"-p:JellyfinAbi={abi}",
        f"-p:PluginBaseVersion={version}", "-o", str(publish)], timeout=900, check_rc=True)
    result = sh([sys.executable, str(ROOT / "tools/package.py"), "build", "--abi", abi, "--publish-dir", str(publish),
                 "--version", version, "--out", str(out), "--changelog", "e2e"], check_rc=True)
    return pathlib.Path(result.stdout.strip().splitlines()[0])


def download_release(env, args):
    manifest = json.loads(urllib.request.urlopen("https://raw.githubusercontent.com/StrongeGurke/Protonfin/main/manifest.json", timeout=60).read())
    versions = manifest[0]["versions"]
    wanted = "10.11.0.0" if args.abi == "10.11" else "12.0.0.0"
    entry = next(v for v in versions if v["targetAbi"] == wanted and (not args.tag or v["sourceUrl"].find("/" + args.tag + "/") >= 0))
    data = urllib.request.urlopen(entry["sourceUrl"], timeout=120).read()
    if hashlib.md5(data).hexdigest() != entry["checksum"]:
        raise AssertionError("Checksum of the released zip does not match the manifest")
    path = env.work / "pkg" / pathlib.Path(entry["sourceUrl"]).name
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)
    return path


def install_plugin(env, zip_path):
    with zipfile.ZipFile(zip_path) as archive:
        names = archive.namelist()
        meta = json.loads(archive.read("meta.json"))
        target = env.work / "config" / "plugins" / f"Protonfin_{meta['version']}"
        target.mkdir(parents=True, exist_ok=True)
        archive.extractall(target)
    env.meta = meta
    return names, meta


def make_remote(env):
    remote = env.work / "remote" / "my-files" / "Movies"
    for folder in ("Test Movie (2020)", "Second Film (2021)", "Extras"):
        (remote / folder).mkdir(parents=True, exist_ok=True)
    ffmpeg = "/usr/lib/jellyfin-ffmpeg/ffmpeg"

    def make(path, seed):
        rel = path.relative_to(env.work / "remote")
        sh(["docker", "run", "--rm", "--entrypoint", ffmpeg, "-v", f"{env.work / 'remote'}:/out", env.image_tag, "-y", "-loglevel", "error",
            "-f", "lavfi", "-i", f"testsrc=duration=3:size=320x240:rate=10", "-f", "lavfi", "-i", f"sine=frequency={seed}:duration=3",
            "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", f"/out/{rel.as_posix()}"], timeout=180, check_rc=True)

    make(remote / "Test Movie (2020)" / "Test Movie (2020).mkv", 440)
    make(remote / "Second Film (2021)" / "Second Film (2021).mkv", 660)
    make(remote / "Extras" / "bonus.mkv", 880)
    (remote / "fail-me.mkv").write_bytes(b"x" * 2048)
    for language in ("en", "de", "fr", "es"):
        (remote / "Test Movie (2020)" / f"Test Movie (2020).{language}.srt").write_text("1\n00:00:00,000 --> 00:00:01,000\nHello\n")


def default_config(env):
    return {
        "CliPath": "/usr/local/bin/proton-drive",
        "CredentialStore": "unsafe_file",
        "ExtraEnvironment": "FAKE_REMOTE=/testremote\nFAKE_ENV_LOG=/tmp/fake-env.txt\nFAKE_CALL_LOG=/tmp/fake-calls.txt",
        "Mappings": [{"Name": "Movies", "RemotePath": "/my-files/Movies", "Enabled": True}],
        "ExcludePatterns": "Extras",
        "MinFileSizeMb": 0,
        "RequestDelayMs": 0,
        "DownloadRetries": 0,
        "RefreshLibrariesAfterSync": False,
        "DeleteRemovedFiles": True,
        "PreserveModifiedTime": True,
        "EnvironmentMode": "filtered",
        "RedactLogs": True,
        "StreamEnabled": False,
    }


def set_config(env, **changes):
    api = env.api
    current = merge_config(api.json("GET", f"/Plugins/{PLUGIN_GUID}/Configuration"), changes)
    status, _, payload = api.request("POST", f"/Plugins/{PLUGIN_GUID}/Configuration", current)
    if status not in (200, 204):
        raise AssertionError(f"Saving configuration returned {status}: {payload[:200]!r}")
    env.config = current
    return current


def wait_sync(env, previous_started):
    def done():
        status = env.api.json("GET", "/Protonfin/Status")
        report = status.get("lastReport")
        if not status.get("running") and report and report.get("startedAt") != previous_started:
            return status
        return None
    return wait_for(done, 240, 2, "the sync to finish")


def run_sync(env, dry_run=False):
    before = (env.api.json("GET", "/Protonfin/Status").get("lastReport") or {}).get("startedAt")
    status, _, payload = env.api.request("POST", f"/Protonfin/Sync?dryRun={'true' if dry_run else 'false'}")
    if status not in (200, 202):
        raise AssertionError(f"Starting the sync returned {status}: {payload[:200]!r}")
    return wait_sync(env, before)["lastReport"]


def mount_state(env):
    return env.api.json("GET", "/Protonfin/Status").get("mount", {})


def dexec(env, *cmd, timeout=60):
    return sh(["docker", "exec", env.container, *cmd], timeout=timeout)


def libraries_items(env):
    user = env.user_id
    data = env.api.json("GET", f"/Items?userId={user}&Recursive=true&IncludeItemTypes=Movie&Fields=Path")
    return data.get("Items", [])


def create_library(env, name, path):
    body = {"LibraryOptions": {"PathInfos": [{"Path": path}], "EnableRealtimeMonitor": False,
                               "EnableTrickplayImageExtraction": False, "ExtractChapterImagesDuringLibraryScan": False}}
    status, _, payload = env.api.request("POST", f"/Library/VirtualFolders?name={urllib.request.quote(name)}&collectionType=movies&refreshLibrary=true", body)
    if status not in (200, 204):
        raise AssertionError(f"Creating the library returned {status}: {payload[:300]!r}")


def range_read(env, item_id):
    status, headers, payload = env.api.request("GET", f"/Videos/{item_id}/stream?static=true&mediaSourceId={item_id}", headers={"Range": "bytes=0-1023"}, timeout=120)
    if status not in (200, 206):
        raise AssertionError(f"Range request returned {status}")
    if len(payload) < 100:
        raise AssertionError(f"Range request returned only {len(payload)} bytes")
    return status, len(payload)


def main():
    parser = argparse.ArgumentParser(description="Isolated end to end tests for Protonfin")
    parser.add_argument("--abi", choices=["12", "10.11"], default="12")
    parser.add_argument("--source", choices=["build", "release"], default="build")
    parser.add_argument("--zip", help="use an existing plugin zip instead of building")
    parser.add_argument("--tag", help="release tag to test when --source release (for example v0.2.0)")
    parser.add_argument("--image", help="Jellyfin base image")
    parser.add_argument("--skip-stream", action="store_true", help="skip the rclone/FUSE tests")
    parser.add_argument("--keep", action="store_true", help="keep the container and files for debugging")
    parser.add_argument("--port", type=int, default=0)
    parser.add_argument("--label", help="name for the report files (default: abi and time)")
    parser.add_argument("--dotnet", help="path to a specific dotnet executable for building")
    args = parser.parse_args()

    run_id = uuid.uuid4().hex[:8]
    env = Env()
    env.run_id = run_id
    env.work = HERE / "out" / f"work-{run_id}"
    env.work.mkdir(parents=True, exist_ok=True)
    env.container = f"{PREFIX}-{run_id}"
    env.network = f"{PREFIX}-{run_id}"
    env.image_tag = f"{PREFIX}-jellyfin:{run_id}"
    env.port = args.port or (20000 + secrets.randbelow(20000))
    env.admin_pw = secrets.token_urlsafe(18)
    env.secret_env = secrets.token_hex(8)
    base_image = args.image or DEFAULT_IMAGES[args.abi]
    started_all = time.time()
    out_dir = HERE / "out"
    out_dir.mkdir(exist_ok=True)

    try:
        def preflight():
            for tool in ("docker", "python3"):
                if not shutil.which(tool):
                    raise AssertionError(f"{tool} is required")
            sh(["docker", "info"], check_rc=True)
            if args.source == "build" and not args.zip and not (args.dotnet and os.path.exists(args.dotnet)) and not shutil.which("dotnet"):
                raise AssertionError("dotnet SDK is required for --source build (or use --zip / --source release)")
            REPORT.info["docker"] = sh(["docker", "--version"]).stdout.strip()
            REPORT.info["host"] = platform.platform()
            return REPORT.info["docker"]
        if not check("Preflight tools", preflight):
            return finish(args, started_all)

        def build_image():
            sh(["docker", "build", "-q", "--label", f"{PREFIX}=1", "--build-arg", f"BASE={base_image}", "-t", env.image_tag, str(HERE)], timeout=1200, check_rc=True)
            REPORT.info["base_image"] = base_image
            return base_image
        if not check("Build isolated test image (Jellyfin + fuse3 + rclone)", build_image):
            return finish(args, started_all)

        def get_zip():
            if args.zip:
                path = pathlib.Path(args.zip)
            elif args.source == "release":
                path = download_release(env, args)
            else:
                path = build_zip(env, args)
            names, meta = install_plugin(env, path)
            assert "Jellyfin.Plugin.Protonfin.dll" in names and "meta.json" in names, f"zip contents: {names}"
            for key in ("guid", "version", "targetAbi", "assemblies"):
                assert key in meta, f"meta.json lacks {key}"
            assert meta["guid"] == PLUGIN_GUID, "plugin GUID mismatch"
            REPORT.info["plugin_zip"] = path.name
            REPORT.info["plugin_version"] = meta["version"]
            REPORT.info["target_abi"] = meta["targetAbi"]
            return f"{path.name}, version {meta['version']}, targetAbi {meta['targetAbi']}"
        if not check("Obtain and install plugin package", get_zip):
            return finish(args, started_all)

        def prepare_remote():
            for name in ("config", "cache", "rclone", "bin"):
                (env.work / name).mkdir(exist_ok=True)
            make_remote(env)
            shutil.copy(HERE / "fake-proton-drive", env.work / "bin" / "proton-drive")
            os.chmod(env.work / "bin" / "proton-drive", 0o755)
            (env.work / "rclone" / "rclone.conf").write_text("[testremote]\ntype = local\n")
            os.chmod(env.work / "rclone" / "rclone.conf", 0o600)
            return "fake Proton remote with generated test videos"
        if not check("Prepare fake Proton remote and test media", prepare_remote):
            return finish(args, started_all)

        def start_container():
            sh(["docker", "network", "create", "--label", f"{PREFIX}=1", env.network], check_rc=True)
            cmd = ["docker", "run", "-d", "--name", env.container, "--label", f"{PREFIX}=1", "--network", env.network,
                   "-p", f"127.0.0.1:{env.port}:8096", "--memory", "2g", "--cpus", "2",
                   "-e", f"E2E_SECRET={env.secret_env}",
                   "-v", f"{env.work / 'config'}:/config", "-v", f"{env.work / 'cache'}:/cache",
                   "-v", f"{env.work / 'rclone'}:/rclone", "-v", f"{env.work / 'remote'}:/testremote:ro",
                   "-v", f"{env.work / 'bin' / 'proton-drive'}:/usr/local/bin/proton-drive:ro"]
            if not args.skip_stream:
                cmd += ["--device", "/dev/fuse", "--cap-add", "SYS_ADMIN", "--security-opt", "apparmor:unconfined"]
            cmd.append(env.image_tag)
            sh(cmd, check_rc=True)
            env.api = Api(f"http://127.0.0.1:{env.port}")
            def public_info():
                status, _, payload = env.api.request("GET", "/System/Info/Public", auth=False)
                if status != 200:
                    return {}
                try:
                    return json.loads(payload) if payload else {}
                except ValueError:
                    return {}

            def jellyfin_version():
                info = public_info()
                return info.get("Version") or info.get("version")

            version = wait_for(jellyfin_version, 180, 3, "Jellyfin version")
            REPORT.info["jellyfin_version"] = version
            wanted = "12." if args.abi == "12" else "10.11."
            assert str(version).startswith(wanted), f"The image runs Jellyfin {version} but --abi {args.abi} was requested. Use --image to pick a matching image."
            return f"Jellyfin {version} on 127.0.0.1:{env.port}"
        if not check("Start isolated Jellyfin container", start_container):
            return finish(args, started_all)

        def wizard():
            api = env.api

            def post_with_retry(path, body=None, expect=(200, 204), timeout=120):
                deadline = time.time() + timeout
                last = None
                while time.time() < deadline:
                    status, _, payload = api.request("POST", path, body)
                    if status in expect:
                        if not payload:
                            return {}
                        try:
                            return json.loads(payload)
                        except ValueError:
                            return {"raw": payload.decode(errors="replace")}
                    last = (status, payload[:300])
                    if status not in (0, 502, 503, 504):
                        raise AssertionError(f"POST {path} returned {status}: {last[1]!r}")
                    time.sleep(2)
                raise AssertionError(f"POST {path} did not succeed within {timeout}s: {last}")

            post_with_retry("/Startup/Configuration", {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"})
            api.request("GET", "/Startup/User")
            post_with_retry("/Startup/User", {"Name": "e2eadmin", "Password": env.admin_pw})
            post_with_retry("/Startup/RemoteAccess", {"EnableRemoteAccess": False, "EnableAutomaticPortMapping": False})
            post_with_retry("/Startup/Complete")
            auth = api.json("POST", "/Users/AuthenticateByName", {"Username": "e2eadmin", "Pw": env.admin_pw})
            api.token = auth["AccessToken"]
            env.user_id = auth["User"]["Id"]
            return "admin user created and signed in"
        if not check("Complete Jellyfin setup wizard and sign in", wizard):
            return finish(args, started_all)

        def plugin_loaded():
            plugins = env.api.json("GET", "/Plugins")
            entry = next((p for p in plugins if p.get("Name") == "Protonfin"), None)
            assert entry, f"Protonfin not listed. Plugins: {[p.get('Name') for p in plugins]}"
            assert entry.get("Status") == "Active", f"Plugin status is {entry.get('Status')}"
            return f"Protonfin {entry.get('Version')} is Active"
        if not check("Plugin loads and is Active", plugin_loaded):
            logs = sh(["docker", "logs", "--tail", "120", env.container]).stdout
            REPORT.notes.append("Plugin did not load. Last container log lines:\n" + redact(logs[-3000:]))
            return finish(args, started_all)

        def config_page():
            status, _, payload = env.api.request("GET", "/web/ConfigurationPage?name=Protonfin")
            assert status == 200, f"configuration page returned {status}"
            text = payload.decode(errors="replace")
            assert "ProtonfinConfigPage" in text and "pfRoot" in text, "page content is not the Protonfin page"
            return f"{len(text)} bytes"
        check("Settings page is served", config_page)

        def auth_required():
            anonymous = Api(env.api.base)
            status, _, _ = anonymous.request("GET", "/Protonfin/Status", auth=False)
            assert status in (401, 403), f"anonymous request returned {status}"
            created = env.api.json("POST", "/Users/New", {"Name": "viewer", "Password": env.admin_pw + "x"}, expect=(200, 204))
            viewer = Api(env.api.base)
            auth = viewer.json("POST", "/Users/AuthenticateByName", {"Username": "viewer", "Pw": env.admin_pw + "x"})
            viewer.token = auth["AccessToken"]
            status, _, _ = viewer.request("GET", "/Protonfin/Status")
            assert status == 403, f"non-admin request returned {status}"
            for path in ("/Protonfin/Diagnostics", "/Protonfin/Sync", "/Protonfin/Mount/Start"):
                status, _, _ = viewer.request("POST", path)
                assert status == 403, f"non-admin POST {path} returned {status}"
            return "anonymous and non-admin users are rejected"
        check("API requires an administrator", auth_required)

        def save_config():
            raw = env.api.json("GET", f"/Plugins/{PLUGIN_GUID}/Configuration")
            REPORT.info["plugin_config_json_casing"] = "camelCase" if is_camel(raw) else "PascalCase"
            set_config(env, **default_config(env))
            saved_back = env.api.json("GET", f"/Plugins/{PLUGIN_GUID}/Configuration")
            assert saved_back.get("CliPath") == "/usr/local/bin/proton-drive", f"configuration was not stored: {saved_back.get('CliPath')!r}"
            return "saved and read back (" + REPORT.info["plugin_config_json_casing"] + ")"
        check("Save test configuration", save_config)

        def cli_check():
            result = env.api.json("POST", "/Protonfin/Check")
            assert result.get("cliFound") and result.get("authenticated"), f"check result: {result}"
            return f"CLI {result.get('cliVersion')}"
        check("Proton CLI check (fake CLI)", cli_check)

        def browse_check():
            data = env.api.json("GET", "/Protonfin/Browse?path=/my-files/Movies")
            names = [entry.get("name") for entry in data.get("entries", [])]
            assert "Test Movie (2020)" in names and "Second Film (2021)" in names, f"entries: {names}"
            rejected, _, _ = env.api.request("GET", "/Protonfin/Browse?path=/my-files/../etc")
            assert rejected == 400, f"path with .. returned {rejected}"
            return f"{len(names)} entries listed, unsafe path rejected"
        check("Browse Proton Drive folders", browse_check)

        def login_flow():
            env.api.json("POST", "/Protonfin/Login/Start")
            final = wait_for(lambda: (lambda s: s if s.get("login", {}).get("state") in ("succeeded", "failed") else None)(env.api.json("GET", "/Protonfin/Status")), 30, 1, "the sign-in to finish")
            login = final["login"]
            assert login.get("state") == "succeeded", f"sign-in state: {login}"
            assert "FAKECODE" in (login.get("url") or ""), "sign-in link was not captured"
            return "sign-in link captured and sign-in completed"
        check("Sign-in flow", login_flow)

        def missing_cli():
            set_config(env, CliPath="/nonexistent/proton-drive")
            result = env.api.json("POST", "/Protonfin/Check")
            set_config(env, CliPath="/usr/local/bin/proton-drive")
            assert result.get("cliFound") is False, f"check result: {result}"
            return "a missing CLI is reported clearly"
        check("Missing CLI is reported", missing_cli)

        def cli_data_folder():
            set_config(env, CliDataMode="plugin")
            env.api.json("POST", "/Protonfin/Check")
            values = dexec(env, "cat", "/tmp/fake-env.txt.values").stdout.strip()
            set_config(env, CliDataMode="default")
            assert values.startswith("PROTON_DRIVE_CACHE_DIR=/config/") and values.endswith("/cli"), f"value: {values!r}"
            return values
        check("CLI data folder option", cli_data_folder)

        def env_filter():
            keys = dexec(env, "cat", "/tmp/fake-env.txt").stdout.split()
            assert "E2E_SECRET" not in keys, "Jellyfin container secret leaked into the CLI environment"
            assert "FAKE_REMOTE" in keys and "PATH" in keys, f"expected variables missing: {keys}"
            set_config(env, EnvironmentMode="inherit")
            env.api.json("POST", "/Protonfin/Check")
            keys = dexec(env, "cat", "/tmp/fake-env.txt").stdout.split()
            assert "E2E_SECRET" in keys, "inherit mode did not pass the environment"
            set_config(env, EnvironmentMode="filtered")
            return "filtered mode hides unrelated variables, inherit passes them"
        check("Environment filtering", env_filter)

        def dry_run():
            report = run_sync(env, dry_run=True)
            assert report["dryRun"], "report is not a dry run"
            assert report["downloaded"] >= 3, f"dry run counted {report['downloaded']} files"
            mirror = pathlib.Path(env.work / "config" / "data" / "protonfin" / "library")
            assert not any(mirror.rglob("*.mkv")) if mirror.exists() else True, "dry run created files"
            return f"would download {report['downloaded']} files"
        check("Mirror dry run changes nothing", dry_run)

        def first_sync():
            started_sync = time.time()
            report = run_sync(env)
            elapsed = time.time() - started_sync
            assert elapsed < 15, f"the sync of three small files took {elapsed:.0f}s"
            assert report["downloaded"] == 6, f"downloaded {report['downloaded']} (expected 2 videos + 4 subtitles)"
            assert report["failed"] == 1, f"failed {report['failed']} (expected the fail-me file)"
            blob = json.dumps(report["errors"])
            assert "SUPERSECRET123" not in blob and "LEAKYKEY999" not in blob, "secrets were not redacted in the report"
            mirror = env.work / "config" / "data" / "protonfin" / "library" / "Movies"
            files = sorted(p.name for p in mirror.rglob("*") if p.is_file())
            assert "Test Movie (2020).mkv" in files and "Second Film (2021).mkv" in files, f"files: {files}"
            assert "bonus.mkv" not in files, "excluded file was downloaded"
            tmp = env.work / "config" / "data" / "protonfin" / "library" / ".protonfin-tmp"
            assert not tmp.exists() or not any(tmp.rglob("*")), "temporary files left behind"
            calls = [line for line in dexec(env, "cat", "/tmp/fake-calls.txt").stdout.split("\n") if line.startswith("download")]
            sizes = [int(line.split()[1]) for line in calls]
            assert any(size >= 4 for size in sizes), f"downloads were not batched: {calls}"
            assert len(calls) <= 3, f"too many CLI download calls: {calls}"
            return f"downloaded {report['downloaded']}, failed {report['failed']} (redacted), took {elapsed:.0f}s, CLI download calls: {len(calls)}"
        check("Mirror sync downloads, excludes, and redacts errors", first_sync)

        def second_sync():
            report = run_sync(env)
            assert report["downloaded"] == 0, f"second sync downloaded {report['downloaded']}"
            assert report["skipped"] >= 3, f"skipped {report['skipped']}"
            return "incremental sync skipped unchanged files"
        check("Mirror sync is incremental", second_sync)

        def change_and_delete():
            remote = env.work / "remote" / "my-files" / "Movies"
            (remote / "Second Film (2021)" / "Second Film (2021).mkv").unlink()
            report = run_sync(env)
            assert report["deleted"] == 1, f"deleted {report['deleted']}"
            return "removed remote file was deleted locally"
        check("Mirror deletes files removed from Proton Drive", change_and_delete)

        def history_and_diag():
            history = env.api.json("GET", "/Protonfin/History")["items"]
            assert len(history) >= 3, f"history has {len(history)} entries"
            text = env.api.json("POST", "/Protonfin/Diagnostics")["text"]
            assert text.startswith("Protonfin diagnostics"), "diagnostics text malformed"
            for secret in (env.admin_pw, env.api.token, env.secret_env, "SUPERSECRET123"):
                assert secret not in text, "diagnostics leaked a secret"
            return f"{len(history)} history entries, {len(text)} bytes of diagnostics"
        check("History and diagnostics (no secrets)", history_and_diag)

        def mirror_library():
            create_library(env, "E2E Mirror", "/config/data/protonfin/library/Movies")
            items = wait_for(lambda: [i for i in libraries_items(env) if "Test Movie" in i.get("Name", "")], 240, 5, "the mirrored movie to appear")
            env.mirror_item = items[0]["Id"]
            status, size = range_read(env, env.mirror_item)
            return f"item found, range request {status} with {size} bytes"
        check("Jellyfin indexes and serves mirrored media", mirror_library)

        if args.skip_stream:
            REPORT.add("Stream tests", "SKIP", "--skip-stream")
        else:
            stream_tests(env)

        def restart_survival():
            sh(["docker", "restart", env.container], timeout=180, check_rc=True)
            wait_for(lambda: env.api.request("GET", "/System/Info/Public", auth=False)[0] == 200, 180, 3, "Jellyfin to come back")
            auth = env.api.json("POST", "/Users/AuthenticateByName", {"Username": "e2eadmin", "Pw": env.admin_pw})
            env.api.token = auth["AccessToken"]
            plugin_loaded()
            return "plugin loads again after a restart"
        check("Plugin survives a Jellyfin restart", restart_survival)

        def logs_clean():
            logs = sh(["docker", "logs", env.container], timeout=60)
            text = logs.stdout + logs.stderr
            lines = [l for l in text.splitlines() if "Protonfin" in l or "protonfin" in l]
            bad = [l for l in text.splitlines() if re.search(r"Unhandled exception|Jellyfin\.Plugin\.Protonfin.*Exception", l)]
            REPORT.notes.append("Protonfin log lines (redacted, first 60):\n" + "\n".join(redact(l) for l in lines[:60]))
            assert not bad, "unhandled exceptions: " + redact(" | ".join(bad[:3]))
            return f"{len(lines)} Protonfin log lines, no unhandled exceptions"
        check("Server log has no unhandled Protonfin exceptions", logs_clean)
    finally:
        cleanup(env, args)
    return finish(args, started_all)


def stream_tests(env):
    mount_point = "/config/data/protonfin/stream"

    def configure():
        set_config(env, StreamEnabled=True, RcloneRemote="testremote:/testremote/my-files/Movies", RcloneConfigPath="/rclone/rclone.conf",
                   CacheMode="full", CacheDirectory="/cache/protonfin", MountAutoStart=True,
                   ExtraRcloneArguments="--read-only=false\n--rc\n--vfs-cache-poll-interval\n1m")
        return "saved"
    if not check("Save stream configuration", configure):
        return

    def rclone_check():
        result = env.api.json("POST", "/Protonfin/Rclone/Check")
        assert result.get("found"), f"rclone not found: {result}"
        assert result.get("fuse"), f"FUSE not available: {result}"
        assert "testremote:" in result.get("remotes", []), f"remotes: {result.get('remotes')}"
        return f"rclone {result.get('version')}"
    check("rclone check finds FUSE and the test remote", rclone_check)

    def remote_test():
        result = env.api.json("POST", "/Protonfin/Rclone/Test")
        assert result.get("ok"), f"test failed: {result}"
        assert result.get("total", 0) >= 1, f"entries: {result}"
        return result.get("message")
    check("rclone remote test lists the folder", remote_test)

    def mount_now():
        env.api.json("POST", "/Protonfin/Mount/Start")
        state = wait_for(lambda: mount_state(env).get("state") in ("mounted", "failed") and mount_state(env), 90, 2, "the mount")
        assert state["state"] == "mounted", f"mount state {state['state']}: {state.get('message')}"
        listing = dexec(env, "ls", mount_point).stdout
        assert "Test Movie (2020)" in listing, f"mount listing: {listing!r}"
        return "mounted and listing works"
    if not check("Mount Proton remote through rclone", mount_now):
        REPORT.notes.append("Mount log: " + redact("\n".join(mount_state(env).get("log", [])[-20:])))
        return

    def read_only_and_args():
        touched = dexec(env, "sh", "-c", f"touch '{mount_point}/should-not-exist' 2>&1; echo rc=$?")
        assert "rc=0" not in touched.stdout, "the mount is writable"
        log = "\n".join(mount_state(env).get("log", []))
        assert "Ignored unsafe extra argument" in log, "unsafe arguments were not reported"
        mounts = dexec(env, "sh", "-c", "grep fuse.rclone /proc/self/mountinfo").stdout
        assert " ro," in mounts or " ro " in mounts, f"mount is not read only: {mounts!r}"
        return "read only, unsafe arguments ignored"
    check("Mount is read only and unsafe arguments are ignored", read_only_and_args)

    def stream_library():
        create_library(env, "E2E Stream", mount_point)
        items = wait_for(lambda: [i for i in libraries_items(env) if i.get("Path", "").startswith(mount_point)], 300, 5, "streamed movies to appear")
        status, size = range_read(env, items[0]["Id"])
        cache = dexec(env, "sh", "-c", "ls /cache/protonfin 2>/dev/null | head").stdout
        assert "vfs" in cache, f"cache folder content: {cache!r}"
        return f"{len(items)} items, range {status} with {size} bytes, cache populated"
    check("Jellyfin plays from the mount with cache", stream_library)

    def crash_recovery():
        dexec(env, "pkill", "-9", "-x", "rclone")
        state = wait_for(lambda: mount_state(env).get("state") in ("failed", "stopped") and mount_state(env), 60, 2, "the failure to be noticed")
        recovered = wait_for(lambda: mount_state(env).get("state") == "mounted" and mount_state(env), 180, 5, "automatic remount")
        listing = dexec(env, "ls", mount_point).stdout
        assert "Test Movie (2020)" in listing, "listing missing after remount"
        return "stale mount cleaned and remounted automatically"
    check("Crash recovery remounts automatically", crash_recovery)

    def unmount_and_cache():
        stopped = env.api.json("POST", "/Protonfin/Mount/Stop")
        assert stopped.get("state") == "stopped", f"state {stopped}"
        mounts = dexec(env, "sh", "-c", "grep -c fuse.rclone /proc/self/mountinfo || true").stdout.strip()
        assert mounts == "0", f"still mounted: {mounts}"
        cleared = env.api.json("POST", "/Protonfin/Mount/ClearCache")
        assert cleared.get("ok"), f"clear cache: {cleared}"
        left = dexec(env, "sh", "-c", "ls /cache/protonfin 2>/dev/null | wc -l").stdout.strip()
        assert left == "0", f"cache folder not empty: {left}"
        return "unmounted cleanly and cache cleared"
    check("Unmount and clear cache", unmount_and_cache)

    def auto_mount_after_restart():
        set_config(env, StreamEnabled=True, MountAutoStart=True)
        sh(["docker", "restart", env.container], timeout=180, check_rc=True)
        wait_for(lambda: env.api.request("GET", "/System/Info/Public", auth=False)[0] == 200, 180, 3, "Jellyfin to come back")
        auth = env.api.json("POST", "/Users/AuthenticateByName", {"Username": "e2eadmin", "Pw": env.admin_pw})
        env.api.token = auth["AccessToken"]
        wait_for(lambda: mount_state(env).get("state") == "mounted" and mount_state(env), 150, 5, "automatic mount after startup")
        return "mounted automatically after startup"
    check("Auto mount after Jellyfin restart", auto_mount_after_restart)


def redact(text):
    text = re.sub(r"https?://\S+", "[url]", text or "")
    text = re.sub(r"(?i)(password|token|secret|key)\s*[=:]\s*\S+", r"\1=[redacted]", text)
    return text


def cleanup(env, args):
    if args.keep:
        print(f"Kept container {env.container} and {env.work}", flush=True)
        return
    sh(["docker", "rm", "-f", env.container], timeout=120)
    sh(["docker", "network", "rm", env.network], timeout=60)
    if (env.work).exists():
        sh(["docker", "run", "--rm", "--entrypoint", "rm", "-v", f"{env.work}:/w", env.image_tag, "-rf", "/w/config", "/w/cache", "/w/remote"], timeout=120)
    sh(["docker", "rmi", "-f", env.image_tag], timeout=120)
    shutil.rmtree(env.work, ignore_errors=True)


def finish(args, started):
    out = HERE / "out"
    out.mkdir(exist_ok=True)
    total = len(REPORT.items)
    passed = sum(1 for i in REPORT.items if i["status"] == "PASS")
    failed = len(REPORT.failed)
    skipped = sum(1 for i in REPORT.items if i["status"] == "SKIP")
    stamp = time.strftime("%Y%m%d-%H%M%S")
    lines = [f"# Protonfin end to end report ({args.abi})", "",
             f"Result: **{'PASS' if not failed else 'FAIL'}** - {passed} passed, {failed} failed, {skipped} skipped, {round(time.time() - started)}s", "",
             "## Environment", ""]
    for key, value in REPORT.info.items():
        lines.append(f"- {key}: {value}")
    lines += ["", "## Checks", "", "| Result | Check | Detail |", "| --- | --- | --- |"]
    for item in REPORT.items:
        detail = (item["detail"] or "").replace("|", "/").replace("\n", " ")[:300]
        lines.append(f"| {item['status']} | {item['name']} | {detail} |")
    for note in REPORT.notes:
        lines += ["", "## Notes", "", "```", note, "```"]
    text = "\n".join(lines) + "\n"
    name = f"report-{args.label}" if args.label else f"report-{args.abi}-{stamp}"
    (out / f"{name}.md").write_text(text)
    (out / f"{name}.json").write_text(json.dumps({"info": REPORT.info, "items": REPORT.items}, indent=2))
    print("\n" + text, flush=True)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
