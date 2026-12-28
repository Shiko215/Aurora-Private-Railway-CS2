using System;
using System.Linq;

namespace Aurora.PrivateRailway
{
    // Toyokawa demonstration. Values are in units of 100 million JPY.
    public sealed class Proposal
    {
        public readonly string Name;
        public readonly int Offset;
        // 60 samples plus endpoint. Fixed termini, smoothly displaced middle.
        public float Lateral(int index)
        {
            if (index < 0 || index > 60) throw new ArgumentOutOfRangeException(nameof(index));
            double s = Math.Sin(index * Math.PI / 60);
            return index == 60 ? 0 : (float)(Offset * s * s);
        }
        public readonly int Cost, Months, Votes, YesArea, TotalArea, Value;
        public bool Passes => Votes * 3 >= 8 && YesArea * 3 >= TotalArea * 2;

        public Proposal(string name, int offset, int cost, int months, int income,
                        int parcelArea, bool ownerAgrees, bool compensation)
        {
            Name = name; Offset = offset;
            Cost = cost + (compensation ? 12 : 0);
            Months = months + (compensation ? 2 : 0);
            // Farm (two lots), factory, shop association and corridor landowner.
            Votes = 2 + (ownerAgrees ? 1 : 0) + (compensation ? 1 : 0);
            YesArea = 4500 + (ownerAgrees ? parcelArea : 0) + (compensation ? 2000 : 0);
            TotalArea = 6500 + parcelArea;
            Value = income - Cost - (4 - Votes) * 10;
        }
    }

    public sealed class Hearing
    {
        public readonly int Budget;
        public bool Protect { get; private set; }
        public bool Compensate { get; private set; }
        public Proposal Current { get; private set; }
        public int Revision { get; private set; }
        public string Decision { get; private set; } = "Pending";
        public int Reserved => Decision == "Approved" ? Current.Cost : 0;
        public bool Open => Decision == "Pending";
        public Hearing(int budget)
        {
            if (budget < 0) throw new ArgumentOutOfRangeException(nameof(budget));
            Budget = budget;
            Revise(false, false);
        }

        public void Revise(bool protect, bool compensate)
        {
            if (!Open) return;
            Protect = protect;
            Compensate = compensate;
            Revision++;
            var direct = new Proposal("Central / Shrine", 0,320,36,460,5500,false,compensate);
            Current = new[] {
                direct,
                new Proposal("North / Kitada",240,390,42,455,3500,true,compensate),
                new Proposal("South / Industrial",-240,350,39,380,2500,true,compensate)
            }.Where(p => !(p == direct && protect) && p.Cost <= Budget && p.Value > 0)
             .OrderByDescending(p => p.Value).ThenBy(p => p.Cost).FirstOrDefault();
        }

        public void Decide(bool approve)
        {
            if (!Open || Current == null || (approve && !Current.Passes)) return;
            Decision = approve ? "Approved" : "Rejected";
        }
    }

    // A new preview allocates a new point array even at the same camera position.
    public sealed class TrialPermit
    {
        private object checkedRoute;
        public bool Valid(object route) => route != null && ReferenceEquals(checkedRoute,route);
        public void Clear() => checkedRoute = null;
        public void Pass(object route) => checkedRoute = route;
        public bool Consume(object route)
        {
            bool pass = Valid(route);
            Clear();
            return pass;
        }
    }
}
