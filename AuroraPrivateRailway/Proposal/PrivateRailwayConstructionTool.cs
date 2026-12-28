using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.Scripting;

namespace Aurora.PrivateRailway
{
    /// <summary>
    /// Builds an approved proposal for real, one piece at a time, through
    /// the game's own definition/validation/apply pipeline (the same
    /// mechanism TrialTool proved for a single 120 m span, and
    /// CS2MCP.Bridge's BridgeRoadToolSystem uses for snapped net builds):
    /// CreationDefinition + NetCourse for track chunks (ends reference the
    /// previously built node so chunks join), CreationDefinition +
    /// ObjectDefinition for station/depot buildings. Each piece is
    /// defined, validated with GetAllowApply(), applied, then verified
    /// against live entities. A failed piece is logged, marked red on the
    /// ghost, and construction continues with the next piece instead of
    /// dying as a whole.
    ///
    /// Honest scope: track is real native train track; stations/depot are
    /// real vanilla buildings IF an unlocked prefab is found and native
    /// validation passes, otherwise they stay ghost markers and the log
    /// says so. Tunnel segments are skipped (no tunnel boring in this
    /// spike). Elevated/bridge chunks are built at +12 m elevation;
    /// surface chunks that would cross water are raised to +12 m as a
    /// bridge instead of failing.
    /// </summary>
    public sealed partial class PrivateRailwayConstructionTool : ObjectToolBaseSystem
    {
        public static PrivateRailwayConstructionTool Instance { get; private set; }

        private enum Phase { Idle, Define, Validate, Verify, Exit }
        private enum JobKind { Track, Station, Depot }

        private sealed class PrefabCandidate
        {
            public Entity Entity;
            public PrefabBase Prefab;
            public int Score;
        }

        private sealed class Attempt
        {
            public PrefabCandidate Candidate; // buildings only
            public float3 Pos;                // buildings only
            public float RotationY;           // buildings only
            public float Elevation;           // track only
            public bool UseStartNode = true;  // track only
            public string Desc;
        }

        private sealed class BuildJob
        {
            public JobKind Kind;
            public int SegmentIndex = -1;
            public string Label;
            public float3 From;
            public float3 To;
            public float Elevation;
            public StructureType Structure;
            public float RotationY;
            public readonly List<Attempt> Attempts = new List<Attempt>();
            public int AttemptIndex;
            public Attempt CurrentAttempt =>
                Attempts.Count > 0 ? Attempts[Math.Min(AttemptIndex, Attempts.Count - 1)] : null;
        }

        private Phase m_Phase;
        private readonly Queue<BuildJob> m_Queue = new Queue<BuildJob>();
        private BuildJob m_Current;
        private Action<string> m_Log;
        private PrivateRailwayProposal m_Proposal;
        private Entity m_TrackPrefabEntity;
        private PrefabBase m_TrackPrefab;
        private readonly List<PrefabCandidate> m_StationCandidates = new List<PrefabCandidate>();
        private readonly List<PrefabCandidate> m_DepotCandidates = new List<PrefabCandidate>();
        private int m_VerifyFrames;
        private PrefabBase m_ActivePrefab;
        private Entity m_StartNode;
        private int m_Total;
        private int m_Done;
        private int m_Built;
        private int m_Failed;
        private readonly Dictionary<int, int> m_SegmentChunksLeft = new Dictionary<int, int>();
        private readonly HashSet<int> m_SegmentFailed = new HashSet<int>();

        private EntityQuery m_Tracks;
        private EntityQuery m_Buildings;
        private EntityQuery m_LiveEdges;
        private EntityQuery m_LiveBuildings;

        public override string toolID => "AuroraPrivateRailway.Construction";
        public override PrefabBase GetPrefab() => m_ActivePrefab;
        public override bool TrySetPrefab(PrefabBase value) => false;
        public bool IsBuilding => m_Phase != Phase.Idle;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            Instance = this;
            m_Tracks = GetEntityQuery(ComponentType.ReadOnly<TrackData>(),
                ComponentType.ReadOnly<PrefabData>());
            m_Buildings = GetEntityQuery(ComponentType.ReadOnly<BuildingData>(),
                ComponentType.ReadOnly<PrefabData>());
            m_LiveEdges = GetEntityQuery(ComponentType.ReadOnly<Edge>(),
                ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
            m_LiveBuildings = GetEntityQuery(ComponentType.ReadOnly<Game.Buildings.Building>(),
                ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Game.Objects.Transform>(),
                ComponentType.Exclude<Temp>(), ComponentType.Exclude<Deleted>());
        }

