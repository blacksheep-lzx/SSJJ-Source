#!/usr/bin/env python3
"""
Idempotent ABC bytecode patcher for SSJJ AIR Lobby SWF (A3 anti-focus-out kick).

Patches the 6 focus-out / room-owner idle kick methods in the local copy of
`_work/lobby_air/Lobby_*.swf` to a single `returnvoid` (`0x47`) opcode while
preserving the newer official SWF asset baseline (never touches `D:\\Game\\SSJJ-4399`).

Target methods (matched by (class_qname, method_local_name) so it works across SWF builds):
  1. lobby.model:FocusProxy :: start
  2. lobby.model:FocusProxy :: onStageFocusOutTimer
  3. lobby.model:FocusProxy :: startRoomOwnerTimer
  4. lobby.model:FocusProxy :: onRoomOwnerTimeOut
  5. lobby.controller:LeaveRoomWhenFocusOutCommand :: execute
  6. globalRoom.controller.room:LeaveGRoomWhenFocusOutCommand :: execute
"""
from __future__ import annotations

import argparse
import hashlib
import json
import lzma
import re
import struct
import sys
import zlib
from pathlib import Path

LOBBY_MD5_RE = re.compile(r"^Lobby_([0-9a-fA-F]{32})\.swf$")
PATCH_MAP_FILENAME = "lobby_patched_map.json"

TARGET_METHODS: tuple[tuple[str, str], ...] = (
    ("lobby.model:FocusProxy", "start"),
    ("lobby.model:FocusProxy", "onStageFocusOutTimer"),
    ("lobby.model:FocusProxy", "startRoomOwnerTimer"),
    ("lobby.model:FocusProxy", "onRoomOwnerTimeOut"),
    ("lobby.controller:LeaveRoomWhenFocusOutCommand", "execute"),
    ("globalRoom.controller.room:LeaveGRoomWhenFocusOutCommand", "execute"),
)

RETURNVOID_CODE = b"\x47"


def _read_u30(buf: bytes, pos: int) -> tuple[int, int]:
    result = 0
    shift = 0
    for _ in range(5):
        b = buf[pos]
        pos += 1
        result |= (b & 0x7F) << shift
        if not (b & 0x80):
            return result, pos
        shift += 7
    raise ValueError(f"Malformed u30 at offset {pos}")


def _encode_u30(val: int) -> bytes:
    if val < 0:
        raise ValueError(f"Negative u30: {val}")
    out = bytearray()
    while True:
        b = val & 0x7F
        val >>= 7
        if val:
            out.append(b | 0x80)
        else:
            out.append(b)
            break
    return bytes(out)


def _skip_s32(buf: bytes, pos: int) -> int:
    _, pos = _read_u30(buf, pos)
    return pos


def _decompress_swf(raw: bytes) -> tuple[bytes, int, bytes]:
    if len(raw) < 12:
        raise ValueError("SWF too short")
    sig = raw[:3]
    ver = raw[3]
    uncomp_len = struct.unpack_from("<I", raw, 4)[0]
    if sig == b"FWS":
        body = raw[8:]
    elif sig == b"CWS":
        body = zlib.decompress(raw[8:])
    elif sig == b"ZWS":
        if len(raw) < 17:
            raise ValueError("ZWS SWF too short")
        lzma_props = raw[12:17]
        lzma_stream = raw[17:]
        alone_header = lzma_props + struct.pack("<Q", uncomp_len - 8)
        body = lzma.decompress(alone_header + lzma_stream, format=lzma.FORMAT_ALONE)
    else:
        raise ValueError(f"Unknown SWF signature: {sig!r}")
    if len(body) + 8 != uncomp_len:
        raise ValueError(f"SWF length mismatch: header={uncomp_len}, actual={len(body) + 8}")
    return sig, ver, body


