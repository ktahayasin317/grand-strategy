#!/usr/bin/env python3
"""Validate generated map artifacts. Exit code 1 on any hard failure.

Checks are independent of the generator: they re-decode provinces.bmp and cross-check it
against definition.csv, adjacency files and nations.csv.
"""

from __future__ import annotations

import argparse
import csv
import json
import sys
from collections import Counter, defaultdict
from pathlib import Path

import numpy as np
from PIL import Image

FAIL = []
WARN = []


def fail(msg):
    FAIL.append(msg)


def warn(msg):
    WARN.append(msg)


def decode_bmp(path: Path):
    img = Image.open(path).convert("RGB")
    arr = np.asarray(img, dtype=np.int64)
    return (arr[:, :, 0] << 16) | (arr[:, :, 1] << 8) | arr[:, :, 2]


def read_csv(path: Path, delimiter=";"):
    with path.open(encoding="utf-8", newline="") as fh:
        return list(csv.DictReader(fh, delimiter=delimiter))


def main(argv=None) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", default=str(Path(__file__).resolve().parents[2] / "data" / "map"))
    args = ap.parse_args(argv)
    d = Path(args.dir).resolve()

    required = ["provinces.bmp", "terrain.bmp", "definition.csv", "land_adjacency.csv",
                "adjacencies.csv", "nations.csv", "map_meta.json"]
    for name in required:
        if not (d / name).exists():
            fail(f"missing output: {name}")
    if FAIL:
        for f in FAIL:
            print(f"FAIL  {f}")
        return 1

    meta = json.loads((d / "map_meta.json").read_text(encoding="utf-8"))
    ids = decode_bmp(d / "provinces.bmp")
    h, w = ids.shape
    print(f"raster      : {w}x{h}  ({meta['map']['projection']})")

    # ---- definition <-> raster ----
    defs = read_csv(d / "definition.csv")
    def_ids = [int(r["id"]) for r in defs]
    if len(set(def_ids)) != len(def_ids):
        fail("definition.csv has duplicate province ids")
    raster_ids = set(int(v) for v in np.unique(ids)) - {0}
    if raster_ids != set(def_ids):
        missing_in_raster = sorted(set(def_ids) - raster_ids)
        missing_in_def = sorted(raster_ids - set(def_ids))
        if missing_in_def:
            fail(f"{len(missing_in_def)} province ids in provinces.bmp have no definition row")
        if missing_in_raster:
            fail(f"{len(missing_in_raster)} definition rows never appear in provinces.bmp")
    for r in defs:
        pid = int(r["id"])
        expected = ((pid >> 16) & 0xFF, (pid >> 8) & 0xFF, pid & 0xFF)
        got = (int(r["r"]), int(r["g"]), int(r["b"]))
        if got != expected:
            fail(f"definition.csv key colour mismatch for province {pid}: {got} != {expected}")
            break
        if not r["name"].strip():
            fail(f"province {pid} has an empty name")
            break

    # ---- coverage / counts ----
    counts = np.bincount(ids.ravel(), minlength=max(def_ids) + 1)
    sea_px = int(counts[0])
    land_px = int(counts[1:].sum())
    print(f"pixels      : land={land_px} sea={sea_px} land_share={land_px / (land_px + sea_px):.1%}")
    if land_px == 0:
        fail("no land pixels in raster")
    if sea_px == 0:
        fail("no sea pixels in raster")

    empty = [pid for pid in def_ids if counts[pid] == 0]
    if empty:
        fail(f"{len(empty)} provinces have zero pixels")

    smallest = sorted(def_ids, key=lambda p: counts[p])[:3]
    largest = sorted(def_ids, key=lambda p: -counts[p])[:3]
    names = {int(r["id"]): r["name"] for r in defs}
    print("smallest    : " + ", ".join(f"{names[p]}({counts[p]}px)" for p in smallest))
    print("largest     : " + ", ".join(f"{names[p]}({counts[p]}px)" for p in largest))

    # ---- nations ----
    nations = read_csv(d / "nations.csv")
    tags = {r["tag"] for r in nations}
    by_country = Counter(r["country"] for r in defs)
    for tag, cnt in by_country.items():
        if tag not in tags:
            fail(f"province country tag {tag!r} ({cnt} provinces) missing from nations.csv")
            break
    declared = {r["tag"]: int(r["province_count"]) for r in nations}
    for tag, cnt in by_country.items():
        if declared.get(tag, -1) != cnt:
            fail(f"nations.csv province_count for {tag} is {declared.get(tag)} but raster has {cnt}")
            break
    print(f"nations     : {len(nations)}  provinces={len(def_ids)}")

    # ---- land adjacency ----
    edges = read_csv(d / "land_adjacency.csv")
    seen = set()
    degree = Counter()
    bad = 0
    for r in edges:
        a, b = int(r["a"]), int(r["b"])
        if a == b or a == 0 or b == 0:
            bad += 1
            continue
        key = (min(a, b), max(a, b))
        if key in seen:
            fail(f"duplicate land adjacency edge {key}")
            break
        seen.add(key)
        degree[a] += 1
        degree[b] += 1
    if bad:
        fail(f"{bad} invalid land adjacency edges")
    # every land adjacency pair must actually touch in the raster
    touch = set()
    for axis in (0, 1):
        if axis == 0:
            a_, b_ = ids[:, :-1], ids[:, 1:]
        else:
            a_, b_ = ids[:-1, :], ids[1:, :]
        m = (a_ > 0) & (b_ > 0) & (a_ != b_)
        for x, y in zip(a_[m].tolist(), b_[m].tolist()):
            touch.add((min(x, y), max(x, y)))
    if touch != seen:
        only_file = sorted(seen - touch)[:5]
        only_raster = sorted(touch - seen)[:5]
        if only_raster:
            fail(f"adjacency file misses {len(touch - seen)} touching pairs, e.g. {only_raster}")
        if only_file:
            fail(f"adjacency file has {len(seen - touch)} non-touching pairs, e.g. {only_file}")
    isolated = [p for p in def_ids if degree[p] == 0]
    print(f"adjacency   : {len(seen)} edges, avg degree {sum(degree.values()) / max(1, len(def_ids)):.2f}, "
          f"isolated provinces {len(isolated)}")
    if isolated:
        warn(f"{len(isolated)} land provinces have no land neighbour: "
             + ", ".join(names[p] for p in isolated[:8]) + ("..." if len(isolated) > 8 else ""))

    # ---- sea crossings ----
    straits = read_csv(d / "adjacencies.csv")
    max_gap = int(meta["counts"]["max_strait_gap_px"])
    for r in straits:
        a, b, gap = int(r["a"]), int(r["b"]), int(r["gap_px"])
        if a not in names or b not in names:
            fail(f"strait references unknown province: {a},{b}")
            break
        if (min(a, b), max(a, b)) in seen:
            fail(f"strait duplicates a land adjacency edge: {a},{b}")
            break
        if not (0 < gap <= max_gap):
            fail(f"strait gap out of range: {gap}")
            break
    print(f"sea links   : {len(straits)} (max gap {max_gap}px)")

    # ---- terrain ----
    terrain_classes = meta["terrain_classes"]
    terr = read_csv(d / "definition.csv")
    terrains = Counter(r["terrain"] for r in terr)
    unknown = [t for t in terrains if t not in terrain_classes]
    if unknown:
        fail(f"unknown terrain class in definition.csv: {unknown}")
    print("terrain     : " + ", ".join(f"{k}={v}" for k, v in terrains.most_common()))
    timg = Image.open(d / "terrain.bmp")
    if timg.size != (w, h):
        fail(f"terrain.bmp size {timg.size} != provinces.bmp size {(w, h)}")

    # ---- self consistency of map_meta ----
    if meta["counts"]["provinces"] != len(def_ids):
        fail("map_meta province count mismatch")
    if meta["counts"]["land_adjacency_edges"] != len(seen):
        fail("map_meta adjacency count mismatch")
    if meta["counts"]["sea_crossing_edges"] != len(straits):
        fail("map_meta strait count mismatch")

    print()
    for wmsg in WARN:
        print(f"WARN  {wmsg}")
    if FAIL:
        for f in FAIL:
            print(f"FAIL  {f}")
        print(f"\nvalidation FAILED ({len(FAIL)} problems)")
        return 1
    print("validation PASSED")
    return 0


if __name__ == "__main__":
    sys.exit(main())
