#!/usr/bin/env python3
"""
SSJJ Offline Server - Step B Standalone Local Web Studio
Zero third-party dependencies (Python 3 stdlib only).
Listens strictly on 127.0.0.1 and performs schema-validated atomic saves with rolling backups.
"""

from __future__ import annotations

import argparse
import json
import mimetypes
import os
import re
import shutil
import struct
import threading
import webbrowser
from datetime import datetime
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from urllib.parse import parse_qs, urlparse


REPO_ROOT = Path(__file__).resolve().parent.parent
TOOLS_DIR = REPO_ROOT / "tools"
STUDIO_UI_DIR = TOOLS_DIR / "studio_ui"
BACKUP_DIR = TOOLS_DIR / ".studio_backups"

OVERRIDES_PATH = TOOLS_DIR / "studio_overrides.local.json"
LEGACY_BOT_MODE_PATH = TOOLS_DIR / "bot_mode.local.json"
DATA_DIR = REPO_ROOT / "SSJJ-Server" / "Data"
TEMPLATES_PATH = DATA_DIR / "bot_templates.json"
STYLES_PATH = DATA_DIR / "bot_styles.json"
CAREERS_PATH = DATA_DIR / "bot_team_careers.json"
CAPABILITIES_PATH = DATA_DIR / "battle_capabilities.json"
WEAPON_BALANCE_PATH = DATA_DIR / "weapon_balance.json"
WEAPON_TABLE_PATH = REPO_ROOT / "Game source" / "06_singleplayer" / "tables_json" / "Weapon.json"
WEAPON_SKIN_TABLE_PATH = REPO_ROOT / "Game source" / "06_singleplayer" / "tables_json" / "WeaponSkinInfo.json"

LOBBY_HOST_DIR = REPO_ROOT / "_work" / "lobby_host"
USER_PROFILE_PATH = LOBBY_HOST_DIR / "user_profile.json"
PROFILES_DIR = LOBBY_HOST_DIR / "profiles"
ACCOUNTS_INDEX_PATH = PROFILES_DIR / "accounts_index.json"
LOBBY_CATALOG_PATH = REPO_ROOT / "_work" / "clean_lobby" / "catalog_21669.json"
GAMEDATA_AMF3_PATH = LOBBY_HOST_DIR / "cache" / "gamedata1.amf3"
CAREER_ANIM_MODELS_PATH = DATA_DIR / "career_anim_models.json"

MAX_BACKUPS_PER_FILE = 20
FILE_LOCK = threading.Lock()
_CATALOG_CACHE: tuple[tuple[float, float], dict[str, Any]] | None = None
_GAMEDATA_META_CACHE: tuple[float, dict[str, Any]] | None = None

WEAPON_QUALITY_LABELS: dict[int, str] = {
    8: "传说品质",
    6: "黄金(NEW)",
    2: "黄金品质",
    1: "英雄品质",
    3: "卓越品质",
    4: "收藏武器",
    0: "其它品质",
    9: "其它品质",
}
WEAPON_QUALITY_ORDER: list[str] = [
    "传说品质",
    "黄金(NEW)",
    "黄金品质",
    "英雄品质",
    "卓越品质",
    "收藏武器",
    "其它品质",
]
INVENTORY_CATEGORIES: list[dict[str, Any]] = [
    {"id": "primary", "label": "主武器", "isWeapon": True},
    {"id": "secondary", "label": "副武器", "isWeapon": True},
    {"id": "melee", "label": "近战武器", "isWeapon": True},
    {"id": "throwable", "label": "投掷武器", "isWeapon": True},
    {"id": "tactical", "label": "战术武器", "isWeapon": True},
    {"id": "role", "label": "角色", "isWeapon": False},
    {"id": "role_other", "label": "角色宠物/配件", "isWeapon": False},
    {"id": "skin", "label": "武器皮肤", "isWeapon": False},
    {"id": "prop", "label": "道具", "isWeapon": False},
    {"id": "material", "label": "材料/碎片", "isWeapon": False},
    {"id": "pack", "label": "礼包/礼盒", "isWeapon": False},
    {"id": "personalise", "label": "个性化/喷漆", "isWeapon": False},
    {"id": "dye", "label": "染色盒", "isWeapon": False},
    {"id": "accessory", "label": "武器配件", "isWeapon": False},
    {"id": "avatar_part", "label": "角色饰品", "isWeapon": False},
    {"id": "medal", "label": "勋章/称号", "isWeapon": False},
    {"id": "ring", "label": "戒指", "isWeapon": False},
]
_MATERIAL_KEYWORDS = ("碎片", "零件", "水晶", "催化剂", "结晶", "蓝图", "图纸", "核心")

ALLOWED_TARGETS: dict[str, Path] = {
    "studio_overrides.local.json": OVERRIDES_PATH,
    "bot_templates.json": TEMPLATES_PATH,
    "bot_styles.json": STYLES_PATH,
    "user_profile.json": USER_PROFILE_PATH,
}

DIFFICULTY_PRESETS: dict[str, dict[str, float]] = {
    "easy": {"reactionMin": 500, "reactionMax": 750, "turnRate": 155, "aimError": 2.4},
    "normal": {"reactionMin": 350, "reactionMax": 550, "turnRate": 220, "aimError": 1.35},
    "hard": {"reactionMin": 250, "reactionMax": 420, "turnRate": 335, "aimError": 0.8},
}

BUILTIN_STYLES: list[dict[str, Any]] = [
    {
        "id": "balanced",
        "name": "全能均衡（内置）",
        "description": "兼顾推进、架点与适量侧翼游走的基准预设",
        "builtin": True,
        "aggression": 0.55,
        "spawnCampPreference": 0.45,
        "holdAnglePreference": 0.40,
        "holdTimeoutSec": 9.0,
        "retreatHpRatio": 0.30,
        "peekHideChance": 0.25,
        "peekHideDurationSec": 0.9,
        "crouchStopChance": 0.25,
        "jumpPeekChance": 0.15,
        "strafeIntensity": 0.55,
        "burstScale": 1.0,
        "flankChance": 0.35,
        "secondarySwitchRange": 700.0,
    },
    {
        "id": "rusher",
        "name": "莽夫突破（内置）",
        "description": "强前压推进、跳拉抢点、长连射压制、极低撤退倾向",
        "builtin": True,
        "aggression": 0.90,
        "spawnCampPreference": 0.35,
        "holdAnglePreference": 0.15,
        "holdTimeoutSec": 3.5,
        "retreatHpRatio": 0.15,
        "peekHideChance": 0.00,
        "peekHideDurationSec": 0.6,
        "crouchStopChance": 0.10,
        "jumpPeekChance": 0.45,
        "strafeIntensity": 0.80,
        "burstScale": 1.35,
        "flankChance": 0.45,
        "secondarySwitchRange": 700.0,
    },
    {
        "id": "camper",
        "name": "老六架点（内置）",
        "description": "偏爱卡角落/高台长时间架点、高闪烁躲避与高急停蹲射率",
        "builtin": True,
        "aggression": 0.25,
        "spawnCampPreference": 0.30,
        "holdAnglePreference": 0.85,
        "holdTimeoutSec": 20.0,
        "retreatHpRatio": 0.48,
        "peekHideChance": 0.75,
        "peekHideDurationSec": 1.2,
        "crouchStopChance": 0.55,
        "jumpPeekChance": 0.00,
        "strafeIntensity": 0.35,
        "burstScale": 0.75,
        "flankChance": 0.25,
        "secondarySwitchRange": 700.0,
    },
    {
        "id": "spawn_camper",
        "name": "压家卡点（内置）",
        "description": "主动前压到敌方出生点外围架点封锁通道",
        "builtin": True,
        "aggression": 0.75,
        "spawnCampPreference": 0.90,
        "holdAnglePreference": 0.70,
        "holdTimeoutSec": 11.0,
        "retreatHpRatio": 0.30,
        "peekHideChance": 0.40,
        "peekHideDurationSec": 0.9,
        "crouchStopChance": 0.30,
        "jumpPeekChance": 0.25,
        "strafeIntensity": 0.65,
        "burstScale": 1.10,
        "flankChance": 0.40,
        "secondarySwitchRange": 700.0,
    },
]

STYLE_PARAM_SPECS: list[dict[str, Any]] = [
    {"key": "aggression", "label": "进攻倾向", "min": 0.0, "max": 1.0, "step": 0.05},
    {"key": "spawnCampPreference", "label": "压家偏好", "min": 0.0, "max": 1.0, "step": 0.05},
    {"key": "holdAnglePreference", "label": "架点偏好", "min": 0.0, "max": 1.0, "step": 0.05},
    {"key": "holdTimeoutSec", "label": "单次架点上限(秒)", "min": 2.0, "max": 30.0, "step": 0.5},
    {"key": "retreatHpRatio", "label": "回撤血线比例", "min": 0.0, "max": 0.7, "step": 0.02},
    {"key": "peekHideChance", "label": "闪身回掩体概率", "min": 0.0, "max": 1.0, "step": 0.05},
    {"key": "peekHideDurationSec", "label": "缩回掩体时长(秒)", "min": 0.4, "max": 2.5, "step": 0.1},
    {"key": "crouchStopChance", "label": "下蹲急停概率", "min": 0.0, "max": 1.0, "step": 0.05},
    {"key": "jumpPeekChance", "label": "跳拉探头概率", "min": 0.0, "max": 1.0, "step": 0.05},
    {"key": "strafeIntensity", "label": "对枪横移强度", "min": 0.0, "max": 1.0, "step": 0.05},
    {"key": "burstScale", "label": "点射/连射长度倍率", "min": 0.5, "max": 2.0, "step": 0.05},
    {"key": "flankChance", "label": "侧翼绕后概率", "min": 0.0, "max": 1.0, "step": 0.05},
    {"key": "secondarySwitchRange", "label": "切副武器距离(cm)", "min": 0.0, "max": 1500.0, "step": 50.0},
]

WEAPON_TYPE_META: dict[str, tuple[str, str]] = {
    "0": ("手枪", "secondary"),
    "1": ("步枪", "primary"),
    "2": ("近战", "melee"),
    "3": ("投掷", "throwable"),
    "4": ("C4", "special"),
    "5": ("狙击", "primary"),
    "6": ("霰弹", "primary"),
    "8": ("重武器", "primary"),
    "10": ("机枪", "primary"),
    "12": ("冲锋", "primary"),
    "14": ("特殊", "special"),
    "21": ("特殊", "special"),
    "22": ("特殊", "special"),
}

