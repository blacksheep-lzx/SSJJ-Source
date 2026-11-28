# -*- coding: utf-8 -*-
"""External local runtime adapter for SSJJ-Source.

Keeps machine-specific discovery, on-demand CDN caching proxy, and lazy asset
bootstrapping outside upstream hotspot files (_work/gateway_8080.py and
_work/launch_lobby.py) so upstream rebases stay clean and minimal.
"""
from __future__ import annotations

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import threading
import urllib.parse
import urllib.request

DEFAULT_UNITY_VERSION = "76376c1d1efcf9fdc47cba965130b916_20261022110940"


def repo_root(start: str | Path | None = None) -> Path:
    if start is not None:
        return Path(start).resolve()
    return Path(__file__).resolve().parent.parent


def load_local_env(root: str | Path | None = None) -> dict[str, str]:
    cfg_path = repo_root(root) / "tools" / "local_env.local.json"
    if not cfg_path.is_file():
        return {}
    try:
        data = json.loads(cfg_path.read_text(encoding="utf-8-sig"))
        return {str(k): str(v) for k, v in data.items() if isinstance(v, str) and v.strip()}
    except Exception:
        return {}


def resolve_battle_dir(root: str | Path | None = None) -> str:
    env_dir = os.environ.get("SSJJ_BATTLE_DIR")
    if env_dir and os.path.isdir(env_dir):
        return env_dir
    cfg = load_local_env(root)
    candidates: list[str] = []
    if cfg.get("battle_dir"):
        candidates.append(cfg["battle_dir"])
    for base in (Path(r"D:\Game\SSJJ-4399\battle"), Path(r"D:\SSJJ-4399\battle")):
        if base.is_dir():
            for child in sorted(base.glob("*_64"), reverse=True):
                if child.is_dir():
                    candidates.append(str(child))
    candidates.extend([r"D:\Game\SSJJ-4399\battle\21_64", r"D:\SSJJ-4399\battle\3_64"])
    for cand in candidates:
        if os.path.isfile(os.path.join(cand, "SSJJ_BattleClient_Unity.exe")):
            return cand
    return r"D:\SSJJ-4399\battle\3_64"


def resolve_lobby_source_dir(root: str | Path | None = None) -> str:
    env_dir = os.environ.get("SSJJ_LOBBY_DIR")
    if env_dir and os.path.isdir(env_dir):
        return env_dir
    cfg = load_local_env(root)
    candidates: list[str] = []
    if cfg.get("lobby_dir"):
        candidates.append(cfg["lobby_dir"])
    candidates.extend([r"D:\Game\SSJJ-4399\Lobby", r"D:\SSJJ\SSJJ-4399\Lobby"])
    for cand in candidates:
        if os.path.isfile(os.path.join(cand, "AirLobbyPreloader.exe")):
            return cand
    return r"D:\Game\SSJJ-4399\Lobby"


def resolve_preload_dir(root: str | Path | None = None) -> str:
    env_dir = os.environ.get("SSJJ_PRELOAD_DIR")
    if env_dir and os.path.isdir(env_dir):
        return env_dir
    cfg = load_local_env(root)
    if cfg.get("preload_dir") and os.path.isdir(cfg["preload_dir"]):
        return cfg["preload_dir"]
    return os.path.join(os.environ.get("LOCALAPPDATA", ""), "Wooduan", "Preload")


def resolve_cdn_base(root: str | Path | None = None) -> str:
    env_base = os.environ.get("SSJJ_CDN_BASE")
    if env_base:
        return env_base.rstrip("/")
    cfg = load_local_env(root)
    return (cfg.get("cdn_base") or "http://cdn.4399ssjj.com/s21").rstrip("/")


def resolve_java_tool(name: str, root: str | Path | None = None) -> str:
    found = shutil.which(name)
    if found:
        return found
    cfg = load_local_env(root)
    for jdk_root in (os.environ.get("JAVA_HOME", ""), cfg.get("java_home", "")):
        if jdk_root:
            cand = os.path.join(jdk_root, "bin", name + ".exe")
            if os.path.isfile(cand):
                return cand
    return name


