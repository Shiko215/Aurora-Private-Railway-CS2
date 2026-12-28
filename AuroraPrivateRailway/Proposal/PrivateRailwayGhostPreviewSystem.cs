using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Rendering;
using Game.Simulation;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Scripting;

namespace Aurora.PrivateRailway
{
    /// <summary>One route segment of a ghost preview, in CS2 world metres (x/z).</summary>
    public sealed class GhostSegment
    {
        public float FromX;
        public float FromZ;
        public float ToX;
        public float ToZ;
        public StructureType Structure;
    }

    public sealed class GhostStation
    {
        public string Name;
        public float X;
        public float Z;
        public int Entrances = 1;
    }

    public sealed class GhostBuilding
    {
        public string Kind;
        public float X;
        public float Z;
        public int Floors = 1;
        public float FootprintSquareMeters;
    }

    /// <summary>
    /// Geometry of one proposal, built in-mod from a
    /// PrivateRailwayProposal (PrivateRailwayReview.ToGhost).
    /// </summary>
    public sealed class GhostPreviewData
    {
        public string ProposalId;
        public int Version;
        public string CompanyName;
        public float AnchorX;
        public float AnchorZ;
        public readonly List<GhostSegment> Segments = new List<GhostSegment>();
        public readonly List<GhostStation> Stations = new List<GhostStation>();
        public float DepotX;
        public float DepotZ;
        public float DepotAreaSquareMeters;
        public bool DepotNoiseMitigation;
        public readonly List<GhostBuilding> Buildings = new List<GhostBuilding>();
    }

    /// <summary>
    /// Draws a private-railway Preview Proposal as an in-game ghost.
    ///
    /// Mechanism: per-frame overlay primitives submitted to the game's
    /// OverlayRenderSystem (Game.Rendering), the same system the game itself
    /// uses for area borders, building lots and tool previews:
    ///   var buffer = overlay.GetBuffer(out JobHandle deps);
    ///   buffer.DrawLine(color, new Line3.Segment(a, b), width);
    ///   buffer.DrawDashedLine(color, segment, width, dash, gap);
    ///   buffer.DrawCircle(color, position, diameter);
    ///   overlay.AddBufferWriter(deps);
    /// Compile-verified against CS2 1.7.0f1 Managed DLLs; in-game
    /// rendering still to be verified on a real city.
    ///
    /// Because the ghost is redrawn from memory every frame, it creates no
    /// entities, applies no definitions and writes nothing to the save.
    /// Clearing (or rejecting the proposal) is just dropping the data.
    ///
    /// Height assumption: proposal coordinates are x/z only. Y is sampled
    /// from terrain (TerrainSystem.GetHeightData + TerrainUtils.SampleHeight,
    /// as in RequestHandlers.Build.cs) plus a per-structure offset so
    /// elevated/bridge read above ground and tunnel below. If the overlay
    /// pipeline projects lines onto the terrain, the offset may be flattened
    /// visually; colour and dash pattern still distinguish structure types.
    /// </summary>
    public sealed class PrivateRailwayGhostPreviewSystem : GameSystemBase
    {
        public static PrivateRailwayGhostPreviewSystem Instance { get; private set; }

        private OverlayRenderSystem m_Overlay;
        private TerrainSystem m_Terrain;
        private WaterSystem m_Water;
        private GhostPreviewData m_Current;
        private readonly HashSet<int> m_BuiltSegments = new HashSet<int>();
        private readonly HashSet<int> m_FailedSegments = new HashSet<int>();

        public bool IsShowing => m_Current != null;
        public string CurrentProposalId => m_Current?.ProposalId;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            m_Terrain = World.GetOrCreateSystemManaged<TerrainSystem>();
            m_Water = World.GetOrCreateSystemManaged<WaterSystem>();
        }

        [Preserve]
        protected override void OnDestroy()
        {
            m_Current = null;
            if (Instance == this)
            {
                Instance = null;
            }
            base.OnDestroy();
        }