MODE_DISPLAY_NAMES: dict[str, str] = {
    "team_ai": "团队竞技 (AI)",
    "team": "团队竞技",
    "explode": "爆破模式",
    "personal": "个人竞技 (FFA)",
    "kingofgun": "枪王之王",
    "bighead": "大头英雄",
    "blade": "刀锋战士",
    "blade_special": "特殊刀战 (4.41)",
    "blade_personal": "个人刀战 (5.52)",
    "deathmatch": "死斗模式",
    "weaponmaster": "武器大师",
    "flyknife": "飞刀模式",
    "biohazard": "生化模式",
    "challenge": "挑战模式 (PVE)",
    "pve": "工业区 (PVE)",
}


def default_overrides() -> dict[str, Any]:
    return {
        "schemaVersion": 1,
        "bot_mode": "auto",
        "bot_difficulty": "normal",
        "mode_bot_counts": {
            "default": {"enabled": False, "ally_bot_count": 3, "enemy_bot_count": 4},
            "tdm": {"enabled": False, "ally_bot_count": 1, "enemy_bot_count": 8},
            "gun_king": {"enabled": False, "total_bot_count": 12},
            "bighead": {"enabled": False, "ally_bot_count": 3, "enemy_bot_count": 4},
            "blade": {"enabled": False, "ally_bot_count": 3, "enemy_bot_count": 4},
            "ffa": {"enabled": False, "total_bot_count": 15},
            "explode": {"enabled": False, "ally_bot_count": 4, "enemy_bot_count": 5},
            "biohazard": {"enabled": False, "ally_bot_count": 4, "enemy_bot_count": 4},
            "by_race_type": {
                "1": {"enabled": False, "ally_bot_count": 3, "enemy_bot_count": 4},
            },
        },
        "roster": {
            "selection_mode": "weighted_random",
            "active_roster_id": "",
            "global_reroll_on_respawn": None,
            "global_reroll_chance": None,
        },
        "debug": {
            "unlimited_bag": False,
            "match_over_celebration_sec": 12.0,
        },
        "learning": {
            "enabled": False,
            "persist_across_matches": False,
        },
    }


