# -*- coding: utf-8 -*-
"""External local runtime adapter for SSJJ-Source.

Keeps machine-specific discovery, on-demand CDN caching proxy, and lazy asset
bootstrapping outside upstream hotspot files (_work/gateway_8080.py and
_work/launch_lobby.py) so upstream rebases stay clean and minimal.
"""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import threading
import urllib.parse
import urllib.request

DEFAULT_UNITY_VERSION = "76376c1d1efcf9fdc47cba965130b916_20261022110940"

# Official 21_64 hit-splash prefabs already bundled inside effect/common (mingzhong_*),
# mapped to ResConfigFactory.GetSplashEventId(type, color) -> 139..146 plus legacy 95..97.
_HIT_EFFECT_COMMON_MAPPING = (
    ("139", "hitEffect_0_0", "mingzhong_l"),
    ("140", "hitEffect_0_1", "mingzhong_h"),
    ("141", "hitEffect_0_2", "mingzhong_lan"),
    ("142", "hitEffect_0_3", "mingzhong_meihong"),
    ("143", "hitEffect_1_0", "mingzhong_2_l"),
    ("144", "hitEffect_1_1", "mingzhong_2_h"),
    ("145", "hitEffect_1_2", "mingzhong_2_lan"),
    ("146", "hitEffect_1_3", "mingzhong_2_meihong"),
)
_HIT_EFFECT_COMMON_FALLBACKS = (
    ("95", "mingzhong_meihong"),
    ("96", "mingzhong_2_meihong"),
    ("97", "mingzhong_h"),
)
_EFFECT_COMMON_TAG_RE = re.compile(r'<AssetBundle\b[^>]*\bname="effect/common"[^>]*>', re.IGNORECASE)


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
    lobby_air = root_p / "_work" / "lobby_air"
    legacy = lobby_air / "Lobby_013451cd1d4ccdad2e745525781b395e.swf"
    if legacy.is_file():
        return str(legacy)
    patch_map: dict[str, str] = {}
    map_file = lobby_air / "lobby_patched_map.json"
    if map_file.is_file():
        try:
            raw_map = json.loads(map_file.read_text(encoding="utf-8"))
            if isinstance(raw_map, dict):
                patch_map = {str(k): str(v) for k, v in raw_map.items()}
        except Exception:
            pass
    for p in (paras_path + ".orig.bak", paras_path):
        if os.path.isfile(p):
            try:
                name = json.loads(Path(p).read_text(encoding="utf-8-sig")).get("lobbyFileName")
                if name:
                    mapped = patch_map.get(name)
                    if mapped and (lobby_air / mapped).is_file():
                        return str(lobby_air / mapped)
                    return str(lobby_air / name)
            except Exception:
                pass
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
        self.patched_bundles_dir = str(self.root / "extracted" / "patched_bundles")
        self._patch_lock = threading.Lock()
        os.makedirs(self.cdn_cache_dir, exist_ok=True)
        os.makedirs(self.patched_bundles_dir, exist_ok=True)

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

    def ensure_patched_effect_common(
        self, src_md5: str, hash_pool: dict | None = None, log_fn=None
    ) -> tuple[str, int, str] | None:
        """Build/reuse a patched effect/common bundle that registers event_139..146 hit VFX.

        Official 21_64 SceneBuffLoader hardcodes legacy bundle 'effect/halfloadeffect' which
        was split into per-event bundles in newer manifests, leaving ParticleManager without
        139..146. BattleLoadingManager always loads effect/common and parses its XMLs, and
        effect/common already ships all 8 mingzhong_* prefabs/materials/textures.
        """
        src_md5 = src_md5.lower()
        meta_path = os.path.join(self.patched_bundles_dir, f"effect_common_v1_{src_md5}.json")
        with self._patch_lock:
            if os.path.isfile(meta_path):
                try:
                    meta = json.loads(Path(meta_path).read_text(encoding="utf-8"))
                    p_md5 = str(meta.get("patched_md5", "")).lower()
                    p_path = str(meta.get("patched_path", ""))
                    p_size = int(meta.get("patched_size", 0))
                    if p_md5 and p_size > 0 and os.path.isfile(p_path) and os.path.getsize(p_path) == p_size:
                        if hash_pool is not None:
                            hash_pool[p_md5] = p_path
                        return p_md5, p_size, p_path
                except Exception:
                    pass

            src_path = (hash_pool or {}).get(src_md5)
            if not src_path or not os.path.isfile(src_path):
                src_path = self.lookup_local_windows_asset(f"effect/common_{src_md5}", src_md5, hash_pool or {})
            if not src_path or not os.path.isfile(src_path):
                src_path = self.fetch_windows_asset(f"effect/common_{src_md5}", hash_pool=hash_pool, log_fn=log_fn)
            if not src_path or not os.path.isfile(src_path):
                return None

            try:
                import UnityPy  # type: ignore
            except Exception as exc:
                if log_fn:
                    log_fn(f"    [HIT_VFX_PATCH] skipped (UnityPy unavailable: {exc})")
                return None

            try:
                env = UnityPy.load(src_path)
                objs_by_pid = {obj.path_id: obj for obj in env.objects}
                ab_obj = next(obj for obj in env.objects if obj.type.name == "AssetBundle")
                ab_tt = ab_obj.read_typetree()
                container = ab_tt["m_Container"]
                by_key = {k.lower(): v for k, v in container}

                prefab_info = {}
                for _ev_id, _eff_name, mz_name in _HIT_EFFECT_COMMON_MAPPING:
                    key = f"assets/res/assets/effect/common/hiteffect/{mz_name}/prefab/{mz_name}.prefab"
                    if key not in by_key:
                        if log_fn:
                            log_fn(f"    [HIT_VFX_PATCH] missing {key} in effect/common")
                        return None
                    prefab_info[mz_name] = by_key[key]
                    go_pid = by_key[key]["asset"]["m_PathID"]
                    go = objs_by_pid[go_pid].read()
                    for comp in go.m_Component:
                        c_obj = objs_by_pid.get(comp.component.path_id)
                        if c_obj and c_obj.type.name == "MonoBehaviour":
                            tt = c_obj.read_typetree()
                            if "autoPlay" in tt and "ssjjpaList" in tt:
                                tt["autoPlay"] = 1
                                c_obj.save_typetree(tt)

                existing = {k.lower() for k, _ in container}
                for ev_id, _eff_name, mz_name in _HIT_EFFECT_COMMON_MAPPING:
                    alias = f"assets/res/assets/effect/common/particle/event_{ev_id}.prefab"
                    if alias not in existing:
                        container.append([alias, dict(prefab_info[mz_name])])
                        existing.add(alias)
                for ev_id, mz_name in _HIT_EFFECT_COMMON_FALLBACKS:
                    alias = f"assets/res/assets/effect/common/particle/event_{ev_id}.prefab"
                    if alias not in existing:
                        container.append([alias, dict(prefab_info[mz_name])])
                        existing.add(alias)
                ab_obj.save_typetree(ab_tt)

                effect_lines = [
                    "<effectConfig>",
                    '\t<EffectParticle name="invlidParticleEffect" url="/effect/common/invlidParticleEffect.uf3d"/>',
                ]
                particle_lines = [
                    "<particleEffectConfig>",
                    '\t<moveEntityEffect moveEntityName="INVALID" effectName="invlidParticleEffect"/>',
                ]
                for ev_id, eff_name, mz_name in _HIT_EFFECT_COMMON_MAPPING:
                    effect_lines.append(
                        f'\t<EffectParticle name="{eff_name}" url="/effect/common/hiteffect/{mz_name}.uf3d"/>'
                    )
                    particle_lines.append(f'\t<eventEffect eventId="{ev_id}" effectName="{eff_name}"/>')
                effect_lines.append("</effectConfig>")
                particle_lines.append("</particleEffectConfig>")
                new_effect_xml = "\r\n".join(effect_lines)
                new_particle_xml = "\r\n".join(particle_lines)

                for k, v in env.container.items():
                    kl = k.lower()
                    if kl == "assets/res/assets/effect/common/effectconfig.xml":
                        ta = v.read()
                        ta.m_Script = new_effect_xml
                        ta.save()
                    elif kl == "assets/res/assets/effect/common/particleeffectconfig.xml":
                        ta = v.read()
                        ta.m_Script = new_particle_xml
                        ta.save()

                data = env.file.save(packer="lz4")
                p_md5 = hashlib.md5(data).hexdigest()
                p_size = len(data)
                p_path = os.path.join(self.patched_bundles_dir, f"effect_common_{p_md5}.bundle")
                tmp_path = f"{p_path}.{threading.get_ident()}.tmp"
                with open(tmp_path, "wb") as f:
                    f.write(data)
                os.replace(tmp_path, p_path)

                meta = {
                    "src_md5": src_md5,
                    "patched_md5": p_md5,
                    "patched_size": p_size,
                    "patched_path": p_path,
                }
                Path(meta_path).write_text(json.dumps(meta, indent=2), encoding="utf-8")
                if hash_pool is not None:
                    hash_pool[p_md5] = p_path
                if log_fn:
                    log_fn(f"    [HIT_VFX_PATCH] built effect/common {src_md5[:8]} -> {p_md5[:8]} ({p_size}B)")
                return p_md5, p_size, p_path
            except Exception as exc:
                if log_fn:
                    log_fn(f"    [HIT_VFX_PATCH] failed: {exc}")
                return None

    def patch_manifest_bytes(self, raw_bytes: bytes, hash_pool: dict | None = None, log_fn=None) -> bytes:
        """Rewrite effect/common entry in served manifest XML to the hit-VFX patched bundle."""
        if os.environ.get("SSJJ_PATCH_HIT_VFX", "1") == "0":
            return raw_bytes
        try:
            text = raw_bytes.decode("utf-8", errors="replace")
            m = _EFFECT_COMMON_TAG_RE.search(text)
            if not m:
                return raw_bytes
            tag = m.group(0)
            md5_m = re.search(r'\bmd5="([0-9a-fA-F]{32})"', tag)
            if not md5_m:
                return raw_bytes
            src_md5 = md5_m.group(1).lower()
            patched = self.ensure_patched_effect_common(src_md5, hash_pool=hash_pool, log_fn=log_fn)
            if not patched:
                return raw_bytes
            p_md5, p_size, _ = patched
            new_tag = re.sub(r'\bmd5="[0-9a-fA-F]{32}"', f'md5="{p_md5}"', tag)
            new_tag = re.sub(r'\bcrc="\d+"', 'crc="0"', new_tag)
            new_tag = re.sub(r'\bsize="\d+"', f'size="{p_size}"', new_tag)
            if new_tag == tag:
                return raw_bytes
            patched_text = text[:m.start()] + new_tag + text[m.end():]
            return patched_text.encode("utf-8")
        except Exception as exc:
            if log_fn:
                log_fn(f"    [HIT_VFX_PATCH] manifest rewrite warn: {exc}")
            return raw_bytes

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
