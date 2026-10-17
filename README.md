# Grand Strategy

A HOI4-like grand strategy game built on a **raster province map**: the world is a texture of
adjacent province blocks, the clock flows on its own, and diplomacy, economy, technology and the
focus tree are wide and menu-driven while combat stays deliberately simple.

**Status: Phase 0 (paper design) + Phase 1 (interactive map prototype) complete.**
The map data is generated from public-domain Natural Earth geodata; nothing is copied from any
commercial game.

| | |
|---|---|
| Engine | Godot 4.7 (GL Compatibility renderer) |
| Simulation | C# / .NET 8, headless and unit-tested |
| Map data pipeline | Python 3 + numpy + Pillow |
| Map size | 5632 × 2816 px, 3 633 land provinces, 229 nations |
| Calendar | Hourly tick, pause + 5 speed steps |
| Platforms | Windows first, then Linux/macOS (no mobile, no console, no multiplayer in v1) |

---

## What works right now

- **Generated world map** — `provinces.bmp` index raster, `definition.csv`, land-adjacency graph
  derived from pixel neighbourhoods, 555 auto-detected straits/sea crossings, terrain classes from
  Natural Earth geography regions, per-province `value`/economy columns left blank for authoring.
- **Godot map prototype** — renders the raster through a shader that decodes province ids and looks
  up colours from a palette texture; zoom from world to single province, pan, hover tooltip, click
  selection, province + nation + coastline borders, adjacency graph loaded and shown live.
- **C# simulation skeleton** — stable province/country ids, map loader, integer calendar, pausable
  clock with data-driven speeds, fixed documented tick order, save/load with schema versioning,
  validated command layer, and 31 headless tests (determinism, save round-trip, tick order,
  calendar leap years, map data integrity).

Screenshots: `docs/screenshots/phase1_world.png`, `docs/screenshots/phase1_zoom.png`.

---

## Quick start

### 1. Requirements

- **Godot 4.7 (.NET not required for the map prototype)** — the prototype scripts are GDScript.
- **Python 3.10+** with `numpy` and `Pillow` — only needed to regenerate the map.
- **.NET SDK 8+** — only needed for the C# simulation and its tests.

### 2. Run the map prototype

```powershell
tools\run_game.ps1
```

or directly:

```powershell
godot --path . 
```

Controls: **wheel** zoom · **right/middle drag** pan · **left click** select · **F** fit · **Esc** deselect.

Useful CLI switches (pass after `--`):

```
--screenshot=C:\path\shot.png   capture a frame and quit
--zoom=6                        initial zoom
--center=2950,640               initial camera centre in map pixels
--select=551                    pre-select a province id
--mouse=800,450                 warp the cursor (deterministic hover for screenshots)
--shot-delay=10                 wait N frames before the screenshot
```

### 3. Regenerate the map (only when changing the pipeline)

```powershell
tools\run_game.ps1 map      # builds data/map/* and prints the validation report
```

The generator downloads nothing: Natural Earth GeoJSON is expected in
`tools/mapgen/geodata/` (see `tools/mapgen/README.md`). A full build takes ~50 s.

### 4. Run the simulation tests

```powershell
dotnet test
```

---

## Repository layout

```
project.godot            Godot 4 project (root = project directory)
scenes/                  main scene (built mostly in code)
scripts/                 GDScript view layer: world_map_data.gd (data), main.gd (map view)
shaders/map.gdshader     province-id raster -> political colour + borders
data/map/                generated map data (index raster, CSV tables, metadata)
data/content/            authorable content (clock config; nations/tech/focus later)
src/Simulation/          C# simulation library (engine-agnostic, headless)
tests/Simulation.Tests/  xUnit tests for the simulation library
tools/mapgen/            map generation pipeline + validator
tools/run_game.ps1       one-command dev entry point
docs/                    design, data schemas, architecture, screenshots
```

## Documentation

- [`docs/DESIGN.md`](docs/DESIGN.md) — Phase 0 vertical slice: what v1 contains and what was cut.
- [`docs/DATA_SCHEMAS.md`](docs/DATA_SCHEMAS.md) — every data file, column and encoding rule.
- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) — layers, determinism rules, tick order, saves.

## Data licensing

Map geometry comes from [Natural Earth](https://www.naturalearthdata.com/) (public domain).
No Paradox or other commercial map/province/tree/event data is used. Nation colours in the current
build are deterministic placeholders; the flag-derived colour pipeline is specified but not built.