def read_json_lenient(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def deep_merge_dict(base: dict[str, Any], patch: dict[str, Any]) -> dict[str, Any]:
    result = dict(base)
    for k, v in patch.items():
        if isinstance(v, dict) and isinstance(result.get(k), dict):
            result[k] = deep_merge_dict(result[k], v)
        else:
            result[k] = v
    return result


def load_overrides() -> dict[str, Any]:
    data = default_overrides()
    if OVERRIDES_PATH.exists():
        loaded = read_json_lenient(OVERRIDES_PATH)
        if isinstance(loaded, dict):
            data = deep_merge_dict(data, loaded)
        if str(data.get("bot_difficulty", "")).strip().lower() not in ("easy", "normal", "hard"):
            data["bot_difficulty"] = "normal"
        return data

    if LEGACY_BOT_MODE_PATH.exists():
        try:
            legacy = read_json_lenient(LEGACY_BOT_MODE_PATH)
            if isinstance(legacy, dict):
                if isinstance(legacy.get("bot_mode"), str) and legacy["bot_mode"].strip():
                    data["bot_mode"] = legacy["bot_mode"].strip()
                if isinstance(legacy.get("bot_difficulty"), str):
                    ldiff = legacy["bot_difficulty"].strip().lower()
                    if ldiff in ("easy", "normal", "hard"):
                        data["bot_difficulty"] = ldiff
        except Exception:
            pass
    return data


def _next_backup_path(target_name: str) -> Path:
    BACKUP_DIR.mkdir(parents=True, exist_ok=True)
    stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
    cand = BACKUP_DIR / f"{target_name}.{stamp}.bak"
    if not cand.exists():
        return cand
    for idx in range(1, 100):
        cand = BACKUP_DIR / f"{target_name}.{stamp}_{idx:02d}.bak"
        if not cand.exists():
            return cand
    return BACKUP_DIR / f"{target_name}.{stamp}_{os.getpid()}.bak"


def _prune_backups(target_name: str) -> None:
    if not BACKUP_DIR.exists():
        return
    prefix = f"{target_name}."
    files = [
        p for p in BACKUP_DIR.iterdir()
        if p.is_file() and p.name.startswith(prefix) and p.name.endswith(".bak")
    ]
    files.sort(key=lambda p: p.stat().st_mtime, reverse=True)
    for old in files[MAX_BACKUPS_PER_FILE:]:
        try:
            old.unlink()
        except OSError:
            pass


def atomic_write_json(target: Path, payload: Any) -> str | None:
    """Backup existing target, atomically replace via temp file, and return backup filename if created."""
    target.parent.mkdir(parents=True, exist_ok=True)
    backup_name: str | None = None
    if target.exists():
        bak_path = _next_backup_path(target.name)
        shutil.copy2(target, bak_path)
        backup_name = bak_path.name
        _prune_backups(target.name)

    tmp_path = target.with_name(f"{target.name}.tmp.{os.getpid()}")
    serialized = json.dumps(payload, indent=2, ensure_ascii=False) + "\n"
    try:
        tmp_path.write_text(serialized, encoding="utf-8")
        os.replace(tmp_path, target)
    except Exception:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass
        raise
    return backup_name


def validate_overrides(payload: Any) -> dict[str, Any]:
    if not isinstance(payload, dict):
        raise ValueError("Root payload must be a JSON object")
    out = deep_merge_dict(default_overrides(), payload)
    out["schemaVersion"] = 1

    valid_modes = {"auto", "combat", "static", "peaceful", "off"}
    valid_diffs = {"easy", "normal", "hard"}
    out["bot_mode"] = str(out.get("bot_mode", "auto")).strip().lower()
    if out["bot_mode"] not in valid_modes:
        raise ValueError(f"Invalid bot_mode: {out['bot_mode']}")
    raw_diff = str(out.get("bot_difficulty", "normal")).strip().lower()
    if raw_diff == "auto":
        raw_diff = "normal"
    out["bot_difficulty"] = raw_diff
    if out["bot_difficulty"] not in valid_diffs:
        raise ValueError(f"Invalid bot_difficulty: {out['bot_difficulty']}")

    counts = out.get("mode_bot_counts")
    if not isinstance(counts, dict):
        raise ValueError("mode_bot_counts must be an object")

    def clean_rule(rule: Any, ffa_default: bool = False) -> dict[str, Any]:
        if not isinstance(rule, dict):
            raise ValueError("mode_bot_counts rule must be an object")
        cleaned: dict[str, Any] = {"enabled": bool(rule.get("enabled", False))}
        if "total_bot_count" in rule and rule["total_bot_count"] is not None:
            cleaned["total_bot_count"] = max(0, min(31, int(rule["total_bot_count"])))
        if "ally_bot_count" in rule and rule["ally_bot_count"] is not None:
            cleaned["ally_bot_count"] = max(0, min(31, int(rule["ally_bot_count"])))
        if "enemy_bot_count" in rule and rule["enemy_bot_count"] is not None:
            cleaned["enemy_bot_count"] = max(0, min(31, int(rule["enemy_bot_count"])))
        if ffa_default and "total_bot_count" not in cleaned:
            cleaned["total_bot_count"] = 12
        return cleaned

    for key in ("default", "tdm", "bighead", "blade", "explode", "biohazard"):
        if key in counts:
            counts[key] = clean_rule(counts[key], ffa_default=False)
    for key in ("ffa", "gun_king"):
        if key in counts:
            counts[key] = clean_rule(counts[key], ffa_default=True)

    by_rt = counts.get("by_race_type")
    if by_rt is None:
        counts["by_race_type"] = {}
    elif not isinstance(by_rt, dict):
        raise ValueError("by_race_type must be an object")
    else:
        cleaned_rt: dict[str, Any] = {}
        for rt_key, rt_rule in by_rt.items():
            rt_str = str(rt_key).strip()
            if not rt_str.isdigit():
                raise ValueError(f"Invalid race_type key '{rt_key}'")
            cleaned_rt[rt_str] = clean_rule(rt_rule, ffa_default=False)
        counts["by_race_type"] = cleaned_rt

    roster = out.get("roster")
    if not isinstance(roster, dict):
        raise ValueError("roster must be an object")
    sel_mode = str(roster.get("selection_mode", "weighted_random")).strip()
    if sel_mode not in ("weighted_random", "roster_preset"):
        raise ValueError(f"Invalid roster.selection_mode: {sel_mode}")
    roster["selection_mode"] = sel_mode
    roster["active_roster_id"] = str(roster.get("active_roster_id", "") or "").strip()
    if roster.get("global_reroll_on_respawn") is not None:
        roster["global_reroll_on_respawn"] = bool(roster["global_reroll_on_respawn"])
    if roster.get("global_reroll_chance") is not None:
        chance = float(roster["global_reroll_chance"])
        roster["global_reroll_chance"] = max(0.0, min(1.0, round(chance, 4)))

    debug = out.get("debug")
    if not isinstance(debug, dict):
        raise ValueError("debug must be an object")
    debug["unlimited_bag"] = bool(debug.get("unlimited_bag", False))
    cel_sec = float(debug.get("match_over_celebration_sec", 12.0))
    if cel_sec < 1.0 or cel_sec > 120.0:
        raise ValueError("match_over_celebration_sec must be in 1..120")
    debug["match_over_celebration_sec"] = round(cel_sec, 2)

    learning = out.get("learning")
    if not isinstance(learning, dict):
        raise ValueError("learning must be an object")
    learning["enabled"] = bool(learning.get("enabled", False))
    learning["persist_across_matches"] = bool(learning.get("persist_across_matches", False))
    return out


def validate_templates(payload: Any) -> dict[str, Any]:
    if not isinstance(payload, dict):
        raise ValueError("Root payload must be a JSON object")
    templates = payload.get("templates")
    rosters = payload.get("rosters", [])
    if not isinstance(templates, list):
        raise ValueError("templates must be an array")
    if not isinstance(rosters, list):
        raise ValueError("rosters must be an array")

    seen_tpl_ids: set[str] = set()
    cleaned_templates: list[dict[str, Any]] = []
    for idx, tpl in enumerate(templates):
        if not isinstance(tpl, dict):
            raise ValueError(f"Template at index {idx} must be an object")
        tid = str(tpl.get("id", "")).strip()
        if not tid:
            raise ValueError(f"Template at index {idx} has empty id")
        if tid in seen_tpl_ids:
            raise ValueError(f"Duplicate template id '{tid}'")
        seen_tpl_ids.add(tid)

        name = str(tpl.get("name", "")).strip() or tid
        aff = str(tpl.get("teamAffinity", "any")).strip().lower()
        if aff not in ("any", "team1", "team2"):
            raise ValueError(f"Template '{tid}' has invalid teamAffinity '{aff}'")

        weight = float(tpl.get("weight", 1.0))
        if weight <= 0:
            raise ValueError(f"Template '{tid}' weight must be > 0")

        armor = max(0, min(100, int(tpl.get("armor", 100))))
        reroll_chance = max(0.0, min(1.0, float(tpl.get("rerollChance", 0.0))))

        loadouts = tpl.get("loadouts", [])
        if not isinstance(loadouts, list):
            raise ValueError(f"Template '{tid}' loadouts must be an array")
        cleaned_loadouts: list[dict[str, Any]] = []
        for lidx, lo in enumerate(loadouts):
            if not isinstance(lo, dict):
                raise ValueError(f"Template '{tid}' loadout[{lidx}] must be an object")
            lo_weight = max(0.01, float(lo.get("weight", 1.0)))

            def clean_choices(slot_name: str) -> list[dict[str, str]]:
                items = lo.get(slot_name, [])
                if not isinstance(items, list):
                    raise ValueError(f"Template '{tid}' loadout[{lidx}].{slot_name} must be an array")
                res: list[dict[str, str]] = []
                for ch in items:
                    if isinstance(ch, str):
                        w = ch.strip()
                        s = ""
                    elif isinstance(ch, dict):
                        w = str(ch.get("weapon", "")).strip()
                        s = str(ch.get("skin", "") or "").strip()
                    else:
                        raise ValueError(f"Invalid weapon choice in '{tid}'")
                    if w:
                        res.append({"weapon": w, "skin": s})
                return res

            cleaned_loadouts.append({
                "name": str(lo.get("name", "")).strip() or f"配装{lidx + 1}",
                "weight": round(lo_weight, 3),
                "primary": clean_choices("primary"),
                "secondary": clean_choices("secondary"),
                "melee": clean_choices("melee"),
                "throwables": [str(x).strip() for x in (lo.get("throwables") or []) if str(x).strip()],
            })

        diff_ov = tpl.get("difficultyOverride") or {}
        if not isinstance(diff_ov, dict):
            diff_ov = {}
        diff_mode = str(diff_ov.get("mode", "inherit") or "inherit").strip().lower()
        if diff_mode not in ("inherit", "easy", "normal", "hard"):
            diff_mode = "inherit"

        def opt_int(val: Any) -> int | None:
            return None if val in (None, "") else int(val)

        def opt_float(val: Any) -> float | None:
            return None if val in (None, "") else float(val)

        chat_raw = tpl.get("chat") or {}
        if not isinstance(chat_raw, dict):
            chat_raw = {}
        lines_raw = chat_raw.get("lines") or {}
        if not isinstance(lines_raw, dict):
            lines_raw = {}

        def clean_lines(key: str) -> list[str]:
            vals = lines_raw.get(key) or []
            return [str(x).strip() for x in vals if str(x).strip()] if isinstance(vals, list) else []

        cleaned_templates.append({
            "id": tid,
            "name": name,
            "enabled": bool(tpl.get("enabled", True)),
            "teamAffinity": aff,
            "weight": round(weight, 3),
            "tags": [str(x).strip() for x in (tpl.get("tags") or []) if str(x).strip()],
            "careers": list(dict.fromkeys(str(x).strip() for x in (tpl.get("careers") or []) if str(x).strip())),
            "careersTeam1": list(dict.fromkeys(str(x).strip() for x in (tpl.get("careersTeam1") or []) if str(x).strip())),
            "careersTeam2": list(dict.fromkeys(str(x).strip() for x in (tpl.get("careersTeam2") or []) if str(x).strip())),
            "styleId": str(tpl.get("styleId", "balanced") or "balanced").strip(),
            "armor": armor,
            "hasDefuser": bool(tpl.get("hasDefuser", False)),
            "difficultyOverride": {
                "mode": diff_mode,
                "reactionMin": opt_int(diff_ov.get("reactionMin")),
                "reactionMax": opt_int(diff_ov.get("reactionMax")),
                "turnRate": opt_float(diff_ov.get("turnRate")),
                "aimError": opt_float(diff_ov.get("aimError")),
            },
            "rerollOnRespawn": bool(tpl.get("rerollOnRespawn", False)),
            "rerollChance": round(reroll_chance, 4),
            "loadouts": cleaned_loadouts,
            "chat": {
                "enabled": bool(chat_raw.get("enabled", False)),
                "cooldownSec": max(1.0, float(chat_raw.get("cooldownSec", 20))),
                "triggerChance": max(0.0, min(1.0, float(chat_raw.get("triggerChance", 0.25)))),
                "lines": {
                    "matchStart": clean_lines("matchStart"),
                    "firstKill": clean_lines("firstKill"),
                    "multiKill": clean_lines("multiKill"),
                    "killedByMelee": clean_lines("killedByMelee"),
                    "victory": clean_lines("victory"),
                },
            },
        })

    seen_roster_ids: set[str] = set()
    cleaned_rosters: list[dict[str, Any]] = []
    for idx, roster in enumerate(rosters):
        if not isinstance(roster, dict):
            raise ValueError(f"Roster at index {idx} must be an object")
        rid = str(roster.get("id", "")).strip()
        if not rid:
            raise ValueError(f"Roster at index {idx} has empty id")
        if rid in seen_roster_ids:
            raise ValueError(f"Duplicate roster id '{rid}'")
        seen_roster_ids.add(rid)
        cleaned_rosters.append({
            "id": rid,
            "name": str(roster.get("name", "")).strip() or rid,
            "description": str(roster.get("description", "") or "").strip(),
            "team1TemplateIds": [str(x).strip() for x in (roster.get("team1TemplateIds") or []) if str(x).strip()],
            "team2TemplateIds": [str(x).strip() for x in (roster.get("team2TemplateIds") or []) if str(x).strip()],
            "ffaTemplateIds": [str(x).strip() for x in (roster.get("ffaTemplateIds") or []) if str(x).strip()],
        })

    return {
        "schemaVersion": 1,
        "templates": cleaned_templates,
        "rosters": cleaned_rosters,
    }


def validate_styles(payload: Any) -> dict[str, Any]:
    if not isinstance(payload, dict):
        raise ValueError("Root payload must be a JSON object")
    styles = payload.get("styles")
    if not isinstance(styles, list):
        raise ValueError("styles must be an array")

    ranges = {s["key"]: (float(s["min"]), float(s["max"])) for s in STYLE_PARAM_SPECS}
    seen_ids: set[str] = set()
    cleaned_styles: list[dict[str, Any]] = []
    for idx, st in enumerate(styles):
        if not isinstance(st, dict):
            raise ValueError(f"Style at index {idx} must be an object")
        sid = str(st.get("id", "")).strip()
        if not sid:
            raise ValueError(f"Style at index {idx} has empty id")
        if sid in seen_ids:
            raise ValueError(f"Duplicate style id '{sid}'")
        seen_ids.add(sid)
        entry: dict[str, Any] = {
            "id": sid,
            "name": str(st.get("name", "") or "").strip() or sid,
            "description": str(st.get("description", "") or "").strip(),
        }
        for key, (lo, hi) in ranges.items():
            val = float(st.get(key, BUILTIN_STYLES[0][key]))
            entry[key] = round(max(lo, min(hi, val)), 4)
        cleaned_styles.append(entry)

    return {
        "schemaVersion": 1,
        "styles": cleaned_styles,
    }


def calc_storage_id(item_type: int, tid: int) -> int:
    # Type 16 (avatar parts) uses +16_000_000 in storage_grand_slam.bin; all others use t * 10_000_000.
    if item_type == 16:
        return 16_000_000 + tid
    return item_type * 10_000_000 + tid


class _Amf3MinimalReader:
    """Minimal stdlib AMF3 binary decoder for reading gamedata1.amf3 tables."""

    def __init__(self, data: bytes) -> None:
        self.d = data
        self.p = 0
        self.str_refs: list[str] = []
        self.obj_refs: list[Any] = []
        self.trait_refs: list[tuple[str, list[str], bool]] = []

    def _u29(self) -> int:
        acc = 0
        for i in range(4):
            b = self.d[self.p]
            self.p += 1
            if i == 3:
                return (acc << 8) | b
            acc = (acc << 7) | (b & 0x7F)
            if not (b & 0x80):
                return acc
        return acc

    def _str(self) -> str:
        ref = self._u29()
        if (ref & 1) == 0:
            return self.str_refs[ref >> 1]
        ln = ref >> 1
        if ln == 0:
            return ""
        s = self.d[self.p : self.p + ln].decode("utf-8", errors="replace")
        self.p += ln
        self.str_refs.append(s)
        return s

    def read(self) -> Any:
        t = self.d[self.p]
        self.p += 1
        if t in (0, 1):
            return None
        if t == 2:
            return False
        if t == 3:
            return True
        if t == 4:
            v = self._u29()
            return v - 0x20000000 if v >= 0x10000000 else v
        if t == 5:
            v = struct.unpack(">d", self.d[self.p : self.p + 8])[0]
            self.p += 8
            return v
        if t == 6:
            return self._str()
        if t == 8:
            ref = self._u29()
            if (ref & 1) == 0:
                return self.obj_refs[ref >> 1]
            v = struct.unpack(">d", self.d[self.p : self.p + 8])[0]
            self.p += 8
            self.obj_refs.append(v)
            return v
        if t == 9:
            ref = self._u29()
            if (ref & 1) == 0:
                return self.obj_refs[ref >> 1]
            cnt = ref >> 1
            assoc: dict[str, Any] = {}
            arr: list[Any] = []
            idx = len(self.obj_refs)
            self.obj_refs.append(assoc)
            while True:
                k = self._str()
                if not k:
                    break
                assoc[k] = self.read()
            for _ in range(cnt):
                arr.append(self.read())
            res: Any = assoc if assoc and not arr else (arr if arr and not assoc else (assoc or arr))
            self.obj_refs[idx] = res
            return res
        if t == 10:
            ref = self._u29()
            if (ref & 1) == 0:
                return self.obj_refs[ref >> 1]
            if (ref & 2) == 0:
                trait = self.trait_refs[ref >> 2]
            else:
                dyn = bool(ref & 8)
                scnt = ref >> 4
                cname = self._str()
                sealed = [self._str() for _ in range(scnt)]
                trait = (cname, sealed, dyn)
                self.trait_refs.append(trait)
            _, sealed, dyn = trait
            obj: dict[str, Any] = {}
            self.obj_refs.append(obj)
            for k in sealed:
                obj[k] = self.read()
            if dyn:
                while True:
                    k = self._str()
                    if not k:
                        break
                    obj[k] = self.read()
            return obj
        if t == 12:
            ref = self._u29()
            if (ref & 1) == 0:
                return self.obj_refs[ref >> 1]
            ln = ref >> 1
            v = self.d[self.p : self.p + ln]
            self.p += ln
            self.obj_refs.append(v)
            return v
        raise ValueError(f"Unsupported AMF3 marker {t} at offset {self.p - 1}")


def _load_gamedata_meta_cached() -> dict[str, Any]:
    global _GAMEDATA_META_CACHE
    if not GAMEDATA_AMF3_PATH.exists():
        return {"weaponYearsByTid": {}, "weaponYearsByCode": {}, "shopItemMetaByTid": {}, "rootAvatarIds": set()}
    mtime = GAMEDATA_AMF3_PATH.stat().st_mtime
    if _GAMEDATA_META_CACHE and _GAMEDATA_META_CACHE[0] == mtime:
        return _GAMEDATA_META_CACHE[1]

    weapon_years_by_tid: dict[int, str] = {}
    weapon_years_by_code: dict[str, str] = {}
    shop_item_meta_by_tid: dict[int, tuple[int, int | None]] = {}
    root_avatar_ids: set[int] = set()

    try:
        raw_root = _Amf3MinimalReader(GAMEDATA_AMF3_PATH.read_bytes()).read()
        if isinstance(raw_root, dict):
            sw = raw_root.get("shop_weapon")
            if isinstance(sw, dict):
                for row in sw.values():
                    if not isinstance(row, dict):
                        continue
                    tid = int(row.get("id", 0) or 0)
                    code = str(row.get("codeName", "") or "").strip().lower()
                    spec = str(row.get("specific", "") or "")
                    m = re.search(r"(\d{4})年", spec)
                    if m:
                        yr = m.group(1)
                        if tid > 0:
                            weapon_years_by_tid[tid] = yr
                        if code and (code not in weapon_years_by_code or yr < weapon_years_by_code[code]):
                            weapon_years_by_code[code] = yr
            si = raw_root.get("shop_item")
            if isinstance(si, dict):
                for row in si.values():
                    if not isinstance(row, dict):
                        continue
                    tid = int(row.get("id", 0) or 0)
                    if tid <= 0:
                        continue
                    itype = int(row.get("type", 0) or 0)
                    rpg_raw = row.get("rpgType")
                    rpg = int(rpg_raw) if isinstance(rpg_raw, (int, float)) else None
                    shop_item_meta_by_tid[tid] = (itype, rpg)
            ra = raw_root.get("rootAvatar")
            if isinstance(ra, dict):
                for k in ra.keys():
                    ks = str(k).strip()
                    if ks.isdigit():
                        rid = int(ks)
                        if rid > 0:
                            root_avatar_ids.add(rid)
    except Exception:
        pass

    meta = {
        "weaponYearsByTid": weapon_years_by_tid,
        "weaponYearsByCode": weapon_years_by_code,
        "shopItemMetaByTid": shop_item_meta_by_tid,
        "rootAvatarIds": root_avatar_ids,
    }
    _GAMEDATA_META_CACHE = (mtime, meta)
    return meta


def _classify_type3_item(tid: int, name: str, shop_item_meta: dict[int, tuple[int, int | None]]) -> tuple[str, str, int]:
    """Return (category_id, category_label, default_amount) for t==3 items."""
    meta = shop_item_meta.get(tid)
    if meta is not None:
        itype, rpg_type = meta
        if itype == 4:
            return ("pack", "礼包/礼盒", 10)
        if rpg_type in (1, 2, 3) or itype in (5, 101, 107, 117):
            return ("material", "材料/碎片", 99)
        return ("prop", "道具", 1)
    if "礼盒" in name or "礼包" in name or "宝箱" in name:
        return ("pack", "礼包/礼盒", 10)
    if any(kw in name for kw in _MATERIAL_KEYWORDS):
        return ("material", "材料/碎片", 99)
    return ("prop", "道具", 1)


def _load_lobby_catalog_cached() -> dict[str, Any]:
    global _CATALOG_CACHE
    empty = {
        "careerNames": {},
        "weaponQualityByCode": {},
        "rolesByFaction": {"1": [], "2": []},
        "inventoryItems": [],
        "inventoryByStorageId": {},
        "inventoryCategoryCounts": {},
        "inventoryYears": ["未标注"],
        "profileCatalog": {
            "weapons": {"primary": [], "secondary": [], "melee": [], "bom1": [], "bom2": [], "bom3": [], "tactical": []},
            "roles": [],
            "skins": [],
            "source": "missing",
        },
    }
    if not LOBBY_CATALOG_PATH.exists():
        return empty
    cat_mtime = LOBBY_CATALOG_PATH.stat().st_mtime
    gd_mtime = GAMEDATA_AMF3_PATH.stat().st_mtime if GAMEDATA_AMF3_PATH.exists() else 0.0
    cache_key = (cat_mtime, gd_mtime)
    if _CATALOG_CACHE and _CATALOG_CACHE[0] == cache_key:
        return _CATALOG_CACHE[1]

    raw = read_json_lenient(LOBBY_CATALOG_PATH)
    items = raw.get("items", []) if isinstance(raw, dict) else []
    gd_meta = _load_gamedata_meta_cached()
    weapon_years_by_tid: dict[int, str] = gd_meta["weaponYearsByTid"]
    shop_item_meta: dict[int, tuple[int, int | None]] = gd_meta["shopItemMetaByTid"]
    root_avatar_ids: set[int] = gd_meta.get("rootAvatarIds", set())

    career_rank: dict[str, tuple[int, str]] = {}
    weapon_quality_rank: dict[str, tuple[int, int, str]] = {}
    weapons: dict[str, list[dict[str, Any]]] = {
        "primary": [], "secondary": [], "melee": [], "bom1": [], "bom2": [], "bom3": [], "tactical": []
    }
    roles: list[dict[str, Any]] = []
    skins: list[dict[str, Any]] = []
    roles_t1_best: dict[str, dict[str, Any]] = {}
    roles_t2_best: dict[str, dict[str, Any]] = {}
    inventory_items: list[dict[str, Any]] = []
    inventory_by_sid: dict[str, dict[str, Any]] = {}
    cat_counts: dict[str, int] = {c["id"]: 0 for c in INVENTORY_CATEGORIES}
    year_set: set[str] = set()

    primary_sub = {1: "步枪", 2: "狙击", 3: "冲锋", 4: "机枪", 5: "霰弹"}
    skin_slot_labels = {1: "主武器皮肤", 2: "副武器皮肤", 3: "近战皮肤", 4: "投掷皮肤", 6: "战术皮肤", 0: "角色/其他皮肤"}
    simple_t_cats: dict[int, tuple[str, str, int]] = {
        4: ("pack", "礼包/礼盒", 10),
        10: ("personalise", "个性化/喷漆", 1),
        11: ("dye", "染色盒", 10),
        15: ("accessory", "武器配件", 1),
        16: ("avatar_part", "角色饰品", 1),
        17: ("medal", "勋章/称号", 1),
        21: ("ring", "戒指", 1),
    }

    for item in items:
        if not isinstance(item, dict):
            continue
        t = int(item.get("t", 0) or 0)
        tid = int(item.get("id", 0) or 0)
        name = str(item.get("n", "") or "").strip()
        code = str(item.get("c", "") or "").strip()
        sl = int(item.get("sl", 0) or 0)
        st = int(item.get("st", 0) or 0)
        g = int(item.get("g", 0) or 0)
        q = int(item.get("q", 0) or 0)
        if tid <= 0 or t <= 0:
            continue

        sid = calc_storage_id(t, tid)
        inv_cat = ""
        inv_cat_label = ""
        sub_label = ""
        q_label = ""
        yr = ""
        def_amt = 1

        if t == 1:
            q_label = WEAPON_QUALITY_LABELS.get(q, "其它品质")
            yr = weapon_years_by_tid.get(tid, "")
            if yr:
                year_set.add(yr)
            if code:
                ck = code.lower()
                q_rank = (0 if st == 1 else 1, tid)
                if ck not in weapon_quality_rank or q_rank < weapon_quality_rank[ck][:2]:
                    weapon_quality_rank[ck] = (q_rank[0], tid, q_label)

            entry = {
                "tid": tid,
                "storageId": sid,
                "codeName": code,
                "name": name or code,
                "slot": sl,
                "subType": st,
                "quality": q,
                "qualityLabel": q_label,
                "year": yr,
            }
            if sl == 1:
                sub_label = primary_sub.get(st, "主武器")
                entry["typeLabel"] = sub_label
                weapons["primary"].append(entry)
                inv_cat, inv_cat_label = "primary", "主武器"
            elif sl == 2:
                sub_label = "手枪"
                entry["typeLabel"] = sub_label
                weapons["secondary"].append(entry)
                inv_cat, inv_cat_label = "secondary", "副武器"
            elif sl == 3:
                sub_label = "近战"
                entry["typeLabel"] = sub_label
                weapons["melee"].append(entry)
                inv_cat, inv_cat_label = "melee", "近战武器"
            elif sl == 4:
                if st == 9:
                    sub_label = "闪光弹"
                    entry["typeLabel"] = sub_label
                    weapons["bom2"].append(entry)
                elif st == 8:
                    sub_label = "烟雾/特殊"
                    entry["typeLabel"] = sub_label
                    weapons["bom3"].append(entry)
                else:
                    sub_label = "高爆手雷"
                    entry["typeLabel"] = sub_label
                    weapons["bom1"].append(entry)
                inv_cat, inv_cat_label = "throwable", "投掷武器"
            elif sl == 6:
                sub_label = "战术武器"
                entry["typeLabel"] = sub_label
                weapons["tactical"].append(entry)
                inv_cat, inv_cat_label = "tactical", "战术武器"
            else:
                inv_cat, inv_cat_label = "tactical", "战术/特殊武器"
                sub_label = "其他武器"
        elif t == 2:
            if code:
                rank = (0 if sl == 1 else 10) + (0 if st == 1 else 5)
                key = code.lower()
                prev = career_rank.get(key)
                if prev is None or rank < prev[0]:
                    career_rank[key] = (rank, name or code)
            if sl == 1:
                role_entry = {
                    "tid": tid,
                    "storageId": sid,
                    "codeName": code,
                    "name": name or code,
                    "group": g,
                    "subType": st,
                }
                if code and g in (1, 2):
                    ck = code.lower()
                    target_map = roles_t1_best if g == 1 else roles_t2_best
                    cur_best = target_map.get(ck)
                    if cur_best is None or (st == 1 and cur_best["subType"] != 1) or (st == cur_best["subType"] and tid < cur_best["tid"]):
                        target_map[ck] = role_entry
                if root_avatar_ids and tid not in root_avatar_ids:
                    if tid in (1, 2):
                        continue
                    inv_cat, inv_cat_label = "role_other", "角色宠物/配件"
                    sub_label = "角色皮肤/变体"
                else:
                    roles.append(role_entry)
                    inv_cat, inv_cat_label = "role", "角色"
                    sub_label = "风暴联盟" if g == 1 else ("雷霆战警" if g == 2 else ("生化/突变" if g == 3 else "通用角色"))
            else:
                inv_cat, inv_cat_label = "role_other", "角色宠物/配件"
                sub_label = "宠物/部件"
        elif t == 8:
            sub_label = skin_slot_labels.get(sl, "其他皮肤")
            skins.append({
                "tid": tid,
                "storageId": sid,
                "codeName": code,
                "name": name or code,
                "slot": sl,
                "slotLabel": sub_label,
            })
            inv_cat, inv_cat_label = "skin", "武器皮肤"
        elif t == 3:
            inv_cat, inv_cat_label, def_amt = _classify_type3_item(tid, name, shop_item_meta)
            sub_label = inv_cat_label
        elif t in simple_t_cats:
            inv_cat, inv_cat_label, def_amt = simple_t_cats[t]
            sub_label = inv_cat_label
        else:
            continue

        cat_counts[inv_cat] = cat_counts.get(inv_cat, 0) + 1
        inv_item = {
            "storageId": sid,
            "tid": tid,
            "t": t,
            "name": name or code or f"ID:{tid}",
            "codeName": code,
            "category": inv_cat,
            "categoryLabel": inv_cat_label,
            "subLabel": sub_label,
            "quality": q,
            "qualityLabel": q_label,
            "year": yr,
            "group": g,
            "defaultAmount": def_amt,
        }
        inventory_items.append(inv_item)
        inventory_by_sid[str(sid)] = inv_item

    for lst in weapons.values():
        lst.sort(key=lambda x: (x["name"], x["tid"]))
    roles.sort(key=lambda x: (0 if x["tid"] in (150, 151) else 1, x["subType"], x["group"], x["tid"]))
    skins.sort(key=lambda x: (x["slot"], x["name"], x["tid"]))
    inventory_items.sort(key=lambda x: (x["t"], x["tid"]))

    years_sorted = sorted(year_set, reverse=True) + ["未标注"]

    parsed = {
        "careerNames": {k: v[1] for k, v in career_rank.items()},
        "weaponQualityByCode": {k: v[2] for k, v in weapon_quality_rank.items()},
        "rolesByFaction": {
            "1": sorted(roles_t1_best.values(), key=lambda r: (r["tid"], r["codeName"].lower())),
            "2": sorted(roles_t2_best.values(), key=lambda r: (r["tid"], r["codeName"].lower())),
        },
        "inventoryItems": inventory_items,
        "inventoryByStorageId": inventory_by_sid,
        "inventoryCategoryCounts": cat_counts,
        "inventoryYears": years_sorted,
        "profileCatalog": {
            "source": str(LOBBY_CATALOG_PATH.relative_to(REPO_ROOT)).replace("\\", "/"),
            "weapons": weapons,
            "roles": roles,
            "skins": skins,
            "qualities": list(WEAPON_QUALITY_ORDER),
            "years": years_sorted,
        },
    }
    _CATALOG_CACHE = (cache_key, parsed)
    return parsed


def build_catalogs() -> dict[str, Any]:
    skins_by_weapon: dict[str, list[str]] = {}
    if WEAPON_SKIN_TABLE_PATH.exists():
        try:
            skin_rows = read_json_lenient(WEAPON_SKIN_TABLE_PATH).get("rows", [])
            for row in skin_rows:
                sname = str(row.get("Name", "")).strip()
                if not sname:
                    continue
                targets = str(row.get("Weapon", "")).split(":")
                for tgt in targets:
                    wkey = tgt.strip().lower()
                    if wkey:
                        skins_by_weapon.setdefault(wkey, []).append(sname)
        except Exception:
            pass

    lobby_cat = _load_lobby_catalog_cached()
    gd_meta = _load_gamedata_meta_cached()
    q_by_code: dict[str, str] = lobby_cat["weaponQualityByCode"]
    y_by_code: dict[str, str] = gd_meta["weaponYearsByCode"]

    weapons: list[dict[str, Any]] = []
    weapon_source = "fallback"
    if WEAPON_TABLE_PATH.exists():
        try:
            rows = read_json_lenient(WEAPON_TABLE_PATH).get("rows", [])
            seen_w: set[str] = set()
            for row in rows:
                name = str(row.get("Name", "")).strip()
                if not name:
                    continue
                low = name.lower()
                if low in seen_w:
                    continue
                seen_w.add(low)
                wt = str(row.get("WeaponType", "")).strip()
                type_label, slot_group = WEAPON_TYPE_META.get(wt, ("其他", "special"))
                display_name = str(row.get("StringName", "")).strip() or name
                weapons.append({
                    "name": name,
                    "displayName": display_name,
                    "weaponType": wt,
                    "typeLabel": type_label,
                    "slotGroup": slot_group,
                    "qualityLabel": q_by_code.get(low, "其它品质"),
                    "year": y_by_code.get(low, ""),
                    "skins": sorted(set(skins_by_weapon.get(low, []))),
                })
            weapon_source = "Game source/06_singleplayer/tables_json/Weapon.json"
        except Exception:
            weapons = []

    if not weapons:
        fallback_items = [
            ("awp", "AWM", "5", "狙击", "primary"),
            ("ak47", "AK47", "1", "步枪", "primary"),
            ("m4a1", "M4A1", "1", "步枪", "primary"),
            ("rpk", "RPK", "10", "机枪", "primary"),
            ("mp5", "MP5", "12", "冲锋", "primary"),
            ("spas12", "SPAS-12", "6", "霰弹", "primary"),
            ("m3", "M3", "6", "霰弹", "primary"),
            ("deagle", "沙漠之鹰", "0", "手枪", "secondary"),
            ("usp45", "USP", "0", "手枪", "secondary"),
            ("glock", "GLOCK", "0", "手枪", "secondary"),
            ("92fs", "Beretta92", "0", "手枪", "secondary"),
            ("dagger", "匕首", "2", "近战", "melee"),
        ]
        for wname, dname, wt, tlabel, sgrp in fallback_items:
            low = wname.lower()
            weapons.append({
                "name": wname,
                "displayName": dname,
                "weaponType": wt,
                "typeLabel": tlabel,
                "slotGroup": sgrp,
                "qualityLabel": q_by_code.get(low, "其它品质"),
                "year": y_by_code.get(low, ""),
                "skins": sorted(set(skins_by_weapon.get(wname, []))),
            })
        if WEAPON_BALANCE_PATH.exists():
            weapon_source = "builtin-fallback (+ weapon_balance.json)"

    weapons.sort(key=lambda w: (w["slotGroup"], w["typeLabel"], w["name"].lower()))
    weapon_years = sorted({w["year"] for w in weapons if w.get("year")}, reverse=True) + ["未标注"]

    careers_doc: dict[str, list[str]] = {"1": [], "2": []}
    if CAREERS_PATH.exists():
        try:
            loaded_c = read_json_lenient(CAREERS_PATH)
            if isinstance(loaded_c, dict):
                careers_doc["1"] = [str(x).strip() for x in loaded_c.get("1", []) if str(x).strip()]
                careers_doc["2"] = [str(x).strip() for x in loaded_c.get("2", []) if str(x).strip()]
        except Exception:
            pass

    playable_models: dict[str, str] = {}
    if CAREER_ANIM_MODELS_PATH.exists():
        try:
            cam_raw = read_json_lenient(CAREER_ANIM_MODELS_PATH)
            if isinstance(cam_raw, dict):
                for k, v in cam_raw.items():
                    if v in ("manct", "woman"):
                        playable_models[str(k).strip().lower()] = str(v)
        except Exception:
            pass

    career_name_map = dict(lobby_cat["careerNames"])
    roles_by_faction = lobby_cat["rolesByFaction"]

    def build_faction_items(faction_key: str) -> list[dict[str, Any]]:
        by_low: dict[str, dict[str, Any]] = {}
        for role in roles_by_faction.get(faction_key, []):
            code = role["codeName"].strip()
            if not code:
                continue
            low = code.lower()
            if playable_models and low not in playable_models:
                continue
            by_low[low] = {
                "code": code,
                "name": role["name"] or code,
                "tid": role["tid"],
                "model": playable_models.get(low, "manct"),
            }
            career_name_map.setdefault(low, role["name"] or code)
        for legacy_code in careers_doc.get(faction_key, []):
            low = legacy_code.lower()
            if low not in by_low:
                by_low[low] = {
                    "code": legacy_code,
                    "name": career_name_map.get(low, legacy_code),
                    "tid": 999999,
                    "model": playable_models.get(low, "woman"),
                }
        return sorted(by_low.values(), key=lambda x: (x["tid"], x["code"].lower()))

    team1_items = build_faction_items("1")
    team2_items = build_faction_items("2")
    team1_codes = [x["code"] for x in team1_items]
    team2_codes = [x["code"] for x in team2_items]
    all_careers = list(dict.fromkeys(team1_codes + team2_codes))
    career_names = {c: career_name_map.get(c.lower(), c) for c in all_careers}

    modes: list[dict[str, Any]] = []
    if CAPABILITIES_PATH.exists():
        try:
            caps = read_json_lenient(CAPABILITIES_PATH)
            for m in caps.get("modes", []):
                key = str(m.get("key", ""))
                modes.append({
                    "id": m.get("id"),
                    "subRaceType": m.get("sub_race_type", 0),
                    "key": key,
                    "displayName": MODE_DISPLAY_NAMES.get(key, key),
                })
        except Exception:
            pass

    return {
        "weaponSource": weapon_source,
        "weapons": weapons,
        "weaponQualities": list(WEAPON_QUALITY_ORDER),
        "weaponYears": weapon_years,
        "careers": {
            "team1": team1_codes,
            "team2": team2_codes,
            "team1Items": team1_items,
            "team2Items": team2_items,
            "all": all_careers,
            "names": career_names,
        },
        "difficultyPresets": DIFFICULTY_PRESETS,
        "modes": modes,
    }


def get_inventory_meta() -> dict[str, Any]:
    cat_data = _load_lobby_catalog_cached()
    counts = cat_data["inventoryCategoryCounts"]
    categories = [
        {
            "id": c["id"],
            "label": c["label"],
            "isWeapon": c["isWeapon"],
            "count": counts.get(c["id"], 0),
        }
        for c in INVENTORY_CATEGORIES
        if counts.get(c["id"], 0) > 0
    ]
    return {
        "total": len(cat_data["inventoryItems"]),
        "categories": categories,
        "primarySubTypes": ["步枪", "狙击", "冲锋", "机枪", "霰弹"],
        "qualities": list(WEAPON_QUALITY_ORDER),
        "years": cat_data["inventoryYears"],
    }


def search_inventory(
    cat: str = "all",
    sub: str = "all",
    quality: str = "all",
    year: str = "all",
    q: str = "",
    page: int = 1,
    page_size: int = 60,
    all_items: bool = False,
) -> dict[str, Any]:
    cat_data = _load_lobby_catalog_cached()
    items = cat_data["inventoryItems"]
    kw = q.strip().lower()
    matched: list[dict[str, Any]] = []
    for item in items:
        if cat != "all" and item["category"] != cat:
            continue
        if sub != "all" and item["subLabel"] != sub:
            continue
        if quality != "all":
            if item["t"] != 1 or item["qualityLabel"] != quality:
                continue
        if year != "all":
            if item["t"] != 1:
                continue
            if year == "未标注":
                if item["year"]:
                    continue
            elif item["year"] != year:
                continue
        if kw:
            if (
                kw not in item["name"].lower()
                and kw not in item["codeName"].lower()
                and kw not in str(item["tid"])
                and kw not in str(item["storageId"])
            ):
                continue
        matched.append(item)

    total = len(matched)
    if all_items:
        limit = 2000
        return {
            "total": total,
            "page": 1,
            "pageSize": min(total, limit),
            "truncated": total > limit,
            "items": matched[:limit],
        }

    page_size = max(1, min(200, page_size))
    page = max(1, page)
    start = (page - 1) * page_size
    end = start + page_size
    return {
        "total": total,
        "page": page,
        "pageSize": page_size,
        "truncated": False,
        "items": matched[start:end],
    }


def resolve_inventory(storage_ids: list[Any]) -> dict[str, Any]:
    cat_data = _load_lobby_catalog_cached()
    by_sid = cat_data["inventoryByStorageId"]
    resolved: dict[str, dict[str, Any]] = {}
    for raw_sid in storage_ids:
        key = str(raw_sid).strip()
        if not key:
            continue
        if key.endswith(".0"):
            key = key[:-2]
        hit = by_sid.get(key)
        if hit is not None:
            resolved[key] = hit
    return {"items": resolved}


def _default_profile_doc() -> dict[str, Any]:
    bag = {
        "roleTID": 3,
        "roleCTID": 4,
        "master": {"storageId": 10000001.0, "tid": 1, "codeName": "m4a1"},
        "secondary": {"storageId": 10000003.0, "tid": 3, "codeName": "deagle"},
        "closed": {"storageId": 10000009.0, "tid": 9, "codeName": "dagger"},
        "bom1": {"storageId": 10000010.0, "tid": 10, "codeName": "grenade"},
        "bom2": {"storageId": 10000020.0, "tid": 20, "codeName": "flashgrenade"},
        "bom3": {"storageId": 10012020.0, "tid": 12020, "codeName": "smoke"},
    }
    return {
        "selectedBagIndex": 0,
        "selectedAvatarBagIndex": 0,
        "defaultAvatar": 3,
        "defaultCareer": "baofeng",
        "playerName": "离线测试玩家",
        "lastChangePlayerName": 0,
        "team": 1,
        "lv": 1,
        "vipLv": 0,
        "clanId": 1,
        "clanName": "无端离线战队",
        "gold": 0,
        "gp": 0,
        "gift": 0,
        "reputationScore": 100,
        "avatarAppearances": [],
        "avatarParts": [],
        "propertyWings": [],
        "envoyAppearances": [],
        "killIcons": ["defaultkill", "headshot", "knifekill", "wallkill"],
        "userSettings": {},
        "bags": [json.loads(json.dumps(bag)) for _ in range(5)],
        "equippedSkins": {},
        "customInventoryOnly": False,
        "storageAmounts": {},
        "equippedPersonalise": {},
        "sprayId": 100,
        "activeMedalLine": 0,
        "pvpTactical": None,
        "rpgTactical": None,
        "equippedTitle": "",
        "mounts": {},
    }


def _sanitize_account_id(raw_id: str) -> str:
    clean = raw_id.strip()
    if not clean or not re.match(r"^[A-Za-z0-9_\-]+$", clean):
        raise ValueError("Invalid account id")
    return clean


def _account_file_path(account_id: str) -> Path:
    return PROFILES_DIR / f"{_sanitize_account_id(account_id)}.json"


def _write_json_plain_atomic(target: Path, payload: Any) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = target.with_name(f"{target.name}.tmp.{os.getpid()}")
    try:
        tmp_path.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        os.replace(tmp_path, target)
    except Exception:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass
        raise


def _heal_role_tid(raw_tid: Any, default_tid: int) -> int:
    tid = int(raw_tid or default_tid)
    if tid == 1:
        return 150
    if tid == 2:
        return 151
    return max(1, tid)


def validate_profile(payload: Any, existing: dict[str, Any] | None = None) -> dict[str, Any]:
    if not isinstance(payload, dict):
        raise ValueError("Profile payload must be a JSON object")

    out: dict[str, Any] = {}
    if isinstance(existing, dict):
        for k, v in existing.items():
            out[k] = v
    for k, v in payload.items():
        out[k] = v

    out["selectedBagIndex"] = max(0, min(4, int(out.get("selectedBagIndex", 0) or 0)))
    out["selectedAvatarBagIndex"] = max(0, min(1, int(out.get("selectedAvatarBagIndex", 0) or 0)))
    out["defaultAvatar"] = _heal_role_tid(out.get("defaultAvatar", 3), 3)
    out["defaultCareer"] = str(out.get("defaultCareer", "baofeng") or "baofeng").strip()
    out["playerName"] = str(out.get("playerName", "") or "").strip() or "玩家"
    out["lastChangePlayerName"] = int(out.get("lastChangePlayerName", 0) or 0)
    team = int(out.get("team", 1) or 1)
    out["team"] = 2 if team == 2 else 1
    out["lv"] = max(1, int(out.get("lv", 1) or 1))
    out["vipLv"] = max(0, int(out.get("vipLv", 0) or 0))
    out["clanId"] = max(0, int(out.get("clanId", 0) or 0))
    out["clanName"] = str(out.get("clanName", "") or "")
    out["gold"] = max(0, int(out.get("gold", 0) or 0))
    out["gp"] = max(0, int(out.get("gp", 0) or 0))
    out["gift"] = max(0, int(out.get("gift", 0) or 0))
    out["reputationScore"] = max(0, min(1000, int(out.get("reputationScore", 100) or 0)))
    out["sprayId"] = max(1, int(out.get("sprayId", 100) or 100))
    out["activeMedalLine"] = max(0, int(out.get("activeMedalLine", 0) or 0))
    out["equippedTitle"] = str(out.get("equippedTitle", "") or "")

    icons_raw = out.get("killIcons")
    defaults_icons = ["defaultkill", "headshot", "knifekill", "wallkill"]
    if not isinstance(icons_raw, list):
        out["killIcons"] = list(defaults_icons)
    else:
        cleaned_icons = [str(x or "").strip() for x in icons_raw[:4]]
        while len(cleaned_icons) < 4:
            cleaned_icons.append(defaults_icons[len(cleaned_icons)])
        out["killIcons"] = cleaned_icons

    bags_raw = out.get("bags")
    if not isinstance(bags_raw, list) or len(bags_raw) == 0:
        raise ValueError("bags must be a non-empty array")
    cleaned_bags: list[dict[str, Any]] = []
    for i in range(5):
        src_bag = bags_raw[i] if i < len(bags_raw) and isinstance(bags_raw[i], dict) else {}
        bag_out: dict[str, Any] = {
            "roleTID": _heal_role_tid(src_bag.get("roleTID", 3), 3),
            "roleCTID": _heal_role_tid(src_bag.get("roleCTID", 4), 4),
        }
        for slot_key in ("master", "secondary", "closed", "bom1", "bom2", "bom3"):
            slot_val = src_bag.get(slot_key)
            if slot_val is None:
                bag_out[slot_key] = None
            elif isinstance(slot_val, dict):
                tid = int(slot_val.get("tid", 0) or 0)
                code = str(slot_val.get("codeName", "") or "").strip()
                if tid > 0 and code:
                    bag_out[slot_key] = {
                        "storageId": float(slot_val.get("storageId") or (10000000 + tid)),
                        "tid": tid,
                        "codeName": code,
                    }
                else:
                    bag_out[slot_key] = None
            else:
                raise ValueError(f"Invalid bag slot '{slot_key}' at bag[{i}]")
        cleaned_bags.append(bag_out)
    out["bags"] = cleaned_bags

    skins_raw = out.get("equippedSkins")
    if skins_raw is None:
        skins_raw = {}
    if not isinstance(skins_raw, dict):
        raise ValueError("equippedSkins must be an object")
    cleaned_skins: dict[str, int] = {}
    for k, v in skins_raw.items():
        wkey = str(int(float(k))) if str(k).strip().replace(".", "", 1).isdigit() else str(k).strip()
        if not wkey.isdigit():
            raise ValueError(f"equippedSkins key '{k}' must be a numeric weapon storageId")
        sval = int(float(v))
        if sval <= 0:
            raise ValueError(f"equippedSkins['{k}'] value must be a positive skin storageId integer")
        cleaned_skins[wkey] = sval
    out["equippedSkins"] = cleaned_skins

    out["customInventoryOnly"] = bool(out.get("customInventoryOnly", False))

    for list_key in ("avatarAppearances", "avatarParts", "propertyWings", "envoyAppearances"):
        if not isinstance(out.get(list_key), list):
            out[list_key] = []
    for dict_key in ("userSettings", "storageAmounts", "equippedPersonalise", "mounts"):
        if not isinstance(out.get(dict_key), dict):
            out[dict_key] = {}

    raw_amounts = out.get("storageAmounts") or {}
    cleaned_amounts: dict[str, int] = {}
    for k, v in raw_amounts.items():
        s_key = str(k).strip()
        if s_key.endswith(".0"):
            s_key = s_key[:-2]
        if not s_key.isdigit():
            raise ValueError(f"storageAmounts key '{k}' must be a numeric storageId")
        try:
            amt = max(0, min(999999, int(float(v))))
        except (TypeError, ValueError) as exc:
            raise ValueError(f"storageAmounts['{k}'] must be an integer amount") from exc
        if out["customInventoryOnly"] and amt <= 0:
            continue
        if s_key == "20000001" and amt > 0:
            s_key = "20000150"
        elif s_key == "20000002" and amt > 0:
            s_key = "20000151"
        cleaned_amounts[s_key] = amt
    out["storageAmounts"] = cleaned_amounts

    return out


def ensure_profiles_initialized() -> dict[str, Any]:
    PROFILES_DIR.mkdir(parents=True, exist_ok=True)
    if ACCOUNTS_INDEX_PATH.exists():
        index_doc = read_json_lenient(ACCOUNTS_INDEX_PATH)
        if isinstance(index_doc, dict) and isinstance(index_doc.get("accounts"), list):
            return index_doc

    initial_profile = read_json_lenient(USER_PROFILE_PATH) if USER_PROFILE_PATH.exists() else _default_profile_doc()
    acc_id = "acc_default"
    _write_json_plain_atomic(_account_file_path(acc_id), initial_profile)
    player_name = str(initial_profile.get("playerName", "") or "").strip() or "默认账号"
    index_doc = {
        "schemaVersion": 1,
        "activeAccountId": acc_id,
        "accounts": [{"id": acc_id, "label": player_name}],
    }
    _write_json_plain_atomic(ACCOUNTS_INDEX_PATH, index_doc)
    return index_doc


def list_profiles_summary() -> dict[str, Any]:
    idx_doc = ensure_profiles_initialized()
    active_id = str(idx_doc.get("activeAccountId", "") or "")
    accounts_out: list[dict[str, Any]] = []
    for meta in idx_doc.get("accounts", []):
        if not isinstance(meta, dict):
            continue
        aid = str(meta.get("id", "") or "").strip()
        if not aid:
            continue
        pfile = _account_file_path(aid)
        if aid == active_id and USER_PROFILE_PATH.exists():
            prof = read_json_lenient(USER_PROFILE_PATH)
        elif pfile.exists():
            prof = read_json_lenient(pfile)
        else:
            continue
        accounts_out.append({
            "id": aid,
            "label": str(meta.get("label", "") or prof.get("playerName", aid)),
            "playerName": str(prof.get("playerName", aid)),
            "lv": int(prof.get("lv", 1) or 1),
            "vipLv": int(prof.get("vipLv", 0) or 0),
            "team": int(prof.get("team", 1) or 1),
            "isActive": aid == active_id,
        })
    return {"activeAccountId": active_id, "accounts": accounts_out}


def get_profile_detail(account_id: str) -> dict[str, Any]:
    idx_doc = ensure_profiles_initialized()
    aid = _sanitize_account_id(account_id)
    active_id = str(idx_doc.get("activeAccountId", "") or "")
    meta = next((a for a in idx_doc.get("accounts", []) if a.get("id") == aid), None)
    if meta is None:
        raise FileNotFoundError(f"Account '{aid}' not found")
    pfile = _account_file_path(aid)
    if aid == active_id and USER_PROFILE_PATH.exists():
        profile = read_json_lenient(USER_PROFILE_PATH)
    elif pfile.exists():
        profile = read_json_lenient(pfile)
    else:
        raise FileNotFoundError(f"Profile file missing for '{aid}'")
    return {
        "account": {
            "id": aid,
            "label": str(meta.get("label", "") or profile.get("playerName", aid)),
            "isActive": aid == active_id,
        },
        "profile": profile,
    }


def create_profile_account(payload: dict[str, Any]) -> dict[str, Any]:
    idx_doc = ensure_profiles_initialized()
    clone_from = str(payload.get("cloneFromId", "") or "").strip()
    label = str(payload.get("label", "") or "").strip()
    base_profile: dict[str, Any]
    if clone_from:
        src_detail = get_profile_detail(clone_from)
        base_profile = json.loads(json.dumps(src_detail["profile"]))
    elif USER_PROFILE_PATH.exists():
        base_profile = read_json_lenient(USER_PROFILE_PATH)
    else:
        base_profile = _default_profile_doc()

    stamp = datetime.now().strftime("%Y%m%d_%H%M%S")
    existing_ids = {a.get("id") for a in idx_doc.get("accounts", [])}
    new_id = f"acc_{stamp}"
    seq = 1
    while new_id in existing_ids:
        seq += 1
        new_id = f"acc_{stamp}_{seq}"

    if not label:
        label = f"{base_profile.get('playerName', '账号')}_副本"
    if isinstance(payload.get("playerName"), str) and payload["playerName"].strip():
        base_profile["playerName"] = payload["playerName"].strip()

    validated = validate_profile(base_profile)
    _write_json_plain_atomic(_account_file_path(new_id), validated)
    idx_doc.setdefault("accounts", []).append({"id": new_id, "label": label})
    _write_json_plain_atomic(ACCOUNTS_INDEX_PATH, idx_doc)
    return {
        "id": new_id,
        "label": label,
        "playerName": validated["playerName"],
        "lv": validated["lv"],
        "vipLv": validated["vipLv"],
        "isActive": False,
    }


def save_profile_account(account_id: str, payload: dict[str, Any]) -> dict[str, Any]:
    idx_doc = ensure_profiles_initialized()
    aid = _sanitize_account_id(account_id)
    meta = next((a for a in idx_doc.get("accounts", []) if a.get("id") == aid), None)
    if meta is None:
        raise FileNotFoundError(f"Account '{aid}' not found")

    profile_in = payload.get("profile") if "profile" in payload else payload
    pfile = _account_file_path(aid)
    existing_profile = read_json_lenient(pfile) if pfile.exists() else None
    validated = validate_profile(profile_in, existing=existing_profile)

    if isinstance(payload.get("label"), str) and payload["label"].strip():
        meta["label"] = payload["label"].strip()
        _write_json_plain_atomic(ACCOUNTS_INDEX_PATH, idx_doc)

    active_id = str(idx_doc.get("activeAccountId", "") or "")
    bak_name: str | None = None
    _write_json_plain_atomic(pfile, validated)
    if aid == active_id:
        bak_name = atomic_write_json(USER_PROFILE_PATH, validated)

    return {"ok": True, "backup": bak_name, "isActive": aid == active_id, "profile": validated}


def delete_profile_account(account_id: str) -> None:
    idx_doc = ensure_profiles_initialized()
    aid = _sanitize_account_id(account_id)
    active_id = str(idx_doc.get("activeAccountId", "") or "")
    if aid == active_id:
        raise ValueError("无法删除当前活跃账号，请先切换到其他账号后再删除")
    accounts = idx_doc.get("accounts", [])
    idx = next((i for i, a in enumerate(accounts) if a.get("id") == aid), -1)
    if idx < 0:
        raise FileNotFoundError(f"Account '{aid}' not found")
    pfile = _account_file_path(aid)
    if pfile.exists():
        pfile.unlink()
    accounts.pop(idx)
    _write_json_plain_atomic(ACCOUNTS_INDEX_PATH, idx_doc)


def activate_profile_account(account_id: str) -> dict[str, Any]:
    idx_doc = ensure_profiles_initialized()
    target_id = _sanitize_account_id(account_id)
    if not any(a.get("id") == target_id for a in idx_doc.get("accounts", [])):
        raise FileNotFoundError(f"Account '{target_id}' not found")
    target_file = _account_file_path(target_id)
    if not target_file.exists():
        raise FileNotFoundError(f"Profile file missing for '{target_id}'")

    old_active_id = str(idx_doc.get("activeAccountId", "") or "")
    if old_active_id and USER_PROFILE_PATH.exists():
        try:
            live_disk_profile = read_json_lenient(USER_PROFILE_PATH)
            _write_json_plain_atomic(_account_file_path(old_active_id), live_disk_profile)
        except Exception:
            pass

    target_profile = validate_profile(read_json_lenient(target_file))
    bak_name = atomic_write_json(USER_PROFILE_PATH, target_profile)
    idx_doc["activeAccountId"] = target_id
    _write_json_plain_atomic(ACCOUNTS_INDEX_PATH, idx_doc)
    return {
        "ok": True,
        "activeAccountId": target_id,
        "backup": bak_name,
        "profile": target_profile,
    }


def list_backups_and_status() -> dict[str, Any]:
    files_status: list[dict[str, Any]] = []
    tracked: list[tuple[str, Path, str]] = [
        ("studio_overrides.local.json", OVERRIDES_PATH, "本地对局覆写与调试配置"),
        ("bot_mode.local.json", LEGACY_BOT_MODE_PATH, "旧版 Bot 开关覆写（向下兼容）"),
        ("bot_templates.json", TEMPLATES_PATH, "Bot 模板库与战队预设"),
        ("bot_styles.json", STYLES_PATH, "Bot 自定义风格库"),
        ("user_profile.json", USER_PROFILE_PATH, "当前活跃玩家档案（大厅实际读取）"),
        ("Weapon.json", WEAPON_TABLE_PATH, "客户端武器静态目录（只读数据源）"),
        ("catalog_21669.json", LOBBY_CATALOG_PATH, "大厅完整物品/角色/皮肤目录（只读数据源）"),
    ]
    for label, path, desc in tracked:
        exists = path.exists()
        stat = path.stat() if exists else None
        files_status.append({
            "name": label,
            "path": str(path),
            "description": desc,
            "exists": exists,
            "size": stat.st_size if stat else 0,
            "mtime": datetime.fromtimestamp(stat.st_mtime).strftime("%Y-%m-%d %H:%M:%S") if stat else None,
        })

    backups: list[dict[str, Any]] = []
    if BACKUP_DIR.exists():
        for p in BACKUP_DIR.iterdir():
            if not p.is_file() or not p.name.endswith(".bak"):
                continue
            target_key = next((k for k in ALLOWED_TARGETS if p.name.startswith(f"{k}.")), None)
            if not target_key:
                continue
            st = p.stat()
            backups.append({
                "filename": p.name,
                "target": target_key,
                "size": st.st_size,
                "mtime": datetime.fromtimestamp(st.st_mtime).strftime("%Y-%m-%d %H:%M:%S"),
                "ts": st.st_mtime,
            })
    backups.sort(key=lambda b: b["ts"], reverse=True)
    for b in backups:
        b.pop("ts", None)

    return {
        "files": files_status,
        "backups": backups,
    }


def restore_backup(filename: str) -> tuple[str, str | None]:
    if not filename or "/" in filename or "\\" in filename or ".." in filename:
        raise ValueError("Invalid backup filename")
    if not re.match(r"^[A-Za-z0-9_.\-]+\.bak$", filename):
        raise ValueError("Invalid backup filename format")

    target_key = next((k for k in ALLOWED_TARGETS if filename.startswith(f"{k}.")), None)
    if not target_key:
        raise ValueError("Backup does not belong to an allowed studio configuration file")

    bak_path = BACKUP_DIR / filename
    if not bak_path.exists() or not bak_path.is_file():
        raise FileNotFoundError(f"Backup not found: {filename}")

    payload = read_json_lenient(bak_path)
    if target_key == "studio_overrides.local.json":
        validated = validate_overrides(payload)
    elif target_key == "bot_templates.json":
        validated = validate_templates(payload)
    elif target_key == "user_profile.json":
        validated = validate_profile(payload)
    else:
        validated = validate_styles(payload)

    safety_bak = atomic_write_json(ALLOWED_TARGETS[target_key], validated)
    if target_key == "user_profile.json" and ACCOUNTS_INDEX_PATH.exists():
        try:
            idx_doc = ensure_profiles_initialized()
            active_id = str(idx_doc.get("activeAccountId", "") or "")
            if active_id:
                _write_json_plain_atomic(_account_file_path(active_id), validated)
        except Exception:
            pass
    return target_key, safety_bak


class StudioHandler(BaseHTTPRequestHandler):
    server_version = "SSJJLocalStudio/1.0"

    def log_message(self, format: str, *args: Any) -> None:  # noqa: A002
        return

    def _send_json(self, code: int, data: Any) -> None:
        raw = json.dumps(data, ensure_ascii=False).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(raw)))
        self.end_headers()
        self.wfile.write(raw)

    def _read_json_body(self) -> Any:
        length = int(self.headers.get("Content-Length", "0") or "0")
        if length <= 0 or length > 8 * 1024 * 1024:
            raise ValueError("Invalid or too-large request body")
        raw = self.rfile.read(length).decode("utf-8")
        return json.loads(raw)

    def _serve_static(self, rel_path: str) -> None:
        clean = "index.html" if rel_path in ("", "/") else rel_path.lstrip("/")
        if "/" in clean or "\\" in clean or ".." in clean:
            self.send_error(HTTPStatus.NOT_FOUND)
            return
        file_path = STUDIO_UI_DIR / clean
        if not file_path.exists() or not file_path.is_file():
            self.send_error(HTTPStatus.NOT_FOUND)
            return
        ctype, _ = mimetypes.guess_type(str(file_path))
        if clean.endswith(".js"):
            ctype = "application/javascript; charset=utf-8"
        elif clean.endswith(".css"):
            ctype = "text/css; charset=utf-8"
        elif clean.endswith(".html"):
            ctype = "text/html; charset=utf-8"
        data = file_path.read_bytes()
        self.send_response(HTTPStatus.OK)
        self.send_header("Content-Type", ctype or "application/octet-stream")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self) -> None:  # noqa: N802
        parsed_url = urlparse(self.path)
        path = parsed_url.path
        try:
            if path == "/api/catalogs":
                self._send_json(HTTPStatus.OK, build_catalogs())
            elif path == "/api/profile/catalog":
                self._send_json(HTTPStatus.OK, _load_lobby_catalog_cached()["profileCatalog"])
            elif path == "/api/inventory/meta":
                self._send_json(HTTPStatus.OK, get_inventory_meta())
            elif path == "/api/inventory/search":
                qs = parse_qs(parsed_url.query)
                def q1(key: str, default: str = "all") -> str:
                    vals = qs.get(key)
                    return vals[0] if vals else default
                page = int(q1("page", "1") or "1")
                page_size = int(q1("pageSize", "60") or "60")
                all_flag = q1("all", "0").lower() in ("1", "true", "yes")
                res = search_inventory(
                    cat=q1("cat", "all"),
                    sub=q1("sub", "all"),
                    quality=q1("quality", "all"),
                    year=q1("year", "all"),
                    q=q1("q", ""),
                    page=page,
                    page_size=page_size,
                    all_items=all_flag,
                )
                self._send_json(HTTPStatus.OK, res)
            elif path == "/api/profiles":
                with FILE_LOCK:
                    self._send_json(HTTPStatus.OK, list_profiles_summary())
            elif path.startswith("/api/profiles/"):
                aid = path[len("/api/profiles/"):].strip("/")
                if not aid or "/" in aid:
                    self._send_json(HTTPStatus.NOT_FOUND, {"error": "Unknown profile path"})
                else:
                    with FILE_LOCK:
                        self._send_json(HTTPStatus.OK, get_profile_detail(aid))
            elif path == "/api/overrides":
                with FILE_LOCK:
                    self._send_json(HTTPStatus.OK, load_overrides())
            elif path == "/api/templates":
                with FILE_LOCK:
                    doc = read_json_lenient(TEMPLATES_PATH) if TEMPLATES_PATH.exists() else {"schemaVersion": 1, "templates": [], "rosters": []}
                    self._send_json(HTTPStatus.OK, doc)
            elif path == "/api/styles":
                with FILE_LOCK:
                    doc = read_json_lenient(STYLES_PATH) if STYLES_PATH.exists() else {"schemaVersion": 1, "styles": []}
                    self._send_json(HTTPStatus.OK, {
                        "schemaVersion": doc.get("schemaVersion", 1),
                        "styles": doc.get("styles", []),
                        "builtinStyles": BUILTIN_STYLES,
                        "styleParams": STYLE_PARAM_SPECS,
                    })
            elif path == "/api/backups":
                with FILE_LOCK:
                    self._send_json(HTTPStatus.OK, list_backups_and_status())
            else:
                self._serve_static(path)
        except FileNotFoundError as exc:
            self._send_json(HTTPStatus.NOT_FOUND, {"error": str(exc)})
        except ValueError as exc:
            self._send_json(HTTPStatus.BAD_REQUEST, {"error": str(exc)})
        except Exception as exc:
            self._send_json(HTTPStatus.INTERNAL_SERVER_ERROR, {"error": str(exc)})

    def do_PUT(self) -> None:  # noqa: N802
        path = urlparse(self.path).path
        try:
            payload = self._read_json_body()
            with FILE_LOCK:
                if path == "/api/overrides":
                    validated = validate_overrides(payload)
                    bak = atomic_write_json(OVERRIDES_PATH, validated)
                    self._send_json(HTTPStatus.OK, {"ok": True, "backup": bak, "data": validated})
                elif path == "/api/templates":
                    validated = validate_templates(payload)
                    bak = atomic_write_json(TEMPLATES_PATH, validated)
                    self._send_json(HTTPStatus.OK, {"ok": True, "backup": bak, "data": validated})
                elif path == "/api/styles":
                    validated = validate_styles(payload)
                    bak = atomic_write_json(STYLES_PATH, validated)
                    self._send_json(HTTPStatus.OK, {"ok": True, "backup": bak, "data": validated})
                elif path.startswith("/api/profiles/"):
                    aid = path[len("/api/profiles/"):].strip("/")
                    if not aid or "/" in aid:
                        self._send_json(HTTPStatus.NOT_FOUND, {"error": "Unknown profile path"})
                    else:
                        if not isinstance(payload, dict):
                            raise ValueError("Request body must be a JSON object")
                        self._send_json(HTTPStatus.OK, save_profile_account(aid, payload))
                else:
                    self._send_json(HTTPStatus.NOT_FOUND, {"error": "Unknown API endpoint"})
        except FileNotFoundError as exc:
            self._send_json(HTTPStatus.NOT_FOUND, {"error": str(exc)})
        except ValueError as exc:
            self._send_json(HTTPStatus.BAD_REQUEST, {"error": str(exc)})
        except Exception as exc:
            self._send_json(HTTPStatus.INTERNAL_SERVER_ERROR, {"error": str(exc)})

    def do_POST(self) -> None:  # noqa: N802
        path = urlparse(self.path).path
        try:
            if path == "/api/backups/restore":
                payload = self._read_json_body()
                if not isinstance(payload, dict):
                    raise ValueError("Request body must be an object")
                filename = str(payload.get("filename", "")).strip()
                with FILE_LOCK:
                    target_name, safety_bak = restore_backup(filename)
                    self._send_json(HTTPStatus.OK, {
                        "ok": True,
                        "restoredTarget": target_name,
                        "restoredFrom": filename,
                        "safetyBackup": safety_bak,
                    })
            elif path == "/api/profiles":
                payload = self._read_json_body()
                if not isinstance(payload, dict):
                    raise ValueError("Request body must be an object")
                with FILE_LOCK:
                    self._send_json(HTTPStatus.OK, {"ok": True, "account": create_profile_account(payload)})
            elif path == "/api/inventory/resolve":
                payload = self._read_json_body()
                if not isinstance(payload, dict):
                    raise ValueError("Request body must be an object")
                sids = payload.get("storageIds")
                if not isinstance(sids, list):
                    raise ValueError("storageIds must be an array")
                self._send_json(HTTPStatus.OK, resolve_inventory(sids))
            elif path.startswith("/api/profiles/") and path.endswith("/activate"):
                aid = path[len("/api/profiles/"):-len("/activate")].strip("/")
                if not aid or "/" in aid:
                    self._send_json(HTTPStatus.NOT_FOUND, {"error": "Unknown profile activate path"})
                else:
                    with FILE_LOCK:
                        self._send_json(HTTPStatus.OK, activate_profile_account(aid))
            else:
                self._send_json(HTTPStatus.NOT_FOUND, {"error": "Unknown API endpoint"})
        except FileNotFoundError as exc:
            self._send_json(HTTPStatus.NOT_FOUND, {"error": str(exc)})
        except ValueError as exc:
            self._send_json(HTTPStatus.BAD_REQUEST, {"error": str(exc)})
        except Exception as exc:
            self._send_json(HTTPStatus.INTERNAL_SERVER_ERROR, {"error": str(exc)})

    def do_DELETE(self) -> None:  # noqa: N802
        path = urlparse(self.path).path
        try:
            if path.startswith("/api/profiles/"):
                aid = path[len("/api/profiles/"):].strip("/")
                if not aid or "/" in aid:
                    self._send_json(HTTPStatus.NOT_FOUND, {"error": "Unknown profile path"})
                else:
                    with FILE_LOCK:
                        delete_profile_account(aid)
                        self._send_json(HTTPStatus.OK, {"ok": True, "deletedId": aid})
            else:
                self._send_json(HTTPStatus.NOT_FOUND, {"error": "Unknown API endpoint"})
        except FileNotFoundError as exc:
            self._send_json(HTTPStatus.NOT_FOUND, {"error": str(exc)})
        except ValueError as exc:
            self._send_json(HTTPStatus.BAD_REQUEST, {"error": str(exc)})
        except Exception as exc:
            self._send_json(HTTPStatus.INTERNAL_SERVER_ERROR, {"error": str(exc)})


def main() -> int:
    parser = argparse.ArgumentParser(description="SSJJ Local Studio Web Console (Step B)")
    parser.add_argument("--port", type=int, default=18080, help="Loopback HTTP port (default: 18080)")
    parser.add_argument("--no-browser", action="store_true", help="Do not automatically open the browser")
    args = parser.parse_args()

    if not STUDIO_UI_DIR.exists():
        print(f"[Studio] ERROR: UI directory missing: {STUDIO_UI_DIR}")
        return 1

    server = ThreadingHTTPServer(("127.0.0.1", args.port), StudioHandler)
    url = f"http://127.0.0.1:{args.port}/"
    print(f"[Studio] SSJJ Local Web Console running at {url} (loopback only)")
    print(f"[Studio] Repo root: {REPO_ROOT}")
    if not args.no_browser:
        threading.Timer(0.4, lambda: webbrowser.open(url)).start()

    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n[Studio] Shutting down...")
    finally:
        server.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
