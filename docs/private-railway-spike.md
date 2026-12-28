# Private Railway Proposal — technical spike

Branch: `feature/private-railway-preview-spike`
Status: **spike.** Offline domain loop plus an in-game ghost-preview overlay
(compile-verified 2026-12-28, see below; not yet verified in game). Nothing constructs anything yet. All numbers
and formulas are transparent spike illustrations, not balance decisions.

> **Two lines of work exist — read this first.** On 2026-12-28 the user
> showed a screenshot of a local build, **AURORA / PRIVATE RAILWAY 0.0.6**,
> already running in CS2 (game 1.7.0f1) with a LAND OFFICE panel: parcel
> selection at the crosshair (128 m × 128 m plots), a sold parcel with
> proceeds, tender offers from three companies (station+housing,
> station+retail, depot+industry), offer review/decline, and a yellow ghost
> quadrilateral outlining the parcel on the map. That local build is AHEAD
> of this repo: it has real parcel selection, tenders and in-game ghost
> outlines, none of which exist here yet. This repo spike is the offline
> domain layer (proposal generator/review/consent) plus a route/station/
> depot ghost overlay, compile-verified against the user's CS2 1.7.0f1
> Managed DLLs, waiting to be verified in game and aligned with the
> local build. **Next step before more features: sync the user's local 0.0.6
> source into this repo** so the two lines merge instead of diverging. The
> user's Windows machine already has the toolchain (Unity Editor
> 2022.3.62f2, .NET SDK 9.0.321, Node 22.21.0, Visual Studio detected).

## Concept (from the design draft)

Cities: Skylines II Japanese-style private-railway mod. The player is not an
all-powerful mayor and not the railway president; the player chairs the
land-stakeholder meeting. A private railway company AI submits a complete
**Preview Proposal** — route, buildings, depot, structures, station placement,
depot location, fares, headway, costs, land-acquisition state — and the
player approves, approves with conditions, sends it back for revision, or
rejects it. Only after approval would construction begin.

The opening problem (a blank map has no citizens, owners, or demand) is
solved by building from the **map boundary**: beyond the boundary is the
metropolis. The playable map is its suburban frontier; the line enters from
the boundary gateway and extends inward through farmland and villages whose
land already has owners.

## Architecture audit and chosen seam

Existing repo (CS2MCP fork):

- `CS2MCP.Bridge/` — C# in-game mod. `BridgeToolSystem`,
  `BridgeRoadToolSystem`, `BridgeTransitToolSystem` drive the game's native
  definition/validation/apply pipelines (`CreateDefinitions.cs`), so
  programmatic construction of networks, buildings, stops and lines already
  exists. It references `Game.dll` etc. from a local CS2 install and cannot
  build on a machine without the game.
- `mcp-server/` — TypeScript MCP server translating tool calls into bridge
  HTTP requests. Builds and tests offline with Node.
- `tests/` — a C# grid-validation test plus a PowerShell regression script.

Chosen seam for this spike: add a **pure domain layer** that does not touch
existing tool behaviour.

| Piece | Location | Game-dependent? |
| --- | --- | --- |
| Proposal model, generator, review actions, consent check | `mcp-server/src/private-railway.ts` | No — pure TypeScript |
| MCP tools `cs2_private_railway_preview` / `cs2_private_railway_review` | `mcp-server/src/index.ts` | No — offline, in-memory store, never calls the bridge |
| Mirrored C# pure model + rules | `CS2MCP.Bridge/PrivateRailwayProposal.cs` | No Game/Unity references; compiles with the bridge on a machine that has CS2 |
| Ghost payload builder + validation | `mcp-server/src/private-railway.ts` (`buildGhostPayload`) | No — pure TypeScript |
| MCP tools `cs2_private_railway_ghost_show` / `_ghost_clear` | `mcp-server/src/index.ts` | POSTs geometry to the bridge; clear error if unreachable |
| Ghost overlay system | `CS2MCP.Bridge/PrivateRailwayGhostPreviewSystem.cs` | Yes — `Game.Rendering.OverlayRenderSystem`, registered at `SystemUpdatePhase.Rendering` |
| Ghost endpoints `/private-railway/ghost/show|clear` | `CS2MCP.Bridge/RequestHandlers.PrivateRailway.cs` | Yes — validates JSON payload, hands geometry to the overlay system |
| Tests | `mcp-server/test/private-railway.test.mjs` | No |

## What is implemented

