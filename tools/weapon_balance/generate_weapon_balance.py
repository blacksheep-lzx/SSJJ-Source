#!/usr/bin/env python3
"""Generate SSJJ-Server/Data/weapon_balance.json from:
  1) Calibrated empirical formulas fitted against 4399 official weapon wiki stats
     (tools/weapon_balance/wiki_4399_weapons.json) + local Weapon.json metadata
  2) Direct community & in-game measured anchor overrides (highest priority)

Usage:
  python tools/weapon_balance/generate_weapon_balance.py
"""

from __future__ import annotations

import json
import math
import sys
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
WIKI_JSON = Path(__file__).resolve().parent / "wiki_4399_weapons.json"
WEAPON_JSON = ROOT / "Game source" / "06_singleplayer" / "tables_json" / "Weapon.json"
OUT_JSON = ROOT / "SSJJ-Server" / "Data" / "weapon_balance.json"

COMBAT_WEAPON_TYPES = {0, 1, 2, 5, 6, 10, 12}

# Expected 4399 category for each WeaponType (used to disambiguate multi-form entries)
WT_EXPECTED_CAT = {
    0: "fwq",
    1: "wq",
    2: "jzwq",
    5: "wq",
    6: "wq",
    10: "wq",
    12: "wq",
}


def clamp(v: float, lo: float, hi: float) -> float:
    return max(lo, min(hi, v))


def r2(v: float) -> float:
    return round(v, 2)


def r4(v: float) -> float:
    return round(v, 4)


def load_weapons() -> dict[str, dict]:
    with WEAPON_JSON.open("r", encoding="utf-8") as f:
        rows = json.load(f).get("rows", [])
    out: dict[str, dict] = {}
    for row in rows:
        name = str(row.get("Name", "")).strip()
        if not name:
            continue
        wt = int(row["WeaponType"]) if str(row.get("WeaponType", "")).lstrip("-").isdigit() else 1
        fb = int(row["FireBullets"]) if str(row.get("FireBullets", "")).isdigit() else 1
        out[name.lower()] = {
            "name": name,
            "string_name": str(row.get("StringName", "")).strip(),
            "wt": wt,
            "attack_type": str(row.get("AttackType", "")).strip(),
            "fire_bullets": max(1, fb),
        }
    return out