def _compress_swf(sig: bytes, ver: int, body: bytes) -> bytes:
    uncomp_len = len(body) + 8
    header = sig + bytes([ver]) + struct.pack("<I", uncomp_len)
    if sig == b"FWS":
        return header + body
    if sig == b"CWS":
        return header + zlib.compress(body, 6)
    if sig == b"ZWS":
        alone = lzma.compress(body, format=lzma.FORMAT_ALONE)
        # FORMAT_ALONE header is 5-byte props + 8-byte uncompressed size; SWF ZWS stores
        # <I compressed_len (stream only) + 5-byte props + stream.
        props = alone[:5]
        stream = alone[13:]
        return header + struct.pack("<I", len(stream)) + props + stream
    raise ValueError(f"Unsupported SWF signature: {sig!r}")


def _skip_swf_header_rect(body: bytes) -> int:
    # RECT (NBits:5 + 4*NBits padded to byte) + FrameRate (2) + FrameCount (2)
    nbits = body[0] >> 3
    total_bits = 5 + 4 * nbits
    rect_bytes = (total_bits + 7) // 8
    return rect_bytes + 4


def _iter_swf_tags(body: bytes) -> list[tuple[int, int, int, int, int]]:
    """Return list of (tag_code, tag_start, payload_start, payload_end, is_long)."""
    pos = _skip_swf_header_rect(body)
    tags: list[tuple[int, int, int, int, int]] = []
    n = len(body)
    while pos + 2 <= n:
        tag_start = pos
        rc = struct.unpack_from("<H", body, pos)[0]
        pos += 2
        code = rc >> 6
        length = rc & 0x3F
        is_long = 0
        if length == 0x3F:
            is_long = 1
            length = struct.unpack_from("<I", body, pos)[0]
            pos += 4
        payload_start = pos
        payload_end = pos + length
        if payload_end > n:
            raise ValueError(f"SWF tag {code} overruns EOF ({payload_end} > {n})")
        tags.append((code, tag_start, payload_start, payload_end, is_long))
        pos = payload_end
        if code == 0:
            break
    return tags


def _skip_traits(abc: bytes, pos: int) -> tuple[list[tuple[int, int, int]], int]:
    """Parse traits_info array; return list of (name_idx, kind, method_idx_or_0) and new pos."""
    count, pos = _read_u30(abc, pos)
    traits: list[tuple[int, int, int]] = []
    for _ in range(count):
        name_idx, pos = _read_u30(abc, pos)
        kind_byte = abc[pos]
        pos += 1
        kind = kind_byte & 0x0F
        attrs = kind_byte >> 4
        method_idx = 0
        if kind in (0, 6):  # Slot / Const
            _, pos = _read_u30(abc, pos)  # slot_id
            _, pos = _read_u30(abc, pos)  # type_name
            vindex, pos = _read_u30(abc, pos)
            if vindex != 0:
                pos += 1  # vkind
        elif kind in (1, 2, 3):  # Method / Getter / Setter
            _, pos = _read_u30(abc, pos)  # disp_id
            method_idx, pos = _read_u30(abc, pos)
        elif kind == 4:  # Class
            _, pos = _read_u30(abc, pos)  # slot_id
            _, pos = _read_u30(abc, pos)  # classi
        elif kind == 5:  # Function
            _, pos = _read_u30(abc, pos)  # slot_id
            method_idx, pos = _read_u30(abc, pos)
        else:
            raise ValueError(f"Unknown ABC trait kind {kind} at {pos}")
        if attrs & 0x04:  # ATTR_Metadata
            mc, pos = _read_u30(abc, pos)
            for _ in range(mc):
                _, pos = _read_u30(abc, pos)
        traits.append((name_idx, kind, method_idx))
    return traits, pos


