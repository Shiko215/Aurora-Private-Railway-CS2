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

namespace CS2MCP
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
    /// Geometry of one proposal as sent by the MCP server
    /// (mcp-server/src/private-railway.ts buildGhostPayload).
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
    /// API names/signatures verified against the public CS2 modding guide
    /// (ps1ke.github.io/Cities-Skylines-2-Modding-Guide, Game/Rendering/
    /// OverlayRenderSystem and Game/Rendering/Buffer pages); this repo had
    /// no prior overlay usage. NOT yet compile-verified against a real
    /// Game.dll — see docs/private-railway-spike.md.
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
        private GhostPreviewData m_Current;

        public bool IsShowing => m_Current != null;
        public string CurrentProposalId => m_Current?.ProposalId;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            m_Overlay = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            m_Terrain = World.GetOrCreateSystemManaged<TerrainSystem>();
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
            Mod.Log.Info(
                $"private-railway ghost preview showing proposal {data.ProposalId} v{data.Version} " +
                $"({data.Segments.Count} segments, {data.Stations.Count} stations)");
        }

        /// <returns>True if a ghost was showing and is now cleared.</returns>
        public bool Clear()
        {
            bool wasShowing = m_Current != null;
            m_Current = null;
            return wasShowing;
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

            foreach (GhostSegment segment in data.Segments)
            {
                float offset = HeightOffset(segment.Structure);
                var line = new Line3.Segment(
                    Ground(ref heightData, segment.FromX, segment.FromZ, offset),
                    Ground(ref heightData, segment.ToX, segment.ToZ, offset));
                Color color = StructureColor(segment.Structure);
                if (segment.Structure == StructureType.Tunnel
                    || segment.Structure == StructureType.LevelCrossing)
                {
                    buffer.DrawDashedLine(color, line, 6f, 24f, 16f);
                }
                else
                {
                    buffer.DrawLine(color, line, 6f);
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
