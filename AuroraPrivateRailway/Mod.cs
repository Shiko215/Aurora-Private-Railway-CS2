using Colossal.Logging;
using Colossal.Serialization.Entities;
using Game;
using Game.Modding;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Scripting;

[assembly: System.Reflection.AssemblyVersion("0.1.0.0")]
namespace Aurora.PrivateRailway
{
    public sealed class Mod : IMod
    {
        internal static readonly ILog Log = LogManager.GetLogger("AuroraPrivateRailway").SetShowsErrorsInUI(false);
        internal static bool Active;
        internal static Panel View;
        public void OnLoad(UpdateSystem updates)
        {
            Active = true;
            updates.UpdateAt<TrialTool>(SystemUpdatePhase.ToolUpdate);
            updates.UpdateAt<PrivateRailwayConstructionTool>(SystemUpdatePhase.ToolUpdate);
            updates.UpdateAt<RailwaySystem>(SystemUpdatePhase.UIUpdate);
            updates.UpdateAt<PrivateRailwayGhostPreviewSystem>(SystemUpdatePhase.Rendering);
            updates.UpdateAt<PrivateRailwayReviewUISystem>(SystemUpdatePhase.UIUpdate);
            Log.Info("Aurora Private Railway 0.1.0 loaded (land office + proposal review)");
        }

        internal static void Close()
        {
            if (View != null) Object.Destroy(View.gameObject);
            View = null;
        }

        public void OnDispose()
        {
            Active = false;
            Close();
        }
    }

    public sealed partial class RailwaySystem : GameSystemBase
    {
        private EntityQuery stops, tracks, depots;
        private float next;
        private Game.Simulation.TerrainSystem terrain;
        private Game.Rendering.CameraUpdateSystem cameras;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            InitLand();
            terrain = World.GetOrCreateSystemManaged<Game.Simulation.TerrainSystem>();
            cameras = World.GetOrCreateSystemManaged<Game.Rendering.CameraUpdateSystem>();
            Mod.Log.Info("Railway system initialized");
            stops = Query<Game.Routes.TrainStop>();
            tracks = Query<Game.Net.TrainTrack>();
            depots = Query<Game.Buildings.TransportDepot>();
        }

        private EntityQuery Query<T>() where T : unmanaged, IComponentData
        {
            return GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<T>() },
                None = new[] { ComponentType.ReadOnly<Game.Common.Deleted>(),
                               ComponentType.ReadOnly<Game.Tools.Temp>() }
            });
        }

        [Preserve]
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            Mod.Close();
            Mod.Log.Info($"Load complete: {mode}");
            if (!Mod.Active || mode != GameMode.Game) return;
            Attach();
        }

        private void Attach()
        {
            var go = new GameObject("AuroraPrivateRailway");
            Object.DontDestroyOnLoad(go);
            Mod.View = go.AddComponent<Panel>();
            next = 0;
            Mod.Log.Info("City ready. Railway panel attached.");
        }

        [Preserve]
        protected override void OnUpdate()
        {
            if (!Mod.Active) return;
            var manager = Game.SceneFlow.GameManager.instance;
            if (manager == null || manager.isGameLoading) return;
            if (manager.gameMode != GameMode.Game) { Mod.Close(); return; }
            if (Mod.View == null) Attach();
            Mod.View.Refresh(terrain, cameras.activeCamera);
            ProcessLand(Mod.View);
            if (Mod.View.queued)
            {
                Mod.View.queued = false;
                var tool = World.GetOrCreateSystemManaged<TrialTool>();
                Mod.View.Dispatch(tool);
            }
            if (UnityEngine.Time.realtimeSinceStartup < next) return;
            next = UnityEngine.Time.realtimeSinceStartup + 3f;
            Mod.View.Stats = $"Stops {stops.CalculateEntityCount()}   Track tags {tracks.CalculateEntityCount()}   All depots {depots.CalculateEntityCount()}";
        }

        [Preserve]
        protected override void OnDestroy()
        {
            Mod.Close();
            base.OnDestroy();
        }
    }

    [Preserve]
    public sealed partial class Panel : MonoBehaviour
    {
        internal string Stats = "Reading city...";
        private Hearing session = new Hearing(410);
        private Rect bounds = new Rect(24, 135, 424, 532);
        private bool expanded;

        [Preserve]
        private void OnGUI()
        {
            if (Mod.View != this) return;
            if (Event.current.type == EventType.Repaint) { if (landTab) DrawPlots(); else DrawRoute(); }
            if (!expanded)
            {
                if (GUI.Button(new Rect(18, 125, 180, 30), "Aurora Railway  0.1.0")) expanded = true;
                return;
            }
            bounds.x = Mathf.Clamp(bounds.x, 0, Mathf.Max(0, Screen.width - bounds.width));
            bounds.y = Mathf.Clamp(bounds.y, 0, Mathf.Max(0, Screen.height - bounds.height));
            bounds = GUI.Window(GetInstanceID(), bounds, Tabs, "AURORA   /   PRIVATE RAILWAY     0.1.0");
        }

        private void Draw(int id)
        {
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && !busy;
            if (GUI.Button(new Rect(386, 3, 30, 22), "X")) expanded = false;
            GUI.Label(new Rect(15,30,400,24), "LIVE CITY   /   " + Stats);
            GUI.Label(new Rect(15,58,400,24), "TOYOKAWA DEMO    /    New budget (100M JPY)");
            for (int i=0; i<3; i++)
            {
                int amount = i==0 ? 410 : i==1 ? 390 : 350;
                if (GUI.Button(new Rect(15+i*132,84,126,26), amount.ToString())) { ClearRoute(); session = new Hearing(amount); }
            }
            var s = session;
            GUI.Label(new Rect(15,115,400,24), $"Budget {s.Budget}     Reserved {s.Reserved}     Available {s.Budget-s.Reserved}");
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && s.Open;
            bool protect = GUI.Toggle(new Rect(15,145,190,25),s.Protect,"Protect shrine");
            bool pay = GUI.Toggle(new Rect(210,145,200,25),s.Compensate,"Compensate shops");
            if (protect != s.Protect || pay != s.Compensate) s.Revise(protect,pay);
            var p = s.Current;
            GUI.Label(new Rect(15,177,400,24), $"v{s.Revision}   {p?.Name ?? "No affordable route"}   /   {s.Decision}");
            if (p != null)
            {
                GUI.Label(new Rect(15,203,400,24), $"Cost {p.Cost}      Net {p.Value}      Duration {p.Months} months");
                GUI.Label(new Rect(15,228,400,24), $"Owners {p.Votes}/4     Land {p.YesArea}/{p.TotalArea} m2     Need 2/3 each");
            }
            GUI.enabled = enabled && s.Open && p != null && p.Passes;
            if (GUI.Button(new Rect(15,260,191,32),"Approve")) s.Decide(true);
            GUI.enabled = enabled && s.Open && p != null;
            if (GUI.Button(new Rect(214,260,191,32),"Reject")) { s.Decide(false); ClearRoute(); }
            GUI.enabled = enabled && s.Decision != "Rejected";
            if (GUI.Button(new Rect(15,301,190,28), "Preview at camera")) { ClearRoute(); requested = true; }
            if (GUI.Button(new Rect(215,301,190,28), "Clear preview")) { ClearRoute(); }
            GUI.enabled = enabled;
            GUI.Label(new Rect(15,332,400,24), note);
            DrawTrial();
            GUI.enabled = wasEnabled;
            GUI.DragWindow(new Rect(0,0,380,25));
        }
    }
}