def _parse_abc_targets(abc: bytes) -> tuple[dict[tuple[str, str], int], dict[int, tuple[int, int, bytes, int, int]]]:
    """
    Parse an ABC payload and locate target method indices and method_body code spans.
    Returns:
      matched: {(class_qname, method_local_name): method_index}
      bodies:  {method_index: (code_len_start, code_end, code_bytes, exc_count, trait_count)}
    """
    pos = 4  # minor(2) + major(2)

    # Constant pool: integers
    c, pos = _read_u30(abc, pos)
    for _ in range(max(0, c - 1)):
        pos = _skip_s32(abc, pos)
    # uintegers
    c, pos = _read_u30(abc, pos)
    for _ in range(max(0, c - 1)):
        _, pos = _read_u30(abc, pos)
    # doubles
    c, pos = _read_u30(abc, pos)
    if c > 1:
        pos += (c - 1) * 8
    # strings
    c, pos = _read_u30(abc, pos)
    strings: list[str] = [""]
    for _ in range(max(0, c - 1)):
        slen, pos = _read_u30(abc, pos)
        strings.append(abc[pos : pos + slen].decode("utf-8", errors="replace"))
        pos += slen
    # namespaces
    c, pos = _read_u30(abc, pos)
    namespaces: list[tuple[int, str]] = [(0, "")]
    for _ in range(max(0, c - 1)):
        kind = abc[pos]
        pos += 1
        name_i, pos = _read_u30(abc, pos)
        namespaces.append((kind, strings[name_i]))
    # ns_sets
    c, pos = _read_u30(abc, pos)
    for _ in range(max(0, c - 1)):
        sc, pos = _read_u30(abc, pos)
        for _ in range(sc):
            _, pos = _read_u30(abc, pos)
    # multinames
    c, pos = _read_u30(abc, pos)
    multinames: list[tuple[str, str]] = [("", "")]
    for _ in range(max(0, c - 1)):
        kind = abc[pos]
        pos += 1
        if kind in (0x07, 0x0D):  # QName / QNameA
            ns_i, pos = _read_u30(abc, pos)
            nm_i, pos = _read_u30(abc, pos)
            multinames.append((namespaces[ns_i][1], strings[nm_i]))
        elif kind in (0x0F, 0x10):  # RTQName / RTQNameA
            nm_i, pos = _read_u30(abc, pos)
            multinames.append(("", strings[nm_i]))
        elif kind in (0x11, 0x12):  # RTQNameL / RTQNameLA
            multinames.append(("", ""))
        elif kind in (0x09, 0x0E):  # Multiname / MultinameA
            nm_i, pos = _read_u30(abc, pos)
            _, pos = _read_u30(abc, pos)
            multinames.append(("", strings[nm_i]))
        elif kind in (0x1B, 0x1C):  # MultinameL / MultinameLA
            _, pos = _read_u30(abc, pos)
            multinames.append(("", ""))
        elif kind == 0x1D:  # TypeName (generic)
            _, pos = _read_u30(abc, pos)
            pc, pos = _read_u30(abc, pos)
            for _ in range(pc):
                _, pos = _read_u30(abc, pos)
            multinames.append(("", ""))
        else:
            raise ValueError(f"Unknown multiname kind 0x{kind:02X} at {pos}")

    def mn_qname(idx: int) -> str:
        ns, nm = multinames[idx]
        return f"{ns}:{nm}" if ns else nm

    # methods
    method_count, pos = _read_u30(abc, pos)
    for _ in range(method_count):
        param_count, pos = _read_u30(abc, pos)
        _, pos = _read_u30(abc, pos)  # return_type
        for _ in range(param_count):
            _, pos = _read_u30(abc, pos)
        _, pos = _read_u30(abc, pos)  # name
        flags = abc[pos]
        pos += 1
        if flags & 0x08:  # HAS_OPTIONAL
            oc, pos = _read_u30(abc, pos)
            for _ in range(oc):
                _, pos = _read_u30(abc, pos)
                pos += 1
        if flags & 0x80:  # HAS_PARAM_NAMES
            for _ in range(param_count):
                _, pos = _read_u30(abc, pos)

    # metadata
    meta_count, pos = _read_u30(abc, pos)
    for _ in range(meta_count):
        _, pos = _read_u30(abc, pos)
        ic, pos = _read_u30(abc, pos)
        for _ in range(ic * 2):
            _, pos = _read_u30(abc, pos)

    # instances (match target class + instance method traits)
    target_set = set(TARGET_METHODS)
    matched: dict[tuple[str, str], int] = {}
    class_count, pos = _read_u30(abc, pos)
    for _ in range(class_count):
        name_i, pos = _read_u30(abc, pos)
        _, pos = _read_u30(abc, pos)  # super_name
        flags = abc[pos]
        pos += 1
        if flags & 0x08:  # CONSTANT_ClassProtectedNs
            _, pos = _read_u30(abc, pos)
        ic, pos = _read_u30(abc, pos)
        for _ in range(ic):
            _, pos = _read_u30(abc, pos)
        _, pos = _read_u30(abc, pos)  # iinit
        traits, pos = _skip_traits(abc, pos)
        cls_qname = mn_qname(name_i)
        for t_name_i, t_kind, t_method_i in traits:
            if t_kind == 1:  # Trait_Method
                local_name = multinames[t_name_i][1]
                key = (cls_qname, local_name)
                if key in target_set:
                    matched[key] = t_method_i

    # classes (static traits)
    for _ in range(class_count):
        _, pos = _read_u30(abc, pos)  # cinit
        _, pos = _skip_traits(abc, pos)

    # scripts
    script_count, pos = _read_u30(abc, pos)
    for _ in range(script_count):
        _, pos = _read_u30(abc, pos)  # init
        _, pos = _skip_traits(abc, pos)

    # method bodies
    wanted_mis = set(matched.values())
    bodies: dict[int, tuple[int, int, bytes, int, int]] = {}
    body_count, pos = _read_u30(abc, pos)
    for _ in range(body_count):
        mi, pos = _read_u30(abc, pos)
        _, pos = _read_u30(abc, pos)  # max_stack
        _, pos = _read_u30(abc, pos)  # local_count
        _, pos = _read_u30(abc, pos)  # init_scope_depth
        _, pos = _read_u30(abc, pos)  # max_scope_depth
        code_len_start = pos
        code_len, pos = _read_u30(abc, pos)
        code_bytes = abc[pos : pos + code_len]
        pos += code_len
        code_end = pos
        exc_count, pos = _read_u30(abc, pos)
        for _ in range(exc_count):
            for _ in range(5):
                _, pos = _read_u30(abc, pos)
        traits, pos = _skip_traits(abc, pos)
        if mi in wanted_mis:
            bodies[mi] = (code_len_start, code_end, code_bytes, exc_count, len(traits))

    return matched, bodies