        [Preserve]
        protected override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        /// <summary>Start building an approved proposal. Log lines go to the review panel.</summary>
        public bool Begin(PrivateRailwayProposal proposal, Action<string> log)
        {
            m_Log = log;
            if (m_Phase != Phase.Idle)
            {
                Log("Construction already running; approval queued nowhere. Wait for it to finish.");
                return false;
            }
            if (m_ToolSystem.activeTool != m_DefaultToolSystem)
            {
                Log("Construction cannot start: close other tools and approve again.");
                return false;
            }
            m_Proposal = proposal;
            m_Queue.Clear();
            m_SegmentChunksLeft.Clear();
            m_SegmentFailed.Clear();
            m_Done = m_Built = m_Failed = 0;
            m_StartNode = Entity.Null;

            FindPrefabs();
            if (m_TrackPrefabEntity == Entity.Null)
            {
                Log("Construction aborted: no unlocked vanilla train track prefab " +
                    "(unlock trains in city progression). Nothing was built.");
                return false;
            }
            Log("Construction started: " + proposal.CompanyName + " v" + proposal.Version +
                " using track " + m_TrackPrefab.name +
                "; station candidates (vanilla first): " + CandidateNames(m_StationCandidates) +
                "; depot candidates: " + CandidateNames(m_DepotCandidates) + ".");

            PlanJobs();
            m_Total = m_Queue.Count;
            if (m_Total == 0)
            {
                Log("Construction: nothing buildable in this proposal.");
                return false;
            }
            m_Phase = Phase.Define;
            m_ToolSystem.activeTool = this;
            if (m_ToolSystem.activeTool != this)
            {
                Log("Construction aborted: could not activate construction tool.");
                m_Phase = Phase.Idle;
                return false;
            }
            return true;
        }