def compute_from_4399(meta: dict, wiki_entry: dict) -> dict | None:
    wt = meta["wt"]
    if wt not in COMBAT_WEAPON_TYPES:
        return None
    stats = wiki_entry.get("stats") or {}
    pwr = stats.get("power")
    pen = stats.get("penetration")
    if pwr is None:
        return None

    name_l = meta["name"].lower()
    atk_l = meta["attack_type"].lower()
    fb = meta["fire_bullets"]
    title = wiki_entry.get("title", "")

    entry: dict = {}

    if wt == 2:
        # Official melee power bar formula (exact 0.00 error on 6 measured weapons):
        #   pwr = 50 + (2/9) * light + (4/27) * heavy
        if pwr < 80.0:
            heavy = 85.0
        elif pwr < 85.0:
            heavy = 85.0 + (pwr - 80.0) * 10.0
        else:
            heavy = 135.0
        light = clamp((pwr - 50.0 - heavy * 4.0 / 27.0) * 9.0 / 2.0, 33.0, 92.0)
        entry["base_damage"] = r2(light)
        entry["melee_heavy_damage"] = r2(heavy)
        entry["armor_penetration"] = 1.0
        entry["wall_penetration"] = 0.0
        entry["max_wall_thickness_cm"] = 0
        entry["note"] = f"{title} | 4399公式反解 (威力={pwr})"
        return entry

    if wt == 5:
        # Snipers: 4 measured anchors (Scout 85.09->84.75, SVD 92.49->109.75, AWM 93.97->114.25, M107 98.0->180)
        if pwr <= 94.0:
            base = clamp(84.75 + 3.31 * (pwr - 85.09), 55.0, 115.0)
        else:
            t = clamp((pwr - 93.97) / (98.0 - 93.97), 0.0, 1.15)
            base = clamp(114.25 + t * (180.0 - 114.25), 114.25, 185.0)

        is_heavy = (
            pwr >= 96.5
            or "barrett" in name_l
            or "m107" in name_l
            or "m99" in name_l
        )
        is_light = pwr < 89.0 or "scout" in name_l or "vss" in name_l
        if is_heavy:
            armor_pen = 1.00
            wall_pen = 0.88
            max_wall = 300
            falloff = 0.9995
        elif is_light:
            armor_pen = 0.94
            wall_pen = 0.76
            max_wall = 210
            falloff = 0.9990
        else:
            armor_pen = 0.95
            wall_pen = 0.71
            max_wall = 220
            if pen is not None:
                wall_pen = clamp(0.71 + (pen - 80.2) * 0.008, 0.65, 0.86)
                max_wall = int(round(clamp(220 + (pen - 80.2) * 4.0, 200, 290)))
            falloff = 0.9990

        entry["base_damage"] = r2(base)
        entry["armor_penetration"] = r4(armor_pen)
        entry["wall_penetration"] = r4(wall_pen)
        entry["max_wall_thickness_cm"] = max_wall
        entry["range_falloff_per_meter"] = r4(falloff)
        entry["note"] = f"{title} | 4399狙击拟合 (威力={pwr}, 穿透={pen})"
        return entry

    if wt == 6:
        # Primary shotguns: 3 collinear anchors (M3 69.28->24.08, M1887 69.80->25.25, 气锤 70.47->26.67)
        pellet = clamp(-126.5055 + 2.1738 * pwr, 16.0, 31.0)
        if fb >= 2:
            if fb >= 8:
                pellet = clamp(pellet * (6.0 / fb), 12.0, 26.0)
            base = pellet
        else:
            # Single-beam / slug shotguns (FireBullets=1 in Weapon.json)
            base = clamp(pellet * 4.5, 75.0, 145.0)
        entry["base_damage"] = r2(base)
        entry["armor_penetration"] = 0.80
        entry["wall_penetration"] = 0.42
        entry["max_wall_thickness_cm"] = 125
        entry["range_falloff_per_meter"] = 0.968
        entry["note"] = f"{title} | 4399霰弹拟合 (威力={pwr}, 弹丸={fb})"
        return entry

    if wt == 0:
        # Pistols & shotgun pistols
        if fb >= 2 or "shotgun" in atk_l or "ripper" in name_l or "blunderbuss" in name_l:
            # Shotgun pistols (e.g. 撕裂者 pwr=90 -> 26/pellet x 5 = 130)
            pellet = clamp(26.0 + (pwr - 90.0) * 0.35, 18.0, 29.0)
            entry["base_damage"] = r2(pellet if fb >= 2 else pellet * 4.5)
            entry["armor_penetration"] = 0.725
            entry["wall_penetration"] = 0.42
            entry["max_wall_thickness_cm"] = 125
            entry["range_falloff_per_meter"] = 0.968
            entry["note"] = f"{title} | 4399副霰弹拟合 (威力={pwr}, 弹丸={fb})"
            return entry

        # Standard & heavy pistols: 6 anchors (CZ75/USP/92式/沙鹰/巨蟒/M500)
        base = clamp(math.exp((pwr - 25.8356) / 12.3241), 18.0, 86.0)
        is_heavy = pwr >= 72.0 or any(
            k in name_l for k in ("deagle", "colt1873", "boa", "python", "anaconda", "m500", "revolver", "magnum")
        )
        if is_heavy:
            armor_pen = 0.725
            wall_pen = 0.65
            max_wall = 180
            falloff = 0.986
        else:
            armor_pen = 0.75
            wall_pen = 0.54
            max_wall = 150
            falloff = 0.990
        if pen is not None and pen > 1.0:
            wall_pen = clamp(wall_pen + (pen - (68.8 if is_heavy else 60.4)) * 0.006, 0.45, 0.75)

        entry["base_damage"] = r2(base)
        entry["armor_penetration"] = r4(armor_pen)
        entry["wall_penetration"] = r4(wall_pen)
        entry["max_wall_thickness_cm"] = max_wall
        entry["range_falloff_per_meter"] = r4(falloff)
        entry["note"] = f"{title} | 4399手枪拟合 (威力={pwr}, 穿透={pen})"
        return entry

    # Primary automatic bullet guns: WT=1 (Rifle), WT=10 (MG), WT=12 (SMG)
    # 10 measured anchors: base = exp((pwr - 29.7239) / 11.3907), max error < 1.6%
    base = math.exp((pwr - 29.7239) / 11.3907)
    is_smg = wt == 12 or "submachine" in atk_l

    if is_smg:
        base = clamp(base, 19.0, 34.0)
        armor_pen = 0.62 if pen is None else clamp(0.62 + (pen - 59.4) * 0.004, 0.58, 0.72)
        wall_pen = 0.70 if pen is None else clamp(0.70 + (pen - 59.4) * 0.005, 0.62, 0.76)
        max_wall = 175
        falloff = 0.987
        cls_label = "冲锋枪"
    elif wt == 10:
        base = clamp(base, 24.0, 42.0)
        armor_pen = 0.70 if pen is None else clamp(0.70 + (pen - 67.0) * 0.005, 0.65, 0.80)
        wall_pen = 0.60 if pen is None else clamp(0.60 + (pen - 67.0) * 0.006, 0.55, 0.74)
        max_wall = 200
        falloff = 0.995
        cls_label = "机枪"
    else:
        base = clamp(base, 25.0, 44.0)
        if fb > 1:
            base = clamp(base / fb, 8.0, 28.0)
        if pen is not None and pen > 1.0:
            armor_pen = clamp(0.80 + (pen - 68.6) * 0.015, 0.75, 0.85)
        else:
            armor_pen = 0.80
        is_m4_family = any(k in name_l for k in ("m4a1", "m4_", "scar", "aug", "famas", "qbz95", "ar15"))
        is_ak_family = any(k in name_l for k in ("ak47", "ak_", "akm", "an94"))
        if is_m4_family and not is_ak_family:
            wall_pen = 0.76 if "m4" in name_l else 0.70
            max_wall = 220 if "m4" in name_l else 210
        else:
            wall_pen = 0.62
            max_wall = 200
        if pen is not None and pen > 69.2:
            wall_pen = clamp(wall_pen + (pen - 69.2) * 0.008, wall_pen, 0.82)
        falloff = 0.9937 if "ar15" in name_l else 0.9980
        cls_label = "步枪"

    entry["base_damage"] = r2(base)
    if wt == 1 and ("glory" in name_l or "hero" in name_l or "legend" in name_l):
        entry["melee_heavy_damage"] = 134.0
    elif wt == 1:
        entry["melee_heavy_damage"] = 68.0
    entry["armor_penetration"] = r4(armor_pen)
    entry["wall_penetration"] = r4(wall_pen)
    entry["max_wall_thickness_cm"] = max_wall
    entry["range_falloff_per_meter"] = r4(falloff)
    entry["note"] = f"{title} | 4399{cls_label}拟合 (威力={pwr}, 穿透={pen})"
    return entry


