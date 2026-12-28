using Game.Simulation;
using Unity.Mathematics;
using UnityEngine;

namespace Aurora.PrivateRailway
{
    public sealed partial class Panel
    {
        private Camera mapCamera;
        private Vector3[] points;
        private Vector3 origin, along, across;
        private bool requested, anchored;
        private int version;
        private string note = "Look down at the city, then preview.";
        private static readonly Color Blue = new Color(.08f,.82f,1f,.90f);
        private static readonly Color Green = new Color(.2f,1f,.58f,.95f);

        private void ClearRoute()
        {
            permit.Clear();
            result = "";
            requested = anchored = false;
            points = null;
            note = "Preview off";
        }

        private static float Height(ref TerrainHeightData data, Vector3 p)
        {
            return TerrainUtils.SampleHeight(ref data, new float3(p.x,0,p.z));
        }

        internal void Refresh(TerrainSystem terrain, Camera camera)
        {
            mapCamera = camera != null ? camera : Camera.main;
            var p = session.Current;
            if (session.Decision == "Rejected" || p == null)
            {
                if (requested || points != null) ClearRoute();
                return;
            }
            if (!requested && (!anchored || version == session.Revision)) return;
            if (mapCamera == null) { note = "Waiting for map camera"; return; }
            try
            {
                var data = terrain.GetHeightData(true);
                if (requested)
                {
                    ClearRoute();
                    var ray = mapCamera.ViewportPointToRay(new Vector3(.5f,.5f,0));
                    if (ray.direction.y > -.18f) { note = "Tilt camera down and retry."; return; }
                    float lo = 0, hi = 32000;
                    for (int i=0; i<20; i++)
                    {
                        float mid = (lo+hi)*.5f;
                        var probe = ray.GetPoint(mid);
                        if (probe.y > Height(ref data,probe)) lo = mid;
                        else hi = mid;
                    }
                    origin = ray.GetPoint(hi);
                    if (Mathf.Abs(origin.y-Height(ref data,origin)) > 3)
                    { note = "No ground hit. Zoom in and retry."; return; }
                    along = Vector3.ProjectOnPlane(mapCamera.transform.right,Vector3.up).normalized;
                    across = Vector3.Cross(along, Vector3.up);
                    anchored = true;
                }
                var route = new Vector3[61];
                for (int i=0; i<route.Length; i++)
                {
                    var v = origin + along*((i-30)*30f) + across*p.Lateral(i);
                    v.y = Height(ref data,v)+3f;
                    route[i] = v;
                }
                version = session.Revision;
                points = route;
                note = "4 stops / 1.8 km span / conceptual alignment";
                Mod.Log.Info($"Preview v{version}: {p.Name}, 61 terrain samples");
            }
            catch (System.Exception ex)
            {
                ClearRoute();
                note = "Terrain unavailable. See mod log.";
                Mod.Log.Error(ex,"Preview failed");
            }
        }

        private void DrawRoute()
        {
            if (points == null || mapCamera == null || version != session.Revision) return;
            var saved = GUI.matrix;
            var tint = GUI.color;
            try
            {
                var color = session.Open ? Blue : Green;
                Vector2 prev = default;
                bool last = false;
                for (int i=0; i<points.Length; i++)
                {
                    var screen = mapCamera.WorldToScreenPoint(points[i]);
                    if (screen.z <= mapCamera.nearClipPlane) { last = false; continue; }
                    var pos = new Vector2(screen.x, Screen.height-screen.y);
                    if (last)
                    {
                        var d = pos-prev;
                        GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y,d.x)*Mathf.Rad2Deg, prev);
                        GUI.color = i > 28 && i <= 32 && !session.Open ? Color.yellow : color;
                        GUI.DrawTexture(new Rect(prev.x,prev.y-2,d.magnitude+1,4),Texture2D.whiteTexture);
                        GUI.matrix = saved;
                    }
                    if (i%20 == 0)
                    {
                        GUI.color = Color.black;
                        GUI.DrawTexture(new Rect(pos.x-8,pos.y-8,16,16),Texture2D.whiteTexture);
                        GUI.color = Color.white;
                        GUI.DrawTexture(new Rect(pos.x-5,pos.y-5,10,10),Texture2D.whiteTexture);
                        GUI.Box(new Rect(pos.x-21,pos.y-35,42,23),"S"+(i/20+1));
                    }
                    prev = pos;
                    last = true;
                }
            }
            finally { GUI.matrix = saved; GUI.color = tint; }
        }
    }
}