- `PrivateRailwayProposal`: company, boundary anchor (direction, gateway
  coordinate, inward vector), route segments with structure type
  (surface / elevated / tunnel / bridge / level-crossing), stations
  (position, name, entrances, platforms, distance from boundary), depot
  (position, area, noise mitigation), buildings, fare table (base fare,
  per-km, fare to each station, monthly pass), headway, cost breakdown
  (civil works, stations, depot, land acquisition, clearing compensation,
  rolling stock, mitigation), land-acquisition state, stakeholder support,
  version, status (`draft` / `preview` / `approved` / `rejected` /
  `revision-requested`).
- Deterministic generator: seeded PRNG, line enters from the chosen boundary,
  3–6 stations at 900–1,400 m spacing, depot beyond the terminus. Same seed
  → identical proposal (tested).
- Transparent formulas, e.g. fare = 160 + 18/km rounded to 10 credits;
  civil cost per km by structure type; clearing compensation is charged
  separately from land purchase because buying title is not buying vacant
  possession.
- Review actions: `approve` / `reject` / `request-revision` with preset
  conditions (`station-shift`, `elevated-instead-of-level-crossing`,
  `depot-noise-mitigation`, `fare-cap`, `add-station-entrance`). A revision
  returns the next version with a human-readable diff summary (cost and
  terminus fare before/after) and updated stakeholder support.
- Dual consent threshold as a design proposal: approval is blocked unless
  consenting owners **and** consenting land area are each at least 2/3.

## How to run / test

```bash
cd mcp-server
npm install
npm test        # builds, then node --test test/*.test.mjs
npm run build   # tsc only
```

The two MCP tools work without the game running (they never contact the
bridge): call `cs2_private_railway_preview`, then
`cs2_private_railway_review` with the returned proposal id.

C# bridge build (requires a local Cities: Skylines II install):

```powershell
dotnet build CS2MCP.Bridge\CS2MCP.Bridge.csproj
```

## Ghost preview (this spike)

`cs2_private_railway_ghost_show` sends the proposal geometry to the bridge,
which redraws it every frame as overlay primitives — no entities are
created, no definitions applied, nothing written to the save; clearing (or
loading another save) removes it completely.

- Route segments coloured by structure: surface green, elevated yellow,
  tunnel purple dashed, bridge blue, level-crossing red dashed.
- Stations as cyan footprint boxes with an entrance circle each; depot as an
  orange square sized by area (green edge when noise mitigation applies);
  station buildings as magenta footprint boxes; white circle at the boundary
  gateway.
- Coordinates are proposal x/z in world metres; y is sampled from terrain
  (`TerrainUtils.SampleHeight`, as in `RequestHandlers.Build.cs`) plus a
  per-structure offset (elevated/bridge +12 m, tunnel −12 m).
- Rendering API: `Game.Rendering.OverlayRenderSystem.GetBuffer(out
  JobHandle)`, `Buffer.DrawLine/DrawDashedLine/DrawCircle`,
  `AddBufferWriter` — the game's own overlay mechanism (area borders,
  building lots). This repo had no prior overlay usage; names/signatures
  were verified against the public modding guide
  (ps1ke.github.io/Cities-Skylines-2-Modding-Guide, Game/Rendering/
  OverlayRenderSystem and Game/Rendering/Buffer). Registered at
  `SystemUpdatePhase.Rendering` so it submits with the game's overlay
  renderers.
- Compile-verified 2026-12-28 (see below). Whether overlay lines keep
  their y offset or are projected flat onto terrain is still unverified
  in-game.

### Verify on Windows (user machine, toolchain already installed)

```powershell
git checkout feature/private-railway-preview-spike
dotnet build CS2MCP.Bridge\CS2MCP.Bridge.csproj
# post-build target deploys CS2MCP.dll to
# %LOCALAPPDATA%Low\Colossal Order\Cities Skylines II\Mods\CS2MCP
# (set CS2_PATH if the game install is not auto-detected)
cd mcp-server; npm install; npm test
```

Then: launch CS2, enable the CS2MCP mod, load a city, and via the MCP
client call `cs2_private_railway_preview`, then
`cs2_private_railway_ghost_show` with the proposal id. Expect the coloured
route ghost entering from the map boundary; `cs2_private_railway_ghost_clear`
removes it. If the build fails on overlay API names, the fix belongs in
`PrivateRailwayGhostPreviewSystem.cs` only.

## In-game review panel (this spike)

