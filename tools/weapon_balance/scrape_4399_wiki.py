#!/usr/bin/env python3
"""Scrape relative weapon comparison stats from the official 4399 SSJJ weapon wiki.

Sources:
  - Primary weapons (主武器): 449082.html (user-specified) + latest wq page (superset)
  - Secondary / Melee / Throwable / Tactical categories on news.4399.com/gonglue/ssjj/wuqi/

Outputs (written beside this script):
  - wiki_4399_weapons.json  (structured JSON with Weapon.json internal Name mapping)
  - wiki_4399_primary.csv   (UTF-8 BOM CSV for primary weapons)
  - wiki_4399_all.csv       (UTF-8 BOM CSV for all categories)
"""

from __future__ import annotations

import csv
import json
import re
import sys
import unicodedata
import urllib.request
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = Path(__file__).resolve().parent
WEAPON_JSON = ROOT / "Game source" / "06_singleplayer" / "tables_json" / "Weapon.json"
SHOP_MAP_JSON = ROOT / "_work" / "lobby_host" / "shop_weapon_map.json"

CATEGORY_SOURCES = [
    ("wq", "主武器", "https://news.4399.com/gonglue/ssjj/wuqi/wq/449082.html", True),
    ("wq", "主武器", "https://news.4399.com/gonglue/ssjj/wuqi/wq/1015639.html", False),
    ("fwq", "副武器", "https://news.4399.com/gonglue/ssjj/wuqi/fwq/1015637.html", False),
    ("jzwq", "近战武器", "https://news.4399.com/gonglue/ssjj/wuqi/jzwq/1015597.html", False),
    ("tzwq", "投掷武器", "https://news.4399.com/gonglue/ssjj/wuqi/tzwq/1015636.html", False),
    ("zswq", "战术武器", "https://news.4399.com/gonglue/ssjj/wuqi/zswq/1015588.html", False),
]

STAT_INDEX_MAP = {
    "0": "power",        # 威力
    "1": "penetration",  # 穿透
    "2": "fire_rate",    # 射速
    "3": "accuracy",     # 精准
    "4": "mobility",     # 携带
    "5": "stability",    # 稳定
    "6": "range",        # 范围
    "7": "ammo",         # 弹药数
}


def norm_key(text: str) -> str:
    if not text:
        return ""
    s = unicodedata.normalize("NFKC", text).lower()
    s = re.sub(r"[\s\-_·•\.()（）【】\[\]—－/+:：'\"`]+", "", s)
    return s


def fetch_data_json(url: str) -> dict:
    req = urllib.request.Request(
        url,
        headers={"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36"},
    )
    raw = urllib.request.urlopen(req, timeout=20).read()
    html = raw.decode("gb18030", errors="replace")
    match = re.search(r"var\s+data_json\s*=\s*(\{.*?\});?\s*\r?\n", html, re.S)
    if not match:
        raise RuntimeError(f"data_json not found in {url}")
    return json.loads(match.group(1))


def load_weapon_index() -> tuple[dict[str, dict], dict[str, list[str]], dict[str, list[str]]]:
    weapon_meta: dict[str, dict] = {}
    by_exact: dict[str, list[str]] = {}
    by_norm: dict[str, list[str]] = {}

    def add_alias(label: str, code_name: str) -> None:
        if not label or not code_name:
            return
        lst = by_exact.setdefault(label, [])
        if code_name not in lst:
            lst.append(code_name)
        nk = norm_key(label)
        if nk:
            nlst = by_norm.setdefault(nk, [])
            if code_name not in nlst:
                nlst.append(code_name)

    with WEAPON_JSON.open("r", encoding="utf-8") as f:
        rows = json.load(f).get("rows", [])

    for row in rows:
        code = str(row.get("Name", "")).strip()
        if not code:
            continue
        weapon_meta[code.lower()] = {
            "name": code,
            "string_name": str(row.get("StringName", "")).strip(),
            "weapon_type": int(row.get("WeaponType", 1)) if str(row.get("WeaponType", "")).lstrip("-").isdigit() else None,
            "attack_interval_ms": int(row["AttackInterval"]) if str(row.get("AttackInterval", "")).isdigit() else None,
            "max_clip": int(row["MaxClip"]) if str(row.get("MaxClip", "")).isdigit() else None,
            "max_carry_clip": int(row["MaxCarryClip"]) if str(row.get("MaxCarryClip", "")).isdigit() else None,
            "fire_bullets": int(row["FireBullets"]) if str(row.get("FireBullets", "")).isdigit() else 1,
        }
        add_alias(code, code)
        sn = str(row.get("StringName", "")).strip()
        if sn:
            add_alias(sn, code)

    if SHOP_MAP_JSON.exists():
        # shop_weapon_map.json may have duplicate keys; parse line-by-line pairs cleanly
        raw_text = SHOP_MAP_JSON.read_text(encoding="utf-8", errors="ignore")
        for m in re.finditer(r'"codeName"\s*:\s*"([^"]+)"\s*,\s*"name"\s*:\s*"([^"]+)"', raw_text):
            code, cn = m.group(1).strip(), m.group(2).strip()
            if code.lower() in weapon_meta:
                add_alias(cn, weapon_meta[code.lower()]["name"])

    return weapon_meta, by_exact, by_norm