def detect_default_lobby_swf(root: str | Path, paras_path: str) -> str:
    root_p = repo_root(root)
    legacy = root_p / "_work" / "lobby_air" / "Lobby_013451cd1d4ccdad2e745525781b395e.swf"
    if legacy.is_file():
        return str(legacy)
    for p in (paras_path + ".orig.bak", paras_path):
        if os.path.isfile(p):
            try:
                name = json.loads(Path(p).read_text(encoding="utf-8-sig")).get("lobbyFileName")
                if name:
                    return str(root_p / "_work" / "lobby_air" / name)
            except Exception:
                pass
    lobby_air = root_p / "_work" / "lobby_air"
    if lobby_air.is_dir():
        for swf in sorted(lobby_air.glob("Lobby_*.swf")):
            return str(swf)
    return str(legacy)


def ensure_lobby_runtime_ready(root: str | Path, lobby_source_dir: str, lobby_dir: str) -> str:
    """Lazily prepare extracted/lobby_air_1 and gamedata1.amf3 if missing."""
    root_p = repo_root(root)
    gd_amf3 = root_p / "_work" / "lobby_host" / "cache" / "gamedata1.amf3"
    need_sync = (
        not os.path.isfile(os.path.join(lobby_dir, "AirLobbyPreloader.exe"))
        or not gd_amf3.is_file()
    )
    if need_sync and os.path.isfile(os.path.join(lobby_source_dir, "AirLobbyPreloader.exe")):
        sync_script = root_p / "tools" / "sync_local_assets.py"
        if sync_script.is_file():
            subprocess.run([sys.executable, str(sync_script), "--scope", "lobby"], cwd=str(root_p), check=True)
    if os.path.isfile(os.path.join(lobby_dir, "AirLobbyPreloader.exe")):
        return lobby_dir
    if os.path.isfile(os.path.join(lobby_source_dir, "AirLobbyPreloader.exe")):
        return lobby_source_dir
    return lobby_dir


