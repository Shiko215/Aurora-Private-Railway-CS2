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
        }

        private Phase m_Phase;
        private readonly Queue<BuildJob> m_Queue = new Queue<BuildJob>();
        private BuildJob m_Current;
        private Action<string> m_Log;
        private PrivateRailwayProposal m_Proposal;
        private Entity m_TrackPrefabEntity;
        private PrefabBase m_TrackPrefab;
        private Entity m_StationPrefabEntity;
        private PrefabBase m_StationPrefab;
        private Entity m_DepotPrefabEntity;
        private PrefabBase m_DepotPrefab;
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
                " using " + m_TrackPrefab.name +
                (m_StationPrefab != null ? ", station prefab " + m_StationPrefab.name : ", no station prefab found (stations stay markers)") +
                (m_DepotPrefab != null ? ", depot prefab " + m_DepotPrefab.name : ", no depot prefab found (depot stays a marker)") + ".");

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
                    m_Queue.Enqueue(new BuildJob
                    {
                        Kind = JobKind.Track,
                        SegmentIndex = i,
                        Label = "segment " + (i + 1) + "/" + m_Proposal.Segments.Count +
                                " chunk " + (c + 1) + "/" + chunks + " (" + s.Structure + ")",
                        From = from,
                        To = to,
                        Elevation = chunkElevation,
                        Structure = s.Structure,
                    });
                }
            }

            for (int i = 0; i < m_Proposal.Stations.Count; i++)
            {
                ProposalStation st = m_Proposal.Stations[i];
                // Offset the building beside the track so its lot does not
                // sit on the rails; direction from neighbouring stations.
                float2 dir = StationDirection(i);
                float2 side = new float2(-dir.y, dir.x);
                var pos = new float3(st.X + side.x * 56f, 0f, st.Z + side.y * 56f);
                pos = ShiftToDryLand(ref water, pos, "Station " + st.Name);
                pos.y = TerrainUtils.SampleHeight(ref heights, pos);
                m_Queue.Enqueue(new BuildJob
                {
                    Kind = JobKind.Station,
                    Label = "station " + st.Name,
                    From = pos,
                    RotationY = math.atan2(dir.x, dir.y),
                });
            }

            var depot = new float3(m_Proposal.DepotX, 0f, m_Proposal.DepotZ);
            depot = ShiftToDryLand(ref water, depot, "Depot");
            depot.y = TerrainUtils.SampleHeight(ref heights, depot);
            m_Queue.Enqueue(new BuildJob
            {
                Kind = JobKind.Depot,
                Label = "depot",
                From = depot,
                RotationY = 0f,
            });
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
            m_StationPrefabEntity = Entity.Null; m_StationPrefab = null;
            m_DepotPrefabEntity = Entity.Null; m_DepotPrefab = null;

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
                    if (isDepot && m_DepotPrefabEntity == Entity.Null)
                    {
                        m_DepotPrefabEntity = e;
                        m_DepotPrefab = candidate;
                        continue;
                    }
                    if (name.IndexOf("Train Station", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        name.IndexOf("Cargo", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        // Prefer the plainest name (fewest qualifiers).
                        if (m_StationPrefab == null || name.Length < m_StationPrefab.name.Length)
                        {
                            m_StationPrefabEntity = e;
                            m_StationPrefab = candidate;
                        }
                    }
                }
            }
            Mod.Log.Info("Construction prefabs: track=" + (m_TrackPrefab?.name ?? "none") +
                " station=" + (m_StationPrefab?.name ?? "none") +
                " depot=" + (m_DepotPrefab?.name ?? "none"));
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
                                CompleteCurrent(false, "skipped before definition");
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
                            CompleteCurrent(false, "blocked by game validation");
                        }
                        else
                        {
                            applyMode = ApplyMode.Apply;
                            m_Phase = Phase.Verify;
                        }
                        break;
                    case Phase.Verify:
                        bool ok = VerifyCurrent();
                        CompleteCurrent(ok, ok ? "built and verified" :
                            "applied but result unconfirmed on the map");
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
                    if (m_StationPrefabEntity == Entity.Null)
                    {
                        Log("Build " + Progress() + " " + job.Label +
                            ": no unlocked train-station prefab; stays a ghost marker only.");
                        m_Failed++;
                        m_Done++;
                        m_Current = null;
                        return false;
                    }
                    m_ActivePrefab = m_StationPrefab;
                    return true;
                default:
                    if (m_DepotPrefabEntity == Entity.Null)
                    {
                        Log("Build " + Progress() + " " + job.Label +
                            ": no unlocked train-depot prefab; stays a ghost marker only.");
                        m_Failed++;
                        m_Done++;
                        m_Current = null;
                        return false;
                    }
                    m_ActivePrefab = m_DepotPrefab;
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
                var curve = new Bezier4x3(job.From,
                    math.lerp(job.From, job.To, 1f / 3f),
                    math.lerp(job.From, job.To, 2f / 3f), job.To);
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
                    m_Elevation = new float2(job.Elevation),
                    m_StartPosition = CourseEnd(job.From, curve, 0f, CoursePosFlags.IsFirst, job.Elevation, m_StartNode),
                    m_EndPosition = CourseEnd(job.To, curve, 1f, CoursePosFlags.IsLast, job.Elevation, Entity.Null),
                });
            }
            else
            {
                Entity prefabEntity = job.Kind == JobKind.Station
                    ? m_StationPrefabEntity : m_DepotPrefabEntity;
                var rotation = quaternion.RotateY(job.RotationY);
                buffer.AddComponent(entity, new CreationDefinition
                {
                    m_Prefab = prefabEntity,
                    m_RandomSeed = RandomSeed.Next().GetRandom(0).NextInt(),
                });
                buffer.AddComponent(entity, default(Updated));
                buffer.AddComponent(entity, new ObjectDefinition
                {
                    m_ParentMesh = -1,
                    m_Position = job.From,
                    m_Rotation = rotation,
                    m_LocalPosition = job.From,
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
            Entity prefabEntity = job.Kind == JobKind.Station
                ? m_StationPrefabEntity : m_DepotPrefabEntity;
            using var entities = m_LiveBuildings.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                if (EntityManager.GetComponentData<PrefabRef>(e).m_Prefab != prefabEntity) continue;
                float3 pos = EntityManager.GetComponentData<Game.Objects.Transform>(e).m_Position;
                if (math.distance(pos.xz, job.From.xz) < 96f) return true;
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
                if ((math.distance(b.a.xz, job.From.xz) < 4f && math.distance(b.d.xz, job.To.xz) < 4f) ||
                    (math.distance(b.a.xz, job.To.xz) < 4f && math.distance(b.d.xz, job.From.xz) < 4f))
                    return true;
            }
            return false;
        }

        private Entity FindNodeNear(float3 pos, out bool found)
        {
            found = false;
            Entity best = Entity.Null;
            float bestDistance = 6f;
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

        private string Progress() => "[" + (m_Done + 1) + "/" + m_Total + "]";

        private void CompleteCurrent(bool ok, string detail)
        {
            BuildJob job = m_Current;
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