def _file_md5(path: Path) -> str:
    return hashlib.md5(path.read_bytes()).hexdigest()


def _expected_md5_from_name(path: Path) -> str | None:
    m = LOBBY_MD5_RE.match(path.name)
    return m.group(1).lower() if m else None


def _load_patch_map(lobby_air_dir: Path) -> dict[str, str]:
    map_path = lobby_air_dir / PATCH_MAP_FILENAME
    if not map_path.is_file():
        return {}
    try:
        data = json.loads(map_path.read_text(encoding="utf-8"))
        return {str(k): str(v) for k, v in data.items()} if isinstance(data, dict) else {}
    except Exception:
        return {}


def _save_patch_map(lobby_air_dir: Path, mapping: dict[str, str]) -> None:
    map_path = lobby_air_dir / PATCH_MAP_FILENAME
    tmp = map_path.with_suffix(".json.tmp")
    tmp.write_text(json.dumps(mapping, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    tmp.replace(map_path)


def resolve_patched_lobby_swf(orig_swf: Path) -> Path | None:
    """Return the verified MD5-named patched SWF for `orig_swf`, if present."""
    lobby_air_dir = orig_swf.parent
    mapping = _load_patch_map(lobby_air_dir)
    mapped_name = mapping.get(orig_swf.name)
    if not mapped_name:
        return None
    cand = lobby_air_dir / mapped_name
    exp = _expected_md5_from_name(cand)
    if cand.is_file() and exp and _file_md5(cand) == exp:
        return cand
    return None


def patch_lobby_swf(swf_path: Path, check_only: bool = False) -> tuple[bool, str]:
    """
    Ensure an MD5-named patched sibling `Lobby_<new_md5>.swf` exists for `swf_path`
    with all 6 focus-out kick methods patched to `returnvoid` (0x47), and register it
    in `lobby_patched_map.json`. Never mutates the original `Lobby_<orig_md5>.swf`
    so AirLobbyPreloader's filename-MD5 integrity check always succeeds.
    Returns (ok, status_message). When check_only=True, ok=False if unpatched.
    """
    if not swf_path.is_file():
        return False, f"SWF not found: {swf_path}"

    lobby_air_dir = swf_path.parent
    existing_patched = resolve_patched_lobby_swf(swf_path)
    if existing_patched is not None:
        # Verify the mapped file actually has all 6 methods patched
        try:
            _, _, ex_body = _decompress_swf(existing_patched.read_bytes())
            ex_ok = 0
            for _, _, ps, pe, _ in [t for t in _iter_swf_tags(ex_body) if t[0] == 82]:
                pl = ex_body[ps:pe]
                nul = pl.index(0, 4)
                em, eb = _parse_abc_targets(pl[nul + 1 :])
                for _, mi in em.items():
                    if eb[mi][2] == RETURNVOID_CODE:
                        ex_ok += 1
            if ex_ok == len(TARGET_METHODS):
                return True, f"{swf_path.name} -> {existing_patched.name}: already patched (6/6, MD5 verified)"
        except Exception:
            pass

    raw = swf_path.read_bytes()
    actual_md5 = hashlib.md5(raw).hexdigest()
    expected_md5 = _expected_md5_from_name(swf_path)
    sig, ver, body = _decompress_swf(raw)
    tags = _iter_swf_tags(body)

    doabc_tags = [t for t in tags if t[0] == 82]
    if not doabc_tags:
        return False, f"No DoABC (82) tag found in {swf_path.name}"

    found_global: dict[tuple[str, str], tuple[int, int]] = {}
    tag_replacements: list[tuple[int, int, bytes]] = []
    already_patched = 0
    needs_patch = 0

    for code, tag_start, payload_start, payload_end, _ in doabc_tags:
        payload = body[payload_start:payload_end]
        # DoABC payload: flags(4) + null-terminated name + ABC bytes
        nul = payload.index(0, 4)
        abc_prefix = payload[: nul + 1]
        abc = payload[nul + 1 :]
        matched, bodies = _parse_abc_targets(abc)
        if not matched:
            continue

        splices: list[tuple[int, int, bytes]] = []
        for key, mi in matched.items():
            if mi not in bodies:
                return False, f"Missing method_body for {key} (mi={mi})"
            code_len_start, code_end, code_bytes, exc_cnt, trait_cnt = bodies[mi]
            if exc_cnt != 0 or trait_cnt != 0:
                return False, f"Refusing to patch {key}: exc={exc_cnt}, traits={trait_cnt}"
            found_global[key] = (mi, len(code_bytes))
            if code_bytes == RETURNVOID_CODE:
                already_patched += 1
            else:
                needs_patch += 1
                splices.append((code_len_start, code_end, _encode_u30(1) + RETURNVOID_CODE))

        if splices:
            # Apply splices in reverse offset order to preserve indices
            new_abc = bytearray(abc)
            for s, e, rep in sorted(splices, key=lambda x: x[0], reverse=True):
                new_abc[s:e] = rep
            new_payload = abc_prefix + bytes(new_abc)
            # Always emit long tag header for DoABC
            new_tag = struct.pack("<HI", (82 << 6) | 0x3F, len(new_payload)) + new_payload
            tag_replacements.append((tag_start, payload_end, new_tag))

    missing = [k for k in TARGET_METHODS if k not in found_global]
    if missing:
        return False, f"Missing target methods in {swf_path.name}: {missing}"

    if needs_patch == 0:
        if expected_md5 and actual_md5 == expected_md5:
            return True, f"{swf_path.name}: already patched ({already_patched}/6, MD5 verified)"
        # Previously patched in-place under the old filename: materialize under real MD5 name
        if check_only:
            return False, f"{swf_path.name}: patched in-place with mismatched MD5 ({actual_md5} != {expected_md5})"
        out_name = f"Lobby_{actual_md5}.swf"
        out_path = lobby_air_dir / out_name
        tmp_path = out_path.with_suffix(".swf.tmp")
        tmp_path.write_bytes(raw)
        tmp_path.replace(out_path)
        mapping = _load_patch_map(lobby_air_dir)
        mapping[swf_path.name] = out_name
        _save_patch_map(lobby_air_dir, mapping)
        return True, f"{swf_path.name} -> {out_name}: relocated in-place patch to MD5-matching filename (6/6)"

    if check_only:
        return False, f"{swf_path.name}: unpatched ({needs_patch}/6 focus-out kick methods active)"

    new_body = bytearray(body)
    for ts, pe, new_tag in sorted(tag_replacements, key=lambda x: x[0], reverse=True):
        new_body[ts:pe] = new_tag

    patched_raw = _compress_swf(sig, ver, bytes(new_body))
    new_md5 = hashlib.md5(patched_raw).hexdigest()
    out_name = f"Lobby_{new_md5}.swf"
    out_path = lobby_air_dir / out_name

    # Self-verify round-trip before writing disk file
    v_sig, v_ver, v_body = _decompress_swf(patched_raw)
    if v_sig != sig or v_ver != ver:
        return False, "Round-trip header mismatch"
    v_tags = _iter_swf_tags(v_body)
    v_ok = 0
    for _, _, ps, pe, _ in [t for t in v_tags if t[0] == 82]:
        pl = v_body[ps:pe]
        nul = pl.index(0, 4)
        vm, vb = _parse_abc_targets(pl[nul + 1 :])
        for key, mi in vm.items():
            if vb[mi][2] == RETURNVOID_CODE:
                v_ok += 1
    if v_ok != len(TARGET_METHODS):
        return False, f"Round-trip verification failed: {v_ok}/{len(TARGET_METHODS)}"

    tmp_path = out_path.with_suffix(".swf.tmp")
    tmp_path.write_bytes(patched_raw)
    tmp_path.replace(out_path)
    mapping = _load_patch_map(lobby_air_dir)
    mapping[swf_path.name] = out_name
    _save_patch_map(lobby_air_dir, mapping)
    return True, (
        f"{swf_path.name} -> {out_name}: patched {needs_patch}/6 anti-focus-out methods "
        f"({sig.decode()} v{ver}, {len(raw):,} -> {len(patched_raw):,} bytes, MD5={new_md5})"
    )


def main() -> int:
    ap = argparse.ArgumentParser(description="Patch SSJJ AIR Lobby SWF to disable focus-out / room-owner idle kicks (A3).")
    ap.add_argument("swf", nargs="?", help="Path to Lobby_*.swf (defaults to _work/lobby_air/Lobby_*.swf)")
    ap.add_argument("--check", action="store_true", help="Check status without modifying the SWF")
    args = ap.parse_args()

    if args.swf:
        targets = [Path(args.swf)]
    else:
        root = Path(__file__).resolve().parent.parent
        targets = sorted((root / "_work" / "lobby_air").glob("Lobby_*.swf"))
        if not targets:
            print("[patch_lobby_swf] No Lobby_*.swf found under _work/lobby_air", file=sys.stderr)
            return 1

    all_ok = True
    for swf in targets:
        ok, msg = patch_lobby_swf(swf, check_only=args.check)
        print(f"[patch_lobby_swf] {'OK' if ok else 'FAIL'} {msg}")
        all_ok = all_ok and ok
    return 0 if all_ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