The stakeholder-review panel now exists in game, drawn with Unity IMGUI
(`PrivateRailwayReviewPanel`, a MonoBehaviour hosted like
`ScreenshotRunner`; created by `PrivateRailwayReviewUISystem` at
`SystemUpdatePhase.UIUpdate`). IMGUI is the least invasive route — no
cohtml/Game.UI assets — and matches the user's local 0.0.6 land-office
panel. Labels are English because the default IMGUI font has no CJK
glyphs. Two new csproj references: `UnityEngine.IMGUIModule` and
`UnityEngine.InputLegacyModule` (both ship in the game's Managed folder).

- **Toggle: Ctrl+Shift+P** (no vanilla CS2 binding uses this chord).
- The demo proposal is generated in C# (`PrivateRailwayReview.
  CreateDemoProposal`, mirroring the TS formulas), so the panel works
  without the MCP server: Aurora Electric Railway (demo), five stations
  entering from the north boundary gateway, depot beyond the terminus.
- Panel shows company, version/status, route length, stations with
  distance/fare/entrances, depot area, headways, cost breakdown (civil
  works, stations, depot, land acquisition, clearing compensation,
  rolling stock, mitigation, total), parcels secured, affected
  households/shops, and the dual consent ratios with pass/fail reason.
- Buttons: **Show ghost / Clear ghost** (drives the existing overlay
  system), **Reset demo**, **Approve**, **Approve with conditions**
  (checked conditions are imposed first), **Request revision** (checked
  conditions produce the next version plus a diff summary in the review
  log; the ghost refreshes if showing), **Reject** (also clears ghost).
- Owner consent starts at 61.0% (below 2/3) while land area is 72.0%, so
  both Approve buttons start disabled with the reason shown. A revision
  round raises owner consent by 8 points (spike negotiation rule), which
  unlocks approval — the full blocked → revised → approvable loop is
  visible in one sitting.
- Compile-verified 2026-12-28 (0 warnings, 0 errors, same VM setup as
  below). **Not yet verified in game**: panel rendering, the Ctrl+Shift+P
  chord against the game's input handling, IMGUI mouse interaction over
  the cohtml UI, and ghost display from the panel button.

## What is NOT done (honest list)

- **Not merged with the local 0.0.6 build** (land office, parcel selection,
  tenders, parcel ghost). Overlap: both draw ghost outlines in-game.
  Gap here: no parcels, no tenders, no land office UI. Gap there (as far as
  the screenshot shows): no proposal generator/review loop, no route ghost.
  Sync the local source into the repo before building more on either line.
- **No construction after approval.** Approval flips a status flag. Wiring
  approved segments/stations/depot into `BridgeRoadToolSystem` /
  `BridgeTransitToolSystem` segment-by-segment, with failure reporting, is
  the following spike.
- **No save/load.** Proposals live in MCP-server memory and vanish on
  restart. Persisting proposal + parcel ownership in the save is unstarted.
- **No real parcel layer.** Land acquisition is aggregate ratios, not a
  cadastre of owned parcels derived from zoning cells/buildings.
- **Panel is a demo, not the meeting.** One hard-coded demo proposal, no
  stakeholder list/objections in the panel yet, no link to MCP-generated
  proposals or to parcels/tenders.
- **C# model is a mirror.** `PrivateRailwayProposal.cs` still has no
  Game/Unity references by design; the panel and review logic sit on top
  of it.
- **Compile verified (2026-12-28).** The bridge (including the ghost
  preview overlay) builds cleanly: `dotnet build CS2MCP.Bridge -c Release
  -p:SkipDeploy=true` with .NET SDK 9.0.321 against the Managed DLLs from
  the user's CS2 1.7.0f1 install (`H:\SteamLibrary\steamapps\common\
  Cities Skylines II`), 0 warnings, 0 errors, producing `CS2MCP.dll`
  (561,664 bytes). **Not yet verified in game**: overlay rendering,
  y-offset behaviour and MCP-to-bridge round trip still need a live test.

## Suggested next steps

1. Sync the user's local 0.0.6 source into this repo and merge the two
   lines (land office/tenders/parcels + proposal domain/ghost route).
2. Approval → construction: apply segments/stations/depot through the
   existing pipelines, report per-segment validation failures back into the
   proposal as a revision request.
3. Parcel seed: generate ownership over farmland/village cells near the
   boundary so consent ratios come from actual parcels.
4. Persistence: serialize proposal state with the save; verify reload.
