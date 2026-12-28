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

Not yet connected: approving a proposal does not yet trigger construction,
and the sale ledger and proposal consent figures are still separate models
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
