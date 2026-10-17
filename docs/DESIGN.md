# Phase 0 — Vertical slice definition

Status: **decided for v1**, derived from the project bible. Anything here that conflicts with the
bible is a bug in this document. Open questions that still block later phases are listed at the end.

## 1. The slice in one paragraph

You pick a nation on the generated world map, unpause an hourly clock, spend industrial capacity on
a small building queue, move army stacks province-to-province along the adjacency graph, and take
provinces through a rock-paper-scissors battle resolution with combat width. A single AI opponent
declares war and fights back. Technology and the shared focus tree are visible but intentionally thin
in v1: they exist as data-driven trees with a handful of nodes, enough to prove the pipeline.

## 2. Scope: v1 vs. cut

### In v1

| Area | v1 content |
|---|---|
| Map | Whole world from Natural Earth, 3 633 land provinces, 229 nations, one implicit sea body |
| Clock | Hourly tick, pause + 5 speeds, save/load at any date |
| Ownership | owner vs controller per province; occupation tint on the map |
| Economy | province industry/resource output, one building queue, civilian + military factories |
| Military | army stacks, adjacency movement, one battle model with combat width and terrain |
| Diplomacy | declare war, peace, war goals as data; no alliance webs yet |
| AI | one usable opponent: builds, moves stacks, declares war under a simple rule |
| Technology | data-driven tree, 20–30 nodes, 3 research slots |
| Focus | shared tree, 4 ideologies gate branches, 12–16 nodes |
| UI | map + 4 panels (nation, production, research, focus), tooltips, one debug overlay |

### Explicitly cut from v1

- naval movement and sea zones (the sea is a single unreachable body for now)
- air warfare, espionage, trade deals, puppets, peace conferences with multiple participants
- multiplayer, mod browser, cosmetics, localisation beyond EN/TR keys
- per-country bespoke focus trees (the tree is shared by design)
- historical events beyond a stub event pipeline

## 3. The starting region

The map is the whole world, but the **content-authored** start setup is limited to one theatre so
balance and AI can be verified: **Europe 1936**, with the dozen majors that drive the world war.
Everything else is owned by its Natural Earth nation and is passive in v1. This keeps the authored
content small while the map stays global, and it is the cheapest way to test that borders, fronts and
occupation read correctly.

## 4. Rules the implementation must not break

1. **Province value is authored.** `value`, `population`, `industry`, `supply`, `victory_points` are
   content, never generated. The generator leaves them at `0` and they are filled by the designer.
2. **One source of truth.** The Godot view and the C# simulation read the same `data/map/` files.
   There is no second copy of the map, and no province table inside code.
3. **Data → systems → UI.** The UI issues commands; only the simulation mutates state.
4. **Determinism.** Same inputs must produce the same state, including across save/load. No floating
   point in saved state; the calendar is integer hours; the tick order is fixed and documented.
5. **Headless-testable.** Simulation code has no scene-tree dependency (it is a plain .NET library).
6. **Every number in a data file.** Speeds, costs, combat values, tech costs and focus times live in
   `data/content/`, never in code.

## 5. Systems detail for v1

### 5.1 Time
Hourly tick. One tick = `hours_per_tick` calendar hours (1 by default) and runs the fixed pipeline
(see `docs/ARCHITECTURE.md`). Real-time pacing is data-driven: `ticks_per_real_second` per speed step.
Tick budget per frame is capped so a stall can never freeze or fast-forward the game.

### 5.2 Economy
Per-province: `industry` (civilian/military capacity), `resources`, `infrastructure`, `supply`.
Nation totals are summed each tick. Construction is a queue of one item per line; production is
abstracted to capacity-per-day. Consumer goods are a flat share of civilian industry. No trade yet.

### 5.3 Military
Units are stacks standing on a province block. Movement is one adjacency hop per N ticks with a speed
from terrain. Combat: attacker vs defender strength modified by terrain, supply, and combat width;
exceeding width applies a penalty, not a hard block. Counter triangle: armour → infantry →
anti-tank → armour. Resolution is intentionally legible: two numbers and one outcome line.

### 5.4 Diplomacy
War declaration, war goals, peace. Relations are a single integer per country pair. No alliance
calling, no guarantees in v1.

### 5.5 Tech and focus
Both are data-driven trees with prerequisites, costs and effects. Research slots are a strategic
resource. The focus tree is one shared tree; each node can carry per-ideology availability and
effects for fascist / democratic / communist / monarchist.

## 6. Exit criteria for v1

- The map renders, hovers, selects, zooms and reads clearly at world and province scale.
- The clock pauses, speeds, and a save round-trips identically at any date.
- A nation can build one thing and see the effect.
- Two stacks can fight and the weaker side loses provinces with occupation shown on the map.
- One AI opponent can declare war and take provinces.
- A 30-minute session is playable and not obviously broken.

## 7. Still open (blocking later phases, not this one)

1. **Map projection.** Equirectangular is simple and deterministic but stretches the poles. A
   Robinson/Winkel-Tripel warp would read better — needs a decision before content art is made.
2. **Sea zones.** The single implicit sea body must be split into zones before naval or supply-by-sea.
3. **Province count.** 3 633 is playable but coarse (Natural Earth admin-1). Subdivision to ~8–13 k
   provinces is a generator parameter, not a rewrite; decide before authoring province values.
4. **Unit list.** The exact unit types and the counter triangle numbers.
5. **Start/end dates and victory conditions.**
6. **Localisation languages** at v1 (TR + EN assumed).