# Direct empirical anchor overrides (Batch 1 + Batch 2 + In-Game Box/Range/Melee Tests)
MEASURED_ANCHORS: dict[str, dict] = {
    # --- Rifles ---
    "ak47": {
        "base_damage": 34.75, "armor_penetration": 0.80, "wall_penetration": 0.62,
        "max_wall_thickness_cm": 200, "range_falloff_per_meter": 0.9980,
        "note": "AK47 [实测锚点] 139-34-43-26, 护甲修正20%, 同木箱穿墙51.4%(35->18), 距修15m/-1",
    },
    "ak47_a": {
        "base_damage": 35.75, "melee_heavy_damage": 68.0, "armor_penetration": 0.80,
        "wall_penetration": 0.62, "max_wall_thickness_cm": 200, "range_falloff_per_meter": 0.9980,
        "note": "AK47-A [实测锚点] 143-35-44-26, 刺刀68, 护甲修正20%, 距修15m/-1",
    },
    "ak47_yh": {
        "base_damage": 35.75, "melee_heavy_damage": 68.0, "armor_penetration": 0.80,
        "wall_penetration": 0.64, "max_wall_thickness_cm": 200, "range_falloff_per_meter": 0.9980,
        "note": "AK47炎煌 [实测锚点] 143-35-44-26, 刺刀68, 护甲修正20%, 距修15m/-1",
    },
    "ak47_glory": {
        "base_damage": 35.75, "melee_heavy_damage": 134.0, "armor_penetration": 0.80,
        "wall_penetration": 0.66, "max_wall_thickness_cm": 205, "range_falloff_per_meter": 0.9980,
        "note": "AK47荣耀 [实测锚点] 143-35-44-26, 荣耀刺刀134, 护甲修正20%, 距修15m/-1",
    },
    "m4a1": {
        "base_damage": 32.75, "armor_penetration": 0.80, "wall_penetration": 0.76,
        "max_wall_thickness_cm": 220, "range_falloff_per_meter": 0.9982,
        "note": "M4A1 [实测锚点] 131-32-41-24/有甲106-26-33-24, 护甲修正20%, 同木箱穿墙64.1%(32->20.5), 距修17m/-1(有甲头38m)",
    },
    "m4a1_a": {
        "base_damage": 32.75, "armor_penetration": 0.80, "wall_penetration": 0.76,
        "max_wall_thickness_cm": 220, "range_falloff_per_meter": 0.9982,
        "note": "M4A1-A [实测锚点] 与M4A1竞技伤害/护甲/距修完全一致",
    },
    "m4a1_glory": {
        "base_damage": 33.0, "armor_penetration": 0.80, "wall_penetration": 0.78,
        "max_wall_thickness_cm": 225, "range_falloff_per_meter": 0.9982,
        "note": "M4A1荣耀 [实测锚点] 穿墙高于原版(削弱45%->保留55%厚箱)",
    },
    "ar15": {
        "base_damage": 27.75, "armor_penetration": 0.75, "wall_penetration": 0.66,
        "max_wall_thickness_cm": 200, "range_falloff_per_meter": 0.9937,
        "note": "AR15 [实测锚点] 111-27-34-20, 护甲修正25%(由DPS与10m发数反推), 距修6m/-1(无甲头20m)",
    },
    "an94": {
        "base_damage": 35.75, "armor_penetration": 0.78, "wall_penetration": 0.62,
        "max_wall_thickness_cm": 200, "range_falloff_per_meter": 0.9980,
        "note": "AN94 [实测锚点] 无甲143-35-44-26/有甲110-27-26, 护甲修正~22%",
    },
    "qbz95_ht": {
        "base_damage": 31.0, "armor_penetration": 0.78, "wall_penetration": 0.70,
        "max_wall_thickness_cm": 210, "range_falloff_per_meter": 0.9980,
        "note": "95式烈焰 [实测锚点] 胸31 脚23, 有甲背24(护甲修正~22%)",
    },
    # --- Snipers ---
    "scout": {
        "base_damage": 84.75, "armor_penetration": 0.94, "wall_penetration": 0.76,
        "max_wall_thickness_cm": 210, "range_falloff_per_meter": 0.9990,
        "note": "Scout [实测锚点] 无甲339-84-106-63/有甲311-79-99-63, 穿墙保留66.7%(84->56)",
    },
    "svd": {
        "base_damage": 109.75, "armor_penetration": 0.95, "wall_penetration": 0.71,
        "max_wall_thickness_cm": 220, "range_falloff_per_meter": 0.9990,
        "note": "SVD [实测锚点] 439-109-137-82",
    },
    "awp": {
        "base_damage": 114.25, "armor_penetration": 0.95, "wall_penetration": 0.71,
        "max_wall_thickness_cm": 220, "range_falloff_per_meter": 0.9990,
        "note": "AWM [实测锚点] 457-114-143-85/有甲440-109-137-85, 护甲修正5%, 同木箱穿墙59.5%(114->68/86->51), 距修10m/-1(90m秒胸)",
    },
    "msr": {
        "base_damage": 114.0, "armor_penetration": 0.95, "wall_penetration": 0.71,
        "max_wall_thickness_cm": 220, "range_falloff_per_meter": 0.9990,
        "note": "雷明顿MSR [实测锚点] 456-114-143-85/有甲440-109-137-85, 护甲修正5%, 90m秒胸",
    },
    "barrett_m107": {
        "base_damage": 180.0, "armor_penetration": 1.00, "wall_penetration": 0.88,
        "max_wall_thickness_cm": 300, "range_falloff_per_meter": 0.9995, "leg_multiplier": 0.70,
        "note": "巴雷特M107 [实测锚点] 无甲=有甲720-180-225-125, 护甲修正0%, 穿墙75%/厚墙23%, 200m+秒胸",
    },
    "m99_barrett": {
        "base_damage": 180.0, "armor_penetration": 1.00, "wall_penetration": 0.88,
        "max_wall_thickness_cm": 300, "range_falloff_per_meter": 0.9995, "leg_multiplier": 0.70,
        "note": "巴雷特M99 [实测锚点] 同巴雷特系基准(威力98.0 穿透95.0)",
    },
    # --- MGs ---
    "rpk": {
        "base_damage": 31.5, "armor_penetration": 0.70, "wall_penetration": 0.60,
        "max_wall_thickness_cm": 200, "range_falloff_per_meter": 0.9952,
        "note": "RPK [实测锚点] 126-31-39-23/有甲88-22-27-23, 护甲修正30%, 距修7m/-1",
    },
    "mk_roadmaster": {
        "base_damage": 31.5, "armor_penetration": 0.70, "wall_penetration": 0.60,
        "max_wall_thickness_cm": 200, "range_falloff_per_meter": 0.9952,
        "note": "MK路霸 [实测锚点] 126-31-39-23/有甲88-22-27-23, 护甲修正30%, 距修7m/-1",
    },
    "m249": {
        "base_damage": 30.75, "armor_penetration": 0.70, "wall_penetration": 0.59,
        "max_wall_thickness_cm": 200, "range_falloff_per_meter": 0.9950,
        "note": "M249 [实测锚点] 123-30-37-23/有甲86-21-26-23, 护甲修正30%, 距修7m/-1",
    },
    # --- SMGs ---
    "mp5": {
        "base_damage": 22.5, "armor_penetration": 0.616, "wall_penetration": 0.70,
        "max_wall_thickness_cm": 175, "range_falloff_per_meter": 0.9870,
        "note": "MP5 [实测锚点] 91-22-28-17/有甲56-14-17-17, 护甲修正38.4%, 同木箱穿墙56.8%(厚箱44%), 实测距修0.987/m",
    },
    "mp5_wr": {
        "base_damage": 26.75, "armor_penetration": 0.616, "wall_penetration": 0.70,
        "max_wall_thickness_cm": 175, "range_falloff_per_meter": 0.9870,
        "note": "MP5风行者 [实测锚点] 107-26-33-20/有甲66-16-20-20, 护甲修正38.4%, 穿墙同MP5",
    },
    # --- Shotguns ---
    "m3": {
        "base_damage": 24.08, "armor_penetration": 0.80, "wall_penetration": 0.42,
        "max_wall_thickness_cm": 125, "range_falloff_per_meter": 0.9680,
        "note": "M3 [实测锚点] 6弹丸x24(578-144-180-108/有甲462-114-144-108), 护甲修正20%",
    },
    "m1887": {
        "base_damage": 25.25, "armor_penetration": 0.80, "wall_penetration": 0.42,
        "max_wall_thickness_cm": 125, "range_falloff_per_meter": 0.9680,
        "note": "M1887 [实测锚点] 6弹丸x25(606-150-186-114/有甲486-120-150-114), 护甲修正20%",
    },
    "jackhammer": {
        "base_damage": 26.67, "armor_penetration": 0.80, "wall_penetration": 0.42,
        "max_wall_thickness_cm": 125, "range_falloff_per_meter": 0.9680,
        "note": "普通气锤 [实测锚点] 6弹丸x26.67(单弹丸脚20), 同木箱穿墙31.2%(160->50/120->31), 实测单弹丸距修0.968/m",
    },
    "jackhammer_g": {
        "base_damage": 26.67, "armor_penetration": 0.80, "wall_penetration": 0.42,
        "max_wall_thickness_cm": 125, "range_falloff_per_meter": 0.9680,
        "note": "黄金气锤 [实测衍生] 7弹丸x26.67(威力70.47同普通气锤)",
    },
    # --- Pistols ---
    "deagle": {
        "base_damage": 51.5, "armor_penetration": 0.725, "wall_penetration": 0.65,
        "max_wall_thickness_cm": 180, "range_falloff_per_meter": 0.9860, "leg_multiplier": 0.70,
        "note": "沙漠之鹰 [实测锚点] 206-51-65-36/有甲148-37-47-36, 护甲修正27.5%, 距修2m/-1(实测0.986/m, 24m有甲秒头)",
    },
    "deagle_glory": {
        "base_damage": 51.5, "armor_penetration": 0.725, "wall_penetration": 0.67,
        "max_wall_thickness_cm": 185, "range_falloff_per_meter": 0.9860, "leg_multiplier": 0.70,
        "note": "荣耀沙鹰 [实测锚点] 中距39/有甲28(护甲修正28.2%), 远距22",
    },
    "usp45": {
        "base_damage": 29.5, "armor_penetration": 0.75, "wall_penetration": 0.54,
        "max_wall_thickness_cm": 150, "range_falloff_per_meter": 0.9900,
        "note": "USP [实测锚点] 贴脸无甲胸29~30, 同木箱穿墙42.4%(29.5->12.5)",
    },
    "92fs_gp": {
        "base_damage": 29.4, "armor_penetration": 0.76, "wall_penetration": 0.54,
        "max_wall_thickness_cm": 150, "range_falloff_per_meter": 0.9920,
        "note": "92式 [实测锚点] 中距胸26/有甲20(护甲修正23.1%), 还原0m约29.4",
    },
    "cz75": {
        "base_damage": 25.5, "armor_penetration": 0.75, "wall_penetration": 0.54,
        "max_wall_thickness_cm": 150, "range_falloff_per_meter": 0.9880,
        "note": "CZ75迅猛龙 [实测锚点] 中距头81胸20/有甲15(护甲修正25%), 还原0m约25.5",
    },
    "colt_boa": {
        "base_damage": 72.9, "armor_penetration": 0.70, "wall_penetration": 0.65,
        "max_wall_thickness_cm": 180, "range_falloff_per_meter": 0.9860,
        "note": "柯尔特巨蟒 [实测锚点] 中距手56/有甲胸39(护甲修正30%), 远距32, 还原0m约72.9",
    },
    "m500": {
        "base_damage": 75.8, "armor_penetration": 0.78, "wall_penetration": 0.67,
        "max_wall_thickness_cm": 185, "range_falloff_per_meter": 0.9880,
        "note": "M500 [实测锚点] 中距手61/有甲胸48(护甲修正21.3%), 远距40, 还原0m约75.8",
    },
    "ripper": {
        "base_damage": 26.0, "armor_penetration": 0.725, "wall_penetration": 0.42,
        "max_wall_thickness_cm": 125, "range_falloff_per_meter": 0.9680,
        "note": "撕裂者 [实测锚点] 5弹丸x26(530-130-165-95/有甲385-95-110-95), 护甲修正27.5%",
    },
    # --- Melee ---
    "dagger": {
        "base_damage": 33.0, "melee_heavy_damage": 75.0, "armor_penetration": 1.00,
        "wall_penetration": 0.0, "max_wall_thickness_cm": 0,
        "note": "匕首 [实测锚点] 轻132-33-41-24/重300-75-93-56, 实测有甲=无甲(护甲修正0%)",
    },
    "axe": {
        "base_damage": 48.0, "melee_heavy_damage": 85.0, "armor_penetration": 1.00,
        "wall_penetration": 0.0, "max_wall_thickness_cm": 0,
        "note": "军用手斧 [实测锚点] 轻192-48-60-36/重340-85-106-63, 护甲修正0%",
    },
    "gloves": {
        "base_damage": 52.0, "melee_heavy_damage": 85.0, "armor_penetration": 1.00,
        "wall_penetration": 0.0, "max_wall_thickness_cm": 0,
        "note": "拳套 [实测锚点] 轻208-52-65-39/重340-85-106-63, 护甲修正0%",
    },
    "nbr_knife": {
        "base_damage": 72.0, "melee_heavy_damage": 135.0, "armor_penetration": 1.00,
        "wall_penetration": 0.0, "max_wall_thickness_cm": 0,
        "note": "尼泊尔军刀 [实测锚点] 轻288-72-90-54/重540-135-168-101, 护甲修正0%",
    },
    "shovel": {
        "base_damage": 72.0, "melee_heavy_damage": 135.0, "armor_penetration": 1.00,
        "wall_penetration": 0.0, "max_wall_thickness_cm": 0,
        "note": "特种军铲 [实测锚点] 轻胸72背90/重同白银尼泊尔135, 护甲修正0%",
    },
    "axe_g": {
        "base_damage": 75.0, "melee_heavy_damage": 135.0, "armor_penetration": 1.00,
        "wall_penetration": 0.0, "max_wall_thickness_cm": 0,
        "note": "黄金手斧 [实测锚点] 轻300-75-94-56/重540-135-168-101, 护甲修正0%",
    },
}


