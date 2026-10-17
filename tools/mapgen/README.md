# Map generation pipeline

Builds every file in `data/map/` from public-domain [Natural Earth](https://www.naturalearthdata.com/)
GeoJSON. Nothing is downloaded from, or derived from, a commercial game.

```
geodata/                     Natural Earth GeoJSON (not committed: 70 MB)
config.json                  dimensions, projection, merge thresholds, output dir
build_map.py                 the generator
validate_map.py              independent validator (exit code 1 on failure)
fetch_geodata.ps1            downloads the exact dataset files the generator needs
```

## Run

```powershell
# once per checkout
tools\mapgen\fetch_geodata.ps1

# build (also run by tools\run_game.ps1 map)
python tools\mapgen\build_map.py
python tools\mapgen\validate_map.py
```

`build_map.py` needs `numpy` and `Pillow`. A full build takes ~50 s and is deterministic: the only
non-reproducible byte is the `generated_at_utc` stamp in `map_meta.json`, which honours
`SOURCE_DATE_EPOCH` (`$env:SOURCE_DATE_EPOCH=1760000000; python tools\mapgen\build_map.py`) so
byte-identical rebuilds are possible.

## Pipeline stages

1. **Read** Natural Earth 1:10m admin-1 divisions as province blocks; fall back to admin-0 country
   polygons for territories that have no admin-1 unit.
2. **Rasterise** polygons into an integer index raster in a lon/lat equirectangular projection, sorted
   by area so enclaves overwrite their containers.
3. **Repair** land pixels left without a province (assign from the nearest already-rasterised one).
4. **Simplify**: lakes become sea, sub-pixel islands that touch nothing are returned to the sea, tiny
   provinces fold into their most common neighbour. Every fold is logged to `merged_provinces.csv`,
   never silent.
5. **Derive adjacency** from 4-neighbour pixel pairs, and **straits** from a bounded nearest-land BFS
   over water.
6. **Terrain** per province from Natural Earth geography regions (deserts, ranges, plateaus, tundra,
   wetlands) plus latitude bands as fallback.
7. **Write** `provinces.bmp` (id-encoded 24-bit), `terrain.bmp`, `definition.csv`, `nations.csv`,
   `land_adjacency.csv`, `adjacencies.csv`, `merged_provinces.csv`, `map_meta.json`, preview PNGs.

## Tuning

`config.json`:

| Key | Effect |
|---|---|
| `map.width/height` | raster resolution. Higher = more provinces survive the minimum-area filter and sharper coastlines, but bigger files. |
| `min_province_area_px` | provinces below this are folded into a neighbour |
| `max_strait_gap_px` | maximum open-water gap that still becomes a `sea_crossing` |
| `province_source.exclude_country_tags` | countries to leave out (currently `ATA` = Antarctica) |
| `outputs.write_preview` | write `preview_political.png` for human review |

Raising the province count later is a parameter change (resolution + minimum area), not a rewrite.
