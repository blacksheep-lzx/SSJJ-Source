# -*- coding: utf-8 -*-
"""Build the local battle launch config from the offline lobby profile."""
from __future__ import annotations

import argparse
import ctypes
import json
import os
from pathlib import Path
import subprocess
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from launch_server_client import (
    BATTLE_DIR as RESOLVED_BATTLE_DIR,
    CLIENT_DLL,
    CLIENT_EXE,
    ORIG_SHA256,
    PRELOAD_DIR,
    build_battle_client_cmd,
    ensure_map_bsp_available,
    is_port_open,
    is_verified_client_dll,
    launch_battle_client_visible,
    sha256_file,
)


ROOT = Path(__file__).resolve().parent.parent
CAREER_ANIM_MODELS_PATH = (
    ROOT / "SSJJ-Server" / "Data" / "career_anim_models.json"
    if (ROOT / "SSJJ-Server" / "Data" / "career_anim_models.json").is_file()
    else ROOT / "runtime" / "server" / "Data" / "career_anim_models.json"
)
VIEWHAND_BUNDLES = frozenset({
    "acg_paila", "acg_yiliya", "acg_yiliya_ss1", "aierya_4399", "anqila", "ares1", "assassin",
    "attendant_summer", "axiuluo_a", "baihu", "bankx_a", "bojue", "chixia1", "chixia2",
    "cia_girl", "cia_girl1", "ct_knight1", "ct_mask", "ct_navy", "ct_wuya", "ct_ziyan",
    "daodangui2022", "destroyrider", "diaochan", "dieying_4399", "dj_girl", "dj_girl_t",
    "dog_02", "feila", "geiger", "gezhe", "gezhe2", "guardian_a", "guardian_b1", "guardian_b2",
    "hasu_a", "hasu_b1", "hellwalker", "huanling", "huanyu", "hyaena", "jiqiaoshi",
    "jiuhudui2022", "lilith", "longnv", "longyin", "longyin_renzhe", "longyin_yh1_v3",
    "luna", "lurker", "lvbu", "machao", "magician", "man", "matrix", "matrix_s3a",
    "meatwoman_s3", "mechaman_ct", "mechaman_t", "mechawoman_ct", "mechawoman_t",
    "miko", "mirage", "pandora_ct", "pandora_t", "pandoramonther_baigu", "pilot",
    "pix_police", "pix_type2", "qinglong", "robot_tiepiren", "rouge", "rouge_card",
    "sakura", "shengdianqishi", "shuangsha", "skating_girl", "sunshangxiang", "sybil_a",
    "sybil_nezha", "sybil_yh1_v5", "t_mask", "t_pirate", "t_qingci", "t_xise",
    "taikonggeji", "tqkxz_t", "woman", "xiaohongmao", "xiaoqiao", "xiya", "xiya_tlz",
    "xiya_tlz1", "xiya_yh1_v3", "xiya_yh1_v5", "zhangfei", "zhaoyun", "zhenji",
    "zhongjiezhe", "zhuque",
})
_CAREER_ANIM_CACHE: dict[str, str] | None = None


def resolve_hand_name(career: str) -> str:
    global _CAREER_ANIM_CACHE
    key = (career or "").strip().lower()
    if key in VIEWHAND_BUNDLES:
        return key
    if _CAREER_ANIM_CACHE is None:
        try:
            raw = json.loads(CAREER_ANIM_MODELS_PATH.read_text(encoding="utf-8"))
            _CAREER_ANIM_CACHE = {str(k).strip().lower(): str(v).strip().lower() for k, v in raw.items()}
        except Exception:
            _CAREER_ANIM_CACHE = {}
    anim = _CAREER_ANIM_CACHE.get(key, "")
    if anim == "woman":
        return "woman"
    if anim in VIEWHAND_BUNDLES:
        return anim
    woman_tokens = (
        "woman", "girl", "lady", "queen", "princess", "heroine", "rose", "luoli",
        "pandora", "xiya", "miko", "sakura", "luna", "lurker", "lilith", "sybil",
        "paila", "yiliya", "diaochan", "sunshangxiang", "xiaoqiao", "zhenji",
        "xiaohongmao", "feila", "dajieda", "chixia", "aisha", "anqila", "bojue",
        "aierya", "dieying",
    )
    return "woman" if any(tok in key for tok in woman_tokens) else "man"