        private void PlanJobs()
        {
            var heights = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData(true);
            var water = World.GetOrCreateSystemManaged<WaterSystem>().GetSurfaceData(out var dep);
            dep.Complete();

            for (int i = 0; i < m_Proposal.Segments.Count; i++)
            {
                ProposalSegment s = m_Proposal.Segments[i];
                if (s.Structure == StructureType.Tunnel)
                {
                    Log("Segment " + (i + 1) + " skipped: tunnel boring not implemented; " +
                        "it stays a purple ghost.");
                    m_SegmentFailed.Add(i);
                    PrivateRailwayGhostPreviewSystem.Instance?.MarkSegment(i, built: false);
                    continue;
                }
                float elevation = s.Structure == StructureType.Elevated ||
                                  s.Structure == StructureType.Bridge ? 12f : 0f;
                float length = math.distance(new float2(s.FromX, s.FromZ), new float2(s.ToX, s.ToZ));
                int chunks = Math.Max(1, (int)Math.Ceiling(length / 200f));
                m_SegmentChunksLeft[i] = chunks;
                for (int c = 0; c < chunks; c++)
                {
                    float t0 = (float)c / chunks, t1 = (float)(c + 1) / chunks;
                    var from = new float3(math.lerp(s.FromX, s.ToX, t0), 0f, math.lerp(s.FromZ, s.ToZ, t0));
                    var to = new float3(math.lerp(s.FromX, s.ToX, t1), 0f, math.lerp(s.FromZ, s.ToZ, t1));
                    float chunkElevation = elevation;
                    if (chunkElevation == 0f && CrossesWater(ref water, from, to))
                    {
                        chunkElevation = 12f;
                        Log("Segment " + (i + 1) + " chunk " + (c + 1) + "/" + chunks +
                            " crosses water: raised to a +12 m bridge instead of failing.");
                    }
                    from.y = TerrainUtils.SampleHeight(ref heights, from) + chunkElevation;
                    to.y = TerrainUtils.SampleHeight(ref heights, to) + chunkElevation;
                    var trackJob = new BuildJob
                    {
                        Kind = JobKind.Track,
                        SegmentIndex = i,
                        Label = "segment " + (i + 1) + "/" + m_Proposal.Segments.Count +
                                " chunk " + (c + 1) + "/" + chunks + " (" + s.Structure + ")",
                        From = from,
                        To = to,
                        Elevation = chunkElevation,
                        Structure = s.Structure,
                    };
                    // Retry ladder: joined to previous node, then free start,
                    // then flipped elevation (surface<->+12 m) for slope/water
                    // validation failures.
                    trackJob.Attempts.Add(new Attempt { Elevation = chunkElevation, UseStartNode = true, Desc = "joined, elev " + chunkElevation.ToString("F0") });
                    trackJob.Attempts.Add(new Attempt { Elevation = chunkElevation, UseStartNode = false, Desc = "free start, elev " + chunkElevation.ToString("F0") });
                    float flipped = chunkElevation == 0f ? 12f : 0f;
                    trackJob.Attempts.Add(new Attempt { Elevation = flipped, UseStartNode = false, Desc = "free start, elev " + flipped.ToString("F0") });
                    m_Queue.Enqueue(trackJob);
                }
            }

            for (int i = 0; i < m_Proposal.Stations.Count; i++)
            {
                ProposalStation st = m_Proposal.Stations[i];
                float2 dir = StationDirection(i);
                float2 side = new float2(-dir.y, dir.x);
                float baseRot = math.atan2(dir.x, dir.y);
                var job = new BuildJob
                {
                    Kind = JobKind.Station,
                    Label = "station " + st.Name,
                    From = new float3(st.X, 0f, st.Z),
                    RotationY = baseRot,
                };
                // Station buildings include their platforms/tracks and need
                // train access: the lot must straddle the built track, NOT
                // sit offset beside it (the old +56 m offset failed game
                // validation for every station: no train access). Try
                // on-track first, then small side/along shifts and flipped
                // rotation, then the next prefab candidate.
                var placements = new List<(float side, float along, float rot)>
                {
                    (0f, 0f, baseRot), (0f, 0f, baseRot + math.PI),
                    (16f, 0f, baseRot), (-16f, 0f, baseRot),
                    (32f, 0f, baseRot), (-32f, 0f, baseRot),
                    (0f, 40f, baseRot), (0f, -40f, baseRot),
                    (0f, 0f, baseRot + math.PI / 2f), (0f, 0f, baseRot - math.PI / 2f),
                };
                AddBuildingAttempts(job, m_StationCandidates, placements,
                    new float2(st.X, st.Z), dir, side, ref heights, ref water, "Station " + st.Name);
                m_Queue.Enqueue(job);
            }

            // Depot: beside the terminus (not isolated at the proposal's
            // far-off depot point), aligned with the line, plus a spur
            // track job connecting terminus to the depot site.
            ProposalStation terminus = m_Proposal.Stations[m_Proposal.Stations.Count - 1];
            float2 tDir = StationDirection(m_Proposal.Stations.Count - 1);
            float2 tSide = new float2(-tDir.y, tDir.x);
            float tRot = math.atan2(tDir.x, tDir.y);
            var depotBase = new float2(terminus.X, terminus.Z) + tDir * 64f + tSide * 96f;
            var depotJob = new BuildJob
            {
                Kind = JobKind.Depot,
                Label = "depot (beside terminus " + terminus.Name + ")",
                From = new float3(depotBase.x, 0f, depotBase.y),
                RotationY = tRot,
            };
            var depotPlacements = new List<(float side, float along, float rot)>
            {
                (0f, 0f, tRot), (0f, 0f, tRot + math.PI),
                (48f, 0f, tRot), (-48f, 0f, tRot),
                (0f, 64f, tRot), (0f, -64f, tRot),
                (96f, 64f, tRot), (-96f, 64f, tRot),
            };
            // Placements are relative to depotBase: side/along offsets.
            AddBuildingAttempts(depotJob, m_DepotCandidates, depotPlacements,
                depotBase, tDir, tSide, ref heights, ref water, "Depot");
            m_Queue.Enqueue(depotJob);

            var spurFrom = new float3(terminus.X, 0f, terminus.Z);
            var spurTo2 = depotBase - tSide * 48f;
            var spurTo = new float3(spurTo2.x, 0f, spurTo2.y);
            float spurElevation = CrossesWater(ref water, spurFrom, spurTo) ? 12f : 0f;
            spurFrom.y = TerrainUtils.SampleHeight(ref heights, spurFrom) + spurElevation;
            spurTo.y = TerrainUtils.SampleHeight(ref heights, spurTo) + spurElevation;
            var spurJob = new BuildJob
            {
                Kind = JobKind.Track,
                SegmentIndex = -1,
                Label = "depot connection spur",
                From = spurFrom,
                To = spurTo,
                Elevation = spurElevation,
                Structure = StructureType.Surface,
            };
            spurJob.Attempts.Add(new Attempt { Elevation = spurElevation, UseStartNode = true, Desc = "joined to terminus" });
            spurJob.Attempts.Add(new Attempt { Elevation = spurElevation, UseStartNode = false, Desc = "free start" });
            spurJob.Attempts.Add(new Attempt { Elevation = spurElevation == 0f ? 12f : 0f, UseStartNode = false, Desc = "flipped elevation" });
            m_Queue.Enqueue(spurJob);
        }

