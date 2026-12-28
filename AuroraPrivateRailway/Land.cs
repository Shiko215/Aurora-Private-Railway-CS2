using Colossal.Serialization.Entities;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Scripting;
using Node = Game.Areas.Node;

namespace Aurora.PrivateRailway
{
    public sealed partial class RailwaySystem : IDefaultSerializable
    {
        private LandBook book = new LandBook();
        private EntityQuery cityTiles;
        private CitySystem citySystem;
        private bool invalid;
        private void InitLand()
        {
            citySystem = World.GetOrCreateSystemManaged<CitySystem>();
            cityTiles = GetEntityQuery(ComponentType.ReadOnly<Game.Areas.MapTile>(),
                ComponentType.ReadOnly<Node>(),ComponentType.Exclude<Game.Common.Native>(),
                ComponentType.Exclude<Game.Common.Deleted>(),ComponentType.Exclude<Game.Tools.Temp>());
        }

        [Preserve]
        public void SetDefaults(Context context) { book = new LandBook(); invalid = false; }

        [Preserve]
        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(1);
            writer.Write(invalid ? -1 : book.Sales.Count);
            if (invalid) return;
            foreach (var s in book.Sales)
            {
                writer.Write(s.X); writer.Write(s.Z); writer.Write(s.Buyer); writer.Write(s.Price);
            }
        }

