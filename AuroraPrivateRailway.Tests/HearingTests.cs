using System;
using Aurora.PrivateRailway;

public static class HearingTests
{
    static void Check(bool pass) { if (!pass) throw new Exception("Hearing assertion failed"); }
    public static void Main()
    {
        Check(LandBook.Grid(-.1f)==-1 && LandBook.Grid(128)==1);
        var city = new LandBook();
        int bid=LandBook.Offer(-1,2,0);
        Check(city.CopyWith(-1,2,0,bid+1)==null);
        var sold=city.CopyWith(-1,2,0,bid);
        Check(city.Total==0 && city.Sales.Count==0);
        Check(sold.Funds[0]+sold.Total==3200000 && sold.Total==bid);
        Check(sold.CopyWith(-1,2,1,LandBook.Offer(-1,2,1))==null);
        Check(!sold.Record(0,1,1,3600001) && !sold.Record(1,1,-1,100));
        var restored=new LandBook();
        foreach(var entry in sold.Sales)
            Check(restored.Record(entry.X,entry.Z,entry.Buyer,entry.Price));
        Check(restored.Find(-1,2)==0 && restored.Total==bid && restored.Funds[0]==sold.Funds[0]);
        Check(restored.CopyWith(1,2,1,LandBook.Offer(1,2,1))!=null);
        var permit = new TrialPermit();
        object first = new object(), moved = new object();
        Check(!permit.Valid(null) && !permit.Consume(first));
        permit.Pass(first);
        Check(!permit.Consume(moved) && !permit.Valid(first));
        permit.Pass(first);
        permit.Clear();
        Check(!permit.Valid(first));
        permit.Pass(moved);
        Check(permit.Consume(moved) && !permit.Consume(moved));
        var h = new Hearing(410);
        var direct = h.Current;
        Check(direct.Lateral(30) == 0);
        Check(h.Current.Value == 120 && !h.Current.Passes);
        h.Decide(true);
        Check(h.Open && h.Reserved == 0);
        h.Revise(false,true);
        Check(h.Current.Votes == 3 && !h.Current.Passes);
        h.Revise(true,true);
        Check(h.Current.Cost == 402 && h.Current.Passes);
        h.Decide(true);
        h.Revise(false,false);
        h.Decide(false);
        Check(!h.Open && h.Reserved == 402 && h.Revision == 3);
        h = new Hearing(390);
        h.Revise(true,false);
        var north = h.Current;
        Check(north.Lateral(30) == 240);
        Check(h.Current.Cost == 390 && h.Current.Passes);
        h.Revise(true,true);
        var south = h.Current;
        Check(south.Lateral(30) == -240);
        foreach (var proposal in new[]{direct,north,south})
            Check(proposal.Lateral(0)==0 && proposal.Lateral(60)==0);
        for(int i=0;i<=60;i++)
            Check(north.Lateral(i) == -south.Lateral(i));
        Check(h.Current.Cost == 362);
        h.Decide(true);
        Check(h.Budget-h.Reserved == 28);
        h = new Hearing(350);
        h.Revise(true,true);
        h.Decide(true);
        Check(h.Current == null && h.Open);
        h.Revise(true,false);
        Check(h.Current.Cost == 350 && h.Current.Passes);
        h.Decide(false);
        Check(!h.Open && h.Reserved == 0);
        Check(new Hearing(0).Current == null);
    }
}
