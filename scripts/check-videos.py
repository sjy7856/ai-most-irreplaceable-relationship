# -*- coding: utf-8 -*-
"""素材 QA：检查 videos 目录下所有 PNG 是否带透明通道且确实包含透明像素，输出各目录素材数量，
并校验唯一数据源 gaze_map.json 的结构完整性（576 格表 / 64 项规范 XY / 方向键合法）与注视素材命名规范。"""
import json
import os
import re
import sys
from PIL import Image
_ROOT = os.environ.get("KX_ROOT") or os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))

GAZE_KEY_RE = re.compile(r"^gaze_a(\d\d)([bcdefgh])?_(.+)\.png$")
TAIL_OFFSET128 = {"": 0.0, "e": 2.8125, "c": 5.625, "f": 8.4375, "b": 11.25, "g": 14.0625, "d": 16.875, "h": 19.6875}


def expected_gaze_filename(key, canonical):
    """与 GazeMap.FileNameForKey 一致：gaze_{键}_{规范XY}.png（历史 e/f/g/h 细键按最近 64 档取 XY）。"""
    if len(key) == 4 and key[3] in "efgh":
        idx = int(key[1:3])
        ang = ((idx - 1) * 22.5 + TAIL_OFFSET128[key[3]]) % 360.0
        n64 = int(round(ang / 5.625)) % 64
        off = {1: 1, 2: 2, 3: 3}.get(n64 % 4, 0)
        xy = canonical[(n64 // 4) * 4 + off]
        return "gaze_%s_%s.png" % (key, xy)
    idx = int(key[1:3])
    off = {"c": 1, "b": 2, "d": 3}.get(key[3] if len(key) == 4 else "", 0)
    return "gaze_%s_%s.png" % (key, canonical[(idx - 1) * 4 + off])


def check_gaze_file_names(root, canonical):
    """注视目录只允许规范文件名（防止旧命名/旧图残留混入）；并输出 576 格方向键在两目录的精确覆盖。"""
    issues = []
    info = []
    canonical_set = set()
    for idx in range(64):
        tail = {1: "c", 2: "b", 3: "d"}.get(idx % 4, "")
        canonical_set.add("a%02d%s" % (idx // 4 + 1, tail))
    for folder in ("gaze", "gaze_think"):
        d = os.path.join(root, folder)
        if not os.path.isdir(d):
            continue
        names = [n for n in sorted(os.listdir(d)) if n.lower().endswith(".png")]
        have = set()
        fine = 0
        for n in names:
            m = GAZE_KEY_RE.match(n)
            if not m:
                continue
            key = "a%s%s" % (m.group(1), m.group(2) or "")
            is_fine = len(key) == 4 and key[3] in "efgh"
            if key not in canonical_set and not is_fine:
                issues.append("%s/%s 方向键 %s 非法" % (folder, n, key))
                continue
            expected = expected_gaze_filename(key, canonical)
            if n != expected:
                issues.append("%s/%s 非规范文件名（应为 %s），请归档旧图" % (folder, n, expected))
                continue
            if is_fine:
                fine += 1
            else:
                have.add(key)
        info.append("%s 规范方向键 %d/64%s" % (folder, len(have), ("+历史精修 %d" % fine) if fine else ""))
    return issues, "；".join(info)


def check_gaze_map(root):
    issues = []
    path = os.path.join(root, "gaze_map.json")
    if not os.path.exists(path):
        return ["缺少 gaze_map.json（由 scripts\\meta\\build_gaze_map.py 生成）"], ""
    try:
        data = json.load(open(path, encoding="utf-8"))
    except Exception as ex:
        return ["gaze_map.json 解析失败: %r" % ex], ""
    canonical = data.get("canonicalXy64") or []
    keys = data.get("keys") or []
    if len(canonical) != 64:
        issues.append("canonicalXy64 数量=%d（期望 64）" % len(canonical))
    if len(keys) != 128:
        issues.append("keys 数量=%d（期望 128）" % len(keys))
    canonical_set = set(canonical)
    key_set = set(e.get("key", "") for e in keys)
    seen = set()
    for e in keys:
        k = e.get("key", "")
        if k in seen:
            issues.append("角度键重复: %s" % k)
        seen.add(k)
        if e.get("xy") not in canonical_set:
            issues.append("%s 的 xy=%s 不在 canonicalXy64 中" % (k, e.get("xy")))
        if not isinstance(e.get("coarse64"), str) or e.get("coarse64") not in key_set:
            issues.append("%s 的 coarse64=%r 不合法" % (k, e.get("coarse64")))
        ang = e.get("angle")
        if not isinstance(ang, (int, float)) or ang < 0 or ang >= 360:
            issues.append("%s 的 angle=%r 越界" % (k, ang))
    regions = data.get("regions") or {}
    for mode, region_map in regions.items():
        if not isinstance(region_map, dict):
            issues.append("regions.%s 不是对象" % mode)
            continue
        for region_key, angle_key in region_map.items():
            if angle_key not in key_set:
                issues.append("regions.%s.%s=%r 不是合法角度键" % (mode, region_key, angle_key))
    grid = data.get("grid576") or {}
    cells = grid.get("cells") or []
    front = 0
    asset_keys = set()
    for idx in range(64):
        tail = {1: "c", 2: "b", 3: "d"}.get(idx % 4, "")
        asset_keys.add("a%02d%s" % (idx // 4 + 1, tail))
    if grid.get("cols") != 32 or grid.get("rows") != 18 or len(cells) != 576:
        issues.append("grid576 应为 32×18=576 格（实际 cols=%r rows=%r cells=%d）" % (grid.get("cols"), grid.get("rows"), len(cells)))
    for cell in cells:
        k = cell.get("key", "")
        if k == "":
            front += 1
        elif k not in asset_keys:
            issues.append("grid576 r%sc%s key=%r 非法" % (cell.get("row"), cell.get("col"), k))
    if front != 1:
        issues.append("grid576 正面格数量=%d（期望 1）" % front)
    file_issues, file_info = check_gaze_file_names(root, canonical)
    issues.extend(file_issues)
    info = "gaze_map.json：576 格（正面 %d）/ %d 规范XY / 区域 %s / %s" % (
        front, len(canonical), "/".join("%s:%d" % (m, len(v)) for m, v in sorted(regions.items())), file_info)
    return issues, info


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else rf"{_ROOT}\assets\videos"
    if not os.path.isdir(root):
        print("素材目录不存在:", root)
        return 2
    counts = {}
    bad = []
    total = 0
    for dirpath, _dirnames, filenames in os.walk(root):
        rel_dir = os.path.relpath(dirpath, root)
        if rel_dir == ".":
            rel_dir = "[顶层]"
        for fn in sorted(filenames):
            if not fn.lower().endswith(".png"):
                continue
            total += 1
            counts[rel_dir] = counts.get(rel_dir, 0) + 1
            path = os.path.join(dirpath, fn)
            rel = os.path.relpath(path, root)
            try:
                with Image.open(path) as im:
                    if im.mode not in ("RGBA", "LA", "PA"):
                        bad.append("%s: 无透明通道 mode=%s" % (rel, im.mode))
                        continue
                    alpha = im.convert("RGBA").getchannel("A")
                    hist = alpha.histogram()
                    pixels = im.size[0] * im.size[1]
                    transparent = sum(hist[:250])
                    ratio = (transparent / float(pixels)) if pixels else 0.0
                    if ratio < 0.02:
                        bad.append("%s: 几乎不透明 transparentRatio=%.4f" % (rel, ratio))
            except Exception as ex:
                bad.append("%s: 读取失败 %r" % (rel, ex))
    map_issues, map_info = check_gaze_map(root)
    bad.extend("gaze_map: " + x for x in map_issues)
    print("总 PNG 数:", total)
    for k in sorted(counts):
        print("  %s: %d" % (k, counts[k]))
    if map_info:
        print("数据源校验:", map_info)
    if bad:
        print("发现不合规素材 %d 张/项:" % len(bad))
        for b in bad:
            print("  -", b)
        return 1
    print("QA 通过：全部 PNG 带透明通道且含有效透明像素；gaze_map.json 576 格表与素材命名校验通过")
    return 0


if __name__ == "__main__":
    sys.exit(main())