        private void AddBuildingAttempts(BuildJob job, List<PrefabCandidate> candidates,
            List<(float side, float along, float rot)> placements, float2 anchor,
            float2 dir, float2 side, ref TerrainHeightData heights,
            ref WaterSurfaceData<SurfaceWater> water, string label)
        {
            int candidateLimit = Math.Min(3, candidates.Count);
            for (int c = 0; c < candidateLimit; c++)
            {
                // Full placement ladder for the best candidate, shorter
                // ladder for fallbacks so one station cannot stall forever.
                int placementLimit = c == 0 ? placements.Count : Math.Min(4, placements.Count);
                for (int k = 0; k < placementLimit; k++)
                {
                    var pl = placements[k];
                    float2 xz = anchor + side * pl.side + dir * pl.along;
                    var pos = new float3(xz.x, 0f, xz.y);
                    if (WaterUtils.SampleDepth(ref water, pos) > 0.05f)
                        pos = ShiftToDryLand(ref water, pos, label);
                    pos.y = TerrainUtils.SampleHeight(ref heights, pos);
                    job.Attempts.Add(new Attempt
                    {
                        Candidate = candidates[c],
                        Pos = pos,
                        RotationY = pl.rot,
                        Desc = candidates[c].Prefab.name + " side " + pl.side.ToString("F0") +
                               " along " + pl.along.ToString("F0") +
                               " rot " + (pl.rot * 180f / math.PI).ToString("F0") + "deg",
                    });
                }
            }
        }

        private float2 StationDirection(int index)
        {
            var stations = m_Proposal.Stations;
            ProposalStation a = stations[Math.Max(0, index - 1)];
            ProposalStation b = stations[Math.Min(stations.Count - 1, index + 1)];
            float2 dir = new float2(b.X - a.X, b.Z - a.Z);
            float len = math.length(dir);
            return len > 0.01f ? dir / len : new float2(0f, -1f);
        }

        private bool CrossesWater(ref WaterSurfaceData<SurfaceWater> water, float3 from, float3 to)
        {
            for (int i = 0; i <= 8; i++)
            {
                float3 p = math.lerp(from, to, i / 8f);
                if (WaterUtils.SampleDepth(ref water, p) > 0.05f) return true;
            }
            return false;
        }

        private float3 ShiftToDryLand(ref WaterSurfaceData<SurfaceWater> water, float3 pos, string label)
        {
            if (WaterUtils.SampleDepth(ref water, pos) <= 0.05f) return pos;
            for (float radius = 64f; radius <= 512f; radius += 64f)
            {
                for (int k = 0; k < 8; k++)
                {
                    float angle = k * math.PI / 4f;
                    var candidate = new float3(
                        pos.x + math.cos(angle) * radius, 0f, pos.z + math.sin(angle) * radius);
                    if (WaterUtils.SampleDepth(ref water, candidate) <= 0.05f)
                    {
                        Log(label + " site was in water: shifted " + radius.ToString("F0") +
                            " m to dry land.");
                        return candidate;
                    }
                }
            }
            Log(label + " site is in water and no dry land within 512 m; " +
                "native validation will likely reject it.");
            return pos;
        }

        private void FindPrefabs()
        {
            var registry = World.GetOrCreateSystemManaged<PrefabSystem>();
            m_TrackPrefabEntity = Entity.Null; m_TrackPrefab = null;
            m_StationCandidates.Clear();
            m_DepotCandidates.Clear();

            using (var items = m_Tracks.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in items)
                {
                    if (EntityManager.GetComponentData<TrackData>(e).m_TrackType != TrackTypes.Train) continue;
                    if (!registry.TryGetPrefab<PrefabBase>(e, out var candidate) || candidate == null) continue;
                    if (candidate.name != "Double Train Track" && candidate.name != "Twoway Train Track") continue;
                    if (IsLocked(e)) continue;
                    if (m_TrackPrefabEntity != Entity.Null && candidate.name != "Double Train Track") continue;
                    m_TrackPrefabEntity = e;
                    m_TrackPrefab = candidate;
                }
            }

