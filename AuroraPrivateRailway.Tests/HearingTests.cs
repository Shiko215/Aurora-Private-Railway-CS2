using System;
using Aurora.PrivateRailway;

public static class HearingTests
{
    static void Check(bool pass) { if (!pass) throw new Exception("Hearing assertion failed"); }
    public static void Main()
    {
        var h = new Hearing(410);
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
        Check(h.Current.Cost == 390 && h.Current.Passes);
        h.Revise(true,true);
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
