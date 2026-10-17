# Architecture

## 1. Layers

```
data/map/*            generated world data (raster + CSV tables + metadata)
data/content/*        authored content (clock, and later nations/units/tech/focus/balance)

src/Simulation/       C# .NET library — the only layer allowed to mutate game state
   GameSession          state + clock + tick pipeline + command validation + save/load
   MapDefinition        immutable map: provinces, nations, CSR adjacency, sea links
   SimulationState      owner[] / controller[] arrays, deterministic checksum
   GameClock            data-driven pacing, integer calendar
   TickPipeline         fixed, documented, ordered set of ITickStep

scripts/              GDScript view layer (no game rules)
   world_map_data.gd    loads the same data/map files into textures + tables
   main.gd              map view: zoom/pan/hover/select, HUD
shaders/map.gdshader  province-id texture -> political colour + border lines
```

Data flows one way: **data → simulation → view**. The view never writes simulation state; it issues
commands (today: selection only, which is view-local).

## 2. Why a raster map

A province is one pixel colour in `provinces.bmp`, not a mesh. Consequences:

- ownership changes are a palette/texture change, never geometry work;
- adjacency is derived offline from pixel neighbourhoods, so borders and the graph can never disagree;
- picking is a texture sample (`Image.get_pixel` on the CPU copy, or the id texture on the GPU);
- the whole world is two textures and one shader.

The shader (`shaders/map.gdshader`) decodes the id from the RGB texel, samples a 1-pixel-high palette
texture for the fill colour, then compares neighbouring id texels to draw province borders, nation
borders and coastlines. Sea is a flat colour and the implicit water body is province id `0`.

## 3. Identity and determinism

- Stable integer ids: `ProvinceId`, `CountryId`. Names are labels; saves store ids.
- The calendar is **integer hours since 0001-01-01** (`GameDate`). No floating-point time in state.
- The clock converts real seconds to whole ticks with an accumulator; a stall changes how *fast* the
  game runs, never the resulting state for a given number of ticks.
- The simulation has no wall-clock, no `Random` yet, and no iteration over dictionaries whose order
  could vary; when randomness arrives it will be a seeded, tick-indexed PRNG.
- `SimulationState.Checksum()` is an order-sensitive FNV-1a over the saved arrays; determinism tests
  compare two independently advanced sessions.

## 4. Fixed tick order

`TickPipeline.CreateDefault()` — orders are unique and asserted by a test:

| Order | Step | Purpose |
|---|---|---|
| 100 | `economy` | production, resources, consumer goods, budget |
| 200 | `production` | apply output to stockpiles and units |
| 300 | `construction` | advance building queue |
| 400 | `research` | advance tech progress |
| 500 | `diplomacy` | relations, war state transitions |
| 600 | `ai_decision` | budgeted AI thinking (not every nation every tick) |
| 700 | `army_movement` | advance stacks along adjacency |
| 800 | `battle_resolution` | resolve battles, apply combat width/terrain/counters |
| 900 | `occupation_supply` | occupation, supply propagation |
| 1000 | `events` | queued events and focus triggers |

Every step is present as an explicitly registered object even while stubbed, so the order is visible,
testable and cannot drift silently. A tick runs **all** steps once; the clock advances before the
steps of that tick (so steps see the date they belong to).

## 5. Save / load

`GameSession.Save(path)` writes JSON with `schema_version: 1`, map identity, calendar, tick count,
speed, and the ownership/control arrays. `GameSession.Load` refuses a mismatched schema or map. The
round-trip test asserts checksum, date, tick count and speed survive unchanged, and that diagnostics
are not part of the save.

## 6. Performance assumptions

Design targets: hundreds of nations, thousands of provinces, tens of thousands of units.

- adjacency is a CSR array (two `int[]`), neighbour lookup is a `ReadOnlySpan<int>` — no allocation,
  no boxing, cache friendly;
- ownership is `int[]` per province, so a save is two allocations and a copy;
- the renderer does O(1) work per pixel regardless of province count;
- the AI is budgeted by design (spec §5): it will never tick every nation every hour.

## 7. View layer notes

- `data/.gdignore` stops Godot from importing the 47 MB province raster as a game asset; the view
  reads it at runtime through `FileAccess`/`Image.load_from_file`.
- Textures are created at runtime (`ImageTexture`) so the pipeline output is used directly.
- Camera works in map-pixel space, so zoom-to-cursor is exact and picking is `floor(world_position)`.
- Graphics settings: GL Compatibility renderer for the widest hardware support; nearest-neighbour
  filtering on the map sprite.

## 8. Known rough edges (deliberately deferred)

- Equirectangular projection stretches the poles (see DESIGN.md open questions).
- One implicit sea body means no naval graph or sea supply yet.
- Nation colours are deterministic placeholders until flag blending exists.
- The Godot view is GDScript only; the C# library is not yet wired into the engine. This keeps the
  map prototype runnable with the non-.NET Godot build, and the simulation fully headless-testable.
