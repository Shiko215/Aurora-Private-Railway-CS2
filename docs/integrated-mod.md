# Aurora Private Railway — integrated mod (0.1.0)

One standalone mod, one DLL. This branch (`feature/private-railway-integrated`)
merges the two development lines:

- **Core** (`feature/private-railway-core`, v0.0.6): land office, 128 m parcel
  selection, tender offers, sale ledger with save/load, Toyokawa hearing demo,
  rail trial. Source in `AuroraPrivateRailway/` (Mod.cs, Land.cs, Hearing.cs,
  Preview.cs, TrialTool.cs).
- **Preview spike** (`feature/private-railway-preview-spike`): proposal domain
  model, ghost overlay, stakeholder-review panel. Moved into
  `AuroraPrivateRailway/Proposal/` under the core namespace
  `Aurora.PrivateRailway`; the CS2MCP HTTP/MCP bridge is **not** part of the
  mod (CS2MCP.Bridge + mcp-server remain in the repo as development tools).

## How the pieces connect

Land Office → tender offer → stakeholder review is one flow:

1. Open **Aurora Railway** (top-left), Land sales tab, select a parcel.
2. Pick a bidder, then **Review plan** (next to SELL / Decline).
3. The review panel opens with that company's proposal: the alignment is
   anchored so its terminus station sits on the tendered parcel, and the
   ghost (route by structure colour, stations, depot, buildings) is drawn
   on the map immediately.
4. Review as the meeting chair: approve (blocked below the dual 2/3 consent
   threshold), approve with conditions, request revision (v2 + diff), or
   reject. **Ctrl+Shift+P** toggles the panel any time; with no tender
   selected it shows the demo proposal.

Not yet connected: the sale ledger and proposal consent figures are still separate models
(the tendered parcel counts as one secured plot; prices do not yet feed
the proposal cost split).

## Build and deploy

Requires the .NET SDK and a CS2 install. From the repo root:

```powershell
$env:CS2_PATH = "H:\SteamLibrary\steamapps\common\Cities Skylines II"
dotnet build AuroraPrivateRailway -c Release
```

The post-build target deploys the single `AuroraPrivateRailway.dll` to
`%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\AuroraPrivateRailway\`.
Pass `-p:SkipDeploy=true` to build without deploying. Close CS2 before
deploying so the DLL is not locked; remove or disable the old CS2MCP mod
copy if you no longer want the bridge loaded alongside.

Tests: `dotnet run --project AuroraPrivateRailway.Tests` (hearing model).

## Verification status

- Compile-verified on the VM against CS2 1.7.0f1 Managed DLLs
  (.NET SDK 9.0.321, 0 warnings / 0 errors), producing a single
  `AuroraPrivateRailway.dll` (57,856 bytes at first integrated build).
- Core hearing tests pass; mcp-server tests (dev tool) still 15/15.
- **Not yet verified in game**: panel rendering, Ctrl+Shift+P against game
  input, ghost overlay appearance/y-offset, tender → Review plan flow,
  and coexistence with the 0.0.6 save ledger (schema unchanged, version
  bumped to 0.1.0).

## Construction on approval (0.1.0+)

Approving a proposal (Approve + build / Approve w/ conditions + build)
starts real construction through the game's native
definition/validation/apply pipeline, one piece at a time, with
progress in the review log (`Build [n/total] ... OK/FAILED`):

- **Track**: real vanilla train track (Double/Twoway), split into
  ≤200 m chunks joined node-to-node. Elevated/bridge segments build at
  +12 m; surface chunks crossing water are raised to a +12 m bridge;
  tunnel segments are skipped and stay purple ghost (no tunnel boring).
- **Stations / depot**: real buildings if an unlocked prefab exists and
  native validation passes; otherwise they remain ghost markers and the
  log says so. Prefab candidates are detected by component
  (TransportStationData refuelling trains / TransportDepotData) and
  ranked vanilla-first — exact "Train Station" / "Local Train Station" /
  RailYard names beat modded asset-pack stations (JP/JRC/Edition/
  Platforms markers are heavily penalised, fallback only). Station lots
  are placed straddling the built track (an earlier +56 m side offset
  failed validation for every station: no train access), rotated along
  the line. The depot sits beside the terminus with a connecting spur
  track job, not isolated at the far-off proposal depot point.
- **Retry ladders**: a piece blocked by game validation retries before
  failing — stations/depot try side/along shifts, flipped rotation, then
  the next prefab candidate; track chunks retry free-start, then flipped
  elevation. The log names the prefab, attempt count and the inferred
  failure cause (water/slope/access/overlap; GetAllowApply is a bare
  bool, so the cause is inferred from the site). Applied pieces are
  re-verified for up to 15 frames before being called unconfirmed.
- **Failure isolation**: a piece that exhausts its attempts is logged,
  its segment stays thick red dashed on the ghost, and construction
  continues with the next piece. Built segments fade to thin green.
- Costs were rescaled to the Land Office economy (offers ~100k,
  company cash ~3M; a full line totals ~1M credits). The review window
  moved right of the Land Office panel to stop IMGUI overlap.

Not yet verified in game: chunk joining, elevated pillars, station/
depot placement acceptance, and cost charged by the game on apply.
Use a test save; construction changes the city and may cost money.

### Terrain-aware routing

Proposals are no longer fixed-coordinate straight lines. When a
proposal is first shown in a city, a terrain pass samples height,
water depth and slope: stations shift within 300 m to dry/flatter
sites, the depot shifts within 400 m to a large flat dry pad, and
each segment's structure is chosen from the ground (water crossing
-> bridge, slope >4% or height range >25 m -> elevated, ridge
>60 m -> tunnel, flat dry -> surface), with the reason shown in the
panel ("Alignment vs terrain") and a terrain cost factor in the
civil-works split. This is sampling + local correction along the
boundary->terminus corridor, not full pathfinding: it will not
invent a wholly different corridor around a mountain range.