PROFILE_PATH = ROOT / "_work" / "lobby_host" / "user_profile.json"
ROLES_PATH = ROOT / "_work" / "all_roles.json"
SKINS_PATH = ROOT / "_work" / "all_skins.json"
BATTLE_DIR = Path(RESOLVED_BATTLE_DIR)
LAUNCH_CONFIG = BATTLE_DIR / "launch_config.json"
STREAMING_ASSETS = BATTLE_DIR / "SSJJ_BattleClient_Unity_Data" / "StreamingAssets"
EXTRACTED_BSP_DIR = Path(os.environ.get("SSJJ_BSP_DIR") or (ROOT / "extracted" / "bsp"))
ASSET_MIRROR_MAPS = Path(r"D:\SSJJ\asset_mirror\Windows\maps")
SERVER_LAUNCHER = ROOT / "_work" / "launch_server_client.py"
LOG_PATH = ROOT / "_work" / "lobby_host" / "battle-bridge.log"
WEAPON_SLOTS = ("primary", "secondary", "melee", "throwable")
LOBBY_TITLES = ("4399生死狙击 - SSJJ_FlashAir", "SSJJ_FlashAir_Battle16397")

RACE_TYPE_TO_MODE = {
    2: "explode",
    3: "team",
    4: "blade_special",
    5: "personal",
    6: "biohazard",
    9: "kingofgun",
    12: "deathmatch",
    15: "blade",
    19: "bighead",
    21: "team_ai",
    22: "team_ai",
    26: "blade",
    30: "parkour",
    64: "weaponmaster",
    65: "blade_ai",
    74: "flyknife",
    1001: "challenge",
    2003: "team_ai",
    2019: "bighead",
    2041: "blade_ai",
    10001: "pve",
    10002: "industrial_02",
    10003: "industrial_03",
}

RACE_TYPE_CANONICAL = {
    19: 2019,  # PVP 大头英雄 -> battle server bighead (2019)
    21: 2003,
    22: 2003,
    26: 15,
    65: 2041,
}
SUPPORTED_BATTLE_MODES = set(RACE_TYPE_TO_MODE.values()) | {"blade_personal"}


def log(message: str) -> None:
    line = f"[LobbyBattleBridge] {message}"
    try:
        print(line, flush=True)
    except Exception:
        pass
    try:
        LOG_PATH.parent.mkdir(parents=True, exist_ok=True)
        with LOG_PATH.open("a", encoding="utf-8") as stream:
            stream.write(line + "\n")
    except OSError:
        pass


def read_json(path: Path, description: str):
    try:
        with path.open("r", encoding="utf-8-sig") as stream:
            return json.load(stream)
    except (OSError, json.JSONDecodeError) as exc:
        raise RuntimeError(f"Cannot read {description}: {path}: {exc}") from exc


def weapon_code(bag: dict, *slot_names: str, required: bool = False) -> str:
    for slot_name in slot_names:
        item = bag.get(slot_name)
        if isinstance(item, dict):
            code = item.get("codeName")
            if code:
                return str(code)
    if required:
        raise RuntimeError(f"Bag is missing its {slot_names[0]} weapon")
    return ""


def weapon_storage_id(item: dict | None) -> int:
    if not isinstance(item, dict):
        return 0
    raw = item.get("storageId") or item.get("id") or 0
    try:
        return int(float(raw))
    except (TypeError, ValueError, OverflowError):
        return 0


_SKINS_CACHE: dict[int, str] | None = None


def load_skin_code_map() -> dict[int, str]:
    global _SKINS_CACHE
    if _SKINS_CACHE is not None:
        return _SKINS_CACHE
    mapping: dict[int, str] = {}
    if SKINS_PATH.is_file():
        try:
            rows = read_json(SKINS_PATH, "skin dictionary")
            if isinstance(rows, list):
                for row in rows:
                    if not isinstance(row, dict):
                        continue
                    skin_id = row.get("id")
                    code = row.get("codeName")
                    if skin_id is not None and code:
                        mapping[int(skin_id)] = str(code)
        except Exception as exc:
            log(f"warning: failed to load skin dictionary: {exc}")
    _SKINS_CACHE = mapping
    return mapping


def _norm_id_key(raw) -> str:
    if raw is None or raw == "":
        return ""
    if isinstance(raw, bool):
        return ""
    if isinstance(raw, (int, float)):
        return str(int(raw))
    text = str(raw).strip()
    if text.endswith(".0") and text[:-2].lstrip("-").isdigit():
        return text[:-2]
    return text