class LocalCdnProxy:
    """On-demand caching CDN proxy for Unity Windows bundles & AIR lobby assets."""

    def __init__(self, root: str | Path, unity_mirror: str, unity_cache: str, default_version: str = DEFAULT_UNITY_VERSION):
        self.root = repo_root(root)
        self.cdn_base = resolve_cdn_base(self.root)
        self.cdn_cache_dir = str(self.root / "extracted" / "cdn_cache" / "Windows")
        self.local_preload = resolve_preload_dir(self.root)
        self.unity_mirror = unity_mirror
        self.unity_cache = unity_cache
        self.cached_ver_path = os.path.join(self.cdn_cache_dir, "version.php")
        if os.path.isfile(self.cached_ver_path):
            ver = Path(self.cached_ver_path).read_text(encoding="utf-8").strip()
            self.unity_version = ver or default_version
        else:
            self.unity_version = default_version
        cached_manifest = os.path.join(self.cdn_cache_dir, f"AssetBundles_{self.unity_version}2019.manifest")
        mirror_manifest = os.path.join(self.unity_mirror, f"AssetBundles_{self.unity_version}2019.manifest")
        self.unity_manifest = cached_manifest if os.path.isfile(cached_manifest) else mirror_manifest
        self.enabled = os.environ.get("SSJJ_CDN_PROXY", "1") != "0" and not os.path.isfile(mirror_manifest)
        os.makedirs(self.cdn_cache_dir, exist_ok=True)

    def resolve_version_file_or_bytes(self, log_fn=None) -> tuple[str | None, bytes]:
        if os.path.isfile(self.cached_ver_path):
            ver = Path(self.cached_ver_path).read_text(encoding="utf-8").strip()
            if ver:
                return None, ver.encode("utf-8")
        fetched = self.fetch_windows_asset("version.php", log_fn=log_fn)
        if fetched:
            return fetched, b""
        return None, self.unity_version.encode("utf-8")

    def resolve_manifest_file(self, manifest_bn: str, log_fn=None) -> str | None:
        cached = os.path.join(self.cdn_cache_dir, manifest_bn)
        if os.path.isfile(cached):
            return cached
        return self.fetch_windows_asset(manifest_bn, log_fn=log_fn)

    def lookup_local_windows_asset(self, rel_name: str, target_md5: str | None, hash_pool: dict) -> str | None:
        if target_md5 and self.local_preload:
            p_data = os.path.join(self.local_preload, target_md5, "data")
            if os.path.isfile(p_data):
                hash_pool[target_md5] = p_data
                return p_data
        cached_local = os.path.join(self.cdn_cache_dir, rel_name.replace("/", os.sep))
        if os.path.isfile(cached_local):
            return cached_local
        return None

    def fetch_windows_asset(self, rel_name: str, hash_pool: dict | None = None, asset_pool: dict | None = None, log_fn=None) -> str | None:
        if not self.enabled:
            return None
        rel_clean = rel_name.lstrip("/")
        dest = os.path.join(self.cdn_cache_dir, rel_clean.replace("/", os.sep))
        if os.path.isfile(dest) and os.path.getsize(dest) > 0:
            return dest
        url = f"{self.cdn_base}/Windows/{urllib.parse.quote(rel_clean, safe='/$_.()-')}"
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "UnityPlayer/2019.4.14f1"})
            with urllib.request.urlopen(req, timeout=30) as resp:
                data = resp.read()
            if not data:
                return None
            os.makedirs(os.path.dirname(dest), exist_ok=True)
            tmp = f"{dest}.{threading.get_ident()}.tmp"
            with open(tmp, "wb") as f:
                f.write(data)
            os.replace(tmp, dest)
            if hash_pool is not None and "_" in rel_clean:
                tail = rel_clean.rsplit("_", 1)[1].lower()
                if len(tail) == 32:
                    hash_pool[tail] = dest
            if asset_pool is not None:
                asset_pool[rel_clean] = dest
            if log_fn:
                log_fn(f"    [CDN_PROXY] cached Windows/{rel_clean} ({len(data)}B)")
            return dest
        except Exception as exc:
            if log_fn:
                log_fn(f"    [CDN_PROXY] miss Windows/{rel_clean}: {exc}")
            return None

    def fetch_lobby_asset(self, rel_path: str, pristine_dir: str, log_fn=None) -> str | None:
        if not self.enabled:
            return None
        rel_clean = rel_path.lstrip("/")
        os.makedirs(pristine_dir, exist_ok=True)
        dest = os.path.join(pristine_dir, rel_clean.replace("/", "_"))
        if os.path.isfile(dest) and os.path.getsize(dest) > 0:
            return dest
        bases = [self.cdn_base]
        if "RenderThread" in rel_clean or rel_clean.startswith("sign_") or "global" in rel_clean.lower():
            bases.append("http://cdn.4399ssjj.com/global_air")
        if "http://cdn.4399ssjj.com/s3" not in bases:
            bases.append("http://cdn.4399ssjj.com/s3")
        quoted = urllib.parse.quote(rel_clean, safe="/$_.()-")
        for base in bases:
            url = f"{base.rstrip('/')}/{quoted}"
            try:
                req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
                with urllib.request.urlopen(req, timeout=20) as resp:
                    data = resp.read()
                if data is None:
                    continue
                tmp = f"{dest}.{threading.get_ident()}.tmp"
                with open(tmp, "wb") as f:
                    f.write(data)
                os.replace(tmp, dest)
                if log_fn:
                    log_fn(f"    [LOBBY_CDN_PROXY] cached {rel_clean} ({len(data)}B) <- {base}")
                return dest
            except Exception as exc:
                if log_fn:
                    log_fn(f"    [LOBBY_CDN_PROXY] miss {url}: {exc}")
        return None