            using (var items = m_Buildings.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in items)
                {
                    if (IsLocked(e)) continue;
                    if (!registry.TryGetPrefab<PrefabBase>(e, out var candidate) || candidate == null) continue;
                    string name = candidate.name;

                    bool isDepot = EntityManager.HasComponent<TransportDepotData>(e) &&
                        EntityManager.GetComponentData<TransportDepotData>(e).m_TransportType == TransportType.Train;
                    if (isDepot)
                    {
                        m_DepotCandidates.Add(new PrefabCandidate
                            { Entity = e, Prefab = candidate, Score = DepotScore(name) });
                        continue;
                    }

                    // Station detection by component, not name alone: a
                    // passenger transport station that refuels trains.
                    // (Name-only matching picked a modded JP station while
                    // vanilla names may not contain "Train Station".)
                    bool isStation = EntityManager.HasComponent<TransportStationData>(e) &&
                        !EntityManager.HasComponent<CargoTransportStationData>(e) &&
                        EntityManager.GetComponentData<TransportStationData>(e).m_TrainRefuelTypes.ToString() != "None";
                    if (!isStation &&
                        name.IndexOf("Train Station", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (name.IndexOf("Cargo", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    m_StationCandidates.Add(new PrefabCandidate
                        { Entity = e, Prefab = candidate, Score = StationScore(name) });
                }
            }
            m_StationCandidates.Sort((a, b) => a.Score.CompareTo(b.Score));
            m_DepotCandidates.Sort((a, b) => a.Score.CompareTo(b.Score));
            Mod.Log.Info("Construction prefabs: track=" + (m_TrackPrefab?.name ?? "none") +
                " stations=[" + CandidateNames(m_StationCandidates) + "]" +
                " depots=[" + CandidateNames(m_DepotCandidates) + "]");
        }

        // Lower is better. Exact vanilla names first; modded/asset-pack
        // markers (JP, JRC, Edition, Platforms, pack names...) are pushed
        // far down so they are only fallbacks, never the first choice.
        private static int StationScore(string name)
        {
            if (name == "Train Station") return 0;
            if (name == "Local Train Station") return 10;
            if (name == "Central Train Station") return 20;
            int score = 100 + name.Length;
            if (name.IndexOf("Train Station", StringComparison.OrdinalIgnoreCase) < 0) score += 200;
            score += ModdedMarkerPenalty(name);
            if (name.IndexOf("Elevated", StringComparison.OrdinalIgnoreCase) >= 0) score += 150;
            if (name.IndexOf("Underground", StringComparison.OrdinalIgnoreCase) >= 0) score += 300;
            if (name.IndexOf("Subway", StringComparison.OrdinalIgnoreCase) >= 0) score += 200;
            if (name.IndexOf("Tram", StringComparison.OrdinalIgnoreCase) >= 0) score += 200;
            return score;
        }

        private static int DepotScore(string name)
        {
            if (name == "RailYard02") return 0;
            if (name.IndexOf("RailYard", StringComparison.OrdinalIgnoreCase) >= 0) return 10 + name.Length;
            if (name.IndexOf("Train Depot", StringComparison.OrdinalIgnoreCase) >= 0) return 50 + name.Length;
            return 100 + name.Length + ModdedMarkerPenalty(name);
        }

        private static int ModdedMarkerPenalty(string name)
        {
            string[] markers = { "JP ", "JRC", "Edition", "Platforms", "Pack", "Asset",
                "Mod", "Custom", " - ", "(", ")", "[", "]" };
            int penalty = 0;
            foreach (string marker in markers)
                if (name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) penalty += 500;
            return penalty;
        }

        private static string CandidateNames(List<PrefabCandidate> candidates)
        {
            if (candidates.Count == 0) return "none";
            var names = new List<string>();
            for (int i = 0; i < Math.Min(4, candidates.Count); i++)
                names.Add(candidates[i].Prefab.name);
            if (candidates.Count > 4) names.Add("+" + (candidates.Count - 4) + " more");
            return string.Join(" > ", names);
        }

        private bool IsLocked(Entity e)
        {
            return EntityManager.HasComponent<Game.Prefabs.Locked>(e) &&
                   EntityManager.IsComponentEnabled<Game.Prefabs.Locked>(e);
        }

        [Preserve]
        protected override JobHandle OnUpdate(JobHandle deps)
        {
            applyMode = ApplyMode.None;
            try
            {
                if (m_Phase == Phase.Idle || m_Phase == Phase.Exit)
                {
                    Release();
                    return deps;
                }
                if (!Mod.Active || Game.SceneFlow.GameManager.instance.isGameLoading)
                {
                    applyMode = ApplyMode.Clear;
                    FinishAll("Construction cancelled (city unloading). Built pieces stay.");
                    return deps;
                }

                switch (m_Phase)
                {
                    case Phase.Define:
                        applyMode = ApplyMode.Clear;
                        if (m_Current == null)
                        {
                            if (m_Queue.Count == 0)
                            {
                                FinishAll(null);
                                return deps;
                            }
                            m_Current = m_Queue.Dequeue();
                            if (!PrepareCurrent())
                            {
                                // PrepareCurrent already logged, counted
                                // and cleared this job (track already
                                // present / no prefab); move to the next
                                // job next frame instead of completing a
                                // null current job.
                                m_Phase = Phase.Define;
                                return deps;
                            }
                        }
                        DefineCurrent();
                        m_Phase = Phase.Validate;
                        break;
                    case Phase.Validate:
                        applyMode = ApplyMode.Clear;
                        if (!GetAllowApply())
                        {
                            // Retry ladder before giving up: next
                            // placement/prefab/elevation attempt.
                            if (m_Current.AttemptIndex + 1 < m_Current.Attempts.Count)
                            {
                                Log("Build " + Progress() + " " + m_Current.Label +
                                    " attempt " + (m_Current.AttemptIndex + 1) + "/" +
                                    m_Current.Attempts.Count + " (" +
                                    m_Current.CurrentAttempt.Desc + ") blocked by game " +
                                    "validation" + InferFailureReason(m_Current) +
                                    "; retrying next attempt.");
                                m_Current.AttemptIndex++;
                                if (!PrepareCurrent())
                                {
                                    // Already logged/counted/cleared by
                                    // PrepareCurrent; see Define phase.
                                    m_Phase = Phase.Define;
                                    return deps;
                                }
                                m_Phase = Phase.Define;
                            }
                            else
                            {
                                CompleteCurrent(false, "blocked by game validation after " +
                                    m_Current.Attempts.Count + " attempts" +
                                    InferFailureReason(m_Current));
                            }
                        }
                        else
                        {
                            applyMode = ApplyMode.Apply;
                            m_VerifyFrames = 0;
                            m_Phase = Phase.Verify;
                        }
                        break;
                    case Phase.Verify:
                        // Applied pieces can take a few frames to appear as
                        // live entities (the first chunks were misreported
                        // "unconfirmed" when checked after one frame).
                        bool ok = VerifyCurrent();
                        if (!ok && m_VerifyFrames < 15)
                        {
                            m_VerifyFrames++;
                            break;
                        }
                        CompleteCurrent(ok, ok
                            ? "built and verified" +
                              (m_Current.Attempts.Count > 1
                                  ? " (attempt " + (m_Current.AttemptIndex + 1) + "/" +
                                    m_Current.Attempts.Count + ": " +
                                    m_Current.CurrentAttempt.Desc + ")"
                                  : "")
                            : "applied but result unconfirmed on the map after " +
                              m_VerifyFrames + " frames");
                        break;
                }
            }
            catch (Exception e)
            {
                applyMode = ApplyMode.Clear;
                Mod.Log.Error(e, "Private railway construction");
                if (m_Current != null) CompleteCurrent(false, "tool error: " + e.Message);
                else FinishAll("Construction stopped by tool error. See mod log.");
            }
            return deps;
        }

        /// <returns>False when the job must be skipped without defining.</returns>
        private bool PrepareCurrent()
        {
            BuildJob job = m_Current;
            switch (job.Kind)
            {
                case JobKind.Track:
                    m_ActivePrefab = m_TrackPrefab;
                    if (TrackAlreadyThere(job))
                    {
                        Log("Build " + Progress() + " " + job.Label + ": track already present, counted as built.");
                        m_Built++;
                        m_Done++;
                        NoteSegmentChunk(job, true);
                        m_Current = null;
                        return false;
                    }
                    return true;
                case JobKind.Station:
                    if (job.Attempts.Count == 0)
                    {
                        Log("Build " + Progress() + " " + job.Label +
                            ": no unlocked train-station prefab; stays a ghost marker only.");
                        m_Failed++;
                        m_Done++;
                        m_Current = null;
                        return false;
                    }
                    m_ActivePrefab = job.CurrentAttempt.Candidate.Prefab;
                    return true;
                default:
                    if (job.Attempts.Count == 0)
                    {
                        Log("Build " + Progress() + " " + job.Label +
                            ": no unlocked train-depot prefab; stays a ghost marker only.");
                        m_Failed++;
                        m_Done++;
                        m_Current = null;
                        return false;
                    }
                    m_ActivePrefab = job.CurrentAttempt.Candidate.Prefab;
                    return true;
            }
        }

        private void DefineCurrent()
        {
            BuildJob job = m_Current;
            var buffer = m_ToolOutputBarrier.CreateCommandBuffer();
            Entity entity = buffer.CreateEntity();
            if (job.Kind == JobKind.Track)
            {
                float elevation = job.CurrentAttempt?.Elevation ?? job.Elevation;
                float dy = elevation - job.Elevation;
                float3 from = job.From + new float3(0f, dy, 0f);
                float3 to = job.To + new float3(0f, dy, 0f);
                Entity startNode = Entity.Null;
                if (job.CurrentAttempt == null || job.CurrentAttempt.UseStartNode)
                {
                    startNode = FindNodeNear(from, out bool foundNode);
                    if (!foundNode) startNode = m_StartNode;
                }
                var curve = new Bezier4x3(from,
                    math.lerp(from, to, 1f / 3f),
                    math.lerp(from, to, 2f / 3f), to);
                buffer.AddComponent(entity, new CreationDefinition
                {
                    m_Prefab = m_TrackPrefabEntity,
                    m_Flags = CreationFlags.SubElevation,
                    m_RandomSeed = RandomSeed.Next().GetRandom(0).NextInt(),
                });
                buffer.AddComponent(entity, default(Updated));
                buffer.AddComponent(entity, new NetCourse
                {
                    m_Curve = curve,
                    m_Length = MathUtils.Length(curve),
                    m_FixedIndex = -1,
                    m_Elevation = new float2(elevation),
                    m_StartPosition = CourseEnd(from, curve, 0f, CoursePosFlags.IsFirst, elevation, startNode),
                    m_EndPosition = CourseEnd(to, curve, 1f, CoursePosFlags.IsLast, elevation, Entity.Null),
                });
            }
            else
            {
                Attempt attempt = job.CurrentAttempt;
                Entity prefabEntity = attempt.Candidate.Entity;
                float3 pos = attempt.Pos;
                var rotation = quaternion.RotateY(attempt.RotationY);
                buffer.AddComponent(entity, new CreationDefinition
                {
                    m_Prefab = prefabEntity,
                    m_RandomSeed = RandomSeed.Next().GetRandom(0).NextInt(),
                });
                buffer.AddComponent(entity, default(Updated));
                buffer.AddComponent(entity, new ObjectDefinition
                {
                    m_ParentMesh = -1,
                    m_Position = pos,
                    m_Rotation = rotation,
                    m_LocalPosition = pos,
                    m_LocalRotation = rotation,
                    m_Probability = 100,
                    m_PrefabSubIndex = -1,
                    m_Scale = 1f,
                    m_Intensity = 1f,
                    m_Elevation = 0f,
                });
            }
        }

        private CoursePos CourseEnd(float3 pos, Bezier4x3 curve, float t,
            CoursePosFlags flag, float elevation, Entity node)
        {
            var flags = flag | CoursePosFlags.IsLeft | CoursePosFlags.IsRight;
            if (node == Entity.Null && elevation != 0f) flags |= CoursePosFlags.FreeHeight;
            return new CoursePos
            {
                m_Entity = node,
                m_Position = pos,
                m_Elevation = elevation,
                m_CourseDelta = t,
                m_ParentMesh = -1,
                m_Flags = flags,
                m_Rotation = NetUtils.GetNodeRotation(MathUtils.Tangent(curve, t)),
            };
        }

        private bool VerifyCurrent()
        {
            BuildJob job = m_Current;
            if (job.Kind == JobKind.Track)
            {
                Entity endNode = FindNodeNear(job.To, out bool found);
                if (found) m_StartNode = endNode;
                return TrackAlreadyThere(job);
            }
            Attempt attempt = job.CurrentAttempt;
            using var entities = m_LiveBuildings.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                if (EntityManager.GetComponentData<PrefabRef>(e).m_Prefab != attempt.Candidate.Entity) continue;
                float3 pos = EntityManager.GetComponentData<Game.Objects.Transform>(e).m_Position;
                if (math.distance(pos.xz, attempt.Pos.xz) < 96f) return true;
            }
            return false;
        }

        private bool TrackAlreadyThere(BuildJob job)
        {
            using var entities = m_LiveEdges.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                if (EntityManager.GetComponentData<PrefabRef>(e).m_Prefab != m_TrackPrefabEntity) continue;
                Bezier4x3 b = EntityManager.GetComponentData<Curve>(e).m_Bezier;
                if ((math.distance(b.a.xz, job.From.xz) < 8f && math.distance(b.d.xz, job.To.xz) < 8f) ||
                    (math.distance(b.a.xz, job.To.xz) < 8f && math.distance(b.d.xz, job.From.xz) < 8f))
                    return true;
                // Joined chunks may be merged/split by the game: accept an
                // edge covering this chunk's midpoint along its direction.
                float2 mid = (job.From.xz + job.To.xz) * 0.5f;
                float2 edgeMid = (b.a.xz + b.d.xz) * 0.5f;
                if (math.distance(mid, edgeMid) < 24f &&
                    math.distance(b.a.xz, b.d.xz) > math.distance(job.From.xz, job.To.xz) * 0.5f)
                    return true;
            }
            return false;
        }