def match_weapon_codes(title: str, short_title: str, by_exact: dict[str, list[str]], by_norm: dict[str, list[str]]) -> list[str]:
    candidates: list[str] = []
    for raw in (title, short_title):
        t = (raw or "").strip()
        if not t:
            continue
        candidates.append(t)
        # Strip duplicated prefix such as "SPAS-12-SPAS-12（泵动）" or "冥蛇突袭-冥蛇突袭0阶"
        if "-" in t:
            parts = t.split("-", 1)
            if parts[1].startswith(parts[0]):
                candidates.append(parts[0])
                candidates.append(parts[1])
        # Strip trailing parenthetical mode / stage suffixes
        stripped = re.sub(r"[（(][^）)]*[）)]$", "", t).strip()
        if stripped and stripped != t:
            candidates.append(stripped)
        stripped_stage = re.sub(r"[0-9一二三四五壹贰叁]+阶$", "", stripped).strip()
        if stripped_stage and stripped_stage != stripped:
            candidates.append(stripped_stage)

    for c in candidates:
        if c in by_exact:
            return list(by_exact[c])
    for c in candidates:
        nk = norm_key(c)
        if nk in by_norm:
            return list(by_norm[nk])
    return []


def parse_stat_value(key: str, val):
    if val is None or val == "":
        return None
    if key == "ammo":
        return str(val).strip()
    try:
        num = float(val)
        return round(num, 4)
    except (ValueError, TypeError):
        return None


