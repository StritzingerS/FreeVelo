# Graphics overhaul: research, decisions and plan

Status: **vertical slice in progress** (since 15 November 2026; see section 3a for the model list and the rules
decided on 18 November). This document keeps everything researched and decided about the
new approach to 3D models, their integration into the map, animations, phone performance and the link to the game
logic, so the work can be picked up later.

Research was done by five agents. Their web research was partly rate-limited: numbers marked *(estimate)* are
judgement, not measurements. Verify prices and licence terms again before spending money.

## 1. Why

- Every 3D model (houses, trees, cars, fences, rider) is built in C# from boxes, tubes and spheres with flat colours
  and no textures (`src/FreeVelo.Core/World/Gen/SceneryModels*.cs`). This cannot get past "programmer art".
- Models are placed first and repaired afterwards. Symptoms reported and patched one by one: floating tables and
  benches, forecourt slabs hanging over slopes, houses half sunk, beer-garden floors disappearing, fences and a
  church wall in the road, trees on the road, pits next to roads.
- Requirements from the owner: good-looking models; nicely integrated into the map (nothing floats or looks out of
  place); natural animations; performant on a phone; the game logic (climbs, junctions, routes, group rides) keeps
  working. Photoreal is preferred, but only if everything looks good and fits together; otherwise stylised.

## 2. Decisions

| Topic | Decision |
|---|---|
| Art direction | **Stylised realism** (confirmed by the owner, 28 Nov 2026): realistic proportions and real PBR textures (wood, plaster, shingles, asphalt, grass), bevelled geometry, detail simplified in a controlled way. Not photoreal, not flat-shaded low-poly. |
| Terrain and roads | Stay procedural, generated from the road data. They get matching textures, shading and edge details. |
| Road data | Frozen "world contract": never changed by graphics work. |
| Experience-based plans | Not related to graphics; decided separately to leave the training plans as they are. |
| Checking the look | Renders come from the real Unity on the owner's PC (render-shot tooling, section 9), not from guesses. |
| Models | **Generated with Tripo** (decided 18 November 2026, after comparing with Blender-scripted models: those "look like you made it"). Every model is shown to the owner for approval before it is built into the game. Blender stays the clean-up and export tool. See section 3a. |
| Budget | About 2,000 Tripo credits (≈ $20) for the reduced list of section 3a; bought in steps. Everything else is free. |

### Why not photoreal

- **Buildings:** no free or cheap photoreal Tyrolean houses, inns or onion-dome churches were found. A scanned
  landscape with visibly weaker houses is exactly the incoherence the owner rules out.
- **Phones:** realistic forests need layers of alpha-tested leaf cards, the most expensive thing for a tile-based
  phone GPU; photoscanned sets want 2–4k albedo/normal/mask maps per asset; a one-hour ride must not overheat and
  throttle. Verdict: not achievable well on mid-range Android. Zwift on phones is stylised too; Rouvy uses video.
- **Licences:** Megascans/Fab and Unity Asset Store assets may not be committed to a public repository (based on
  forum consensus and the store terms, not on reading the full EULAs).
- **Tuning by eye:** photoreal needs lighting and vegetation tuned by eye in Unity.

## 3. Models and where they come from

The repository is public and licensed PolyForm Noncommercial. Only CC0 assets, self-made assets and AI output from
a paid plan (check the terms) can be committed.

| Category | Source | Cost | Effort |
|---|---|---|---|
| Ground, road, rock, plaster, wood, shingle textures | CC0 PBR sets (Poly Haven, ambientCG), 1–2k | $0 | small |
| Terrain shading | Slope/height blend, detail normals, fog | $0 | medium |
| Trees (larch, fir, stone pine, broadleaf) | Blender-scripted trees with CC0 bark/needle atlases, LODs, impostors | $0 | large |
| Rocks | CC0 scans decimated, or procedural with a rock texture | $0 | small |
| Houses, inns, farms | Textured, bevelled, with real window/door/balcony/shutter parts. Decided 18 November 2026: generated with Tripo, with its own texture (section 3a). | $0 | large |
| Church, chapel, maypole | Blender script, or AI image-to-3D plus clean-up | $0–5 | medium |
| Props (benches, signs, fences, log piles) | AI image-to-3D (Meshy or Tripo) or CC0 | $10–20 | small–medium |
| Cars | CC0 or AI-generated generic cars, no real brands | $0–10 | small |
| Rider and bike | Rigged CC0 or AI character; scripted bike | $0–20 | medium–large |

(The table above is the research state; for models it is superseded by section 3a.)

## 3a. Model list and rules (decided 18 November 2026)