        [Preserve]
        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out int schema);
            reader.Read(out int count);
            invalid = schema!=1 || count<0 || count>LandBook.Limit;
            var nextBook = new LandBook();
            if (!invalid)
                for (int i=0;i<count;i++)
                {
                    reader.Read(out int x); reader.Read(out int z);
                    reader.Read(out int buyer); reader.Read(out int price);
                    if (!nextBook.Record(x,z,buyer,price)) invalid=true;
                }
            book = invalid ? new LandBook() : nextBook;
            Mod.Log.Info($"Restored {book.Sales.Count} sales, disabled={invalid}");
        }

        private static bool Contains(DynamicBuffer<Node> nodes,float x,float z)
        {
            bool inside=false;
            for(int i=0,j=nodes.Length-1;i<nodes.Length;j=i++)
            {
                var p=nodes[i].m_Position;
                var q=nodes[j].m_Position;
                if ((p.z>z)!=(q.z>z) && x<(q.x-p.x)*(z-p.z)/(q.z-p.z)+p.x)
                    inside=!inside;
            }
            return inside;
        }

        // Restrict sales to a single purchased tile, away from its boundaries.
        private bool Owned(int x,int z)
        {
            using var tiles=cityTiles.ToEntityArray(Allocator.Temp);
            float left=x*128, top=z*128;
            foreach(var tile in tiles)
            {
                var poly=EntityManager.GetBuffer<Node>(tile,true);
                if(Contains(poly,left,top) && Contains(poly,left+128,top) &&
                   Contains(poly,left,top+128) && Contains(poly,left+128,top+128)) return true;
            }
            return false;
        }

        private void ProcessLand(Panel ui)
        {
            ui.Book=book;
            if (ui.Recall) { ui.Recall=false; var h=terrain.GetHeightData(true); ui.ShowPlot(ref h); ui.Eligible=false; }
            if (!ui.Pick && !ui.Sell) return;
            bool pick=ui.Pick;
            ui.Pick=ui.Sell=false;
            try
            {
                if (invalid) { ui.Eligible=false; ui.Message="Invalid registry. Sales disabled."; return; }
                if (pick)
                {
                    ui.Eligible=false;
                    ui.SelectPlot(terrain);
                    if (ui.Selected && book.Find(ui.X,ui.Z)<0)
                    {
                        ui.Eligible=Owned(ui.X,ui.Z);
                        ui.Message=ui.Eligible ? "Municipal plot. Choose a bid, then confirm sale." :
                            "Outside or across tile borders. Move further inside.";
                    }
                    return;
                }
                int x=ui.X,z=ui.Z,buyer=ui.Buyer;
                if (!ui.Selected || !ui.Eligible || buyer<0 || buyer>2) return;
                ui.Buyer=-1;
                if (!Owned(x,z)) { ui.Message="Choose a plot fully inside a purchased tile."; return; }
                int price=LandBook.Offer(x,z,buyer);
                var staged=book.CopyWith(x,z,buyer,price);
                if (staged==null) { ui.Message="Sale refused. Check ownership, funds or limit."; return; }
                var entity=citySystem.City;
                var money=EntityManager.GetComponentData<Game.City.PlayerMoney>(entity);
                if (!money.m_Unlimited)
                {
                    int before=money.money;
                    money.Add(price);
                    if ((long)money.money-before!=price)
                    { ui.Message="Treasury limit. No sale."; return; }
                    EntityManager.SetComponentData(entity,money);
                }
                book=staged;
                ui.Eligible=false;
                ui.Book=book;
                ui.Message=money.m_Unlimited ? "Sold. Unlimited money: ledger only." : $"Sold. Treasury +{price:N0}";
                Mod.Log.Info($"Sold {x}/{z} to {buyer} for {price}, unlimited={money.m_Unlimited}");
            }
            catch(System.Exception e) { ui.Message="Trade error. Check log."; Mod.Log.Error(e,"Land sale"); }
        }
    }

    public sealed partial class Panel
    {
        internal LandBook Book;
        internal bool Pick,Sell,Selected,Eligible;
        internal int X,Z,Buyer=-1;
        internal string Message="Aim at purchased land, then select a plot.";
        private bool landTab=true;
        private int previous=-1;
        private Vector3[] corners;

        internal void SelectPlot(TerrainSystem terrain)
        {
            Selected=false; Buyer=-1;
            if (mapCamera==null) { Message="No camera."; return; }
            var ray=mapCamera.ViewportPointToRay(new Vector3(.5f,.5f,0));
            var h=terrain.GetHeightData(true);
            float low=0,high=32000;
            for(int i=0;i<21;i++)
            {
                float t=(low+high)/2;
                var p=ray.GetPoint(t);
                if (p.y>Height(ref h,p)) low=t; else high=t;
            }
            var hit=ray.GetPoint(high);
            if(ray.direction.y>-.18f || Mathf.Abs(hit.y-Height(ref h,hit))>3)
            { Message="Tilt down and zoom in."; return; }
            X=LandBook.Grid(hit.x); Z=LandBook.Grid(hit.z);
            ShowPlot(ref h);
        }

        internal void ShowPlot(ref TerrainHeightData h)
        {
            corners=new Vector3[4];
            for(int i=0;i<4;i++)
            {
                var p=new Vector3((X+(i==1||i==2?1:0))*128,0,(Z+(i>=2?1:0))*128);
                p.y=Height(ref h,p)+2;
                corners[i]=p;
            }
            Selected=true;
            previous=Book.Find(X,Z);
            Message=previous<0 ? "Choose a bidder. City ownership checked at sale." : "Registered title. Resale blocked.";
        }

        private void DrawPlots()
        {
            if (!expanded || mapCamera==null || Book==null) return;
            float cx=Screen.width*.5f,cy=Screen.height*.5f;
            GUI.DrawTexture(new Rect(cx-8,cy,16,2),Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(cx,cy-8,2,16),Texture2D.whiteTexture);
            if (!Selected) return;
            var old=GUI.matrix; var color=GUI.color;
            try
            {
                int n=Book.Find(X,Z);
                GUI.color=n<0 ? Color.yellow : Green;
                for(int i=0;i<4;i++)
                {
                    var a=mapCamera.WorldToScreenPoint(corners[i]);
                    var b=mapCamera.WorldToScreenPoint(corners[(i+1)%4]);
                    if(a.z<=0||b.z<=0) continue;
                    var p=new Vector2(a.x,Screen.height-a.y);
                    var d=new Vector2(b.x-a.x,a.y-b.y);
                    GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y,d.x)*Mathf.Rad2Deg,p);
                    GUI.DrawTexture(new Rect(p.x,p.y-2,d.magnitude,4),Texture2D.whiteTexture);
                    GUI.matrix=old;
                }
                var at=mapCamera.WorldToScreenPoint((corners[0]+corners[2])*.5f);
                if(at.z>0) GUI.Box(new Rect(at.x-80,Screen.height-at.y-34,160,24),
                    n<0 ? "Parcel "+X+"/"+Z : LandBook.Companies[Book.Sales[n].Buyer]);
            }
            finally { GUI.color=color; GUI.matrix=old; }
        }

        private void Tabs(int id)
        {
            bool enabled=GUI.enabled;
            GUI.enabled=enabled && !busy && !Pick && !Sell;
            if (GUI.Button(new Rect(14,492,192,30),"Land sales")) landTab=true;
            if (GUI.Button(new Rect(216,492,192,30),"Rail trial")) { landTab=false; Buyer=-1; }
            if (!landTab) { GUI.enabled=enabled; Draw(id); return; }
            if (GUI.Button(new Rect(386,3,30,22),"X")) { expanded=false; Buyer=-1; }
            if (Book==null) { GUI.enabled=enabled; return; }
            GUI.Label(new Rect(16,30,395,24),$"LAND OFFICE   /   {Book.Sales.Count} sold     Proceeds {Book.Total:N0}");
            if (GUI.Button(new Rect(16,60,390,30),"Select 128 m x 128 m plot at crosshair")) { Buyer=-1; Pick=true; }
            int n=Selected ? Book.Find(X,Z) : -1;
            GUI.Label(new Rect(16,100,394,25),Selected ?
                $"Parcel {X}/{Z}    16,384 m2    Estimate {LandBook.Value(X,Z):N0}" : "Select a parcel to request offers");
            GUI.Label(new Rect(16,128,394,26),n<0 ? (Eligible ? "CITY LAND    /    BIDDER   /   PLAN   /   PRICE" : "NO ACTIVE TENDER") :
                $"Owner: {LandBook.Companies[Book.Sales[n].Buyer]}   Paid {Book.Sales[n].Price:N0}");
            for (int i=0;i<3;i++)
            {
                int bid=LandBook.Offer(X,Z,i);
                GUI.enabled=enabled && Selected && Eligible && !Pick && !Sell && n<0 && bid<=Book.Funds[i];
                if (GUI.Button(new Rect(16,155+54*i,390,29),
                    $"{LandBook.Companies[i]}   /   {LandBook.Plans[i]}   /   {(Selected?bid.ToString("N0"):"--")}")) Buyer=i;
                GUI.enabled=enabled;
                GUI.Label(new Rect(20,184+54*i,390,22),$"Cash {Book.Funds[i]:N0}"+(Buyer==i?$"    After sale {Book.Funds[i]-bid:N0}":""));
            }
            GUI.enabled=enabled && !Pick && !Sell && Buyer>=0 && n<0;
            if(GUI.Button(new Rect(16,323,180,32), Buyer<0 ? "Select an offer" :
                $"SELL / {LandBook.Offer(X,Z,Buyer):N0}")) Sell=true;
            if(GUI.Button(new Rect(202,323,84,32),"Decline")) { Buyer=-1; Message="Offer declined. No sale."; }
            // Stakeholder review: refer the selected offer to the proposal
            // panel, which loads that company's alignment anchored on this
            // parcel and draws its ghost (Ctrl+Shift+P toggles the panel).
            if(GUI.Button(new Rect(292,323,114,32),"Review plan"))
                PrivateRailwayReviewPanel.OpenForOffer(
                    LandBook.Companies[Buyer], X, Z, LandBook.Offer(X,Z,Buyer));
            GUI.enabled=enabled;
            GUI.Label(new Rect(16,363,398,42),Message);
            GUI.Label(new Rect(16,405,398,42),"Mod title only. No demolition or zoning change.\nSELL credits city funds except in unlimited mode.");
            GUI.enabled=enabled && Book.Sales.Count>0 && !Sell && !Pick;
            if (GUI.Button(new Rect(16,450,390,28),"Review next sold parcel"))
            {
                previous=(previous+1)%Book.Sales.Count;
                var sale=Book.Sales[previous];
                X=sale.X; Z=sale.Z; Buyer=-1; Recall=true; Selected=false;
            }
            GUI.enabled=enabled;
            GUI.DragWindow(new Rect(0,0,380,25));
        }
        internal bool Recall;
    }
}
