# -*- coding: utf-8 -*-
"""Unified, idempotent local asset sync, validation, and on-demand BSP extractor.

Replaces separate battle/lobby extraction scripts with one clean entrypoint:
  python tools/sync_local_assets.py --check
  python tools/sync_local_assets.py
  python tools/sync_local_assets.py --force --scope lobby
  python tools/sync_local_assets.py --scope bsp --maps map1,map12,map44
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import urllib.request
import xml.etree.ElementTree as ET
import zlib

TOOLS_DIR = Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

from local_runtime import (
    repo_root,
    resolve_battle_dir,
    resolve_cdn_base,
    resolve_java_tool,
    resolve_lobby_source_dir,
    resolve_preload_dir,
)

ROOT = repo_root()
TABLES_OUT = ROOT / "Game source" / "06_singleplayer" / "tables_json"
CDN_CACHE = ROOT / "extracted" / "cdn_cache" / "Windows"
SERVER_PLUGINS_MANAGED = ROOT / "SSJJ-Server" / "Assets" / "Plugins" / "Managed"
SERVER_PLUGINS_X64 = ROOT / "SSJJ-Server" / "Assets" / "Plugins" / "x86_64"
DEFAULT_BASELINE_MAPS = ("map1", "map2", "map3", "map12", "map44", "map111", "map9003", "map100001")
DEFAULT_MANAGED_DLLS = (
    "protobuf-net.dll",
    "SSJJ.Contract.dll",
    "SSJJ.Contract.Serializer.dll",
    "base.net.dll",
    "configNet.dll",
    "physics.net.dll",
    "weaponPredicateNet.net.dll",
    "ssjj.net.dll",
    "itween.net.dll",
)
DEFAULT_NATIVE_DLLS = (
    "WizzardEngine.dll",
    "PhysX3_x64.dll",
    "PhysX3Common_x64.dll",
    "PhysX3Cooking_x64.dll",
    "PhysX3CharacterKinematic_x64.dll",
    "NaviProxy.dll",
    "nvToolsExt64_1.dll",
    "RapidXml.dll",
    "vcruntime140.dll",
)
KNOWN_CLIENT_SHA256S = {
    "28D8901BCEAEF5ED39000D1603F094532120EDA15D46F2AB0DEBF4C6EE45F089": "3_64 official",
    "6C590747CA885588A55F612C75F1428B30C70DB2A0F0A4E4A8B5BF2C52108295": "21_64 (1.0.1.698) official",
}
XOR_KEY = b"3.1415"
BLOCK_SIZE = 1024
OFFSET_IN_BLOCK = 91


def bsp_out_dir() -> Path:
    return Path(os.environ.get("SSJJ_BSP_DIR") or (ROOT / "extracted" / "bsp"))


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest().upper()


def http_get(url: str, timeout: int = 30, user_agent: str = "UnityPlayer/2019.4.14f1") -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": user_agent})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return resp.read()


def atomic_write(dest: Path, data: bytes) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest.with_suffix(dest.suffix + ".tmp")
    tmp.write_bytes(data)
    os.replace(tmp, dest)


def parse_required_managed_dlls() -> list[str]:
    csproj = ROOT / "SSJJ-Server" / "SSJJ-Server.csproj"
    if not csproj.is_file():
        return list(DEFAULT_MANAGED_DLLS)
    found: list[str] = []
    try:
        tree = ET.parse(csproj)
        for elem in tree.iter():
            if elem.tag.endswith("HintPath") and elem.text:
                norm = elem.text.replace("\\", "/")
                if "Assets/Plugins/Managed/" in norm:
                    name = norm.rsplit("/", 1)[-1].strip()
                    if name and name not in found:
                        found.append(name)
    except Exception:
        pass
    return found or list(DEFAULT_MANAGED_DLLS)


def discover_referenced_tables() -> list[str]:
    baseline = ["Weapon.json", "WeaponSkill.json", "WeaponSkinInfo.json", "predicableConfig.xml"]
    src_dir = ROOT / "SSJJ-Server" / "src"
    if not src_dir.is_dir():
        return baseline
    pat = re.compile(r'tables_json[^"\r\n]*?([A-Za-z0-9_]+\.(?:json|xml))')
    for cs in src_dir.rglob("*.cs"):
        try:
            txt = cs.read_text(encoding="utf-8", errors="ignore")
        except Exception:
            continue
        for m in pat.finditer(txt):
            fn = m.group(1)
            if fn not in baseline:
                baseline.append(fn)
    return baseline


def load_manifest(cdn_base: str, offline: bool = False, prefer_cache: bool = True) -> tuple[str, dict[str, tuple[str, int]]]:
    CDN_CACHE.mkdir(parents=True, exist_ok=True)
    ver_file = CDN_CACHE / "version.php"
    version = ver_file.read_text(encoding="utf-8").strip() if ver_file.is_file() else ""
    if not prefer_cache and not offline:
        try:
            remote_ver = http_get(f"{cdn_base}/Windows/version.php", timeout=10).decode("utf-8").strip()
            if remote_ver:
                version = remote_ver
                ver_file.write_text(version, encoding="utf-8")
        except Exception as exc:
            print(f"[WARN] Failed to refresh version.php ({exc}); using cached version={version!r}")
    if not version and not offline:
        version = http_get(f"{cdn_base}/Windows/version.php", timeout=10).decode("utf-8").strip()
        if version:
            ver_file.write_text(version, encoding="utf-8")
    if not version:
        raise RuntimeError("No Unity asset version available from local cache or CDN")

    manifest_name = f"AssetBundles_{version}2019.manifest"
    manifest_file = CDN_CACHE / manifest_name
    if not manifest_file.is_file():
        if offline:
            raise RuntimeError(f"Manifest missing in offline mode: {manifest_file}")
        print(f"[CDN] Downloading {manifest_name} ...")
        atomic_write(manifest_file, http_get(f"{cdn_base}/Windows/{manifest_name}", timeout=30))

    entries: dict[str, tuple[str, int]] = {}
    root = ET.fromstring(manifest_file.read_bytes())
    for elem in root.iter("AssetBundle"):
        name = (elem.get("name") or "").strip()
        md5 = (elem.get("md5") or "").strip().lower()
        size = int(elem.get("size") or "0")
        if name and md5:
            entries[name.lower()] = (md5, size)
    return version, entries


def resolve_bundle(
    bundle_name: str,
    manifest: dict[str, tuple[str, int]],
    preload_dir: Path,
    cdn_base: str,
    offline: bool = False,
) -> tuple[Path | None, str]:
    key = bundle_name.lower()
    if key not in manifest:
        return None, "not-in-manifest"
    md5, _ = manifest[key]

    preload_cand = preload_dir / md5 / "data"
    if preload_cand.is_file() and preload_cand.stat().st_size > 0:
        return preload_cand, "Preload"

    rel = f"{bundle_name}_{md5}"
    cached = CDN_CACHE / Path(rel)
    if cached.is_file() and cached.stat().st_size > 0:
        return cached, "CDN cache"

    if offline:
        return None, "missing-offline"

    url = f"{cdn_base}/Windows/{rel}"
    print(f"[CDN] Downloading {bundle_name} ({md5}) ...")
    atomic_write(cached, http_get(url, timeout=60))
    return cached, "Official CDN"


def _read_text_assets(bundle_path: Path) -> dict[str, bytes]:
    import UnityPy

    env = UnityPy.load(str(bundle_path))
    assets: dict[str, bytes] = {}
    for obj in env.objects:
        if obj.type.name != "TextAsset":
            continue
        data = obj.read()
        script = data.m_Script
        raw = script.encode("utf-8", "surrogateescape") if isinstance(script, str) else bytes(script)
        assets[data.m_Name] = raw
    return assets


def _csv_bytes_to_rows_json(raw: bytes, dest: Path) -> int:
    text = raw.decode("utf-8-sig", errors="replace")
    reader = csv.DictReader(io.StringIO(text))
    rows: list[dict[str, str]] = []
    for row in reader:
        cleaned = {k.strip(): (v if v is not None else "") for k, v in row.items() if k is not None}
        if any(cleaned.values()):
            rows.append(cleaned)
    atomic_write(dest, json.dumps({"rows": rows}, ensure_ascii=False, indent=2).encode("utf-8"))
    return len(rows)


def normalize_map_key(map_name: str) -> str:
    m = map_name.strip().lower()
    return f"map{m}" if m.isdigit() else m


def ensure_map_bsp(
    map_name: str,
    preload_dir: Path | str | None = None,
    cdn_base: str | None = None,
    offline: bool = False,
    force: bool = False,
    manifest_cache: dict[str, tuple[str, int]] | None = None,
) -> bool:
    """Ensure extracted/bsp/<map>/model.bsp.raw exists, extracting on demand if needed."""
    map_key = normalize_map_key(map_name)
    out_file = bsp_out_dir() / map_key / "model.bsp.raw"
    if not force and out_file.is_file() and out_file.stat().st_size > 0:
        return True

    p_dir = Path(preload_dir) if preload_dir else Path(resolve_preload_dir(ROOT))
    c_base = (cdn_base or resolve_cdn_base(ROOT)).rstrip("/")

    manifest = manifest_cache
    if manifest is None:
        _, manifest = load_manifest(c_base, offline=offline, prefer_cache=True)

    bundle_key = f"maps/{map_key}"
    if bundle_key not in manifest and not offline and manifest_cache is None:
        _, manifest = load_manifest(c_base, offline=False, prefer_cache=False)

    bundle_path, source = resolve_bundle(bundle_key, manifest, p_dir, c_base, offline=offline)
    if bundle_path is None:
        print(f"[BSP] Missing bundle for {map_key} ({source})")
        return False

    import UnityPy

    env = UnityPy.load(str(bundle_path))
    bsp_bytes: bytes | None = None
    for obj in env.objects:
        if obj.type.name != "TextAsset":
            continue
        data = obj.read()
        if data.m_Name.lower() in ("model.bsp.raw", "model.bsp.raw.bytes", "model.bsp"):
            script = data.m_Script
            bsp_bytes = script.encode("utf-8", "surrogateescape") if isinstance(script, str) else bytes(script)
            break
    if not bsp_bytes:
        for obj in env.objects:
            if obj.type.name != "TextAsset":
                continue
            data = obj.read()
            if "bsp" in data.m_Name.lower():
                script = data.m_Script
                bsp_bytes = script.encode("utf-8", "surrogateescape") if isinstance(script, str) else bytes(script)
                break
    if not bsp_bytes:
        print(f"[BSP] No BSP TextAsset found in {bundle_key}")
        return False

    atomic_write(out_file, bsp_bytes)
    print(f"[BSP] Extracted {map_key} <- {source} ({len(bsp_bytes)} B, magic={bsp_bytes[:4]!r})")
    return True


def _game_resource_xor(raw: bytes) -> bytes:
    buf = bytearray(raw)
    blocks = (len(buf) + BLOCK_SIZE - 1) // BLOCK_SIZE
    for k in range(blocks):
        pos = k * BLOCK_SIZE + OFFSET_IN_BLOCK
        if pos < len(buf):
            buf[pos] ^= XOR_KEY[5 - (k % 6)]
    return bytes(buf)


def decode_gamedata_bin(raw: bytes) -> bytes:
    xored = _game_resource_xor(raw)
    layer1 = zlib.decompress(xored)
    try:
        return zlib.decompress(layer1)
    except zlib.error:
        return layer1


class SyncReport:
    def __init__(self) -> None:
        self.ok: list[str] = []
        self.synced: list[str] = []
        self.missing: list[str] = []
        self.warnings: list[str] = []

    def add_ok(self, msg: str) -> None:
        self.ok.append(msg)

    def add_synced(self, msg: str) -> None:
        self.synced.append(msg)
        print(f"  [SYNCED] {msg}")

    def add_missing(self, msg: str) -> None:
        self.missing.append(msg)
        print(f"  [MISSING] {msg}")

    def add_warn(self, msg: str) -> None:
        self.warnings.append(msg)
        print(f"  [WARN] {msg}")


def sync_dlls(report: SyncReport, check_only: bool, force: bool) -> None:
    battle_dir = Path(resolve_battle_dir(ROOT))
    managed_src = battle_dir / "SSJJ_BattleClient_Unity_Data" / "Managed"
    native_src = battle_dir / "SSJJ_BattleClient_Unity_Data" / "Plugins" / "x86_64"
    print(f"[Scope:dlls] Battle client: {battle_dir}")

    client_dll = managed_src / "Assembly-CSharp.dll"
    if client_dll.is_file():
        digest = sha256_file(client_dll)
        env_sha = (os.environ.get("SSJJ_CLIENT_SHA256") or "").strip().upper()
        if digest in KNOWN_CLIENT_SHA256S or (env_sha and digest == env_sha):
            label = KNOWN_CLIENT_SHA256S.get(digest, "SSJJ_CLIENT_SHA256")
            report.add_ok(f"Assembly-CSharp.dll verified ({label})")
        else:
            report.add_warn(
                f"Client Assembly-CSharp.dll SHA256={digest} is unrecognized (client upgraded?). "
                f"Set SSJJ_CLIENT_SHA256={digest} or update ALLOWED_CLIENT_SHA256S in _work/launch_server_client.py."
            )
    else:
        report.add_missing(f"Battle client Assembly-CSharp.dll not found under {managed_src} (source: Local Client)")

    req_managed = parse_required_managed_dlls()
    for name in req_managed:
        src = managed_src / name
        dst = SERVER_PLUGINS_MANAGED / name
        if not src.is_file():
            if dst.is_file():
                report.add_ok(f"Managed/{name} (present; source client unavailable)")
            else:
                report.add_missing(f"Managed/{name} (source: Local Client {managed_src})")
            continue
        same = dst.is_file() and dst.stat().st_size == src.stat().st_size and sha256_file(dst) == sha256_file(src)
        if same and not force:
            report.add_ok(f"Managed/{name}")
        elif check_only:
            state = "outdated vs client" if dst.is_file() else "missing"
            report.add_missing(f"Managed/{name} ({state}; source: Local Client {src})")
        else:
            SERVER_PLUGINS_MANAGED.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, dst)
            report.add_synced(f"Managed/{name} <- Local Client")

    native_names = list(DEFAULT_NATIVE_DLLS)
    for name in native_names:
        src = native_src / name
        dst = SERVER_PLUGINS_X64 / name
        if not src.is_file():
            if dst.is_file():
                report.add_ok(f"x86_64/{name}")
            elif name in DEFAULT_NATIVE_DLLS:
                report.add_missing(f"x86_64/{name} (source: Local Client {native_src})")
            continue
        same = dst.is_file() and dst.stat().st_size == src.stat().st_size and sha256_file(dst) == sha256_file(src)
        if same and not force:
            report.add_ok(f"x86_64/{name}")
        elif check_only:
            state = "outdated vs client" if dst.is_file() else "missing"
            report.add_missing(f"x86_64/{name} ({state}; source: Local Client {src})")
        else:
            SERVER_PLUGINS_X64.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, dst)
            report.add_synced(f"x86_64/{name} <- Local Client")


def sync_tables(
    report: SyncReport,
    check_only: bool,
    force: bool,
    preload_dir: Path,
    cdn_base: str,
    offline: bool,
    manifest: dict[str, tuple[str, int]] | None,
) -> dict[str, tuple[str, int]] | None:
    print(f"[Scope:tables] Target: {TABLES_OUT}")
    required = discover_referenced_tables()
    known_csv = {"Weapon.json": "Weapon", "WeaponSkill.json": "WeaponSkill", "WeaponSkinInfo.json": "WeaponSkinInfo"}

    missing_files = [fn for fn in required if not (TABLES_OUT / fn).is_file() or (TABLES_OUT / fn).stat().st_size == 0]
    if not missing_files and not force:
        for fn in required:
            report.add_ok(f"tables_json/{fn}")
        return manifest

    if check_only:
        for fn in missing_files:
            report.add_missing(f"tables_json/{fn} (source: Preload / Official CDN tables bundle)")
        return manifest

    if manifest is None:
        _, manifest = load_manifest(cdn_base, offline=offline, prefer_cache=not force)

    need_csv = [fn for fn in required if fn in known_csv and (force or fn in missing_files)]
    unknown_tables = [fn for fn in required if fn not in known_csv and fn != "predicableConfig.xml" and fn in missing_files]

    if need_csv or unknown_tables:
        t_bundle, src = resolve_bundle("tables", manifest, preload_dir, cdn_base, offline=offline)
        if t_bundle is None:
            report.add_missing(f"tables bundle ({src}; source: Preload / Official CDN)")
        else:
            assets = _read_text_assets(t_bundle)
            for fn in need_csv:
                asset_name = known_csv[fn]
                raw = assets.get(asset_name)
                if raw is None:
                    report.add_missing(f"tables_json/{fn} (TextAsset '{asset_name}' absent in tables bundle)")
                else:
                    cnt = _csv_bytes_to_rows_json(raw, TABLES_OUT / fn)
                    report.add_synced(f"tables_json/{fn} ({cnt} rows <- {src})")
            for fn in unknown_tables:
                stem = Path(fn).stem
                raw = assets.get(stem)
                if raw is not None and fn.endswith(".json"):
                    cnt = _csv_bytes_to_rows_json(raw, TABLES_OUT / fn)
                    report.add_synced(f"tables_json/{fn} ({cnt} rows <- {src} [auto-discovered])")
                elif raw is not None:
                    atomic_write(TABLES_OUT / fn, raw)
                    report.add_synced(f"tables_json/{fn} ({len(raw)} B <- {src} [auto-discovered])")
                else:
                    report.add_missing(f"tables_json/{fn} (new upstream table not found in 'tables' bundle)")

    if force or "predicableConfig.xml" in missing_files:
        w_bundle, src = resolve_bundle("weapon/default", manifest, preload_dir, cdn_base, offline=offline)
        if w_bundle is None:
            report.add_missing(f"tables_json/predicableConfig.xml ({src}; source: Preload / Official CDN weapon/default)")
        else:
            pred = _read_text_assets(w_bundle).get("predicableConfig")
            if pred is None:
                report.add_missing("tables_json/predicableConfig.xml (TextAsset absent in weapon/default)")
            else:
                atomic_write(TABLES_OUT / "predicableConfig.xml", pred)
                report.add_synced(f"tables_json/predicableConfig.xml ({len(pred)} B <- {src})")

    return manifest


def sync_bsps(
    report: SyncReport,
    check_only: bool,
    force: bool,
    maps: list[str],
    all_preloaded: bool,
    preload_dir: Path,
    cdn_base: str,
    offline: bool,
    manifest: dict[str, tuple[str, int]] | None,
) -> dict[str, tuple[str, int]] | None:
    out_dir = bsp_out_dir()
    print(f"[Scope:bsp] Target: {out_dir}")
    requested = [normalize_map_key(m) for m in maps if m.strip()]

    if all_preloaded and preload_dir.is_dir():
        if manifest is None:
            _, manifest = load_manifest(cdn_base, offline=offline, prefer_cache=not force)
        for name, (md5, _) in manifest.items():
            m = re.fullmatch(r"maps/(map\d+)", name)
            if m and (preload_dir / md5 / "data").is_file() and m.group(1) not in requested:
                requested.append(m.group(1))

    for map_key in requested:
        out_file = out_dir / map_key / "model.bsp.raw"
        if not force and out_file.is_file() and out_file.stat().st_size > 0:
            report.add_ok(f"bsp/{map_key}/model.bsp.raw")
            continue
        if check_only:
            report.add_missing(f"bsp/{map_key}/model.bsp.raw (source: Preload / Official CDN maps/{map_key})")
            continue
        if manifest is None:
            _, manifest = load_manifest(cdn_base, offline=offline, prefer_cache=not force)
        if ensure_map_bsp(map_key, preload_dir=preload_dir, cdn_base=cdn_base, offline=offline, force=force, manifest_cache=manifest):
            report.add_synced(f"bsp/{map_key}/model.bsp.raw")
        else:
            report.add_missing(f"bsp/{map_key}/model.bsp.raw (failed extraction from Preload/CDN)")
    return manifest


def sync_lobby(report: SyncReport, check_only: bool, force: bool, cdn_base: str, offline: bool) -> None:
    lobby_src = Path(resolve_lobby_source_dir(ROOT))
    paras_path = lobby_src / "paras.dat"
    print(f"[Scope:lobby] Source: {lobby_src}")

    if not paras_path.is_file():
        report.add_missing(f"Official Lobby paras.dat not found in {lobby_src} (source: Local Client)")
        return

    paras = json.loads(paras_path.read_text(encoding="utf-8-sig"))
    eff_cdn = (paras.get("resurl") or cdn_base).rstrip("/")
    lobby_swf_name = paras.get("lobbyFileName") or ""
    res_config_name = paras.get("resConfigFileName") or ""
    if not lobby_swf_name or not res_config_name:
        report.add_missing("paras.dat missing lobbyFileName or resConfigFileName")
        return

    # 1. Non-destructive AIR runtime copy
    runtime_copy = ROOT / "extracted" / "lobby_air_1"
    orig_bak = runtime_copy / "paras.dat.orig.bak"
    runtime_ok = (
        (runtime_copy / "AirLobbyPreloader.exe").is_file()
        and orig_bak.is_file()
        and sha256_file(orig_bak) == sha256_file(paras_path)
    )
    if runtime_ok and not force:
        report.add_ok("extracted/lobby_air_1 (matches installed Lobby paras.dat)")
    elif check_only:
        reason = "outdated vs installed Lobby/paras.dat" if (runtime_copy / "AirLobbyPreloader.exe").is_file() else "missing"
        report.add_missing(f"extracted/lobby_air_1 ({reason}; source: Local Client {lobby_src})")
    else:
        shutil.copytree(lobby_src, runtime_copy, dirs_exist_ok=True, ignore=shutil.ignore_patterns("*.bak", "md5cache"))
        shutil.copy2(paras_path, orig_bak)
        report.add_synced(f"extracted/lobby_air_1 <- Local Client ({lobby_src})")

    # 2. Lobby_*.swf (pristine MD5-verified original + A3 MD5-named patched sibling)
    lobby_swf_dest = ROOT / "_work" / "lobby_air" / lobby_swf_name
    from patch_lobby_swf import _expected_md5_from_name, _file_md5, patch_lobby_swf

    orig_md5_expected = _expected_md5_from_name(lobby_swf_dest)
    orig_valid = (
        lobby_swf_dest.is_file()
        and lobby_swf_dest.stat().st_size > 0
        and (orig_md5_expected is None or _file_md5(lobby_swf_dest) == orig_md5_expected)
    )
    if orig_valid and not force:
        report.add_ok(f"_work/lobby_air/{lobby_swf_name}")
    elif check_only:
        reason = "MD5 mismatch vs filename" if lobby_swf_dest.is_file() else "missing"
        report.add_missing(f"_work/lobby_air/{lobby_swf_name} ({reason}; source: Official CDN {eff_cdn}/{lobby_swf_name})")
    elif offline:
        report.add_missing(f"_work/lobby_air/{lobby_swf_name} (offline; source: Official CDN)")
    else:
        # If an earlier in-place patch lives at lobby_swf_dest, relocate it first before restoring pristine original
        if lobby_swf_dest.is_file() and orig_md5_expected and _file_md5(lobby_swf_dest) != orig_md5_expected:
            patch_lobby_swf(lobby_swf_dest, check_only=False)
        atomic_write(lobby_swf_dest, http_get(f"{eff_cdn}/{lobby_swf_name}", user_agent="Mozilla/5.0"))
        report.add_synced(f"_work/lobby_air/{lobby_swf_name} <- Official CDN")

    if lobby_swf_dest.is_file() and lobby_swf_dest.stat().st_size > 0:
        swf_ok, swf_msg = patch_lobby_swf(lobby_swf_dest, check_only=check_only)
        if swf_ok:
            if "already patched" in swf_msg:
                report.add_ok(f"A3 SWF anti-focus-out patch ({swf_msg})")
            else:
                report.add_synced(f"A3 SWF anti-focus-out patch ({swf_msg})")
        else:
            report.add_missing(f"A3 SWF anti-focus-out patch ({swf_msg})")

    # 3. config/res_config_*.xml
    pristine_dir = ROOT / "_work" / "lobby_host" / "cdn_pristine"
    rc_dest = pristine_dir / f"config_{res_config_name}"
    rc_data: bytes | None = None
    if rc_dest.is_file() and rc_dest.stat().st_size > 0 and not force:
        rc_data = rc_dest.read_bytes()
        report.add_ok(f"cdn_pristine/config_{res_config_name}")
    elif check_only:
        report.add_missing(f"cdn_pristine/config_{res_config_name} (source: Official CDN {eff_cdn}/config/{res_config_name})")
    elif offline:
        report.add_missing(f"cdn_pristine/config_{res_config_name} (offline; source: Official CDN)")
    else:
        rc_data = http_get(f"{eff_cdn}/config/{res_config_name}", user_agent="Mozilla/5.0")
        atomic_write(rc_dest, rc_data)
        report.add_synced(f"cdn_pristine/config_{res_config_name} <- Official CDN")

    # 4. template/GameData_*.bin -> cache/gamedata1.amf3
    gd_amf3_dest = ROOT / "_work" / "lobby_host" / "cache" / "gamedata1.amf3"
    gd_url = None
    if rc_data:
        for elem in ET.fromstring(rc_data).iter():
            url = elem.get("url") or ""
            if url.startswith("template/GameData_") and url.endswith(".bin"):
                gd_url = url
                break

    gd_bin_dest = pristine_dir / gd_url.replace("/", "_") if gd_url else None
    gd_ready = (
        gd_amf3_dest.is_file()
        and gd_amf3_dest.stat().st_size > 1024 * 1024
        and (gd_bin_dest is None or (gd_bin_dest.is_file() and gd_amf3_dest.stat().st_mtime >= gd_bin_dest.stat().st_mtime))
    )
    if gd_ready and not force:
        report.add_ok("lobby_host/cache/gamedata1.amf3")
    elif check_only:
        report.add_missing(f"lobby_host/cache/gamedata1.amf3 (source: Official CDN {gd_url or 'template/GameData_*.bin'})")
    elif not gd_url or not gd_bin_dest:
        report.add_missing("template/GameData_*.bin entry not found in res_config")
    else:
        if force or not gd_bin_dest.is_file():
            if offline:
                report.add_missing(f"{gd_url} (offline; source: Official CDN)")
                return
            atomic_write(gd_bin_dest, http_get(f"{eff_cdn}/{gd_url}", user_agent="Mozilla/5.0"))
        amf3_bytes = decode_gamedata_bin(gd_bin_dest.read_bytes())
        atomic_write(gd_amf3_dest, amf3_bytes)
        report.add_synced(f"lobby_host/cache/gamedata1.amf3 ({len(amf3_bytes)} B <- {gd_url})")


def sync_storage(report: SyncReport, check_only: bool, force: bool) -> None:
    print("[Scope:storage] Target: _work/storage_grand_slam.bin")
    storage_bin = ROOT / "_work" / "storage_grand_slam.bin"
    gd_amf3 = ROOT / "_work" / "lobby_host" / "cache" / "gamedata1.amf3"
    if not gd_amf3.is_file():
        report.add_missing("_work/storage_grand_slam.bin (blocked: gamedata1.amf3 missing)")
        return

    fresh = (
        storage_bin.is_file()
        and storage_bin.stat().st_size >= 1024
        and storage_bin.stat().st_mtime >= gd_amf3.stat().st_mtime
    )
    if fresh and not force:
        report.add_ok(f"_work/storage_grand_slam.bin ({storage_bin.stat().st_size} B)")
        return
    if check_only:
        reason = "outdated vs gamedata1.amf3" if storage_bin.is_file() else "missing"
        report.add_missing(f"_work/storage_grand_slam.bin ({reason}; source: Java BuildFullStorage)")
        return

    java_dir = ROOT / "_work" / "lobby_host" / "java"
    java_build = ROOT / "_work" / "lobby_host" / "java_build"
    java_build.mkdir(parents=True, exist_ok=True)
    javac = resolve_java_tool("javac", ROOT)
    java = resolve_java_tool("java", ROOT)
    amf = Path("com") / "strikegod" / "downloader" / "service"
    sources = [
        "BuildFullStorage.java",
        str(amf / "Amf3Encoder.java"),
        str(amf / "Amf3TypedObject.java"),
        str(amf / "Amf3Decoder.java"),
    ]
    subprocess.run([javac, "-encoding", "UTF-8", "-d", str(java_build), *sources], cwd=str(java_dir), check=True)
    subprocess.run([java, "-Dfile.encoding=UTF-8", "-cp", str(java_build), "BuildFullStorage"], cwd=str(java_dir), check=True)
    report.add_synced(f"_work/storage_grand_slam.bin ({storage_bin.stat().st_size} B <- BuildFullStorage)")


def main() -> int:
    parser = argparse.ArgumentParser(description="Unified local asset sync & check for SSJJ-Source")
    parser.add_argument("--check", action="store_true", help="Read-only check; exit 1 if any required asset is missing/outdated")
    parser.add_argument("--force", action="store_true", help="Force re-sync/re-extract items in selected scope")
    parser.add_argument(
        "--scope",
        default="all",
        choices=("all", "dlls", "tables", "bsp", "lobby", "storage"),
        help="Asset group to check or sync (default: all)",
    )
    parser.add_argument(
        "--maps",
        default=",".join(DEFAULT_BASELINE_MAPS),
        help="Comma-separated map names for bsp scope",
    )
    parser.add_argument("--all-preloaded-maps", action="store_true", help="Include all maps/map* found in local Preload cache")
    parser.add_argument("--preload-dir", default=resolve_preload_dir(ROOT))
    parser.add_argument("--cdn-base", default=resolve_cdn_base(ROOT))
    parser.add_argument("--offline", action="store_true", help="Do not hit external CDN")
    args = parser.parse_args()

    preload_dir = Path(args.preload_dir)
    cdn_base = args.cdn_base.rstrip("/")
    report = SyncReport()
    manifest: dict[str, tuple[str, int]] | None = None

    scopes = ("dlls", "tables", "bsp", "lobby", "storage") if args.scope == "all" else (args.scope,)
    if "dlls" in scopes:
        sync_dlls(report, args.check, args.force)
    if "tables" in scopes:
        manifest = sync_tables(report, args.check, args.force, preload_dir, cdn_base, args.offline, manifest)
    if "bsp" in scopes:
        maps = [m.strip() for m in args.maps.split(",") if m.strip()]
        manifest = sync_bsps(report, args.check, args.force, maps, args.all_preloaded_maps, preload_dir, cdn_base, args.offline, manifest)
    if "lobby" in scopes:
        sync_lobby(report, args.check, args.force, cdn_base, args.offline)
    if "storage" in scopes:
        sync_storage(report, args.check, args.force)

    print(
        f"\n[Summary] OK={len(report.ok)}  SYNCED={len(report.synced)}  "
        f"MISSING={len(report.missing)}  WARN={len(report.warnings)}"
    )
    if report.missing:
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
