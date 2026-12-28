# Private Railway Proposal — technical spike

Branch: `feature/private-railway-preview-spike`
Status: **spike / proof of the domain loop only.** Nothing here renders in-game
or constructs anything yet. All numbers and formulas are transparent spike
illustrations, not balance decisions.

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

## What is NOT done (honest list)

- **No ghost preview rendering.** The proposal is data only; nothing is drawn
  on the map. Next step: emit temporary/definition entities or a custom
  overlay from the proposal geometry.
- **No construction after approval.** Approval flips a status flag. Wiring
  approved segments/stations/depot into `BridgeRoadToolSystem` /
  `BridgeTransitToolSystem` segment-by-segment, with failure reporting, is
  the following spike.
- **No save/load.** Proposals live in MCP-server memory and vanish on
  restart. Persisting proposal + parcel ownership in the save is unstarted.
- **No real parcel layer.** Land acquisition is aggregate ratios, not a
  cadastre of owned parcels derived from zoning cells/buildings.
- **No in-game UI.** The review panel exists only as MCP tool JSON.
- **C# model is a mirror, not yet used** by any bridge system, and was not
  compiled in the environment where this spike was written (no CS2 install /
  no `Game.dll` there). It has no Game/Unity references by design.

## Suggested next steps

1. In-game spike: render one proposal as ghost geometry (route + station
   footprints + depot area) and clear it on reject.
2. Approval → construction: apply segments/stations/depot through the
   existing pipelines, report per-segment validation failures back into the
   proposal as a revision request.
3. Parcel seed: generate ownership over farmland/village cells near the
   boundary so consent ratios come from actual parcels.
4. Persistence: serialize proposal state with the save; verify reload.