def resolve_skin_codename(value) -> str:
    if isinstance(value, dict):
        value = value.get("codeName") or value.get("skinCodeName") or value.get("skin") or value.get("tid") or value.get("id") or ""
    if value is None or value == "":
        return ""
    if isinstance(value, (int, float)) or (isinstance(value, str) and value.strip().lstrip("-").isdigit()):
        num = int(float(value))
        skin_id = num - 80000000 if num >= 80000000 else num
        code = load_skin_code_map().get(skin_id, "")
        return code
    return str(value).strip()


def weapon_skin(profile: dict, item: dict | None) -> str:
    if not isinstance(item, dict):
        return ""
    skins = profile.get("equippedSkins") or {}
    if not isinstance(skins, dict):
        return ""
    keys = (_norm_id_key(item.get("storageId")), _norm_id_key(item.get("tid")),
            str(item.get("codeName", "")).strip())
    value = next((skins[key] for key in keys if key and key in skins), "")
    return resolve_skin_codename(value)


DEFAULT_MELEE_SLOT = {"storageId": 10000009, "tid": 9, "codeName": "dagger"}


def bag_weapons(profile: dict, bag: dict) -> dict:
    bag_src = bag if isinstance(bag, dict) else {}
    has_main_slot = any(isinstance(bag_src.get(k), dict) for k in ("master", "secondary", "closed", "bom1"))
    if has_main_slot:
        # Older profiles omit the two grenade slots. Explicit null retains an unequipped slot.
        bag_eff = {
            "bom2": {"storageId": 10000020, "tid": 20, "codeName": "flashgrenade"},
            "bom3": {"storageId": 10012020, "tid": 12020, "codeName": "smoke"},
            **bag_src,
        }
    else:
        bag_eff = dict(bag_src)
    if not weapon_code(bag_eff, "closed"):
        bag_eff["closed"] = DEFAULT_MELEE_SLOT
    primary = bag_eff.get("master")
    secondary = bag_eff.get("secondary")
    melee = bag_eff.get("closed")
    bom1 = bag_eff.get("bom1")
    bom2 = bag_eff.get("bom2")
    bom3 = bag_eff.get("bom3")
    return {
        "primary": weapon_code(bag_eff, "master"),
        "secondary": weapon_code(bag_eff, "secondary"),
        "melee": weapon_code(bag_eff, "closed"),
        "throwable": weapon_code(bag_eff, "bom1"),
        "throwable2": weapon_code(bag_eff, "bom2"),
        "throwable3": weapon_code(bag_eff, "bom3"),
        "primary_id": weapon_storage_id(primary),
        "secondary_id": weapon_storage_id(secondary),
        "melee_id": weapon_storage_id(melee),
        "throwable_id": weapon_storage_id(bom1),
        "throwable2_id": weapon_storage_id(bom2),
        "throwable3_id": weapon_storage_id(bom3),
        "primary_skin": weapon_skin(profile, primary),
        "secondary_skin": weapon_skin(profile, secondary),
        "melee_skin": weapon_skin(profile, melee),
        "throwable_skin": weapon_skin(profile, bom1),
        "throwable2_skin": weapon_skin(profile, bom2),
        "throwable3_skin": weapon_skin(profile, bom3),
    }


def career_and_skin_for_bag(profile: dict, bag: dict, roles_path: Path, team_override: int | None = None) -> tuple[str, str]:
    roles = read_json(roles_path, "role dictionary")
    if not isinstance(roles, list):
        raise RuntimeError(f"Role dictionary must be a list: {roles_path}")
    team = int(profile.get("team", 1) if team_override is None else team_override)
    key = "roleCTID" if team == 2 else "roleTID"
    role_id = int(bag.get(key) or profile.get("defaultAvatar") or 0)
    if role_id == 1:
        role_id = 150
    elif role_id == 2:
        role_id = 151
    role = next((row for row in roles if int(row.get("id", -1)) == role_id), None)
    if role is None or not role.get("carrer"):
        raise RuntimeError(f"No battle career mapping for role {role_id}")
    career = str(role["carrer"])
    career_skin = ""
    appearances = profile.get("avatarAppearances")
    if isinstance(appearances, list):
        entry = next((a for a in appearances if isinstance(a, dict) and int(a.get("roleId", -1)) == role_id), None)
        if entry:
            skin_sid = int(entry.get("storageSkinId") or 0)
            if skin_sid > 0:
                skin_tid = skin_sid % 10_000_000 if skin_sid >= 10_000_000 else skin_sid
                skin_role = next((row for row in roles if int(row.get("id", -1)) == skin_tid), None)
                if skin_role and skin_role.get("carrer"):
                    career_skin = str(skin_role["carrer"])
    return career, career_skin