def main() -> int:
    weapon_meta, by_exact, by_norm = load_weapon_index()

    entries: dict[str, dict] = {}
    in_449082_ids: set[str] = set()
    category_counts: dict[str, int] = {}

    for cat, cat_cn, url, is_449082 in CATEGORY_SOURCES:
        data = fetch_data_json(url)
        if is_449082:
            in_449082_ids = set(data.keys())
        for wiki_id, item in data.items():
            wiki_id = str(wiki_id)
            if wiki_id in entries:
                if is_449082:
                    entries[wiki_id]["in_page_449082"] = True
                continue
            title = str(item.get("wuqi_title") or item.get("shorttitle") or "").strip()
            short_title = str(item.get("shorttitle") or "").strip()
            raw_url = str(item.get("url") or "").strip()
            if raw_url.startswith("http://"):
                raw_url = "https://" + raw_url[len("http://"):]
            elif raw_url.startswith("//"):
                raw_url = "https:" + raw_url

            raw_stats = item.get("data") if isinstance(item.get("data"), dict) else {}
            stats = {
                field: parse_stat_value(field, raw_stats.get(idx))
                for idx, field in STAT_INDEX_MAP.items()
            }

            matched_codes = match_weapon_codes(title, short_title, by_exact, by_norm)
            primary_meta = weapon_meta.get(matched_codes[0].lower()) if matched_codes else None

            entries[wiki_id] = {
                "wiki_id": wiki_id,
                "category": cat,
                "category_cn": cat_cn,
                "in_page_449082": wiki_id in in_449082_ids,
                "title": title,
                "short_title": short_title,
                "url": raw_url,
                "stats": stats,
                "matched_weapon_names": matched_codes,
                "weapon_type": primary_meta["weapon_type"] if primary_meta else None,
                "attack_interval_ms": primary_meta["attack_interval_ms"] if primary_meta else None,
                "max_clip": primary_meta["max_clip"] if primary_meta else None,
                "fire_bullets": primary_meta["fire_bullets"] if primary_meta else None,
            }
            category_counts[cat] = category_counts.get(cat, 0) + 1

    cat_order = {"wq": 0, "fwq": 1, "jzwq": 2, "tzwq": 3, "zswq": 4}
    sorted_entries = sorted(
        entries.values(),
        key=lambda e: (cat_order.get(e["category"], 99), -int(e["wiki_id"]) if e["wiki_id"].isdigit() else 0),
    )

    matched_by_cat: dict[str, dict[str, int]] = {}
    for e in sorted_entries:
        c = e["category"]
        rec = matched_by_cat.setdefault(c, {"total": 0, "matched": 0})
        rec["total"] += 1
        if e["matched_weapon_names"]:
            rec["matched"] += 1

    payload = {
        "schema_version": 1,
        "scraped_at_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "source_urls": [u for _, _, u, _ in CATEGORY_SOURCES],
        "stat_labels": {
            "power": "威力",
            "penetration": "穿透",
            "fire_rate": "射速",
            "accuracy": "精准",
            "mobility": "携带",
            "stability": "稳定",
            "range": "范围",
            "ammo": "弹药数",
        },
        "summary": {
            "total": len(sorted_entries),
            "in_page_449082": sum(1 for e in sorted_entries if e["in_page_449082"]),
            "by_category": matched_by_cat,
        },
        "weapons": sorted_entries,
    }

    OUT_DIR.mkdir(parents=True, exist_ok=True)
    json_path = OUT_DIR / "wiki_4399_weapons.json"
    json_path.write_text(json.dumps(payload, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    csv_fields = [
        "wiki_id",
        "category",
        "category_cn",
        "in_page_449082",
        "title",
        "matched_weapon_names",
        "weapon_type",
        "power",
        "penetration",
        "fire_rate",
        "accuracy",
        "mobility",
        "stability",
        "range",
        "ammo",
        "attack_interval_ms",
        "max_clip",
        "fire_bullets",
        "url",
    ]

    def write_csv(path: Path, items: list[dict]) -> None:
        with path.open("w", encoding="utf-8-sig", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=csv_fields)
            writer.writeheader()
            for e in items:
                s = e["stats"]
                writer.writerow({
                    "wiki_id": e["wiki_id"],
                    "category": e["category"],
                    "category_cn": e["category_cn"],
                    "in_page_449082": e["in_page_449082"],
                    "title": e["title"],
                    "matched_weapon_names": "|".join(e["matched_weapon_names"]),
                    "weapon_type": "" if e["weapon_type"] is None else e["weapon_type"],
                    "power": "" if s["power"] is None else s["power"],
                    "penetration": "" if s["penetration"] is None else s["penetration"],
                    "fire_rate": "" if s["fire_rate"] is None else s["fire_rate"],
                    "accuracy": "" if s["accuracy"] is None else s["accuracy"],
                    "mobility": "" if s["mobility"] is None else s["mobility"],
                    "stability": "" if s["stability"] is None else s["stability"],
                    "range": "" if s["range"] is None else s["range"],
                    "ammo": "" if s["ammo"] is None else s["ammo"],
                    "attack_interval_ms": "" if e["attack_interval_ms"] is None else e["attack_interval_ms"],
                    "max_clip": "" if e["max_clip"] is None else e["max_clip"],
                    "fire_bullets": "" if e["fire_bullets"] is None else e["fire_bullets"],
                    "url": e["url"],
                })

    primary_entries = [e for e in sorted_entries if e["category"] == "wq"]
    write_csv(OUT_DIR / "wiki_4399_primary.csv", primary_entries)
    write_csv(OUT_DIR / "wiki_4399_all.csv", sorted_entries)

    print(json.dumps(payload["summary"], ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