        private Entity FindNodeNear(float3 pos, out bool found)
        {
            found = false;
            Entity best = Entity.Null;
            float bestDistance = 12f;
            using var entities = m_LiveEdges.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                if (EntityManager.GetComponentData<PrefabRef>(e).m_Prefab != m_TrackPrefabEntity) continue;
                Edge edge = EntityManager.GetComponentData<Edge>(e);
                Bezier4x3 b = EntityManager.GetComponentData<Curve>(e).m_Bezier;
                float da = math.distance(b.a.xz, pos.xz);
                if (da < bestDistance) { bestDistance = da; best = edge.m_Start; found = true; }
                float dd = math.distance(b.d.xz, pos.xz);
                if (dd < bestDistance) { bestDistance = dd; best = edge.m_End; found = true; }
            }
            return best;
        }

        // GetAllowApply() is a bare bool; infer the likely cause from the
        // attempt's site so the log is actionable instead of generic.
        private string InferFailureReason(BuildJob job)
        {
            try
            {
                var water = World.GetOrCreateSystemManaged<WaterSystem>().GetSurfaceData(out var dep);
                dep.Complete();
                if (job.Kind == JobKind.Track)
                {
                    float elevation = job.CurrentAttempt?.Elevation ?? job.Elevation;
                    if (elevation == 0f && CrossesWater(ref water, job.From, job.To))
                        return " (likely: surface track in water)";
                    float slope = Math.Abs(job.To.y - job.From.y) /
                        Math.Max(1f, math.distance(job.From.xz, job.To.xz));
                    if (slope > 0.04f)
                        return " (likely: slope " + (slope * 100f).ToString("F1") + "% too steep)";
                    return " (likely: overlap with existing network/building or tight geometry)";
                }
                Attempt attempt = job.CurrentAttempt;
                if (attempt == null) return "";
                if (WaterUtils.SampleDepth(ref water, attempt.Pos) > 0.05f)
                    return " (likely: site in water)";
                if (job.Kind == JobKind.Station)
                    return " (likely: no train/road access, overlap with track/building, " +
                           "or lot does not fit terrain; prefab " +
                           attempt.Candidate.Prefab.name + ")";
                return " (likely: overlap, terrain fit, or no road/train access; prefab " +
                       attempt.Candidate.Prefab.name + ")";
            }
            catch
            {
                return "";
            }
        }