def career_for_bag(profile: dict, bag: dict, roles_path: Path, team_override: int | None = None) -> str:
    return career_and_skin_for_bag(profile, bag, roles_path, team_override)[0]


def splash_effect_settings(profile: dict) -> dict:
    """解析大厅 userSettings.otherSettingString 中的命中特效设置（火花/光晕 + 绿/黄/蓝/粉）。"""
    result = {
        "effect_is_open": True,
        "pvp_effect_type": 0,
        "pvp_effect_color": 0,
        "pve_effect_type": 0,
        "pve_effect_color": 0,
    }
    user_settings = profile.get("userSettings")
    if not isinstance(user_settings, dict):
        return result
    raw_other = user_settings.get("otherSettingString")
    if not isinstance(raw_other, str) or not raw_other.strip():
        return result
    try:
        other = json.loads(raw_other)
    except Exception:
        return result
    if not isinstance(other, dict):
        return result

    def parse_style(val, default: int = 0) -> int:
        # 大厅 Flash 写入 pvpEfectType/pveEfectType 为 bool：true=火花(0)，false=光晕(1)
        if isinstance(val, bool):
            return 0 if val else 1
        try:
            return 1 if int(val) == 1 else 0
        except (TypeError, ValueError):
            return default

    def parse_color(val, default: int = 0) -> int:
        try:
            return max(0, min(3, int(val)))
        except (TypeError, ValueError):
            return default

    if "pvpEfectType" in other:
        result["pvp_effect_type"] = parse_style(other["pvpEfectType"])
    elif "pvpEffectType" in other:
        result["pvp_effect_type"] = parse_style(other["pvpEffectType"])
    if "pvpEfectColor" in other:
        result["pvp_effect_color"] = parse_color(other["pvpEfectColor"])
    elif "pvpEffectColor" in other:
        result["pvp_effect_color"] = parse_color(other["pvpEffectColor"])

    if "pveEfectType" in other:
        result["pve_effect_type"] = parse_style(other["pveEfectType"])
    elif "pveEffectType" in other:
        result["pve_effect_type"] = parse_style(other["pveEffectType"])
    if "pveEfectColor" in other:
        result["pve_effect_color"] = parse_color(other["pveEfectColor"])
    elif "pveEffectColor" in other:
        result["pve_effect_color"] = parse_color(other["pveEffectColor"])

    return result


def show_error_box(message: str) -> None:
    if os.name != "nt":
        return
    try:
        ctypes.windll.user32.MessageBoxW(0, message, "生死狙击离线大厅 - 战斗启动失败", 0x10)
    except Exception:
        pass


def find_lobby_hwnd() -> int:
    if os.name != "nt":
        return 0
    for title in LOBBY_TITLES:
        hwnd = ctypes.windll.user32.FindWindowW(None, title)
        if hwnd:
            return int(hwnd)
    return 0


def set_lobby_visible(visible: bool, both_lobbies: bool = False) -> None:
    if os.name != "nt": return
    user32 = ctypes.windll.user32
    handles = [find_lobby_hwnd()]
    if both_lobbies:
        handles.append(user32.FindWindowW(None, "SSJJ_FlashAir_Battle16398"))
    for hwnd in dict.fromkeys(filter(None, handles)):
        if visible:
            user32.ShowWindow(hwnd, 9)   # SW_RESTORE
            user32.ShowWindow(hwnd, 5)   # SW_SHOW
            user32.SetForegroundWindow(hwnd)
        else:
            user32.ShowWindow(hwnd, 0)   # SW_HIDE


def battle_process_running() -> bool:
    if os.name != "nt":
        return False
    res = subprocess.run(
        ["tasklist", "/FI", "IMAGENAME eq SSJJ_BattleClient_Unity.exe", "/FO", "CSV", "/NH"],
        capture_output=True, text=True, encoding="utf-8", errors="replace",
        creationflags=subprocess.CREATE_NO_WINDOW,
    )
    return '"SSJJ_BattleClient_Unity.exe"' in (res.stdout or "")