**Workflow:** generate candidates with Tripo (API key in the user environment variable `TRIPO_API_KEY`), show them
with a textured render, triangle count and proportions, wait for the owner's approval, then clean up in Blender
(`tools/blender/generated_*.py`: scale to the coded model's size so the placement does not change, front to +Z,
FreeVelo materials and the shared CC0 textures instead of Tripo's 2048 px maps, a reduced far version) and export to
`Resources/Models/{Kind}_{Variant}.bytes` (+ `_lod1`). Sources are kept in `tools/blender/sources/` and listed in
`docs/THIRD_PARTY_ASSETS.md`. Lessons: leave `smart_low_poly` off (it gave a blank texture once); say what must not
be there in the negative prompt (an unwanted crucifix came with the first shrine); Tripo's front faces +X.

## 3b. Acceptance rules for generated models (decided 18 November 2026)

Why: the approved house candidate B had funnel-like pieces at its back corners. Instead of regenerating it
(20 credits), they were "repaired" in many rounds of guessed geometry rules (cutting, hole filling, turning faces);
each round fixed a symptom and caused the next, cost far more in tokens than new candidates, and the result still
shows. This must not happen again.

1. **No geometry surgery.** Allowed clean-up: scale, turn, materials or Tripo's texture, the far version, deleting
   whole detached loose parts. Not allowed: cutting off attached pieces, filling holes, turning faces round. A
   candidate that would need that is rejected and regenerated.
2. **Automatic check before approval:** `tools/blender/inspect_candidate.py <glb> <building|tree|prop> <limit>
   <out.png>` on every candidate. It marks in red and lists: attachments sticking out of a building's walls
   (compact pieces; a balcony along a wall does not count), loose floating parts, holes (open edges above the
   ground; for trees only noted), inside-out faces (you would see through), triangles over the limit. Tested on
   18 November: it marks exactly the two funnels of house B; house A had holes and 21 inside-out faces; the
   shrine is clean.
3. **Approval sheet:** the owner sees each candidate textured from four sides plus the grey view with the red
   marks and the findings. Candidates with findings are shown as such, with the recommendation to reject them.
4. **Better generation:** three candidates for buildings (60 credits) instead of two. Standard negative prompt for
   buildings: "gutter, downpipe, drainpipe, lamp, light fixture, satellite dish, antenna, sign, attached objects,
   floating parts, crucifix, religious figure, people, cars, fence, ground, grass".
5. **After export:** `check_fvm.py` (back-face culled renders, open edges) and a render in Unity from all sides
   including behind, before reporting a model as done.
6. **Time box:** if a check fails after clean-up, one look at the cause; if it is the model, regenerate - never
   iterate on geometry rules.
7. **Prompts that do not invite extras** (research 18 Nov; Tripo's blog guides block automated reading, so this
   rests on Tripo's API docs and a third-party guide, docs.3daistudio.com/3d-generation/prompt-tips): 5-20 words,
   "object + key features + material/style + constraints", one object, no scene; add "one solid piece, single
   connected mesh, closed walls". The house prompt that produced the funnels had about 90 words listing ten
   features - too long. Negative prompts are not a reliable way to remove parts.
7a. **Very low triangle counts (fences, 19 Nov):** the H series crumples below a few hundred triangles; the P series
   (P1, 30 credits even without texture) builds clean shapes at about 150 triangles, but as separate boards that
   float 3-10 cm apart (three garden fence tries, none accepted). The garden fence stays the coded model for now;
   simple board props are where the coded models are least noticeable. Rocks (19 Nov): at 600 triangles the H
   series crumpled them into spiky shards; P1 at 500 gave clean faceted boulders. Bushes need Tripo's texture to
   come out as leaf clumps (untextured H candidates were shards at 800 and at 3,000 reduced); textured at 1,500 one
   of two was clean.
8. **Buildings and hero objects: check in 2D before 3D** (Tripo API): reference image -> `image-to-multiview`
   (four view images: front, left, back, right) -> owner and Claude look at the four views; unwanted elements are
   removed with `edit-multiview` (`prompts: [{"prompt": "...", "view": "left"}]`) -> `multiview-to-model` with
   `inputs: [{"task_id": "<multiview task>"}]`. Unwanted parts are then caught before the 3D model exists. To verify
   on first use: the cost of the multiview steps and how reliably edit-multiview removes elements.

**Fewer models:** one model per kind; variety from the random size and rotation every item already has and from
material variants (plaster white or cream, tiles or shingles, needle shades); similar species share a model; kinds
that are never placed are dropped. About 33 models instead of about 85:

| Group | Models |
|---|---|
| Nature (10) | Larch (approved 18 Nov), Spruce/Fir (fir darker), Stone pine, Mountain pine (both done 19 Nov), Broadleaf (beech, maple, linden, alder by leaf colour), Willow (weeping willow, made 19 Nov, taken out of the game 20 Nov at the owner's request: shores have alders only), Apple (both done 19 Nov), Bush (done 19 Nov), Rock × 2 (done 19 Nov: P1 series, see 7a) |
| Buildings (11) | Alpine house × 2 meshes (done 20 Nov: variant 0 the Tripo house with wooden upper floor, variants 1 and 2 the plain plastered Tripo house in four plaster colours (ochre, white, rose, pale green: variants 1–11, 21 Nov); villages 0.5 of their first size, at least 110 m, Valbrune unchanged (21 Nov); junction signposts taken out), Farmhouse as a Paarhof: dwelling + Stadel (done 20 Nov), Inn, Shop (done 20 Nov, same route as the church), Church (done 20 Nov: Tripo 3D from views of our own massing model, see THIRD_PARTY_ASSETS), Hay hut (done 20 Nov), Alpine hut (done 19 Nov), Workshop (done 20 Nov), Sawmill (done 20 Nov), Fire station (done 20 Nov, from our massing model), Shrine (done 18 Nov) |
| Props (11) | Garden fence, Fence, Flower bed, Log pile, Lumber stack, Maypole (all done 20 Nov), Bench (done 20 Nov), Beer table (done 19 Nov); Village sign stays coded (a flat standard road sign that carries the app's lettering; Tripo's came out warped); Car and Direction sign taken out of the game (owner, 20 Nov) |
| Road furniture (3, later) | Guard rail (approved 24 Nov: `RoadFurniture.GuardRails` in the core – on asphalt where the land 8 m beyond the edge lies 2.5 m lower, or on the outside of bends tighter than 45 m radius with 0.8 m fall; never within 22 m of a junction, on bridges, in villages, across lanes, in water or within 2 m of another road or 1.05 m of its own (hairpins); every metre checked, at least 20 m long, 6 m extra at the ends; 114 rails, 6.9 km. Unity: `WorldBuilder.GuardRails.cs`, a W-beam 0.5 m above the road 1.15 m beyond the asphalt, posts every 2 m 0.4 m in the drawn ground, ends sloping into the ground over 4 m, one mesh per 250 m cell; the delineator posts make way), Kerb (approved 24 Nov: `RoadFurniture.Kerbs` along the asphalt within each village's radius, broken at junction corners, bridges, where a lane, yard or path meets the road (`Landscape.BuiltOn`) and next to another road, at least 6 m; 140 kerbs, 6.6 km; Unity: 16 cm wide, 11 cm above the road, chamfered, plain light concrete; round the junction corners too (approved 24 Nov): `RoadFurniture.KerbedCorners` – paved corners in a village with nothing built at the curve, 13 of 13 – the kerb follows the corner's arc (`JunctionCorner.ArcStart/ArcCount/ArcCX/ArcCZ`, new) and runs 3 m on along each road's edge to meet the straight kerbs), Bridge railing (approved 24 Nov: the coded railing in galvanised steel with a second middle rail; at each bridge corner a guard rail continues it for up to 18 m on land, swinging in to the railing's line over the last 4 m instead of sloping down – 10 of 12 corners, the other two start at a yard or leave under 8 m) |

Dropped (never placed): Pine, Oak, Birch, Poplar, Reed, House, Barn, Lane. Yard and PathStone become ground surfaces
(section 4). Placed most often in the home grid: larch 11,696, spruce 7,409, garden fence 1,900, fir 1,633,
bush 987 (`ModelPreview -- --kinds`).

**Triangle limits per model:** trees 3,000–4,000 close (within 70 m) and at most about 450 for 70–300 m; houses and
other big buildings at most 5,000 (Tripo `face_limit` 5000); props at most 1,500; the garden fence at most about 200
(placed 1,900 times). No per-model textures: shared texture set only.

**Measured (18 Nov, `ModelPreview -- --budget`, home grid only):** with the coded models, scenery within 300 m costs
1.4–2.6 million triangles per frame (the coded larch alone has 8,144 triangles); the phone budget is about 400,000 in
total. With the approved larch the forest edge drops to 179,000; the village centre stays at 736,000 until the houses
(Blender test house 15,860 triangles, to be replaced) and the garden fences are replaced. Section 6 (rendering
path) remains necessary on top.

Notes:
- **AI generators:** good for props and single hero objects; weak for precise architecture (wobbly edges, melted
  windows, baked lighting, no modularity) and poor for vegetation. Image-to-3D beats text-to-3D for style control.
  Every model needs decimation, LODs and scale fixes (scriptable in headless Blender).
  - Meshy: API with credits; image-to-3D about 20 credits mesh-only, about 30 textured; Pro reported at about
    $20/month for 1,000 credits, roughly $0.60 per textured model *(third-party figures)*. Paid plans include
    commercial rights; free-plan output is CC BY 4.0.
  - Tripo: plans from $19.90/month; reviewers praise cleaner topology.
  - Rodin (Hyper3D): cleanest meshes, about $30/month.
  - Hunyuan3D 2.1: its licence excludes the EU, UK and South Korea. Do not use.
  - Open models need a GPU; the cloud session has none.
- **Paid packs:** Synty POLYGON Alpine Mountain covers nature but no village, is flat-shaded low-poly and cannot be
  committed. No Synty pack for Alpine villages was found.
- **CC0 packs** (Quaternius, Kenney): low-poly; useful for small props only in this style.
- **BlenderMCP** connects Blender to Claude on the owner's machine (can also pull Poly Haven assets and Rodin
  models). Optional.
- "Stylised but not simplistic" references: Lonely Mountains Downhill, Art of Rally, Zwift. Their richness comes
  from dense vegetation, fog and aerial perspective, good lighting and a tight palette.

## 4. Integration into the map (so nothing floats)

### What is wrong today (verified in the code)

- `Landscape.Generate` places first (`Place*`), then repairs (`LevelBuildingPlots`, `SeatFlatPlates`).
- Two ground truths: items are placed on `Terrain.Height`, but Unity draws `DrawnHeight = min(Height, RoadCap)`.
- Footprints live in four unsynchronised tables: `Size`, `Outline`, `PadSize`, `SceneryModels.Radius`.
- Pads are rectangles on a 4 m grid, flat to 1.5 m beyond the footprint, blended over 8 m; cells on road beds are
  skipped, so a pad next to a road is partly overridden.
- Yards and paths are separate box models (`SceneryKind.Yard`, `PathStone`); `SeatFlatPlates` deletes those with
  more than 0.45 m relief, which is why floors vanish.
- Slope is barely constrained (`Free` allows 0.4, sampled at the centre only).
- `GroundKind` has no gravel, paving or yard kinds.
- There is one test per past symptom in `LandscapeTests`, not one rule for everything.

### Done on 19 November 2026 (first step)

- Measured with `ModelPreview -- --audit` (14,210 items): the placement height (`DrawnHeight`, bilinear, capped at
  the point) was up to 1.7 m off the ground the app really draws (triangles; in the home grid without road cap).
  2,385 fence pieces and 65 other items floated (up to 2.5 m), over 1,000 sank.
- `Terrain.SurfaceHeight`: the drawn ground exactly (same triangle split and corners as the app's meshes).
- `Landscape.SettleOnSurface`, the last placement step: everything stands on that ground. Fences follow the ground
  along their length (`SceneryItem.Slope`, the renderer shears the piece; lowered over crests); rigid props on the
  lowest footprint corner; trees and poles on their foot. Buildings keep their pads (the Tripo house was checked:
  no gap under its walls on any of its 97 plots).
- Result: 0 floating items. `LandscapeTests.NothingFloatsAboveTheDrawnGround` keeps it that way (one rule for all
  items instead of one test per symptom; the old garden-things test is folded into it).
- Yards, forecourts, beer-garden floors and stone paths are ground surfaces (`Landscape.Surfaces`: one rectangle
  each, one continuous path per house instead of separate stones), draped by the app over the drawn ground on a
  1 m grid and rising onto the road where they meet it. The plate models `Yard` and `PathStone` are no longer placed
  and `SeatFlatPlates` is gone. The lanes now follow `SurfaceHeight` too.
- Still open from the target design below: plots planned as a whole (`PlotPlanner`), fences as polylines.

### Target design

- **`AssetDef`** (pure C#, one per kind and variant) replaces the four tables: footprint polygon, floor height,
  plinth depth, maximum relief across the footprint, doors, surface zones (polygon + ground kind), ground anchors,
  snap points, clearance polygon, fence flag.
- **`PlotPlanner`**: for each candidate build the whole plot (building, yard, garden, driveway to the road edge),
  check water, road and lane clearance, overlap and relief; commit only if everything fits, otherwise try the next
  candidate. Replaces `FootprintClear`, `Free`, `FenceClear` and the deletion in `SeatFlatPlates`.
- **`GroundStamp`** replaces `Pad`: polygon, target height, falloff, priority; roads always win. Steep plots get
  two terraces and a retaining wall.
- **Order:** stamps are final first, then every item's height is read once from `DrawnHeight`.
- **Surfaces become ground:** new ground kinds (gravel, paving, lane, garden) and `Landscape.SurfaceAt(x, z)`.
  Because the 4 m ground mesh is too coarse, each plot gets a draped mesh at about 1 m (as `FieldPatch` already
  does for fields). `Yard` and `PathStone` are deleted.
- **Plinths:** every building has a base generated to follow the terrain under its outline.
- **Fences and walls** become polylines: posts on the drawn ground, rails sheared between them.
- **Road edge:** the driveway zone ends at the asphalt edge or the `JunctionCorners` arc, optional kerb.
- **Vegetation:** blocked cells are rasterised from plot polygons plus a margin.
- **Polish later:** terrain-blend shader at the wall base, contact shadows / baked AO, vegetation at the base.
  Done 28 Nov 2026 as: contact shade on the ground (`Shaders/FreeVeloGroundShade.shader`, multiplied, instanced:
  under each house its outline + 1.8 m, under each tree a round patch along the slope; within 120 m, low 70 m;
  two draw calls) and short lush grass along the walls (`GrassField.AddWallBase`: a patchy ring 0.3–0.9 m out,
  not on yards, paths, roads, water or before the door). Fences were checked: the 4 m pieces follow the ground and
  meet post to post, so the polyline rebuild was left out.

### Guarantee: one invariant suite over every placed item

- every ground anchor within 5 cm of `DrawnHeight`; buildings within their plinth depth;
- no clearance polygon closer than its margin to a road, lane, junction corner or water;
- no overlapping plots; no nature item inside a plot;
- every door reaches a road across surface zones within a slope limit;
- no surface zone with more relief than its limit.

Plus an `--audit` mode in `tools/FreeVelo.ModelPreview` that renders the worst offenders, and golden images per
village.

### Imported models

- Metadata lives in the model: Blender empties and custom properties (`fv_footprint`, `fv_door`, `fv_anchor`,
  `fv_zone`), exported as glTF extras (exact key mapping not yet verified).
- A bake step writes one sidecar JSON per model; the core reads only that. A test fails if the mesh bounds exceed
  the footprint.
- Model rules: origin at floor level, skirt down to plinth depth, LODs as named nodes (`_LOD0..2`).

## 5. Animations

### What exists (verified)

- The rider is rigid segments, one `MeshRenderer` per node per material (`RiderAvatar.cs`): limbs cannot bend at
  the joints.
- `AvatarModel.Pose()` already does two-bone IK for legs and arms, ankling and a foot-down blend.
- Missing: torso and hip sway, head motion, standing and sprint poses, hand positions, wind, camera effects.

### Recommendation, by impact per effort

1. **Procedural body motion:** pelvis rock and torso sway scaled by power, head look into bends, corner lean,
   coasting pose. Small, $0, works on the current rig.
2. **Standing and sprint states** with bike rock, plus hoods/drops. Zwift stands on gradients over about 3 % at
   roughly 30–73 rpm and sprints out of the saddle above 2× FTP. Small to medium, $0.
3. **Skinned rider mesh** (CC0 or AI-generated, rigged in headless Blender, glTF/FBX). Keep the existing IK maths
   driving feet and hands so cadence stays exact; baked clips only for one-offs (drinking, looking back). Biggest
   change to the rider's look and the riskiest. Medium to large, $0–20.
4. **Living world:** vegetation wind, grass sway, flags and ribbons, scrolling-normal water, cloud shadows (cheap
   shader effects); chimney smoke and a few birds (cheap particles/scripts). Skip traffic and pedestrians.
5. **Camera feel:** speed-based field of view (+6–10° at most, smoothed), roll at 20–30 % of the bike's lean,
   spring-damped follow, no head bob, a "reduced motion" toggle.

### Living world (2026-11-24, approved by the owner)

- Wind: `Assets/FreeVelo/Shaders/FreeVeloLitWind.shader` is a copy of URP 17.6 Lit whose forward, shadow, depth and
  depth-normals vertex functions first call `FreeVeloWind()` (`FreeVeloWind.hlsl`): the crown leans and sways
  downwind, more the higher a vertex is above the model's foot (h²/(h+8)), with gusts rolling across the land and a
  small leaf flutter; phases from the instance position. Only leaves, needles and bushes of scenery models
  (`SurfaceTextures.IsFoliage`, in `WorldBuilder.Model`) use it, through the templates
  `Resources/FreeVeloLitWind(.Normal).mat` (keep the shader and its normal-map variant in builds). After a URP
  update, copy Lit.shader again and re-apply the four `Wind…Vertex` wrappers.
- `WorldAnimation` (on the WorldBuilder object) sets the globals `_FvWindDir` (from west-south-west) and
  `_FvWindStrength` (0.35–0.95, changing over a minute or two), drifts the water's ripple normal map (generated,
  35 m a repeat, bump 0.12; water UVs are world-scaled now) and puts a generated cloud cookie on the sun (900 m a
  repeat, up to 50 % darker, drifting at 6 m/s).
- Render shots can record sequences (`"frames": 72, "fps": 24`, fixed game time step) for videos.
- Grass tufts (`GrassField`, asked for by the owner with a screenshot of tall verge grass; approved 2026-11-24): three generated tuft
  meshes (14/18/24 tapering, curved blades, 0.3/0.48/0.75 m) and three colourings (gradient texture, base like
  the dark ground grass, lighter or straw tips), instanced round the camera to 160 m (low quality 45 m; owner asked
  for more distance), beyond 30 m (low 18 m) a simple version with a third of the blades, twice as wide, and
  beyond 100 m (high only, owner's choice) 2D cards: three crossed quads with an alpha-tested tuft picture (every
  other tuft, 1.3× bigger; mipmap alpha raised so they keep their cover). No shadows, thinning and shrinking
  towards the edge. Start village: about 4,800 tufts, 190k triangles. The verge is thinner in the first metre
  after the shoulder, thickest from about 2 m off the asphalt, and fades into the meadow from 4.5 to 6 m. Per 1.2 m cell (deterministic): dense clumps on the verge (up to 4.5 m
  from the road edge, four tufts a cell), patchy meadow tufts elsewhere, short ones above the treeline. Never on
  road plus shoulder (0.9 m + 0.3), junction corners, water, `Landscape.BuiltOn` (new, 2 m cells: buildings, yards,
  lanes, gardens, fields; unlike `Blocked` not whole villages or pastures), steep slopes (> 0.75), rock or snow.
  Each stands on `Terrain.SurfaceHeight` 5 cm sunk in. Wind: the same shader with `_FV_GRASS` (template
  `Resources/FreeVeloLitGrass.mat`), bending from the root. In the start village view: about 1,200 tufts drawn,
  roughly 100k triangles – to be measured on the phone.
- Phone (OnePlus Nord 2, 24 Nov 2026, 3D tufts, no smoke yet): 25 fps, CPU 39.4 ms, GPU 31.0 ms, 1,536 draw calls,
  1.98 M triangles: the CPU is the limit. Owner's decision: only 2D cards (`GrassField.CardsOnly`), 120 m (low
  60 m), 128 px card picture; placement matrices prepared once per 16 m piece, pieces well inside the radius are
  handed over whole (before: every tuft every frame); pieces are queued every 4 m of travel, computed within 1 ms a
  frame. Start village: about 3,900 cards, 23k triangles (3D: 4,800 tufts, 188k). The perf line in the app log now
  names the grass count and the quality tier.
- Chimney smoke (`ChimneySmoke`): chimneys are found in the house models themselves (a spot at least 0.5 m above
  everything 1.2–2.4 m round it, upper part of the building); of the current models only AlpineHouse 0 has one,
  the plain houses have none and do not smoke. About two in five such houses smoke (same ones every day): one
  particle system, puffs emitted by hand within 350 m, rising and drifting with the foliage's wind, URP
  Particles/Unlit via `Resources/FreeVeloSmoke.mat`.
- Birds: removed again on 25 Nov 2026 (owner: not needed; under Simple Lit their double-sided meshes flickered
  as bright blobs).
- Smoke and the 2D-only grass are measured on the phones since the benchmark logs of 26–28 Nov 2026 (the perf
  line's `grass` and `smoke` times).

### Camera feel (2026-11-24, built, waiting for the owner's verdict from a real ride)

- `FreeVeloApp.LateUpdate`: the follow is a critically damped spring (`SmoothDamp`, 0.3 s) instead of an
  exponential lerp; the field of view widens from 60° by up to 8° between 20 and 60 km/h (eased over about 1 s);
  the camera rolls with a quarter of the bike's lean in bends (eased over 0.3 s). No head bob.
- Settings → App → "Camera motion": Calm (no field-of-view change, no roll) or Normal (default); stored as
  `reducedMotion`, part of the backup.
- Not visible in render shots (they place the camera themselves); judge it in a ride.

### Tripo rider (2026-11-24, pose and in-game rider approved by the owner)

- Source: Tripo text-to-image → multiview → model, rigged by Tripo (biped, Unity spec, task in the source notes),
  `tools/blender/sources/rider_tripo_rigged.glb`; jersey smoothed and recolourable with a texture mask
  (`tools/blender/rider_jersey.py` → `rider_tripo_jersey.glb`, `rider_tripo_jersey_mask.png`).
- Seated pose on our bike checked in Blender with `tools/blender/rider_on_bike.py` (the approved arguments are in
  its header; picture `docs/rider_grip_approved.png`): legs solved analytically onto the pedals, back bent forward
  from the pelvis (no hollow back), hands on the hoods as on real photos (back of the hand outwards, horn between
  thumb and index finger, fingers closed until they touch hood, lever and bar), skin checked against the bike mesh.
- Known: the index fingertip reaches about 6 mm into the horn and the palm about 6 mm into the hood (glove
  thickness).
- In the game since 2026-11-24: `rider_on_bike.py bake=… mask=…` writes `Resources/FreeVeloRider.bytes` (approved
  pose as rest pose, Unity coordinates, 67 bones, LOD0 11.6k / LOD1 2.9k triangles, 1024 px texture whose alpha
  marks the jersey). `RiderSkin.cs` builds one SkinnedMeshRenderer per LOD, solves the legs onto the pedals every
  frame from `AvatarModel.Pose()` (ball of the foot on the cleat, ankling, knee forward), follows the "Rider" node
  when stopping with the hands kept on the hoods, and recolours the jersey per colour (one texture per colour,
  compressed at runtime to DXT1 or ETC: about 0.7 MB each instead of 5.3 MB; no visible difference in the Unity
  renders). Measured on the phones since 26 Nov 2026 (the perf line's `riders` time). `RiderAvatar` keeps only the generated bike's nodes when the bake is present.
- Render shots can now be placed in the rider's frame (`"rider": true`) and hold a crank angle (`"crank": 90`) and a
  head turn (`"look": 25`).
- Body motion (2026-11-24, approved by the owner): the pelvis rolls ±2.5° and turns ±1.5° with the pedal
  stroke (hip on the pushing side down and forward), spine and chest take most of it back, neck and head the rest;
  the head turns into bends (gaze about 25 m ahead from the curvature 12 m ahead, at most 30°, eased over 0.5 s); the
  arms follow by IK so the hands stay on the hoods. It fades in with pedalling and out when coasting or stopping.
- Out of the saddle (2026-11-24, approved by the owner): `RiderAvatar.UpdateStance` stands on climbs from
  7 % at 30–75 rpm and at least 80 % of FTP (sits again below 5.5 %, above 82 rpm or below 60 % of FTP) and sprints
  from twice FTP at 60 rpm or more (until under 1.5 × FTP); each stance holds at least 1.5 s, blends over 0.4 s.
  Other riders use their W/kg against 3.5 W/kg (their FTP is not sent). Standing: hips 18 cm up and 21 cm forward
  (sprint 14 / 28 cm), lowered so the legs still reach the pedal at the bottom of the stroke, then held at that
  height (bobbing with the stroke looked like too much up and down to the owner); the spine pitches
  until the arms are as long as in the approved pose; the bike rocks ±6° (sprint ±9°) about the tyre contact line,
  away from the pushing leg, and pedals, hoods, feet and hands go with it. Render shots: `"stance": 0/1/2`.
- Seated motion by power (28 Nov 2026): 0.5 × the approved rock when easy, 1 × at about 75 % of FTP, up to 1.5 ×
  hard (`RiderSkin.Apply` effort, eased over about 2 s; render shots: `"effort": 1.2`). Hands in the drops when
  sprinting were tried and left out (the hands kept the hoods' grip and did not wrap the bar); the hands stay on
  the hoods.

- No road-cycling mocap pack with seated, standing and sprint clips was found.
- Licences: Mixamo files and Asset Store assets may not be committed to a public repository.
  Checked 28 Nov 2026: a local Asset Store bike goes to `Assets/FreeVeloLocal/` (ignored); none is in the repository.
- 20 riders in a group do not need baked vertex animation: one skinned renderer per rider, about 25–35 bones at
  LOD0, about 15 at LOD1, the C# pose solver without an Animator, distant riders at half rate *(estimate)*.
- Verification without watching: unit tests on `Pose()` (foot-to-pedal distance, knee angle range), turntable
  renders at 60/90/110 rpm seated and standing, short recordings.

## 6. Phone performance

### What exists (verified)

- URP asset `Assets/Settings/Mobile_RPAsset.asset`: Forward, MSAA 4×, HDR, render scale 1.0, shadows 2048 px with
  2 cascades to 110 m, soft shadows, SRP Batcher on, GPU Resident Drawer off, no SSAO. Vulkan then GLES3, 60 fps
  target, linear fog 250–9000 m, texture streaming off.
- `WorldBuilder.LateUpdate`: every 5 m of camera travel it loops over all scenery chunks of the whole world and
  rebuilds every instance matrix (about 4 times a second at 80 km/h), then calls `Graphics.DrawMeshInstanced` per
  kind × variant × LOD × submesh every frame. No frustum or occlusion culling: everything within 380 m is
  submitted, including what is behind the rider. LOD0 instances cast shadows to 300 m although the shadow distance
  is 110 m. Materials are keyed by colour, which prevents atlasing.

**This rendering path must be reworked before textured models go in.**

**First step done (21 November 2026):** item matrices are computed once per chunk; the instance lists are rebuilt
when the camera moves 5 m or turns 6°, and take only chunks inside a frustum 25° wider than the camera's; outside it,
only items within the shadow distance are drawn, as shadow casters only; items beyond the shadow distance cast no
shadow; the baked-model lookups are cached. `PerfMonitor` writes one line a minute into the app log (average fps,
p95/p99/max frame time, CPU/GPU time via `FrameTimingManager` with Frame Timing Stats on, scenery instances and draw
calls, Android thermal status, battery). Still open: BatchRendererGroup or GPU Resident Drawer, atlasing.
**HLOD for the far scenery (24 Nov 2026):** the home grid's 100 m far chunks are merged into 400 m blocks
(`WorldBuilder.SceneryBlock`, one palette mesh each); a block replaces its up to 16 chunks while its centre is
beyond 1 km. Editor counts in the high view over the start valley: 196 scenery draws → 69 (55 chunks + 14 blocks).
The far mountain tiles (about 450 draws beyond 4 km) followed on 25 Nov 2026 as far and middle blocks (below).

**Measured on a OnePlus Nord 2 (21 November 2026, development build, standing in Lärchwald):** 28–33 fps, CPU 31–36 ms
and GPU 30–33 ms per frame, 2.5–3.1 M triangles, 2,500–7,300 draw calls, thermal none, about 1 % battery a minute;
start-up 9 s (scenery layout 5.1 s). The instanced scenery was only ~175 of the draw calls. Render shots now write a
breakdown next to each picture (`<name>.txt`: renderers, submeshes, triangles by name and distance). It showed the
far mountain tiles drawn with eight submeshes (one per ground cover) up to about 7 km (their textured level held to
a relative height of 0.06), and the far scenery chunks with one submesh per material. Second step, same day: the far
tiles have three levels — textured to about 2 km, then 64 m and 128 m meshes in one piece with the covers' average
colours (a palette texture); the far scenery chunks are one piece with a palette of the materials' colours, cast no
shadow and are culled beyond 4 km (layer 30). Editor counts: valley view 5,627 → 952 submeshes, village view
2,493 → 636. Measured again on the Nord 2: 1,070–1,640 draw calls, but still 34–35 fps with the GPU at 28–29 ms and
2.6 M triangles: the phone is bound by its GPU at the fixed settings (full resolution, 4× MSAA, HDR, soft 2048 px
shadows to 110 m, two cascades). Third step: graphics quality in Settings → App (`GraphicsQuality`, applied to a
runtime copy of the pipeline asset in the player only): low 70 % resolution, no MSAA, hard 1024 px shadows to 50 m,
one cascade; medium (default) 80 %, 2× MSAA, no HDR, hard 1024 px shadows to 70 m; high as before. Measured on the
Nord 2: medium 48–49 fps (GPU 19.5 ms), low 51–53 fps (GPU 17.5 ms), thermal none, about 0.5 % battery a minute;
start-up had grown to 11–12 s (scenery layout 7 s, far tiles 4.8 s). Fourth step: the layout's slowest parts run on
all cores (settling every item on the ground, the nature items per chunk: 1.9 s → 0.4 s on a PC, same result), the
far tiles sample the mountain once on their finest grid for all three levels, and they are computed after the
layout instead of beside it (they read its fields and levelled plots, which it was still changing). The start-up
line in the log now lists the layout's steps. Far tile meshes are prepared as ready arrays in the background (start
on the Nord 2: 11–12 s → 7.8 s). Low now holds a fixed 30 fps (it averaged 52–54 but jumped between 60 and 30).
Owner's decision, same day: only two tiers, high (the default) and low; medium is gone (a stored medium counts as
high). `AutoQuality` watches high after the first 20 s of a running world: below 45 fps on average over 30 s it
switches to low, says so (toast and log line) and remembers it; if the rider then chooses high again by hand, it
stays high.

**Measured 25 Nov 2026 (build with the new rider, grass as cards, wind, clouds, smoke, rails, kerbs):**
- Xiaomi 2602DPT53G (Android 16), high: 59 fps, CPU 17 ms, GPU 13 ms; start-up 19.6 s, but at 3 % battery
  (every step about three times the OnePlus's – most likely battery saving).
- OnePlus Nord 2, low (dropped there by AutoQuality): a fixed 30 fps just held, CPU 33.7 ms, **GPU 30 ms** (21 Nov:
  17.5 ms on low); start-up 7.0 s (was 7.6 s).
- Response: low is now a lite mode – no grass, no wind (strength 0, the shader skips its work), no cloud cookie, no
  chimney smoke (`AppSettings.Lite`; switches during a ride with the quality). High is unchanged.
  `AppSettings.Quality` is cached (it was a PlayerPrefs call several times a frame). The perf line in the app log
  now adds `CPU ms/frame [grass, scenery (incl. streaming), streaming, riders, smoke, hud]` (birds until they were removed) (`PerfTimes`).

**High optimised (owner's choice of 1–3, 25 Nov 2026):**
1. Dynamic resolution on high (`DynamicResolution`): the render scale goes down in 5 % steps to 80 % while the
   GPU needs more than 15 ms a frame (1 s average) and back up below 11.5 ms; phones that keep up stay at 100 %.
   The perf line shows the scale. Player only (the editor keeps the asset).
2. Edge smoothing on high 4× → 2× MSAA.
3. Far mountain blocks: the 128 m level of 4 × 4 far tiles merged (`FarBlock`), drawn instead of the tiles while the
   block's nearest edge is beyond 7.5 km (where every tile shows that level anyway). High view over the start
   valley: mountain draws beyond 4 km 489 → 197 (171 tiles + 26 blocks), renderers in all 859 → 554, triangles
   about the same.
Not done (owner): shadows to 80 m, high at 30 fps for slower phones, HDR off, a shorter tree detail range.

**Mobile best practices (owner's choice of 1–4, 25 Nov 2026):**
1. Android "Optimized Frame Pacing" (Swappy) on, kept on by the editor script `FreeVeloPlayerSettings`.
2. 30 fps outside a ride (menus, summary, loading); riding 60 on high, 30 on low.
3. Generated textures compressed on the GPU after making them (`TextureFactory.CompressForGpu`: ground, roads,
   field rows and surface details RGB → DXT1/ETC, an eighth of the memory; normal maps and grass cards RGBA →
   DXT5/ETC2, a quarter).
4. Per-frame garbage removed: grass (stopwatch, piece clean-up every 2 s with a reused list, reused queue list),
   the power averages (LINQ on every sample), the group riders' set and list.
5. Simple Lit for every matte material (smoothness below 0.5, not foliage): compared with Lit in renders
   (`RenderShots/out/compare_*.png`) the mean pixel difference was 3–7 of 255, at most 18 % of the pixels by more
   than 12 (the street view; asphalt a little lighter). The owner chose it (25 Nov 2026). Templates
   `Resources/FreeVeloSimpleLit(.Normal).mat` keep the shader and its `_NORMALMAP` variant in the build; water,
   galvanised steel and the wind/grass materials stay on Lit.
6. Fewer draws without losing detail (26 Nov 2026, after the OnePlus benchmark): the mountain forest's trees had
   random variants 0–96 and split into up to 97 instance groups (forest climb: 1,353 trees in 1,364 calls → 107);
   far tiles between the textured level and the far blocks are merged 2 × 2 at their 64 m level (middle blocks,
   `MidBlockRadiusAtBias1` 1,950 m × lodBias); the bike is one mesh per moving part with a shared colour /
   metallic / smoothness palette (`Resources/FreeVeloLitPalette.mat`, 32 renderers → 6; renders before/after differ
   by 0.3 of 255 on average). Start view: 554 → 364 renderers.
7. Tree impostors (owner's request, 26–28 Nov 2026): beyond `TreeDetailRadius` (130 m) trees are one upright quad
   (`TreeImpostors`, `Shaders/FreeVeloImpostor.shader`) instead of their middle model. The full-detail tree is
   rendered at run time, one variant per frame when first needed, from 8 sides into a 1024 × 256 atlas (albedo
   DXT5/ETC2 with raised mipmap alpha, object-space normals DXT1/ETC; `FreeVeloImpostorBake.shader`), lit by sun
   and sky in the shader, the two nearest views blended; no shadows (beyond the shadow distance). Edge colours and
   normals are grown into the empty pixels (a light rim showed on the phone before). Forest climb: about 300k
   fewer triangles. On low the full-detail range is 90 m (owner, 28 Nov 2026, after the OnePlus needed 33–36 ms
   of GPU time in the forest at km 1.1: half the scenery triangles there, no visible difference); high keeps 130 m.
   Since 28 Nov also beyond 380 m (owner's request): the far scenery meshes of chunks and 400 m
   blocks get a second submesh with one quad per tree (foot in the position, corner / layer + turn / frame UV in
   UV0–2, `Shaders/FreeVeloImpostorFar.shader`), all variants in one texture array at half resolution (from the
   baked atlases' second mipmap on, `TreeImpostors.FillFarLayer`, up to 32 variants); no more cone-shaped far
   trees and no seam at 380 m. Views on the Alm round: 60–160k fewer triangles, about 15–30 more draws (the second
   submesh). Devices without texture arrays or texture copies keep the palette trees. Render shots: `"almM": 1300` places the rider on the Alm round; empty files
   `RenderShots/noimpostors` / `nosimplelit` / `impostors` (dump atlases) for comparisons. The dark stepped band on
   the Alm round's first kilometre was fixed on 28 Nov 2026 (item 8).
8. 28 Nov 2026: grass instance lists are rebuilt only after 0.4 m or 4° of camera change (selected with a view 12°
   wider) and the fading tufts reuse a prepared matrix (grass CPU 1.3–1.5 → 0.8–1.0 ms a frame in the editor);
   HUD styles are made once per variant (`Theme.With`); mountain streaming without LINQ.
   Look fixes: the dark stepped band beside the Alm road was rock cover on the road's cutting (no rock on road banks
   below the treeline now, `MountainLook.Ground`); the 123 fields outside the home grid are drawn as patches
   (within 450 m) instead of only stepped ground cells.
9. Thermal-aware quality (28 Nov 2026, `ThermalGuard` in `GraphicsQuality.cs`): every 5 s Android's thermal
   status and (Android 11+) headroom; warm (moderate / 0.85) → high without MSAA, shadows to 70 m, at most 85 %
   resolution, low at 60 %; hot (severe / 0.95) → low's settings at 30 fps even on high; up at once, down after 60 s;
   logged, shown in the perf line; AutoQuality does not judge meanwhile.
10. Far buildings from their own models (owner, 29 Nov 2026, after the line-up renders showed the coded far
   houses quite unlike the Tripo ones): the far level (300–380 m, instanced) and the merged far scenery use the
   building's middle-distance mesh with one flat colour per triangle, sampled from its Tripo texture
   (`WorldBuilder.FarBuilding`), in the far palette (now 64 × 64: the WorldMaterials, then sampled colours, 5 bits
   a channel). Still one material per far chunk. Editor benchmark: GPU time the same as with the coded far houses
   (A/B with an empty `RenderShots/oldfar` file). Render shots: `"lineup": "Farmhouse", "variant": 0` shows a
   model's levels side by side.
The HUD left IMGUI on 9 Dec 2026 (section 10). Other practices noted, not done: GPU Resident Drawer (needs Vulkan and Forward+). Note: the editor uses the "PC" quality level (lodBias 2),
the phones "Mobile" (lodBias 1), so editor triangle counts are higher than on the phone.

### Budget for 60 fps on a mid-range phone *(estimate)*

| Item | Budget |
|---|---|
| Triangles per frame | 400k total: terrain 100k, trees 150k, buildings 60k, rider/road/props 50k, shadows 40k |
| Draw calls | 200 or fewer (SetPass under 60) |
| Trees 0–80 m | up to 150 at 1.5–3k triangles |
| Trees 80–400 m | up to 2,000 impostors at 8–24 triangles |
| Trees beyond 400 m | merged billboards, about 2 triangles each |
| Houses | LOD0 3–5k, LOD1 800, LOD2 100–150 triangles; village HLOD beyond 300 m |
| Textures | tree and house atlases 2k, terrain layers 1k × 4, props 1k; 250 MB or less in total (ASTC 6×6) |
| Shadow distance | 70 m |

Thermals are the real limit: use about 60 % of the frame time so the phone holds it for an hour.

### Techniques

- Cheap and effective: tonemapping with a colour LUT, height and distance fog tinted towards the sun, gradient
  sky, baked or vertex AO instead of SSAO, one atlas material per asset family, 2× MSAA instead of 4×.
- Shadows: one directional light, 2 cascades, 2048 px (1024 on low), 60–80 m.
- Trees: opaque stylised canopies instead of leaf cards, impostors at distance, dithered LOD cross-fade.
- Terrain: 4-layer splat, triplanar only on cliffs. Grass: instanced, within 40–60 m, no shadows.
- Avoid: SSAO, depth of field, motion blur, the opaque texture, extra cameras.
- Architecture: precompute matrices per chunk once and frustum-cull chunks; then either BatchRendererGroup (works
  on GLES budget devices) or pooled GameObjects with LODGroups under GPU Resident Drawer (needs Forward+ and
  Vulkan, so keep a fallback). Bake far chunks and village HLODs offline; load models per region; mipmap streaming.
- Quality tiers: low (30 fps, render scale 0.7, no or one shadow cascade, tree mesh radius 50 m), medium (the
  table), high (render scale 1.0, shadows to 110 m, bloom, grass).
- Measuring on the device: extend the in-app log (shareable via "Share log") with average and 95th/99th-percentile
  frame time per minute, CPU/GPU split (`FrameTimingManager`), thermal status and battery drop over a 60-minute
  ride. Unity Profiler and Frame Debugger over adb for details.

## 7. Game logic: the world contract

### Source of truth (verified)

- `WorldMap.Generate(seed)` is the whole gameplay world: pure data, never reads `Terrain`. Graph and centre lines
  (`RoadNode`, `RoadEdge` with `X/Z/E/D`), elevations (`SetElevations`), climbs as exact GPX copies, bridges
  (`LiftBridges` raises `RoadEdge.E`), routes (`BuildRoute`, `ClimbLoop`, `NetworkPath`), `Cornering`,
  `KeepTogetherGroup`.
- The ride uses only `Route.Sample().GradePercent`, `Cornering.StepLimit`, `Path.Update`, `UpdateClimb`.
- Terrain is derived from the roads, not the reverse.
- The server builds the routes itself (`LobbySession`); there is no world or protocol version check.

### Couplings to respect

- Rider and camera come from `Route.Sample`; the camera is clamped by `Terrain.Height`.
- `RoadEdge.Width` (6.5 / 4.0 m) is used by road meshes, bridges, summit signs, terrain carving and `RoadCap`;
  group-ride lanes (`GroupAvatars`) assume it.
- `JunctionCorners.Build` feeds both the terrain and the paving.
- `RoadCap` and `DrawnHeight` encode the ground mesh cell sizes (4/8/16 m).
- Building outlines drive the ground pads and the blocked cells.
- Signs and HUD share node and climb names.
- The terrain cache: `Terrain.FormatVersion` and `Fingerprint`. Pads and scenery are regenerated at each start;
  the maypole depends on the date.

### Safe and unsafe

- **Breaks the logic:** road tools or Unity splines as road authority, hand-sculpted terrain, real-world elevation
  data, resampling the climbs.
- **Risky:** a Unity Terrain object (cannot hold hairpin cuts); hand-placed prefabs in the editor (bypass the
  placement checks and tests).
- **Safe:** new materials and shaders, a prefab per scenery kind/variant, instancing and LODs, a rigged rider,
  decorative meshes generated along roads.

### Architecture

- Core contract (frozen): `WorldMap`, `Route`, `NetworkPath`, `Cornering`, `ClimbData`, `Bridge`,
  `JunctionCorners`, `Terrain.Height`, `SceneryItem` (kind, variant, position, rotation).
- Add `WorldMap.ContractVersion` with a hash of all road data, sent in the lobby handshake.
- Unity: a `SceneryCatalog` mapping (kind, variant) to prefab, LODs and materials; the coded models stay as a
  fallback until every kind is covered.
- Footprints and anchors flow back into the core as checked-in data with their own `CatalogVersion`.
- The road mesh stays procedural (better profile, texture, markings). Guard rails, kerbs, retaining walls and
  bridge parapets are modular pieces instanced along edges from a core `RoadFurniture` list. Tunnels: later.

### Tests to add before changing anything

1. Golden hash of all edges' `X/Z/E`, node names and lengths.
2. Golden length, ascent and climbs for every built-in route.
3. Golden `Terrain.Fingerprint` tied to `FormatVersion`.
4. Golden `NetworkPath.Options` per junction (turn order and names).
5. Footprint test: every catalogue entry fits its core outline; no road furniture within lane reach of a centre
   line.
6. Scenery layout hash for a fixed date.
7. A play-mode check: a ray cast down at route samples hits the road; the camera stays above ground.
8. Server/client contract-version mismatch test.

**Done (24 Nov 2026):** 1 and 2 (`WorldContractTests`), and the world version: `WorldContract.Version` in the core
("2-" + the first 12 hex digits of the road hash; `RideLogicVersion` is raised by hand when route distances,
curvature, cornering or Keep Together change without the roads changing). The app sends it as `X-FreeVelo-World`
with every request; the server refuses creating or joining a group ride for another version (409
`world_mismatch`, the app says to update), apps without the header still pass; `/health` shows the server's
version. Tests: `WorldContractTests.WorldVersionIsKnown`, `LobbyTests.AppWithAnotherWorldVersionIsRefused`.

## 8. Order of work

1. **Safety net:** the golden tests (section 7) and the "nothing floats" invariant suite with audit renders
   (section 4).
2. **Vertical slice of Lärchwald:** one textured house, one tree type, ground and road materials, lighting, the
   new plot placement, the rider's body motion. The owner judges this before anything is scaled up.
3. **Rendering path:** the rework for phones (section 6), measured on the owner's device.
4. **Roll-out:** nature, then buildings, then road furniture, then the skinned rider.

Each step leaves the road data untouched, so the app stays shippable throughout.

## 9. Render shots from the real Unity (in daily use since 18 November 2026)

So that the look can be checked without screenshots going back and forth:

- `unity/FreeVelo/Assets/FreeVelo/Editor/FreeVeloRenderShots.cs`: when `RenderShots/request.json` appears next to
  the `Assets` folder, the editor enters play mode and leaves it when `RenderShots/done.json` is written. Menu:
  FreeVelo → Render shots now. Command line with the editor closed (Unity Hub has to be running, it provides the licence):
  `Unity -projectPath unity/FreeVelo -executeMethod FreeVelo.EditorTools.FreeVeloRenderShots.RenderBatch`
  (opens the editor and closes it again; not with `-batchmode`: `WaitForEndOfFrame` never continues there, so the run hangs
  at the first picture).
- `Scripts/App/ShotRunner.cs` (editor only): waits for the world, puts the game camera at each view
  (`FreeVeloApp.CameraOverride`), waits until the streaming settles (`WorldBuilder.IsStreaming`), writes
  `RenderShots/out/<name>.png` without the HUD.
- `tools/FreeVelo.ModelPreview -- --shots <file>` writes 13 standard views (start from four sides and above,
  Lärchwald street, forest road, Kirchbach junction, climb start, house, inn, church, farm).
- `RenderShots/` is git-ignored.

**Status:** works hands-free with the owner's open editor (it waits while the owner is in play mode; an empty
`RenderShots/refresh` file only refreshes and recompiles). Shots can be placed in the rider's frame, hold a crank
angle, stance or head turn, and record frame sequences for videos; each picture gets a `<name>.txt` breakdown.
Rebuilding the core DLLs in Release while the owner is in play mode recompiles Unity mid-play and floods the log
with NullReferenceExceptions in the HUD (seen 24 Nov) – check for play mode first.

**To set up:** on the PC with Unity, add the repository folder in the Claude desktop app (Settings → Claude Code →
Remote Control), open the project so it compiles the scripts, keep both running. The feature is not available to
everyone yet. Fallbacks: trigger the renders with the menu item and send the pictures; or GitHub Actions with
GameCI (slower, software rendering, and licence activation for Unity Personal is uncertain).

Still only measurable on the phone: frame rate, heat and battery.

## 10. Open questions and to-dos

- ~~Final yes to stylised realism~~ - confirmed by the owner, 28 Nov 2026.
- ~~Which AI generator~~: Tripo (decided 18 November 2026, section 3a).
- ~~Houses: C# generator or Blender script~~: Tripo with its own texture (decided 18 November 2026).
- ~~Whether the Remote Control folder sharing works on the owner's PC~~ - render shots run hands-free through the
  owner's open editor (section 9).
- Menu HUD without IMGUI: started 29 Nov 2026 with the settings as the pilot on UI Toolkit (`UiPanel`, `Kit`,
  `Resources/UI/FreeVelo.uss`, `HudSettings.cs`): sizes in dp (body text 16 dp instead of about 11 dp on a
  phone), flexbox layout, a text-size setting, `UiLayoutCheck` for overflow, render shots with `"ui": [...]`
  at phone size. Later the same day all menus followed (`HudMenu.cs`: rail and pages; `HudHomePage`,
  `HudGroupPage`, `HudWorkouts`, `HudTrainingPage` with ride detail, `HudDevices`); charts are drawn with
  `Painter2D` (`Kit.Canvas`). The ride summary (`HudSummary.cs`) and the workout editor
  (`WorkoutEditorView.cs`, timeline drawn with `Painter2D`, labels and grips as elements over it) followed as
  full-screen views without the rail (render shots: pages `"summary"` and `"editor"`). On 9 Dec 2026 the rest
  followed (Unity calls IMGUI a legacy system not meant for runtime UI): the ride screen (`HudRide.cs`: built
  once per ride, texts written only when their rounded value changes, profiles drawn with `Painter2D` as a few
  filled shapes and only when they would look different, name tags and emojis moved by transform) and the
  overlays (`HudOverlays.cs`: loading screen, benchmark card, friend requests, toasts). No `OnGUI` is left;
  `Ui.cs` keeps only colours, icon textures, the toast message and time formats. Written without Unity in the
  cloud session (compile-checked against Unity reference assemblies). 10 Dec 2026: compiled in the editor and
  checked with render shots of the ride states (solo, workout, climb, junction, end dialog; phone and tablet; text
  sizes; group ride with made-up riders; see UI_LAYOUT.md), five layout bugs fixed. Still to do: compare a phone
  ride's perf lines with one before the change (the total CPU time; the `hud` time now covers only the HUD's own
  updates, UI Toolkit's layout and drawing run in the panel's update).
  10 Dec 2026, first phone rides with it: 59-60 fps, GPU 14.3-14.8 ms, `hud` 0.1 ms. The old "CPU" figure was
  the whole frame including the wait for the display (16.7 ms at a locked 60 fps), so it could not show the
  change; the perf line now adds `[main … render …]`, the work of each thread. The comparison needs a ride with
  that line.
- Still open (9 Dec 2026): the editor's drag & drop and the scrolling pages tried by touch on a phone, the
  new ride screen on a phone and in a real group ride (see above), the owner's camera-feel verdict
  from a real ride, the far buildings tested on the phones; set aside: `PlotPlanner` (section 4), GPU Resident
  Drawer / BatchRendererGroup / atlasing, tunnels.
- ~~The Asset Store bike in `Resources/FreeVeloBicycle` and the public repository~~ - checked 28 Nov 2026: no
  Asset Store bike is installed or was ever committed (git history); the game's bike is the generated one.
  `FreeVelo → Use selected prefab as bicycle` would put one into `Assets/FreeVeloLocal/` (ignored by `.gitignore`).
- ~~TODO: replace the Alpine house properly~~ - done 19 Nov 2026 with the 2D-first workflow (section 3b, 8): front
  render of candidate B -> four views -> funnels, gable lantern and the corner flower boxes removed with
  edit-multiview -> multiview-to-model; approved by the owner. The check leaves only 2 open edges and 1 inside-out
  face, not visible in the Unity renders from front, back and street. Credits for the whole house: 10 views,
  3 x 20 edits (one repeat, one more try), 2 x 30 models = 130.

## 11. Notes from the FTP test of 11 November 2026 (to pick up with the overhaul)

- **Start-up on the phone took 8.2 s** (log: world generated 2.8 s, scenery layout 3.1 s, scene build 2.3 s).
  - The world was generated instead of loaded. Fixed: a generated world is now always saved for the next start
    (before, a bundled world that did not fit the map meant generating at every start). Check that the next log
    says "world loaded".
  - Scenery layout: village and farm placement and the levelling of building plots have grown to about 0.5 s on a
    PC, several times that on a phone. A spatial lookup for the building pads is in; the rest belongs to the
    `PlotPlanner` redesign (section 4). Options: faster placement (spatial index for footprints and lanes), or
    baking the layout like the terrain (keyed by the map fingerprint; date-dependent items stay at runtime).
- **Start-up, 25 Nov 2026** (phone log of 24 Nov: background 4.1 s = world 0.2, layout 1.8, far tiles 2.1; scene
  build 3.5 s, of it mountain 1.8). Baking the layout like the terrain was looked at and left: the layout changes
  the terrain (pads) and is queried all ride long, and caching the far tiles would be over 100 MB. Instead:
  - guard rails and kerbs: the cheap test first, roads on all cores (layout on a PC: rails 140 → 35 ms);
  - far tiles: the textured 32 m level (about 70 % of their work) only within 2.6 km of the start; the others get
    it in the background when the rider comes within 2.6 km (`WorldBuilder.FineTileRadius`, two at a time);
  - yards/paths and lanes: their heights (a road search per point) on all cores (PC: surfaces 605 → 113 ms);
  - the build line in the log now names each step (roads, rails+kerbs, bridges+water, fields, scenery, mountain
    [tiles, signs, lanes, surfaces]). PC main thread: about 2.9 → 2.3 s. Not yet measured on the phone.
- **Recording in the background works:** during the test the rider watched a video in another app for about
  8 minutes and had the phone locked for 2 minutes. The FIT file lost only about 15 s in total (10 gaps of 2–4 s at
  the moments of switching; the log shows "Background: N trainer commands scheduled" there). Left as it is.
  10 Dec 2026: those gaps came from Unity's frames stalling while the screen is made again (on leaving and on
  coming back): the ride stepped by the frame's delta, capped at 0.25 s, so a stall of 2-3 s was lost. The ride
  now steps by the wall clock and catches up longer gaps second by second; on return the log says
  "Background: back after N s, M ticks, last step X s ago" (M near 4 per second means the ticks ran). The perf
  line no longer counts the time away as one frame (its "max" was the time in the background).
- **Valley round:** now completely flat (all valley villages at 627 m, no waves, bridges without ramps). The road
  network changed, so the terrain is regenerated once and the server must run the same version (it builds the
  routes itself).

## 12. Sources

Art direction and assets
- https://forums.unrealengine.com/t/megascans-license/2081542
- https://unity.com/legal/as-terms
- https://forum.unity.com/threads/what-kind-of-license-can-be-used-to-protect-assets-purchased-from-the-asset-store-in-a-public-repo.1189066/
- https://assetstore.unity.com/packages/3d/environments/landscapes/polygon-alpine-mountain-nature-biomes-3d-environment-art-by-synt-271620
- https://docs.meshy.ai/api/pricing
- https://costbench.com/software/ai-3d-generation/tripo-ai/
- https://huggingface.co/tencent/Hunyuan3D-2/blob/main/LICENSE
- https://www.strayspark.studio/blog/generative-3d-tools-comparison-meshy-rodin-tripo-csm-2026
- https://www.3daistudio.com/3d-generator-ai-comparison-alternatives-guide/best-text-to-3d-generators-2026
- https://wavect.io/blog/ai-3d-model-generators-game-development-2026.md
- https://mcpservers.org/fr/servers/ahujasid/blender-mcp

Integration
- https://www.guerrilla-games.com/media/News/Files/GDC2017_VanMuijden_GPUBasedProceduralPlacementInHorizonZeroDawn.pdf
- https://www.guerrilla-games.com/read/gpu-based-procedural-placement-in-horizon-zero-dawn
- https://gdcvault.com/play/1024029/
- https://80.lv/articles/procedural-technology-in-ghost-recon-wildlands/
- https://forums.unrealengine.com/t/terrain-mesh-normal-blending-with-virtual-textures-guide/135471
- https://github.com/unitycoder/TerrainHeightBlend-Shader
- https://docs.blender.org/manual/en/dev/addons/scene_gltf2.html
- https://docs.unity3d.com/Packages/com.unity.cloud.gltfast@6.8/manual/features.html

Animation
- https://zwiftinsider.com/stand-up
- https://zwiftinsider.com/sprinting-update/
- https://zwiftinsider.com/rider-hand-position
- https://community.adobe.com/questions-696/mixamo-faq-licensing-royalties-ownership-eula-and-tos-589400
- https://blog.unity.com/engine-platform/animation-instancing-for-skinnedmeshrenderer
- https://unity.com/blog/rendering-at-scale-efficient-strategies-for-massive-object-counts

Performance
- https://docs.unity3d.com/6000.3/Documentation/Manual/urp/gpu-resident-drawer.html
- https://docs.unity3d.com/Manual/urp/gpu-resident-drawer-performance.html
- https://docs.unity3d.com/Manual/urp/configure-for-better-performance.html
- https://unity.com/resources/mobile-xr-web-game-performance-optimization-unity-6
- https://docs.unity3d.com/ScriptReference/Graphics.DrawMeshInstanced.html
- https://unity.com/blog/engine-platform/batchrenderergroup-sample-high-frame-rate-on-budget-devices
- https://documentation-service.arm.com/static/67a62b17091bfc3e0a947695
- https://forums.zwift.com/t/android-graphics-are-meh/644116

Unity in CI (fallback for render shots)
- https://discussions.unity.com/t/unity-no-longer-supports-manual-activation-of-personal-licenses/926760
- https://dev.to/ankursheel/workaround-for-unity-personal-license-manual-activation-not-supported-49j2
- https://www.github.com/game-ci/unity-license-activate