        private string Progress() => "[" + (m_Done + 1) + "/" + m_Total + "]";

        private void CompleteCurrent(bool ok, string detail)
        {
            BuildJob job = m_Current;
            if (job == null)
            {
                // Defensive: a job already cleared by PrepareCurrent
                // must not crash the tool or be counted twice.
                m_Phase = Phase.Define;
                return;
            }
            m_Done++;
            if (ok) m_Built++; else m_Failed++;
            Log("Build [" + m_Done + "/" + m_Total + "] " + job.Label + ": " +
                (ok ? "OK" : "FAILED") + " - " + detail + ".");
            if (job.Kind == JobKind.Track)
            {
                if (!ok) m_StartNode = Entity.Null;
                NoteSegmentChunk(job, ok);
            }
            m_Current = null;
            m_Phase = Phase.Define;
        }

        private void NoteSegmentChunk(BuildJob job, bool ok)
        {
            int index = job.SegmentIndex;
            if (index < 0) return;
            if (!ok) m_SegmentFailed.Add(index);
            if (m_SegmentChunksLeft.TryGetValue(index, out int left))
            {
                left--;
                m_SegmentChunksLeft[index] = left;
                if (left <= 0)
                {
                    PrivateRailwayGhostPreviewSystem.Instance?.MarkSegment(
                        index, built: !m_SegmentFailed.Contains(index));
                }
            }
        }

        private void FinishAll(string message)
        {
            if (message != null) Log(message);
            else Log("Construction finished: " + m_Built + " built, " + m_Failed +
                     " failed/skipped, of " + m_Total + " pieces. " +
                     "Failed segments stay red on the ghost; built segments fade out.");
            m_Queue.Clear();
            m_Current = null;
            m_Phase = Phase.Exit;
        }

        private void Release()
        {
            m_Phase = Phase.Idle;
            m_ActivePrefab = null;
            if (m_ToolSystem.activeTool == this) m_ToolSystem.activeTool = m_DefaultToolSystem;
        }

        [Preserve]
        protected override void OnStopRunning()
        {
            if (m_Phase != Phase.Idle && m_Phase != Phase.Exit)
            {
                Log("Construction interrupted. Built pieces stay; check the map before saving.");
                m_Queue.Clear();
                m_Current = null;
                m_Phase = Phase.Idle;
            }
            base.OnStopRunning();
        }

        private void Log(string line)
        {
            Mod.Log.Info("Construction: " + line);
            m_Log?.Invoke(line);
        }
    }
}