def validate_battle_assets(map_key: str, mode_key: str) -> None:
    if mode_key not in SUPPORTED_BATTLE_MODES:
        raise RuntimeError(f"离线战斗端暂不支持模式: {mode_key}")
    has_map = (
        (STREAMING_ASSETS / map_key).exists()
        or (EXTRACTED_BSP_DIR / map_key / "model.bsp.raw").is_file()
        or (ASSET_MIRROR_MAPS / map_key).exists()
    )
    if not has_map:
        log(f"map {map_key} BSP missing locally; attempting on-demand extraction...")
        has_map = ensure_map_bsp_available(map_key)
    if not has_map:
        raise RuntimeError(f"本地缺少地图资产包: {map_key}（请先运行 tools\\sync_local_assets.py 或检查客户端资源）")


def prepare_config(profile_path: Path, config_path: Path, template_path: Path | None = None,
                   career_override: str | None = None, bag_override: int | None = None,
                   scene_id: int | None = None, race_type: int | None = None,
                   team_override: int | None = None, ally_bots: int | None = None,
                   enemy_bots: int | None = None, max_human_players: int | None = None,
                   tcp_port: int | None = None, udp_port: int | None = None,
                   career_skin_override: str | None = None,
                   sub_race_type: int | None = None) -> dict:
    profile = read_json(profile_path, "lobby profile")
    bags = profile.get("bags")
    if not isinstance(bags, list) or len(bags) < 5:
        raise RuntimeError("Lobby profile must contain five bags")
    active_bag = int(profile.get("selectedBagIndex", 0) if bag_override is None else bag_override)
    if active_bag < 0 or active_bag >= 5:
        raise RuntimeError(f"Selected bag index is out of range: {active_bag}")

    base_path = template_path or config_path
    if base_path.exists():
        config = read_json(base_path, "battle launch config")
    else:
        config = {}
    if not isinstance(config, dict):
        raise RuntimeError(f"Battle launch config must be an object: {base_path}")

    map_key = f"map{int(scene_id)}" if scene_id is not None else str(config.get("map") or "map12")
    effective_race_type = int(race_type) if race_type is not None else int(config.get("race_type") or 0)
    effective_sub_race_type = int(sub_race_type) if sub_race_type is not None else (int(config.get("sub_race_type") or 0) if race_type is None else 0)
    if race_type is not None:
        rt = int(race_type)
        if rt == 4 and effective_sub_race_type == 41:
            mode_key = "blade_special"
        elif rt == 5 and effective_sub_race_type == 52:
            mode_key = "blade_personal"
        elif rt not in RACE_TYPE_TO_MODE:
            log(f"warning: raceType={race_type} 暂无独立规则实现，自动回退为 team_ai (2003)")
            mode_key = "team_ai"
            effective_race_type = 2003
        else:
            mode_key = RACE_TYPE_TO_MODE[rt]
            effective_race_type = RACE_TYPE_CANONICAL.get(rt, rt)
    else:
        mode_key = str(config.get("mode") or "team_ai")
    validate_battle_assets(map_key, mode_key)

    battle_bags = [bag_weapons(profile, bag) for bag in bags[:5]]

    avatar_bag_idx = max(0, min(1, int(profile.get("selectedAvatarBagIndex", 0) or 0)))
    avatar_bag = bags[avatar_bag_idx]
    bag_career, bag_career_skin = career_and_skin_for_bag(profile, avatar_bag, ROLES_PATH, team_override)
    career = career_override or bag_career
    career_skin = career_skin_override if career_skin_override is not None else bag_career_skin
    team_val = int(profile.get("team", 1) if team_override is None else team_override)
    config["map"] = map_key
    config["mode"] = mode_key
    config["race_type"] = effective_race_type
    config["sub_race_type"] = effective_sub_race_type
    config["career"] = career
    config["career_skin"] = career_skin or ""
    config["hand"] = resolve_hand_name(career)
    config["player_team"] = 2 if team_val == 2 else 1
    config["god_mode"] = False
    config.update(splash_effect_settings(profile))
    if profile.get("playerName"):
        config["player_name"] = str(profile["playerName"])
    if ally_bots is not None:
        config["ally_bot_count"] = max(0, int(ally_bots))
    if enemy_bots is not None:
        config["enemy_bot_count"] = max(0, int(enemy_bots))
    if ally_bots is not None or enemy_bots is not None:
        config["bot_count"] = int(config.get("ally_bot_count", 0)) + int(config.get("enemy_bot_count", 0))
    if max_human_players is not None:
        config["max_human_players"] = max(1, min(16, int(max_human_players)))
    if tcp_port is not None:
        config["tcp_port"] = int(tcp_port)
    if udp_port is not None:
        config["udp_port"] = int(udp_port)
    config["active_bag"] = active_bag + 1
    config["bags"] = battle_bags
    cur_bag = battle_bags[active_bag]
    if mode_key in ("blade", "blade_ai", "flyknife", "blade_special", "blade_personal"):
        start_wpn = cur_bag["melee"] or "dagger"
        start_skin = cur_bag["melee_skin"] if cur_bag["melee"] else ""
    else:
        for w_key, s_key in (("primary", "primary_skin"), ("secondary", "secondary_skin"), ("melee", "melee_skin")):
            if cur_bag.get(w_key):
                start_wpn = cur_bag[w_key]
                start_skin = cur_bag[s_key]
                break
        else:
            start_wpn = "dagger"
            start_skin = ""
    config["weapon"] = start_wpn
    config["weapon_skin"] = start_skin
    config["weapon_skin_weapon"] = start_wpn
    return config