        [Preserve]
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            // A ghost belongs to the city it was shown in; never carry it
            // across a save load.
            m_Current = null;
        }

        /// <summary>Replace any current ghost with this proposal's geometry.</summary>
        public void Show(GhostPreviewData data)
        {
            m_Current = data ?? throw new ArgumentNullException(nameof(data));
            m_BuiltSegments.Clear();
            m_FailedSegments.Clear();
            Mod.Log.Info(
                $"private-railway ghost preview showing proposal {data.ProposalId} v{data.Version} " +
                $"({data.Segments.Count} segments, {data.Stations.Count} stations)");
        }

        /// <returns>True if a ghost was showing and is now cleared.</returns>
        public bool Clear()
        {
            bool wasShowing = m_Current != null;
            m_Current = null;
            m_BuiltSegments.Clear();
            m_FailedSegments.Clear();
            return wasShowing;
        }

        /// <summary>Construction progress: built segments fade to a thin
        /// green line, failed segments stay thick red dashed.</summary>
        public void MarkSegment(int index, bool built)
        {
            if (built) m_BuiltSegments.Add(index);
            else m_FailedSegments.Add(index);
        }

        [Preserve]
        protected override void OnUpdate()
        {
            GhostPreviewData data = m_Current;
            if (data == null || m_Overlay == null)
            {
                return;
            }

            TerrainHeightData heightData = m_Terrain.GetHeightData();
            OverlayRenderSystem.Buffer buffer = m_Overlay.GetBuffer(out JobHandle dependencies);

            // Boundary gateway marker: where the line enters from the metropolis.
            buffer.DrawCircle(Color.white, Ground(ref heightData, data.AnchorX, data.AnchorZ, 1f), 60f);

            for (int i = 0; i < data.Segments.Count; i++)
            {
                GhostSegment segment = data.Segments[i];
                float offset = HeightOffset(segment.Structure);
                var line = new Line3.Segment(
                    Ground(ref heightData, segment.FromX, segment.FromZ, offset),
                    Ground(ref heightData, segment.ToX, segment.ToZ, offset));
                if (m_FailedSegments.Contains(i))
                {
                    buffer.DrawDashedLine(Color.red, line, 10f, 18f, 10f);
                }
                else if (m_BuiltSegments.Contains(i))
                {
                    buffer.DrawLine(new Color(0.2f, 1f, 0.4f, 0.35f), line, 2f);
                }
                else if (segment.Structure == StructureType.Tunnel
                    || segment.Structure == StructureType.LevelCrossing)
                {
                    buffer.DrawDashedLine(StructureColor(segment.Structure), line, 6f, 24f, 16f);
                }
                else
                {
                    buffer.DrawLine(StructureColor(segment.Structure), line, 6f);
                }
            }

            foreach (GhostStation station in data.Stations)
            {
                // Station footprint: 160 m platform box (spike illustration),
                // plus a circle per entrance.
                DrawBox(buffer, ref heightData, station.X, station.Z, 160f, 28f, 2f, Color.cyan);
                for (int i = 0; i < Math.Max(1, station.Entrances); i++)
                {
                    float dx = (i - (station.Entrances - 1) / 2f) * 60f;
                    buffer.DrawCircle(
                        Color.cyan, Ground(ref heightData, station.X + dx, station.Z + 24f, 2f), 16f);
                }
            }

            // Depot: square with the proposal's area, orange (green edge when
            // noise mitigation was a review condition).
            float depotSide = (float)Math.Sqrt(Math.Max(1f, data.DepotAreaSquareMeters));
            DrawBox(
                buffer, ref heightData, data.DepotX, data.DepotZ, depotSide, depotSide, 2f,
                data.DepotNoiseMitigation ? Color.green : new Color(1f, 0.55f, 0f));

            foreach (GhostBuilding building in data.Buildings)
            {
                float side = (float)Math.Sqrt(Math.Max(1f, building.FootprintSquareMeters));
                // Offset from the station centre so buildings do not hide the
                // platform box; exact parcels are a later spike.
                DrawBox(
                    buffer, ref heightData, building.X + 70f, building.Z - 50f,
                    side, side, 2f + building.Floors, Color.magenta);
            }

            m_Overlay.AddBufferWriter(dependencies);
        }

        private static float3 Ground(ref TerrainHeightData heightData, float x, float z, float offset)
        {
            var position = new float3(x, 0f, z);
            position.y = TerrainUtils.SampleHeight(ref heightData, position) + offset;
            return position;
        }

        private static void DrawBox(
            OverlayRenderSystem.Buffer buffer,
            ref TerrainHeightData heightData,
            float centerX,
            float centerZ,
            float sizeX,
            float sizeZ,
            float heightOffset,
            Color color)
        {
            float hx = sizeX / 2f;
            float hz = sizeZ / 2f;
            float3 a = Ground(ref heightData, centerX - hx, centerZ - hz, heightOffset);
            float3 b = Ground(ref heightData, centerX + hx, centerZ - hz, heightOffset);
            float3 c = Ground(ref heightData, centerX + hx, centerZ + hz, heightOffset);
            float3 d = Ground(ref heightData, centerX - hx, centerZ + hz, heightOffset);
            buffer.DrawLine(color, new Line3.Segment(a, b), 3f);
            buffer.DrawLine(color, new Line3.Segment(b, c), 3f);
            buffer.DrawLine(color, new Line3.Segment(c, d), 3f);
            buffer.DrawLine(color, new Line3.Segment(d, a), 3f);
        }


        /// <summary>
        /// Terrain-aware routing pass, run when a proposal is first shown
        /// in a city: sample height/water/slope along the alignment and
        /// adapt it instead of drawing fixed-coordinate straight lines
        /// through lakes. Stations move to nearby dry, flatter sites;
        /// the depot moves to a large flat dry area; each segment's
        /// structure is chosen from sampled terrain (water -> bridge,
        /// steep/undulating -> elevated, big ridge -> tunnel, flat ->
        /// surface) with a human-readable reason and a cost factor.
        /// This is sampling + local correction, not full pathfinding:
        /// the corridor still runs boundary -> terminus through the
        /// station sequence, it just stops ignoring the ground.
        /// </summary>
        public List<string> AdaptToTerrain(PrivateRailwayProposal proposal)
        {
            var log = new List<string>();
            TerrainHeightData heights = m_Terrain.GetHeightData(true);
            WaterSurfaceData<SurfaceWater> water = m_Water.GetSurfaceData(out JobHandle dep);
            dep.Complete();

            // Stations: search a local grid for dry + flat, preferring near.
            foreach (ProposalStation st in proposal.Stations)
            {
                float bestScore = SiteScore(ref heights, ref water, st.X, st.Z, 80f);
                float bestX = st.X, bestZ = st.Z;
                for (float dx = -300f; dx <= 300f; dx += 100f)
                for (float dz = -300f; dz <= 300f; dz += 100f)
                {
                    if (dx == 0f && dz == 0f) continue;
                    float score = SiteScore(ref heights, ref water, st.X + dx, st.Z + dz, 80f)
                        + (float)Math.Sqrt(dx * dx + dz * dz) * 0.02f;
                    if (score < bestScore) { bestScore = score; bestX = st.X + dx; bestZ = st.Z + dz; }
                }
                if (bestX != st.X || bestZ != st.Z)
                {
                    log.Add("Terrain: " + st.Name + " moved " +
                        Math.Sqrt((bestX-st.X)*(bestX-st.X) + (bestZ-st.Z)*(bestZ-st.Z)).ToString("F0") +
                        " m to drier/flatter ground.");
                    st.X = bestX; st.Z = bestZ;
                }
            }

            // Depot: needs a big flat dry pad.
            {
                float bestScore = SiteScore(ref heights, ref water, proposal.DepotX, proposal.DepotZ, 160f);
                float bestX = proposal.DepotX, bestZ = proposal.DepotZ;
                for (float dx = -400f; dx <= 400f; dx += 100f)
                for (float dz = -400f; dz <= 400f; dz += 100f)
                {
                    float score = SiteScore(ref heights, ref water, proposal.DepotX + dx, proposal.DepotZ + dz, 160f)
                        + (float)Math.Sqrt(dx * dx + dz * dz) * 0.02f;
                    if (score < bestScore) { bestScore = score; bestX = proposal.DepotX + dx; bestZ = proposal.DepotZ + dz; }
                }
                if (bestX != proposal.DepotX || bestZ != proposal.DepotZ)
                {
                    log.Add("Terrain: depot moved to a flatter dry site.");
                    proposal.DepotX = bestX; proposal.DepotZ = bestZ;
                }
            }

            // Rebuild segment geometry from anchor + stations, then choose
            // structure per segment from sampled terrain.
            float prevX = proposal.AnchorX, prevZ = proposal.AnchorZ, distance = 0f;
            for (int i = 0; i < proposal.Segments.Count && i < proposal.Stations.Count; i++)
            {
                ProposalSegment seg = proposal.Segments[i];
                ProposalStation st = proposal.Stations[i];
                seg.FromX = prevX; seg.FromZ = prevZ; seg.ToX = st.X; seg.ToZ = st.Z;
                float dx = st.X - prevX, dz = st.Z - prevZ;
                seg.LengthMeters = (float)Math.Sqrt(dx * dx + dz * dz);
                distance += seg.LengthMeters;
                st.DistanceFromBoundaryMeters = distance;
                ChooseStructure(ref heights, ref water, seg);
                log.Add("Terrain: segment " + (i + 1) + " " + seg.Structure +
                    " - " + seg.TerrainReason + " (cost x" +
                    seg.TerrainCostFactor.ToString("F2") + ").");
                prevX = st.X; prevZ = st.Z;
            }
            return log;
        }

        /// <summary>Lower is better: water dominates, then height variance.</summary>
        private static float SiteScore(ref TerrainHeightData heights,
            ref WaterSurfaceData<SurfaceWater> water, float x, float z, float radius)
        {
            float score = 0f;
            float minH = float.MaxValue, maxH = float.MinValue;
            for (int ix = -1; ix <= 1; ix++)
            for (int iz = -1; iz <= 1; iz++)
            {
                var p = new float3(x + ix * radius, 0f, z + iz * radius);
                float depth = WaterUtils.SampleDepth(ref water, p);
                if (depth > 0.05f) score += 1000f + depth * 100f;
                float h = TerrainUtils.SampleHeight(ref heights, p);
                minH = Math.Min(minH, h); maxH = Math.Max(maxH, h);
            }
            return score + (maxH - minH) * 2f;
        }

        private static void ChooseStructure(ref TerrainHeightData heights,
            ref WaterSurfaceData<SurfaceWater> water, ProposalSegment seg)
        {
            const int samples = 16;
            int wet = 0;
            float minH = float.MaxValue, maxH = float.MinValue, maxSlope = 0f, prevH = 0f;
            float step = seg.LengthMeters / samples;
            for (int i = 0; i <= samples; i++)
            {
                float t = (float)i / samples;
                var p = new float3(math.lerp(seg.FromX, seg.ToX, t), 0f,
                                   math.lerp(seg.FromZ, seg.ToZ, t));
                if (WaterUtils.SampleDepth(ref water, p) > 0.05f) wet++;
                float h = TerrainUtils.SampleHeight(ref heights, p);
                minH = Math.Min(minH, h); maxH = Math.Max(maxH, h);
                if (i > 0 && step > 0f) maxSlope = Math.Max(maxSlope, Math.Abs(h - prevH) / step);
                prevH = h;
            }
            float wetRatio = (float)wet / (samples + 1);
            float range = maxH - minH;
            if (wetRatio >= 0.1f)
            {
                seg.Structure = StructureType.Bridge;
                seg.TerrainReason = "water crossing (" + wetRatio.ToString("P0") +
                    " of alignment wet) -> bridge";
                seg.TerrainCostFactor = 1.0 + wetRatio;
            }
            else if (range > 60f)
            {
                seg.Structure = StructureType.Tunnel;
                seg.TerrainReason = "ridge, height range " + range.ToString("F0") +
                    " m -> tunnel (construction skips tunnels for now)";
                seg.TerrainCostFactor = 1.5;
            }
            else if (maxSlope > 0.04f || range > 25f)
            {
                seg.Structure = StructureType.Elevated;
                seg.TerrainReason = "slope up to " + maxSlope.ToString("P1") +
                    ", height range " + range.ToString("F0") + " m -> elevated";
                seg.TerrainCostFactor = 1.0 + Math.Min(0.8, range / 60.0);
            }
            else
            {
                seg.Structure = StructureType.Surface;
                seg.TerrainReason = "flat dry ground, slope " + maxSlope.ToString("P1") +
                    " -> surface";
                seg.TerrainCostFactor = 1.0;
            }
        }

        private static float HeightOffset(StructureType structure)
        {
            switch (structure)
            {
                case StructureType.Elevated:
                case StructureType.Bridge:
                    return 12f;
                case StructureType.Tunnel:
                    return -12f;
                default:
                    return 1f;
            }
        }

        private static Color StructureColor(StructureType structure)
        {
            switch (structure)
            {
                case StructureType.Elevated:
                    return Color.yellow;
                case StructureType.Tunnel:
                    return new Color(0.6f, 0.4f, 1f);
                case StructureType.Bridge:
                    return Color.blue;
                case StructureType.LevelCrossing:
                    return Color.red;
                default:
                    return Color.green;
            }
        }
    }
}
