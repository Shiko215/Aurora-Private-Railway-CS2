using System;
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
    public sealed partial class Panel
    {
        internal bool queued;
        private readonly TrialPermit permit = new TrialPermit();
        private bool busy, built, commit;
        private string result = "";
        private Entity checkedPrefab;
        private bool Ready => !built && !requested && points != null &&
            version == session.Revision && session.Decision == "Approved";

        private void DrawTrial()
        {
            var enabled = UnityEngine.GUI.enabled;
            UnityEngine.GUI.enabled = enabled && Ready;
            if (UnityEngine.GUI.Button(new UnityEngine.Rect(15,360,190,30),"1. Check yellow span"))
            {
                permit.Clear();
                commit = false;
                busy = queued = true;
            }
            UnityEngine.GUI.enabled = enabled && Ready && permit.Valid(points);
            if (UnityEngine.GUI.Button(new UnityEngine.Rect(215,360,190,30),"2. BUILD real track"))
            {
                if (!permit.Consume(points)) return;
                commit = busy = queued = true;
            }
            UnityEngine.GUI.enabled = enabled;
            UnityEngine.GUI.Label(new UnityEngine.Rect(15,396,400,46),
                busy ? "Checking game tool..." : built ? "Trial submitted. Inspect city before saving. " + result :
                result.Length > 0 ? result : "Approve with preview to test the middle 120 m.");
            UnityEngine.GUI.Label(new UnityEngine.Rect(15,446,400,35),
                "BUILD changes your city and may cost money.\nUse a test save. Reset does not undo construction.");
        }

        internal void Dispatch(TrialTool tool)
        {
            try
            {
                if (!Ready) { Done("Preview changed"); return; }
                tool.Begin(this,points[28],points[32],commit,checkedPrefab);
            }
            catch (Exception e) { Done("Check failed: "+e.Message); Mod.Log.Error(e,"Trial"); }
        }

        internal void Done(string message, Entity prefab = default, bool submitted = false)
        {
            busy = false;
            built |= submitted;
            permit.Clear();
            if (!built && prefab != Entity.Null) permit.Pass(points);
            checkedPrefab = prefab;
            result = message;
            Mod.Log.Info("Trial: "+message);
        }
    }

    // One isolated ground-level chord. Both passes recreate native definitions.
    public sealed partial class TrialTool : ObjectToolBaseSystem
    {
        private enum Phase { Idle, Define, Validate, Verify, Exit }
        private Phase phase;
        private EntityQuery tracks, ghostEdges, liveEdges, edits;
        private Panel panel;
        private PrefabBase prefab;
        private Entity asset;
        private float3 a,d;
        private bool build,submitted;
        private string summary;
        public override string toolID => "AuroraPrivateRailway.Trial";
        public override PrefabBase GetPrefab() => prefab;
        public override bool TrySetPrefab(PrefabBase value) => false;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            tracks = GetEntityQuery(ComponentType.ReadOnly<TrackData>(),ComponentType.ReadOnly<PrefabData>());
            ghostEdges = GetEntityQuery(ComponentType.ReadOnly<Temp>(),ComponentType.ReadOnly<Edge>(),
                ComponentType.ReadOnly<Curve>(),ComponentType.ReadOnly<PrefabRef>());
            liveEdges = GetEntityQuery(ComponentType.ReadOnly<Edge>(),ComponentType.ReadOnly<Curve>(),
                ComponentType.ReadOnly<PrefabRef>(),ComponentType.Exclude<Temp>(),ComponentType.Exclude<Deleted>());
            edits = GetEntityQuery(ComponentType.ReadOnly<Temp>(),ComponentType.Exclude<Deleted>());
        }

        private Entity FindTrack(out string failure)
        {
            var registry = World.GetOrCreateSystemManaged<PrefabSystem>();
            Entity choice = Entity.Null;
            prefab = null;
            int trains = 0, locked = 0, unresolved = 0;
            using var items = tracks.ToEntityArray(Allocator.Temp);
            foreach (var e in items)
            {
                if (EntityManager.GetComponentData<TrackData>(e).m_TrackType != TrackTypes.Train) continue;
                trains++;
                if (!registry.TryGetPrefab<PrefabBase>(e,out var candidate) || candidate == null)
                {
                    unresolved++;
                    continue;
                }
                var name = candidate.name;
                if (name != "Double Train Track" && name != "Twoway Train Track") continue;
                bool hasLock = EntityManager.HasComponent<Game.Prefabs.Locked>(e);
                bool isLocked = hasLock && EntityManager.IsComponentEnabled<Game.Prefabs.Locked>(e);
                Mod.Log.Info($"Track {name}: hasLocked={hasLock}, enabled={isLocked}");
                if (isLocked) { locked++; continue; }
                if (choice != Entity.Null && name != "Double Train Track") continue;
                choice = e;
                prefab = candidate;
            }
            Mod.Log.Info($"Track scan: total={items.Length} trains={trains} unresolved={unresolved} locked={locked} selected={prefab?.name}");
            failure = locked > 0 ? "Vanilla track locked. Unlock trains in city progression." :
                trains == 0 ? "No active train prefabs. See track scan log." :
                unresolved > 0 ? "Train prefab lookup failed. See track scan log." :
                "No supported vanilla track name. See track scan log.";
            return choice;
        }

        internal void Begin(Panel view, float3 from, float3 to, bool commit, Entity expected)
        {
            if (phase != Phase.Idle || m_ToolSystem.activeTool != m_DefaultToolSystem)
            { view.Done("Close other tools and retry."); return; }
            asset = FindTrack(out var failure);
            if (asset == Entity.Null) { view.Done(failure); return; }
            if (commit && expected != asset) { view.Done("Track changed. Run Check again."); return; }
            var heights = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData(true);
            var water = World.GetOrCreateSystemManaged<WaterSystem>().GetSurfaceData(out var dependency);
            dependency.Complete();
            float step = math.distance(from.xz,to.xz)/24, previous = 0, grade = 0;
            if (!(step >= 4 && step <= 6)) { view.Done("Invalid span"); return; }
            for(int i=0;i<=24;i++)
            {
                var p = math.lerp(from,to,i/24f);
                p.y = TerrainUtils.SampleHeight(ref heights,p);
                float depth = WaterUtils.SampleDepth(ref water,p);
                if (!math.isfinite(p.y) || !math.isfinite(depth) || depth > .05f)
                { view.Done("Wet or invalid terrain. Move preview."); return; }
                if (i==0) a=p;
                else grade=math.max(grade,math.abs(p.y-previous)/step);
                previous=p.y;
                if(i==24) d=p;
            }
            if (grade > .04f) { view.Done($"Grade {grade:P1} exceeds trial limit 4%."); return; }
            if (Matches(liveEdges)) { view.Done("Track already present."); return; }
            summary = $"{prefab.name} / {step*24:F0} m / max grade {grade:P1}";
            panel=view;
            submitted=false;
            build=commit;
            phase=Phase.Define;
            m_ToolSystem.activeTool=this;
            if(m_ToolSystem.activeTool!=this) { Finish("Could not activate trial tool"); Release(); }
        }

        private bool Matches(EntityQuery query)
        {
            using var entities = query.ToEntityArray(Allocator.Temp);
            foreach(var e in entities)
            {
                if (EntityManager.GetComponentData<PrefabRef>(e).m_Prefab!=asset) continue;
                var b=EntityManager.GetComponentData<Curve>(e).m_Bezier;
                if ((math.distance(b.a.xz,a.xz)<2 && math.distance(b.d.xz,d.xz)<2) ||
                    (math.distance(b.a.xz,d.xz)<2 && math.distance(b.d.xz,a.xz)<2)) return true;
            }
            return false;
        }

        private bool IsIsolated()
        {
            if (ghostEdges.CalculateEntityCount()!=1 || !Matches(ghostEdges)) return false;
            using var changes = edits.ToComponentDataArray<Temp>(Allocator.Temp);
            foreach(var t in changes)
                if (t.m_Original != Entity.Null || (t.m_Flags & (TempFlags.Delete|TempFlags.Replace|TempFlags.Modify)) != 0)
                    return false;
            return true;
        }

        private void Define()
        {
            var curve=new Bezier4x3(a,math.lerp(a,d,1f/3),math.lerp(a,d,2f/3),d);
            CoursePos Endpoint(float t,CoursePosFlags flag) => new CoursePos {
                m_Position=t==0?a:d, m_CourseDelta=t, m_ParentMesh=-1,
                m_Flags=flag|CoursePosFlags.IsLeft|CoursePosFlags.IsRight,
                m_Rotation=NetUtils.GetNodeRotation(MathUtils.Tangent(curve,t))
            };
            var buffer=m_ToolOutputBarrier.CreateCommandBuffer();
            var entity=buffer.CreateEntity();
            buffer.AddComponent(entity,new CreationDefinition {
                m_Prefab=asset,m_Flags=CreationFlags.SubElevation,
                m_RandomSeed=RandomSeed.Next().GetRandom(0).NextInt()
            });
            buffer.AddComponent(entity,default(Updated));
            buffer.AddComponent(entity,new NetCourse {
                m_Curve=curve,m_Length=MathUtils.Length(curve),m_FixedIndex=-1,
                m_StartPosition=Endpoint(0,CoursePosFlags.IsFirst),
                m_EndPosition=Endpoint(1,CoursePosFlags.IsLast)
            });
        }

        [Preserve]
        protected override JobHandle OnUpdate(JobHandle deps)
        {
            applyMode=ApplyMode.None;
            try
            {
                if (phase==Phase.Idle || phase==Phase.Exit) { Release(); return deps; }
                if (!Mod.Active || panel==null || panel!=Mod.View || Game.SceneFlow.GameManager.instance.isGameLoading)
                { applyMode=ApplyMode.Clear; Finish("Trial cancelled"); return deps; }
                switch(phase)
                {
                    case Phase.Define:
                        applyMode=ApplyMode.Clear;
                        Define();
                        phase=Phase.Validate;
                        break;
                    case Phase.Validate:
                        applyMode=ApplyMode.Clear;
                        if(!GetAllowApply()) Finish("Blocked by game validation.");
                        else if(!IsIsolated()) Finish("Need a single clear span. Try empty flat land.");
                        else if(!build) Finish(summary+" / Check passed",asset);
                        else
                        {
                            submitted=true;
                            applyMode=ApplyMode.Apply;
                            phase=Phase.Verify;
                        }
                        break;
                    case Phase.Verify:
                        Finish(Matches(liveEdges)?"Track edge found.":"Result unconfirmed. Check map.");
                        break;
                }
            }
            catch(Exception e)
            {
                applyMode=ApplyMode.Clear;
                Mod.Log.Error(e,"Native rail trial");
                Finish("Tool error. Check map and log.");
            }
            return deps;
        }

        private void Finish(string message,Entity ok=default)
        {
            if(panel!=null) panel.Done(message,ok,submitted);
            panel=null;
            phase=Phase.Exit;
        }
        private void Release()
        {
            phase=Phase.Idle;
            prefab=null;
            if(m_ToolSystem.activeTool==this) m_ToolSystem.activeTool=m_DefaultToolSystem;
        }
        [Preserve]
        protected override void OnStopRunning()
        {
            if (panel!=null) Finish("Interrupted. Inspect city.");
            phase=Phase.Idle;
            prefab=null;
            base.OnStopRunning();
        }
    }
}