def write_config(path: Path, config: dict) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + ".tmp")
    with temporary.open("w", encoding="utf-8", newline="\n") as stream:
        json.dump(config, stream, indent=2, ensure_ascii=False)
        stream.write("\n")
        stream.flush()
        os.fsync(stream.fileno())
    # Parse back before replacing the last known-good config.
    with temporary.open("r", encoding="utf-8") as stream:
        checked = json.load(stream)
    if not checked.get("map") or len(checked.get("bags", [])) != 5:
        temporary.unlink(missing_ok=True)
        raise RuntimeError("Generated battle config failed validation")
    os.replace(temporary, path)


def launch_multiplayer(config: dict, control: Path, room_id: int, seats: list[list[str]], server_only: bool) -> None:
    roster = {}
    for cid, team, name, *profile_file in seats:
        member = {"team": int(team), "name": name}
        if profile_file:
            seat_profile = Path(profile_file[0])
            seat_config = prepare_config(seat_profile, LAUNCH_CONFIG, team_override=int(team))
            member.update({key: seat_config[key] for key in (
                "active_bag", "bags", "career", "career_skin", "hand",
                "effect_is_open", "pvp_effect_type", "pvp_effect_color", "pve_effect_type", "pve_effect_color",
            )})
        roster[int(cid)] = member
    if len(roster) != len(seats) or not (1 if server_only else 2) <= len(roster) <= 16:
        raise RuntimeError("联机房的大厅角色 ID 重复或席位数量超出范围")
    if not server_only:
        if (BATTLE_DIR / "LookSceneDebug.txt").exists():
            raise RuntimeError("LookSceneDebug.txt 会强制离线模式，请先移开该文件")
        if not is_verified_client_dll(CLIENT_DLL):
            raise RuntimeError("原版战斗客户端 DLL SHA256 校验失败")
        if not is_port_open("127.0.0.1", 8080):
            raise RuntimeError("大厅资源网关 127.0.0.1:8080 未启动")

    configured_project = os.environ.get("SSJJ_LOBBY_MULTIPLAYER_PROJECT")
    project = Path(configured_project).resolve() if configured_project else ROOT
    server_path = project / "SSJJ-Server" / "bin" / "Release" / "net10.0" / "SSJJ-Server.exe"
    if not server_path.is_file():
        raise RuntimeError(f"未找到已构建的多人战斗服 {server_path}")
    config.update(room_id=room_id, max_human_players=max(2, len(roster)), lobby_players=roster, god_mode=False)
    config_file = control / "launch_config.json"
    write_config(config_file, config)
    tcp_port, udp_port = config["tcp_port"], config["udp_port"]
    if is_port_open("127.0.0.1", tcp_port):
        raise RuntimeError(f"联机房 TCP 端口已被占用 {tcp_port}")
    launch_args = [str(server_path), "--config-json", str(config_file), "--room-id", str(room_id),
                   "--tcp-port", str(tcp_port), "--udp-port", str(udp_port)]
    environment = dict(os.environ, SSJJ_BIND_ADDR="127.0.0.1", SSJJ_RESOURCE_PORT="8080")
    clients = []
    server = None
    kernel = ctypes.windll.kernel32 if os.name == "nt" else None
    if kernel:
        kernel.GetExitCodeProcess.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_ulong)]
        kernel.TerminateProcess.argtypes = [ctypes.c_void_p, ctypes.c_uint]
        kernel.CloseHandle.argtypes = [ctypes.c_void_p]
    try:
        server_log = control / "server.log"
        with server_log.open("w", encoding="utf-8") as output:
            server = subprocess.Popen(launch_args, cwd=project, env=environment, stdout=output,
                                      stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW if kernel else 0)
        deadline = time.monotonic() + 12
        while server.poll() is None and time.monotonic() < deadline:
            if "Simulation loop started" in server_log.read_text(encoding="utf-8", errors="replace"):
                break
            time.sleep(0.10)
        else:
            raise RuntimeError(f"联机战斗服未就绪，见 {server_log}")

        # Signal readiness as soon as SSJJ-Server is listening so LobbyLoginServer's
        # 10s ready-wait does not prematurely abort while Unity clients stagger-load.
        (control / "ready").touch()
        log(f"room {room_id} ready on 127.0.0.1:{tcp_port}/{udp_port}, seats={len(roster)}, logs={control}")

        if not server_only:
            cids = list(roster.keys())
            for seat_idx, cid in enumerate(cids, start=1):
                token = subprocess.check_output([*launch_args, "--battle-host", "127.0.0.1", "--char-id", str(cid), "--print-la"],
                                                cwd=project, env=environment, text=True, timeout=10).strip().splitlines()[-1]
                client_log = str(control / f"client-{cid}.log")
                cli_cmd = build_battle_client_cmd(token, client_log, fullscreen=False)
                client = launch_battle_client_visible(cli_cmd, str(BATTLE_DIR))
                clients.append(client)
                log(f"room {room_id} role {cid} launched native client PID {client[2]}")
                if seat_idx < len(cids):
                    # Stagger next Unity client until current seat enters arena so concurrent clients do not race on Preload/*/data.tmp.
                    preload_deadline = time.monotonic() + 20
                    while server.poll() is None and time.monotonic() < preload_deadline:
                        srv_txt = server_log.read_text(encoding="utf-8", errors="replace")
                        if (any(f"cid={cid}" in ln and "entered arena" in ln for ln in srv_txt.splitlines())
                                or sum(1 for ln in srv_txt.splitlines() if "entered arena" in ln) >= seat_idx):
                            break
                        time.sleep(0.25)
            set_lobby_visible(False, both_lobbies=True)

        def alive(client):
            process, handle, _ = client
            if process is not None:
                return process.poll() is None
            code = ctypes.c_ulong()
            return bool(kernel.GetExitCodeProcess(handle, ctypes.byref(code))) and code.value == 259

        while server.poll() is None and not (control / "stop").exists() and (server_only or any(map(alive, clients))):
            time.sleep(0.4)
    finally:
        for process, handle, _ in clients:
            if process is not None:
                if process.poll() is None:
                    process.terminate()
            elif handle:
                kernel.TerminateProcess(handle, 0)
                kernel.CloseHandle(handle)
        if server is not None and server.poll() is None:
            server.terminate()
            server.wait(timeout=5)
        if clients:
            set_lobby_visible(True, both_lobbies=True)


