#!/usr/bin/env python3
"""Grand Strategy map generator.

Builds the province index raster (HOI4-style "map is a texture, not a mesh") and all
derived map data from public-domain Natural Earth geodata.

Pipeline
--------
1. Read Natural Earth GeoJSON (admin-1 first-order divisions = province blocks; admin-0
   countries as fallback for territories that have no admin-1 unit).
2. Rasterize polygons into an equirectangular integer index raster, sorted by area so that
   enclaves overwrite their containers.
3. Repair land pixels with no province (assign from the nearest already-rasterized province).
4. Punch lakes out to sea, merge sub-pixel provinces into a neighbour, reindex ids.
5. Derive province adjacency from pixel neighbourhoods, and strait/sea-crossing links from a
   bounded nearest-land BFS over water.
6. Assign a terrain class per province from Natural Earth geography regions + latitude bands.
7. Emit provinces.bmp, terrain.bmp, definition.csv, land_adjacency.csv, adjacencies.csv,
   nations.csv, map_meta.json and human preview PNGs.

Everything is deterministic: same inputs -> byte-identical outputs.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import sys
import time
from collections import Counter
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

# --------------------------------------------------------------------------------------------
# Constants
# --------------------------------------------------------------------------------------------

# Terrain classes. id 0 is reserved for sea; land provinces start at 1.
TERRAIN_CLASSES = {
    "plains": {"id": 1, "color": (124, 168, 90)},
    "forest": {"id": 2, "color": (74, 124, 74)},
    "taiga": {"id": 3, "color": (58, 96, 74)},
    "desert": {"id": 4, "color": (214, 196, 140)},
    "mountain": {"id": 5, "color": (150, 140, 128)},
    "tundra": {"id": 6, "color": (190, 196, 186)},
    "marsh": {"id": 7, "color": (104, 140, 120)},
}
TERRAIN_BY_ID = {v["id"]: k for k, v in TERRAIN_CLASSES.items()}
SEA_TERRAIN = {"id": 0, "key": "sea", "color": (44, 86, 140)}

# Natural Earth FEATURECLA -> terrain class, drawn in ascending priority so that later draws win.
GEO_REGION_TERRAIN = [
    ("Tundra", "tundra"),
    ("Wetlands", "marsh"),
    ("Desert", "desert"),
    ("Plateau", "mountain"),
    ("Foothills", "mountain"),
    ("Range/mtn", "mountain"),
]


def _build_timestamp() -> str:
    """Reproducible build stamp: honour SOURCE_DATE_EPOCH, otherwise use the current time."""
    epoch = os.environ.get("SOURCE_DATE_EPOCH")
    if epoch:
        try:
            return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(int(epoch)))
        except ValueError:
            pass
    return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())

def log(msg: str) -> None:
    print(f"[mapgen] {msg}", flush=True)


# --------------------------------------------------------------------------------------------
# Geometry helpers
# --------------------------------------------------------------------------------------------


def iter_polygons(geom: dict):
    """Yield polygon coordinate lists (exterior first, then holes) for Polygon/MultiPolygon."""
    if not geom:
        return
    gtype = geom.get("type")
    coords = geom.get("coordinates") or []
    if gtype == "Polygon":
        if coords:
            yield coords
    elif gtype == "MultiPolygon":
        for poly in coords:
            if poly:
                yield poly


def ring_area(ring) -> float:
    """Shoelace area in square degrees (absolute)."""
    n = len(ring)
    if n < 3:
        return 0.0
    total = 0.0
    x1, y1 = ring[0][0], ring[0][1]
    for i in range(1, n):
        x2, y2 = ring[i][0], ring[i][1]
        total += x1 * y2 - x2 * y1
        x1, y1 = x2, y2
    return abs(total) * 0.5


def feature_area(geom: dict) -> float:
    total = 0.0
    for poly in iter_polygons(geom):
        total += ring_area(poly[0])
    return total


def geom_centroid(geom: dict):
    """Area-weighted centroid in lon/lat (approximate, good enough for latitude bands)."""
    best, best_area = None, -1.0
    for poly in iter_polygons(geom):
        outer = poly[0]
        a = ring_area(outer)
        if a > best_area:
            best, best_area = outer, a
    if not best:
        return None
    n = len(best)
    lon = sum(p[0] for p in best) / n
    lat = sum(p[1] for p in best) / n
    return lon, lat


class Projector:
    """Equirectangular lon/lat -> pixel mapping."""

    def __init__(self, width: int, height: int, lon_min: float, lon_max: float,
                 lat_min: float, lat_max: float):
        self.width = width
        self.height = height
        self.lon_min = lon_min
        self.lon_max = lon_max
        self.lat_min = lat_min
        self.lat_max = lat_max
        self.sx = width / (lon_max - lon_min)
        self.sy = height / (lat_max - lat_min)

    def pixel(self, lon: float, lat: float):
        x = (lon - self.lon_min) * self.sx
        y = (self.lat_max - lat) * self.sy
        return x, y

    def ring_px(self, ring):
        return [self.pixel(p[0], p[1]) for p in ring]


# --------------------------------------------------------------------------------------------
# Rasterization
# --------------------------------------------------------------------------------------------


def draw_polygon(draw: ImageDraw.ImageDraw, poly, fill: int) -> None:
    """Fill a polygon (list of rings) using the even-odd-free two-pass approach:
    exterior with `fill`, then holes with 0."""
    exterior = poly[0]
    if len(exterior) < 3:
        return
    draw.polygon(exterior, fill=fill)
    for hole in poly[1:]:
        if len(hole) >= 3:
            draw.polygon(hole, fill=0)


def rasterize_provinces(cfg: dict, geodata: Path):
    """Return (province index raster, per-province metadata list)."""
    m = cfg["map"]
    proj = Projector(m["width"], m["height"], m["lon_min"], m["lon_max"],
                     m["lat_min"], m["lat_max"])
    exclude = set(cfg["province_source"]["exclude_country_tags"])

    admin1_path = geodata / f"{cfg['province_source']['primary']}.geojson"
    admin0_path = geodata / f"{cfg['province_source']['fallback']}.geojson"

    log(f"loading {admin1_path.name} ...")
    admin1 = json.loads(admin1_path.read_text(encoding="utf-8"))["features"]
    log(f"loading {admin0_path.name} ...")
    admin0 = json.loads(admin0_path.read_text(encoding="utf-8"))["features"]

    covered = {str(f["properties"].get("adm0_a3") or "") for f in admin1}

    candidates = []  # (sort_key, label, kind, geom, props)

    for f in admin1:
        props = f["properties"]
        geom = f.get("geometry")
        if not geom:
            continue
        tag = props.get("adm0_a3") or props.get("sov_a3") or ""
        if tag in exclude:
            continue
        area = feature_area(geom)
        if area <= 0.0:
            continue
        candidates.append({
            "area": area,
            "name": props.get("name_en") or props.get("name") or props.get("gn_name") or "",
            "name_local": props.get("name") or "",
            "country": tag,
            "country_name": props.get("admin") or "",
            "source": "admin1",
            "code": props.get("adm1_code") or "",
            "type": props.get("type_en") or "Province",
            "geom": geom,
        })

    fallback_count = 0
    for f in admin0:
        props = f["properties"]
        tag = str(props.get("ADM0_A3") or props.get("SOV_A3") or "")
        if not tag or tag in exclude or tag in covered:
            continue
        geom = f.get("geometry")
        if not geom:
            continue
        area = feature_area(geom)
        if area <= 0.0:
            continue
        fallback_count += 1
        candidates.append({
            "area": area,
            "name": props.get("NAME_EN") or props.get("NAME") or tag,
            "name_local": props.get("NAME") or "",
            "country": tag,
            "country_name": props.get("ADMIN") or props.get("NAME") or tag,
            "source": "admin0_fallback",
            "code": tag,
            "type": "Country",
            "geom": geom,
        })

    log(f"province candidates: {len(candidates)} "
        f"(admin1={len(candidates) - fallback_count}, admin0 fallback={fallback_count})")

    # Largest first so enclaves drawn later overwrite their container.
    candidates.sort(key=lambda c: (-c["area"], c["country"], c["code"]))

    raster = Image.new("I", (m["width"], m["height"]), 0)
    draw = ImageDraw.Draw(raster)

    kept = []
    for idx, cand in enumerate(candidates, start=1):
        cand["index"] = idx
        kept.append(cand)
        for poly in iter_polygons(cand["geom"]):
            rings = [proj.ring_px(r) for r in poly]
            draw_polygon(draw, rings, fill=idx)

    prov = np.array(raster, dtype=np.int32)
    return prov, kept, proj


def rasterize_mask(geojson_path: Path, proj: Projector, width: int, height: int) -> np.ndarray:
    """Boolean-ish uint8 mask from a polygon GeoJSON (land, lakes, glaciers, regions)."""
    features = json.loads(geojson_path.read_text(encoding="utf-8"))["features"]
    img = Image.new("L", (width, height), 0)
    draw = ImageDraw.Draw(img)
    for f in features:
        geom = f.get("geometry")
        if not geom:
            continue
        for poly in iter_polygons(geom):
            rings = [proj.ring_px(r) for r in poly]
            if len(rings[0]) < 3:
                continue
            draw.polygon(rings[0], fill=1)
            for hole in rings[1:]:
                if len(hole) >= 3:
                    draw.polygon(hole, fill=0)
    return np.array(img, dtype=np.uint8)


def rasterize_geo_regions(geojson_path: Path, proj: Projector, width: int, height: int) -> np.ndarray:
    """Terrain-class raster from Natural Earth geography regions (drawn in priority order)."""
    features = json.loads(geojson_path.read_text(encoding="utf-8"))["features"]
    img = Image.new("L", (width, height), 0)
    draw = ImageDraw.Draw(img)
    for featcla, terrain in GEO_REGION_TERRAIN:
        cls = TERRAIN_CLASSES[terrain]["id"]
        for f in features:
            props = f["properties"]
            if props.get("FEATURECLA") != featcla:
                continue
            geom = f.get("geometry")
            if not geom:
                continue
            for poly in iter_polygons(geom):
                rings = [proj.ring_px(r) for r in poly]
                if len(rings[0]) < 3:
                    continue
                draw.polygon(rings[0], fill=cls)
                for hole in rings[1:]:
                    if len(hole) >= 3:
                        draw.polygon(hole, fill=0)
    return np.array(img, dtype=np.uint8)


# --------------------------------------------------------------------------------------------
# Raster surgery
# --------------------------------------------------------------------------------------------


def repair_uncovered_land(prov: np.ndarray, land: np.ndarray, passes: int = 8) -> int:
    """Assign land pixels that got no province from an 8-neighbour (deterministic order)."""
    repaired = 0
    offsets = [(-1, 0), (0, -1), (1, 0), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1)]
    for _ in range(passes):
        uncovered = (prov == 0) & (land > 0)
        if not uncovered.any():
            break
        changed = 0
        for dy, dx in offsets:
            shifted = np.roll(np.roll(prov, dy, axis=0), dx, axis=1)
            take = uncovered & (shifted > 0)
            if take.any():
                prov[take] = shifted[take]
                uncovered &= ~take
                changed += int(take.sum())
                if not uncovered.any():
                    break
        repaired += changed
        if changed == 0:
            break
    return repaired


def merge_tiny_provinces(prov: np.ndarray, min_px: int):
    """Fold provinces smaller than min_px into their most common orthogonal neighbour.

    Returns {old_province_id: (target_id, pixel_count)} so the fold can be audited
    (written to merged_provinces.csv) instead of happening silently.
    """
    merged = {}
    for _ in range(4):
        counts = np.bincount(prov.ravel(), minlength=int(prov.max()) + 1)
        tiny = np.where((counts > 0) & (counts < min_px))[0]
        tiny = tiny[tiny != 0]
        if tiny.size == 0:
            break
        tiny_set = set(int(t) for t in tiny)
        changed = 0
        for tid in tiny_set:
            ys, xs = np.where(prov == tid)
            if ys.size == 0:
                continue
            votes = Counter()
            for y, x in zip(ys, xs):
                for dy, dx in ((-1, 0), (0, -1), (1, 0), (0, 1)):
                    ny, nx = y + dy, x + dx
                    if 0 <= ny < prov.shape[0] and 0 <= nx < prov.shape[1]:
                        v = int(prov[ny, nx])
                        if v != 0 and v != tid:
                            votes[v] += 1
            if not votes:
                continue
            target = votes.most_common(1)[0][0]
            prov[prov == tid] = target
            merged[tid] = (target, int(ys.size))
            changed += 1
        if changed == 0:
            break
    return merged


def reindex(prov: np.ndarray):
    """Map sparse province ids to 1..N (0 stays sea). Returns (new raster, old->new list)."""
    ids = np.unique(prov)
    ids = ids[ids != 0]
    mapping = np.zeros(int(ids.max()) + 1, dtype=np.int32) if ids.size else np.zeros(1, np.int32)
    mapping[ids] = np.arange(1, ids.size + 1, dtype=np.int32)
    return mapping[prov], [int(v) for v in ids]


def derive_land_adjacency(prov: np.ndarray):
    """Province pairs that share a pixel edge (4-neighbourhood)."""
    pairs = []
    a = prov[:, :-1]
    b = prov[:, 1:]
    mask = (a > 0) & (b > 0) & (a != b)
    if mask.any():
        pairs.append(np.stack([a[mask], b[mask]], axis=1))
    a = prov[:-1, :]
    b = prov[1:, :]
    mask = (a > 0) & (b > 0) & (a != b)
    if mask.any():
        pairs.append(np.stack([a[mask], b[mask]], axis=1))
    if not pairs:
        return np.zeros((0, 2), dtype=np.int32)
    allp = np.concatenate(pairs, axis=0).astype(np.int32)
    lo = np.minimum(allp[:, 0], allp[:, 1])
    hi = np.maximum(allp[:, 0], allp[:, 1])
    n = int(prov.max()) + 1
    keys = lo.astype(np.int64) * n + hi
    uniq = np.unique(keys)
    return np.stack([uniq // n, uniq % n], axis=1).astype(np.int32)


def derive_straits(prov: np.ndarray, max_gap: int, known: set):
    """Sea crossings: bounded nearest-land BFS over water, then water pixels that touch.

    Distance is a 4-neighbour Manhattan step count, so max_gap ~= pixels of open water
    between the two coasts.
    """
    h, w = prov.shape
    INF = np.int32(max_gap + 1)
    dist = np.where(prov > 0, 0, INF).astype(np.int32)
    src = np.where(prov > 0, prov, 0).astype(np.int32)
    offsets = [(-1, 0), (0, -1), (1, 0), (0, 1)]

    for step in range(1, max_gap + 1):
        frontier = dist == step - 1
        if not frontier.any():
            break
        for dy, dx in offsets:
            shifted_src = np.roll(np.roll(src, dy, axis=0), dx, axis=1)
            shifted_front = np.roll(np.roll(frontier, dy, axis=0), dx, axis=1)
            take = (dist == INF) & (shifted_front) & (shifted_src > 0)
            if take.any():
                dist[take] = step
                src[take] = shifted_src[take]

    water = dist > 0
    found = {}
    for axis, (sa, sb) in enumerate((
        (slice(None), slice(0, -1)),
        (slice(0, -1), slice(None)),
    )):
        if axis == 0:
            wa, wb = water[:, :-1], water[:, 1:]
            da, db = dist[:, :-1], dist[:, 1:]
            ia, ib = src[:, :-1], src[:, 1:]
        else:
            wa, wb = water[:-1, :], water[1:, :]
            da, db = dist[:-1, :], dist[1:, :]
            ia, ib = src[:-1, :], src[1:, :]
        mask = wa & wb & (ia > 0) & (ib > 0) & (ia != ib) & (ia != ib)
        if not mask.any():
            continue
        gap = da[mask].astype(np.int32) + db[mask].astype(np.int32) + 1
        ok = gap <= max_gap
        aa = ia[mask][ok]
        bb = ib[mask][ok]
        gg = gap[ok]
        for a, b, g in zip(aa.tolist(), bb.tolist(), gg.tolist()):
            lo, hi = (a, b) if a < b else (b, a)
            if (lo, hi) in known:
                continue
            cur = found.get((lo, hi))
            if cur is None or g < cur:
                found[(lo, hi)] = g
    return found


# --------------------------------------------------------------------------------------------
# Terrain
# --------------------------------------------------------------------------------------------


def assign_terrain(prov: np.ndarray, geo_terrain: np.ndarray, glacier: np.ndarray,
                   lakes: np.ndarray, centroids: dict) -> dict:
    """Per-province terrain: pixel majority over real geodata, else latitude band."""
    n = int(prov.max()) + 1
    counts = np.zeros((n, len(TERRAIN_BY_ID) + 1), dtype=np.int64)
    flat_prov = prov.ravel()
    for cls in range(1, len(TERRAIN_BY_ID) + 1):
        cls_mask = geo_terrain.ravel() == cls
        if cls_mask.any():
            counts[:, cls] = np.bincount(flat_prov[cls_mask], minlength=n)
    glacier_ids = np.unique(prov[glacier > 0])
    lake_ids = np.unique(prov[lakes > 0])

    result = {}
    for pid in range(1, n):
        row = counts[pid]
        best_cls = int(np.argmax(row)) if row.sum() > 0 else 0
        if best_cls == 0:
            lat = centroids.get(pid, 0.0)
            alat = abs(lat)
            if alat >= 66.0:
                best_cls = TERRAIN_CLASSES["tundra"]["id"]
            elif alat >= 55.0:
                best_cls = TERRAIN_CLASSES["taiga"]["id"]
            else:
                best_cls = TERRAIN_CLASSES["plains"]["id"]
        if pid in glacier_ids:
            best_cls = TERRAIN_CLASSES["tundra"]["id"]
        result[pid] = TERRAIN_BY_ID[best_cls]
    return result, (set(int(x) for x in glacier_ids), set(int(x) for x in lake_ids))


# --------------------------------------------------------------------------------------------
# Output
# --------------------------------------------------------------------------------------------


def encode_id(pid: int):
    return ((pid >> 16) & 0xFF, (pid >> 8) & 0xFF, pid & 0xFF)


def golden_color(i: int, n: int):
    """Deterministic visually-distinct placeholder colour (replaced by flag blending later)."""
    hue = (i * 0.618033988749895) % 1.0
    sat = 0.42 + 0.18 * ((i * 7) % 3) / 2.0
    val = 0.62 + 0.20 * ((i * 11) % 2)
    r, g, b = hsv_to_rgb(hue, sat, val)
    return r, g, b


def hsv_to_rgb(h: float, s: float, v: float):
    if s == 0.0:
        c = int(round(v * 255))
        return c, c, c
    i6 = h * 6.0
    i = int(math.floor(i6))
    f = i6 - i
    p = v * (1.0 - s)
    q = v * (1.0 - s * f)
    t = v * (1.0 - s * (1.0 - f))
    i = i % 6
    if i == 0:
        r, g, b = v, t, p
    elif i == 1:
        r, g, b = q, v, p
    elif i == 2:
        r, g, b = p, v, t
    elif i == 3:
        r, g, b = p, q, v
    elif i == 4:
        r, g, b = t, p, v
    else:
        r, g, b = v, p, q
    return int(round(r * 255)), int(round(g * 255)), int(round(b * 255))


def write_index_bmp(path: Path, prov: np.ndarray) -> None:
    """24-bit RGB where pixel colour encodes the province id (r<<16 | g<<8 | b)."""
    ids = prov.astype(np.int64)
    rgb = np.zeros((prov.shape[0], prov.shape[1], 3), dtype=np.uint8)
    rgb[:, :, 0] = ((ids >> 16) & 0xFF).astype(np.uint8)
    rgb[:, :, 1] = ((ids >> 8) & 0xFF).astype(np.uint8)
    rgb[:, :, 2] = (ids & 0xFF).astype(np.uint8)
    Image.fromarray(rgb, mode="RGB").save(path, format="BMP")


def write_terrain_bmp(path: Path, terrain_raster: np.ndarray) -> None:
    palette = np.zeros((256, 3), dtype=np.uint8)
    palette[0] = SEA_TERRAIN["color"]
    for tid, key in TERRAIN_BY_ID.items():
        palette[tid] = TERRAIN_CLASSES[key]["color"]
    img = Image.fromarray(terrain_raster.astype(np.uint8), mode="P")
    img.putpalette(palette.ravel().tolist())
    img.save(path, format="BMP")


def write_preview(path: Path, prov: np.ndarray, prov_color: dict, size=(2048, 1024)):
    h, w = prov.shape
    sea = np.array(SEA_TERRAIN["color"], dtype=np.uint8)
    rgb = np.tile(sea, (h, w, 1))
    flat = prov.ravel()
    colors = np.zeros((int(flat.max()) + 1, 3), dtype=np.uint8)
    colors[0] = sea
    for pid, col in prov_color.items():
        colors[pid] = col
    rgb = colors[flat].reshape(h, w, 3)
    img = Image.fromarray(rgb, mode="RGB")
    img = img.resize(size, Image.BOX)
    img.save(path, format="PNG")


# --------------------------------------------------------------------------------------------
# Main
# --------------------------------------------------------------------------------------------


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description="Build the grand strategy world map from Natural Earth data.")
    ap.add_argument("--config", default=str(Path(__file__).with_name("config.json")))
    ap.add_argument("--geodata", default=str(Path(__file__).with_name("geodata")))
    ap.add_argument("--out", default=None, help="output dir (default: repo_root/data/map)")
    ap.add_argument("--skip-straits", action="store_true", help="skip the expensive sea-crossing pass")
    args = ap.parse_args(argv)

    t0 = time.time()
    cfg_path = Path(args.config).resolve()
    cfg = json.loads(cfg_path.read_text(encoding="utf-8-sig"))
    repo_root = cfg_path.parent.parent.parent
    geodata = Path(args.geodata).resolve()
    out = Path(args.out).resolve() if args.out else repo_root / cfg["outputs"]["dir"]
    out.mkdir(parents=True, exist_ok=True)

    m = cfg["map"]
    W, H = int(m["width"]), int(m["height"])
    proj = Projector(W, H, m["lon_min"], m["lon_max"], m["lat_min"], m["lat_max"])

    # 1-2. provinces
    prov, meta, proj = rasterize_provinces(cfg, geodata)

    # 3. repair land coverage
    land = rasterize_mask(geodata / "ne_10m_land.geojson", proj, W, H)
    repaired = repair_uncovered_land(prov, land)
    log(f"repaired land pixels: {repaired}")
    lakes = rasterize_mask(geodata / "ne_10m_lakes.geojson", proj, W, H)

    # 4. lakes to sea, then drop unreachable sub-pixel islands, then fold tiny provinces.
    #    Everything below stays in "candidate index" space until the single reindex pass,
    #    so the merge audit keeps a stable key.
    prov[lakes > 0] = 0
    min_px = int(cfg["min_province_area_px"])

    dropped_islands = []
    for _ in range(3):
        land_adj = derive_land_adjacency(prov)
        degree = Counter()
        for a, b in land_adj:
            degree[int(a)] += 1
            degree[int(b)] += 1
        counts_now = np.bincount(prov.ravel())
        n_now = int(prov.max())
        drop = [pid for pid in range(1, min(n_now + 1, len(counts_now)))
                if counts_now[pid] > 0 and counts_now[pid] < min_px and degree[pid] == 0]
        if not drop:
            break
        dropped_islands.extend(drop)
        prov[np.isin(prov, drop)] = 0

    merged = merge_tiny_provinces(prov, min_px)
    log(f"tiny provinces merged: {len(merged)}, "
        f"unreachable sub-pixel islands dropped: {len(dropped_islands)}")

    prov, old_ids = reindex(prov)
    n = int(prov.max())

    # Build reindexed metadata: candidate index -> new id
    old_to_new = {old: i for i, old in enumerate(old_ids, start=1)}
    prov_meta = {}
    for cand in meta:
        new_id = old_to_new.get(cand["index"])
        if new_id is not None:
            prov_meta[new_id] = cand
    log(f"provinces: {n} (land), sea id {cfg['sea_province_id']}")

    # 5. adjacency
    land_adj = derive_land_adjacency(prov)
    known = {(int(a), int(b)) for a, b in land_adj}
    log(f"land adjacency edges: {len(known)}")
    straits = {}
    if not args.skip_straits:
        log("deriving sea crossings ...")
        straits = derive_straits(prov, int(cfg["max_strait_gap_px"]), known)
        log(f"strait / sea-crossing edges: {len(straits)}")

    # 6. terrain
    log("rasterizing geography regions ...")
    geo_terrain = rasterize_geo_regions(geodata / "ne_10m_geography_regions_polys.geojson",
                                        proj, W, H)
    glacier = rasterize_mask(geodata / "ne_10m_glaciated_areas.geojson", proj, W, H)
    centroids = {}
    for pid, cand in prov_meta.items():
        c = geom_centroid(cand["geom"])
        if c:
            centroids[pid] = c[1]
    terrain_by_prov, _ = assign_terrain(prov, geo_terrain, glacier, lakes, centroids)
    lut = np.zeros(n + 1, dtype=np.uint8)
    for pid, tkey in terrain_by_prov.items():
        lut[pid] = TERRAIN_CLASSES[tkey]["id"]
    terrain_raster = lut[prov]
    log(f"terrain classes: {dict(Counter(terrain_by_prov.values()))}")

    # 7. nations + province colours
    nations = {}
    for pid, cand in prov_meta.items():
        tag = cand["country"] or "UNK"
        if tag not in nations:
            nations[tag] = {"tag": tag, "name": cand["country_name"] or tag,
                            "province_count": 0}
        nations[tag]["province_count"] += 1
    tag_list = sorted(nations, key=lambda t: (-nations[t]["province_count"], t))
    for i, tag in enumerate(tag_list):
        r, g, b = golden_color(i, len(tag_list))
        nations[tag]["color"] = (r, g, b)

    prov_color = {}
    for pid, cand in prov_meta.items():
        base = nations[cand["country"] or "UNK"]["color"]
        # Slight deterministic shading so province borders are visible before the shader runs.
        jitter = ((pid * 2654435761) % 17) - 8
        prov_color[pid] = tuple(int(max(0, min(255, c + jitter))) for c in base)

    # writes
    log("writing provinces.bmp ...")
    write_index_bmp(out / "provinces.bmp", prov)
    log("writing terrain.bmp ...")
    write_terrain_bmp(out / "terrain.bmp", terrain_raster)

    with (out / "definition.csv").open("w", encoding="utf-8", newline="") as fh:
        fh.write("id;name;r;g;b;type;is_land;terrain;country;local_name;source;"
                 "value;population;industry;resources;infrastructure;supply;victory_points\n")
        for pid in range(1, n + 1):
            cand = prov_meta.get(pid)
            if cand is None:
                continue
            r, g, b = prov_color[pid]
            kr, kg, kb = encode_id(pid)
            name = (cand["name"] or f"Province {pid}").replace(";", ",")
            local = (cand["name_local"] or "").replace(";", ",")
            fh.write(f"{pid};{name};{kr};{kg};{kb};land;1;{terrain_by_prov[pid]};"
                     f"{cand['country']};{local};{cand['source']};"
                     f"0;0;0;0;0;0;0\n")

    # audit trail: which authored-source provinces were folded into a neighbour, and why
    index_meta = {cand["index"]: cand for cand in meta}
    with (out / "merged_provinces.csv").open("w", encoding="utf-8", newline="") as fh:
        fh.write("source_id;name;country;pixels;merged_into_source_id;merged_into_name\n")
        for tid, (target, px) in sorted(merged.items()):
            src = index_meta.get(tid)
            dst = index_meta.get(target)
            if not src:
                continue
            fh.write(f"{tid};{src['name'].replace(';', ',')};{src['country']};{px};"
                     f"{target};{(dst['name'] if dst else '').replace(';', ',')}\n")

    with (out / "land_adjacency.csv").open("w", encoding="utf-8", newline="") as fh:
        fh.write("a;b\n")
        for a, b in land_adj :
            fh.write(f"{int(a)};{int(b)}\n")

    with (out / "adjacencies.csv").open("w", encoding="utf-8", newline="") as fh:
        fh.write("a;b;type;gap_px\n")
        for (a, b), gap in sorted(straits.items()):
            fh.write(f"{a};{b};sea_crossing;{gap}\n")

    with (out / "nations.csv").open("w", encoding="utf-8", newline="") as fh:
        fh.write("tag;name;color_r;color_g;color_b;ideology;province_count;flag\n")
        for tag in tag_list:
            nat = nations[tag]
            r, g, b = nat["color"]
            name = nat["name"].replace(";", ",")
            fh.write(f"{tag};{name};{r};{g};{b};neutral;{nat['province_count']};\n")

    meta_out = {
        "schema_version": cfg["schema_version"],
        "generator": cfg["generator"],
        "generated_at_utc": _build_timestamp(),
        "map": {
            "width": W, "height": H,
            "projection": m["projection"],
            "lon_min": m["lon_min"], "lon_max": m["lon_max"],
            "lat_min": m["lat_min"], "lat_max": m["lat_max"],
            "sea_province_id": cfg["sea_province_id"],
            "province_id_encoding": "bmp_rgb = ((id >> 16) & 0xFF, (id >> 8) & 0xFF, id & 0xFF)",
        },
        "counts": {
            "provinces": n,
            "nations": len(nations),
            "land_adjacency_edges": int(len(known)),
            "sea_crossing_edges": len(straits),
            "folded_tiny_provinces": len(merged),
            "min_province_area_px": int(cfg["min_province_area_px"]),
            "max_strait_gap_px": int(cfg["max_strait_gap_px"]),
        },
        "sea_color": list(SEA_TERRAIN["color"]),
        "terrain_classes": {k: {"id": v["id"], "color": v["color"]}
                            for k, v in TERRAIN_CLASSES.items()},
        "sources": [
            {"dataset": "Natural Earth 1:10m admin-1 states/provinces",
             "license": "public domain", "url": "https://www.naturalearthdata.com/"},
            {"dataset": "Natural Earth 1:10m admin-0 countries",
             "license": "public domain", "url": "https://www.naturalearthdata.com/"},
            {"dataset": "Natural Earth 1:10m land / lakes / glaciated areas / geography regions",
             "license": "public domain", "url": "https://www.naturalearthdata.com/"},
        ],
        "authoring_required": ["value", "population", "industry", "resources",
                               "infrastructure", "supply", "victory_points"],
        "notes": [
            "Province colours in definition.csv are key colours only; the rendered colour comes "
            "from nation colour / flag blending at runtime.",
            "Nation colours are deterministic placeholders until the flag-blending pipeline exists.",
            "Economy/value columns are intentionally empty: province value is authored content.",
            "Sea province id 0 is a single implicit water body; sea zones are not modelled yet.",
        ],
    }
    (out / "map_meta.json").write_text(json.dumps(meta_out, indent=2), encoding="utf-8")

    if cfg["outputs"]["write_preview"]:
        log("writing preview PNGs ...")
        write_preview(out / "preview_political.png", prov, prov_color)

    dt = time.time() - t0
    log(f"done in {dt:.1f}s -> {out}")
    log(f"provinces={n} nations={len(nations)} adj={len(known)} straits={len(straits)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