def main() -> int:
    weapons = load_weapons()
    with WIKI_JSON.open("r", encoding="utf-8") as f:
        wiki = json.load(f)

    # Pick best 4399 wiki record per Weapon.json Name
    candidates_by_code: dict[str, list[dict]] = {}
    for item in wiki.get("weapons", []):
        for code in item.get("matched_weapon_names", []):
            key = code.lower()
            if key in weapons:
                candidates_by_code.setdefault(key, []).append(item)

    def score_candidate(meta: dict, item: dict) -> tuple:
        expected_cat = WT_EXPECTED_CAT.get(meta["wt"])
        cat_match = 1 if item.get("category") == expected_cat else 0
        sn = meta["string_name"].lower()
        title = str(item.get("title", "")).lower()
        exact_title = 1 if (sn and title == sn) else 0
        no_subform = 0 if ("-" in title and title.count("-") >= 2 or "形态" in title) else 1
        has_power = 1 if (item.get("stats") or {}).get("power") is not None else 0
        wid = int(item["wiki_id"]) if str(item.get("wiki_id", "")).isdigit() else 0
        return (cat_match, has_power, exact_title, no_subform, wid)

    by_weapon: dict[str, dict] = {}
    formula_count = 0
    for code_l, items in sorted(candidates_by_code.items()):
        meta = weapons[code_l]
        best = max(items, key=lambda it: score_candidate(meta, it))
        computed = compute_from_4399(meta, best)
        if computed is not None:
            by_weapon[meta["name"]] = computed
            formula_count += 1

    # Propagate exact measured anchors (and their _ult/_t/_ct twins if present)
    anchor_applied = 0
    for anchor_code, anchor_data in MEASURED_ANCHORS.items():
        if anchor_code in weapons:
            by_weapon[weapons[anchor_code]["name"]] = dict(anchor_data)
            anchor_applied += 1
        for suffix in ("_ult", "_t", "_ct"):
            twin = anchor_code + suffix
            if twin in weapons and weapons[twin]["name"] not in by_weapon:
                twin_copy = dict(anchor_data)
                twin_copy["note"] = anchor_data["note"] + f" (同源衍生 {twin})"
                by_weapon[weapons[twin]["name"]] = twin_copy

    # Also apply measured gold/silver Nepal if present under any name in Weapon.json
    for code_l, meta in weapons.items():
        if meta["wt"] == 2 and meta["name"] not in by_weapon:
            sn = meta["string_name"]
            if "黄金尼泊尔" in sn:
                by_weapon[meta["name"]] = {
                    "base_damage": 80.0, "melee_heavy_damage": 135.0, "armor_penetration": 1.00,
                    "wall_penetration": 0.0, "max_wall_thickness_cm": 0,
                    "note": f"{sn} [实测锚点] 轻320-80-100-60/重540-135-168-101, 护甲修正0%",
                }
            elif "白银尼泊尔" in sn:
                by_weapon[meta["name"]] = {
                    "base_damage": 72.0, "melee_heavy_damage": 135.0, "armor_penetration": 1.00,
                    "wall_penetration": 0.0, "max_wall_thickness_cm": 0,
                    "note": f"{sn} [实测锚点] 轻288-72-90-54/重540-135-168-101, 护甲修正0%",
                }

    # Sort by_weapon alphabetically for clean diffs
    by_weapon = dict(sorted(by_weapon.items(), key=lambda kv: kv[0].lower()))

    output = {
        "schema_version": 1,
        "generated_at_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "description": (
            "SSJJ-Server 外置武器数值覆盖表（由 tools/weapon_balance/generate_weapon_balance.py "
            "基于社区实测 + 实机标尺 + 4399官方武器百科拟合生成）。"
            "优先级从低到高：代码默认 < by_weapon_type < by_pattern(按顺序) < by_weapon；"
            "同目录可放 weapon_balance.local.json（已 gitignore）或设环境变量 SSJJ_WEAPON_BALANCE 叠加覆盖，修改后重启服务端生效。"
        ),
        "combat_defaults": {
            "armor_cost_ratio": 0.5,
            "range_falloff_start_m": 4.0,
            "range_falloff_min_scale": 0.35,
            "gun_part_multipliers": {
                "head": 4.0,
                "chest": 1.0,
                "stomach": 1.25,
                "arm": 1.0,
                "leg": 0.75,
            },
            "melee_part_multipliers": {
                "head": 4.0,
                "chest": 1.0,
                "stomach": 1.25,
                "arm": 1.0,
                "leg": 0.75,
                "backstab": 1.25,
            },
        },
        "by_weapon_type": {
            "0": {
                "base_damage": 29.5,
                "armor_penetration": 0.75,
                "wall_penetration": 0.54,
                "max_wall_thickness_cm": 150,
                "range_falloff_per_meter": 0.990,
                "note": "WeaponType=0 轻/标准手枪兜底（USP/92式等）",
            },
            "1": {
                "base_damage": 32.5,
                "melee_heavy_damage": 68.0,
                "armor_penetration": 0.80,
                "wall_penetration": 0.70,
                "max_wall_thickness_cm": 210,
                "range_falloff_per_meter": 0.9980,
                "note": "WeaponType=1 步枪兜底（M4A1/95式/AUG/SCAR等）",
            },
            "2": {
                "base_damage": 48.0,
                "melee_heavy_damage": 85.0,
                "armor_penetration": 1.00,
                "wall_penetration": 0.0,
                "max_wall_thickness_cm": 0,
                "note": "WeaponType=2 轻/中近战兜底（手斧/拳套/板砖等，护甲修正0%）",
            },
            "5": {
                "base_damage": 114.25,
                "armor_penetration": 0.95,
                "wall_penetration": 0.71,
                "max_wall_thickness_cm": 220,
                "range_falloff_per_meter": 0.9990,
                "note": "WeaponType=5 狙击步枪兜底（AWM/MSR等）",
            },
            "6": {
                "base_damage": 25.0,
                "armor_penetration": 0.80,
                "wall_penetration": 0.42,
                "max_wall_thickness_cm": 125,
                "range_falloff_per_meter": 0.9680,
                "note": "WeaponType=6 主武器霰弹枪兜底（单弹丸伤害，乘以 FireBullets）",
            },
            "10": {
                "base_damage": 31.5,
                "armor_penetration": 0.70,
                "wall_penetration": 0.60,
                "max_wall_thickness_cm": 200,
                "range_falloff_per_meter": 0.9952,
                "note": "WeaponType=10 机枪兜底（RPK/M249/MK路霸等）",
            },
            "12": {
                "base_damage": 22.5,
                "armor_penetration": 0.616,
                "wall_penetration": 0.70,
                "max_wall_thickness_cm": 175,
                "range_falloff_per_meter": 0.9870,
                "note": "WeaponType=12 冲锋枪兜底（MP5/P90等）",
            },
        },
        "by_pattern": [
            {
                "pattern": "",
                "attack_type_contains": "Submachine",
                "weapon_types": [1],
                "base_damage": 22.5,
                "armor_penetration": 0.616,
                "wall_penetration": 0.70,
                "max_wall_thickness_cm": 175,
                "range_falloff_per_meter": 0.9870,
                "note": "归类在 WeaponType=1 下的冲锋枪系",
            },
            {
                "pattern": "",
                "attack_type_contains": "ShotGunPistol",
                "weapon_types": [0],
                "base_damage": 26.0,
                "armor_penetration": 0.725,
                "wall_penetration": 0.42,
                "max_wall_thickness_cm": 125,
                "range_falloff_per_meter": 0.9680,
                "note": "副武器霰弹手枪系（撕裂者/地狱犬等）",
            },
            {
                "pattern": "(glock|93r|cz75)",
                "match": "regex",
                "weapon_types": [0],
                "base_damage": 25.5,
                "armor_penetration": 0.75,
                "wall_penetration": 0.54,
                "max_wall_thickness_cm": 150,
                "range_falloff_per_meter": 0.9880,
                "note": "轻型/连发手枪系",
            },
            {
                "pattern": "(deagle|colt1873|anaconda|python|boa|m500|revolver|raging|magnum)",
                "match": "regex",
                "weapon_types": [0],
                "base_damage": 51.5,
                "armor_penetration": 0.725,
                "wall_penetration": 0.65,
                "max_wall_thickness_cm": 180,
                "range_falloff_per_meter": 0.9860,
                "leg_multiplier": 0.70,
                "note": "重型手枪系（沙鹰/左轮/巨蟒/M500皮肤变体兜底）",
            },
            {
                "pattern": "m4a1",
                "match": "contains",
                "weapon_types": [1],
                "base_damage": 32.75,
                "armor_penetration": 0.80,
                "wall_penetration": 0.76,
                "max_wall_thickness_cm": 220,
                "range_falloff_per_meter": 0.9982,
                "note": "M4A1 皮肤衍生兜底（高穿墙）",
            },
            {
                "pattern": "ar15",
                "match": "contains",
                "weapon_types": [1],
                "base_damage": 27.75,
                "armor_penetration": 0.75,
                "wall_penetration": 0.66,
                "max_wall_thickness_cm": 200,
                "range_falloff_per_meter": 0.9937,
                "note": "AR15 皮肤衍生兜底",
            },
            {
                "pattern": "(ak47|ak_|akm|an94)",
                "match": "regex",
                "weapon_types": [1],
                "base_damage": 35.5,
                "melee_heavy_damage": 68.0,
                "armor_penetration": 0.80,
                "wall_penetration": 0.62,
                "max_wall_thickness_cm": 200,
                "range_falloff_per_meter": 0.9980,
                "note": "AK / AN94 皮肤衍生兜底",
            },
            {
                "pattern": "(glory|hero|legend)",
                "match": "regex",
                "weapon_types": [1],
                "melee_heavy_damage": 134.0,
                "note": "荣耀/英雄级步枪刺刀强化",
            },
            {
                "pattern": "(scout|vss)",
                "match": "regex",
                "weapon_types": [5],
                "base_damage": 84.75,
                "armor_penetration": 0.94,
                "wall_penetration": 0.76,
                "max_wall_thickness_cm": 210,
                "range_falloff_per_meter": 0.9990,
                "note": "鸟狙/轻狙变体兜底",
            },
            {
                "pattern": "(barrett|m107|m99)",
                "match": "regex",
                "weapon_types": [5],
                "base_damage": 180.0,
                "armor_penetration": 1.00,
                "wall_penetration": 0.88,
                "max_wall_thickness_cm": 300,
                "range_falloff_per_meter": 0.9995,
                "leg_multiplier": 0.70,
                "note": "巴雷特/M107/M99 重狙变体兜底",
            },
            {
                "pattern": "(nbr_knife|kukri|shovel|katana|sword|hammer|scythe|jms)",
                "match": "regex",
                "weapon_types": [2],
                "base_damage": 72.0,
                "melee_heavy_damage": 135.0,
                "armor_penetration": 1.00,
                "note": "重型近战皮肤变体兜底（尼泊尔/军铲/刀剑锤等）",
            },
            {
                "pattern": "dagger",
                "match": "contains",
                "weapon_types": [2],
                "base_damage": 33.0,
                "melee_heavy_damage": 75.0,
                "armor_penetration": 1.00,
                "note": "匕首类近战兜底",
            },
        ],
        "by_weapon": by_weapon,
    }

    OUT_JSON.write_text(json.dumps(output, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(
        f"Generated {OUT_JSON} | formula_matched={formula_count}, "
        f"measured_anchors={anchor_applied}, total_by_weapon={len(by_weapon)}"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