def launch(profile_path: Path = PROFILE_PATH, config_path: Path = LAUNCH_CONFIG,
           template_path: Path | None = None, career_override: str | None = None,
           bag_override: int | None = None, start_game: bool = True,
           scene_id: int | None = None, race_type: int | None = None,
           team_override: int | None = None, ally_bots: int | None = None,
           enemy_bots: int | None = None, max_human_players: int | None = None,
           tcp_port: int | None = None, udp_port: int | None = None,
           room_id: int | None = None, seats: list[list[str]] | None = None,
           control: Path | None = None, server_only: bool = False,
           career_skin_override: str | None = None,
           sub_race_type: int | None = None) -> dict:
    config = prepare_config(
        profile_path, config_path, template_path,
        career_override, bag_override, scene_id, race_type,
        team_override, ally_bots, enemy_bots, max_human_players, tcp_port, udp_port,
        career_skin_override=career_skin_override,
        sub_race_type=sub_race_type,
    )
    if seats and start_game:
        if room_id is None or control is None:
            raise RuntimeError("联机席位需要大厅房间号及控制目录")
        launch_multiplayer(config, control, room_id, seats, server_only)
        return config
    write_config(config_path, config)
    active = config["bags"][config["active_bag"] - 1]
    log("prepared map=%s mode=%s career=%s bag=%s primary=%s secondary=%s melee=%s throwable=%s" % (
        config["map"], config["mode"], config["career"], config["active_bag"],
        active["primary"], active["secondary"], active["melee"], active["throwable"]))
    if not start_game:
        return config
    if not SERVER_LAUNCHER.is_file():
        raise RuntimeError(f"Server-First battle launcher not found: {SERVER_LAUNCHER}")
    port_args = []
    if tcp_port is not None:
        port_args += ["--tcp-port", str(tcp_port)]
    if udp_port is not None:
        port_args += ["--udp-port", str(udp_port)]
    flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
    launcher_log = ROOT / "Game-SSJJ-logs" / "single-battle-launcher.log"
    launcher_log.parent.mkdir(parents=True, exist_ok=True)
    hid_lobby = False
    proc = None
    try:
        with launcher_log.open("w", encoding="utf-8", errors="replace") as log_out:
            proc = subprocess.Popen(
                [sys.executable, "-u", str(SERVER_LAUNCHER), "--config-json", str(config_path), *port_args],
                cwd=str(ROOT),
                stdout=log_out,
                stderr=subprocess.STDOUT,
                close_fds=os.name != "nt",
                creationflags=flags,
            )
            log(f"started Server-First launcher: {SERVER_LAUNCHER} --config-json {config_path} (log={launcher_log})")
            # Wait up to 45s for SSJJ_BattleClient_Unity.exe to spin up, then hide lobby and monitor until exit.
            deadline = time.time() + 45.0
            seen = False
            while time.time() < deadline:
                if battle_process_running():
                    seen = True
                    set_lobby_visible(False)
                    hid_lobby = True
                    break
                if proc.poll() is not None:
                    break
                time.sleep(0.5)
        if not seen:
            rc = proc.poll()
            tail = ""
            try:
                lines = [ln.strip() for ln in launcher_log.read_text(encoding="utf-8", errors="replace").splitlines() if ln.strip()]
                tail = " | ".join(lines[-5:])
            except Exception:
                pass
            raise RuntimeError(f"单人战斗启动失败 (exit={rc})，详见 {launcher_log}" + (f": {tail}" if tail else ""))
        while battle_process_running():
            time.sleep(1.0)
        log("battle client exited; restoring lobby window")
    finally:
        if proc is not None and proc.poll() is None:
            try:
                proc.wait(timeout=2.0)
            except subprocess.TimeoutExpired:
                proc.terminate()
        if hid_lobby:
            set_lobby_visible(True)
    return config


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--profile", type=Path, default=PROFILE_PATH)
    parser.add_argument("--config-path", type=Path, default=LAUNCH_CONFIG)
    parser.add_argument("--config-template", type=Path)
    parser.add_argument("--career")
    parser.add_argument("--career-skin")
    parser.add_argument("--bag", type=int, help="zero-based bag index; defaults to profile selection")
    parser.add_argument("--scene-id", type=int)
    parser.add_argument("--race-type", type=int)
    parser.add_argument("--sub-race-type", type=int)
    parser.add_argument("--team", type=int)
    parser.add_argument("--ally-bots", type=int)
    parser.add_argument("--enemy-bots", type=int)
    parser.add_argument("--max-human-players", type=int)
    parser.add_argument("--tcp-port", type=int)
    parser.add_argument("--udp-port", type=int)
    parser.add_argument("--room-id", type=int)
    parser.add_argument("--seat", action="append", nargs="+", metavar="SEAT")
    parser.add_argument("--room-control", type=Path)
    parser.add_argument("--server-only", action="store_true")
    parser.add_argument("--prepare-only", action="store_true", help="write config without launching battle")
    args = parser.parse_args()
    try:
        launch(
            args.profile, args.config_path, args.config_template,
            args.career, args.bag, not args.prepare_only,
            args.scene_id, args.race_type, args.team,
            args.ally_bots, args.enemy_bots, args.max_human_players,
            args.tcp_port, args.udp_port, args.room_id, args.seat, args.room_control, args.server_only,
            career_skin_override=args.career_skin,
            sub_race_type=args.sub_race_type,
        )
        return 0
    except Exception as exc:
        log(f"ERROR {exc}")
        if not args.prepare_only:
            show_error_box(str(exc))
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
