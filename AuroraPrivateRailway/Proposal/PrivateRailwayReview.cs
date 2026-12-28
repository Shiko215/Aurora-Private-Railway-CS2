using System;
using System.Collections.Generic;

namespace Aurora.PrivateRailway
{
    /// <summary>Cost split mirroring mcp-server computeCosts (spike formulas).</summary>
    public sealed class ProposalCosts
    {
        public long CivilWorks;
        public long Stations;
        public long Depot;
        public long LandAcquisition;
        public long ClearingCompensation;
        public long RollingStock;
        public long Mitigation;
        public long Total =>
            CivilWorks + Stations + Depot + LandAcquisition
            + ClearingCompensation + RollingStock + Mitigation;
    }

    /// <summary>
    /// Review logic for the in-game panel: proposal generation (demo and
    /// tender-linked), cost/fare derivation and the approve /
    /// conditional-approve / request-revision / reject actions. Runs
    /// fully in-mod; no external server. Figures are illustrations.
    /// </summary>
    public static class PrivateRailwayReview
    {
        public const int FareCapCredits = 320;

        public static string ConditionLabel(ReviewCondition condition)
        {
            switch (condition)
            {
                case ReviewCondition.StationShift:
                    return "Shift mid station 200 m (avoid shopping street)";
                case ReviewCondition.ElevatedInsteadOfLevelCrossing:
                    return "Elevate level-crossing sections";
                case ReviewCondition.DepotNoiseMitigation:
                    return "Depot noise barriers + buffer strip";
                case ReviewCondition.FareCap:
                    return "Cap fares at " + FareCapCredits + " credits for 5 years";
                case ReviewCondition.AddStationEntrance:
                    return "Second entrance at first station (old town side)";
                default:
                    return condition.ToString();
            }
        }

        public static double RouteLengthMeters(PrivateRailwayProposal p)
        {
            double total = 0;
            foreach (ProposalSegment s in p.Segments) total += s.LengthMeters;
            return total;
        }

        public static int FareToStation(PrivateRailwayProposal p, ProposalStation station)
        {
            int? cap = p.AppliedConditions.Contains(ReviewCondition.FareCap)
                ? FareCapCredits
                : (int?)null;
            return PrivateRailwayRules.FareForDistanceMeters(
                station.DistanceFromBoundaryMeters, 160, 18, cap);
        }

        public static ProposalCosts ComputeCosts(PrivateRailwayProposal p)
        {
            var costs = new ProposalCosts();
            foreach (ProposalSegment s in p.Segments)
            {
                costs.CivilWorks += (long)(s.LengthMeters / 1000.0 * CostPerKm(s.Structure));
            }
            foreach (ProposalStation st in p.Stations)
            {
                costs.Stations += 900_000_000L + (st.Entrances - 1) * 180_000_000L;
            }
            costs.Depot = (long)(p.DepotAreaSquareMeters * 4_500);
            int parcelsToBuy = Math.Max(0, p.Land.ParcelsTotal - p.Land.ParcelsSecured);
            costs.LandAcquisition = parcelsToBuy * 42_000_000L;
            // Buying title is not buying vacant possession: clearing occupied
            // parcels costs extra (relocation, business loss, holdout premium).
            costs.ClearingCompensation = parcelsToBuy * 26_000_000L;
            costs.RollingStock = 6L * 480_000_000L;
            if (p.DepotNoiseMitigation) costs.Mitigation += 240_000_000L;
            if (p.AppliedConditions.Contains(ReviewCondition.StationShift))
            {
                costs.Mitigation += 150_000_000L;
            }
            return costs;
        }

        private static long CostPerKm(StructureType structure)
        {
            switch (structure)
            {
                case StructureType.Elevated: return 42_000_000L;
                case StructureType.Bridge: return 65_000_000L;
                case StructureType.Tunnel: return 95_000_000L;
                case StructureType.LevelCrossing: return 16_000_000L;
                default: return 18_000_000L;
            }
        }

        public static string ConsentReason(PrivateRailwayProposal p)
        {
            double t = PrivateRailwayRules.ConsentThreshold;
            bool ownerOk = p.Land.ConsentingOwnerRatio >= t;
            bool areaOk = p.Land.ConsentingAreaRatio >= t;
            if (ownerOk && areaOk)
            {
                return "Dual threshold met: owners and land area each at least 2/3.";
            }
            return $"Dual threshold not met: owners {p.Land.ConsentingOwnerRatio:P1} " +
                   $"({(ownerOk ? "pass" : "below 2/3")}), land area " +
                   $"{p.Land.ConsentingAreaRatio:P1} ({(areaOk ? "pass" : "below 2/3")}).";
        }

        /// <summary>
        /// Demo proposal generated in C#: a line entering from the north map
        /// boundary (off-map metropolis) with five stations inward and a
        /// depot beyond the terminus. Coordinates are world metres inside a
        /// standard map extent. Owner consent starts below 2/3 so approval
        /// is blocked until a revision round improves it.
        /// </summary>
        public static PrivateRailwayProposal CreateDemoProposal()
        {
            var p = new PrivateRailwayProposal
            {
                Id = "demo-north-5",
                Version = 1,
                Status = ProposalStatus.Preview,
                CompanyName = "Aurora Electric Railway (demo)",
                BoundaryDirection = "north",
                AnchorX = -1500f,
                AnchorZ = 6500f,
                DepotX = -350f,
                DepotZ = 150f,
                DepotAreaSquareMeters = 62_000f,
                DepotNoiseMitigation = false,
                PeakHeadwayMinutes = 5,
                OffPeakHeadwayMinutes = 10,
                AffectedHouseholds = 143,
                AffectedShops = 37,
                Land = new LandAcquisition
                {
                    ParcelsTotal = 130,
                    ParcelsSecured = 94,
                    ConsentingOwnerRatio = 0.61,
                    ConsentingAreaRatio = 0.72,
                },
            };

            string[] names =
            {
                "Kita-Hatano", "Hatano Old Town", "Kawabe", "Minami-Hatano", "Aurora New Town",
            };
            float[] xs = { -1500f, -1350f, -1100f, -800f, -500f };
            float[] zs = { 5400f, 4300f, 3200f, 2100f, 1000f };
            StructureType[] structures =
            {
                StructureType.Elevated, StructureType.Elevated, StructureType.LevelCrossing,
                StructureType.Surface, StructureType.Surface,
            };

            float prevX = p.AnchorX;
            float prevZ = p.AnchorZ;
            float distance = 0f;
            for (int i = 0; i < names.Length; i++)
            {
                float dx = xs[i] - prevX;
                float dz = zs[i] - prevZ;
                float length = (float)Math.Sqrt(dx * dx + dz * dz);
                distance += length;
                p.Segments.Add(new ProposalSegment
                {
                    Id = "segment-" + (i + 1),
                    FromX = prevX,
                    FromZ = prevZ,
                    ToX = xs[i],
                    ToZ = zs[i],
                    LengthMeters = length,
                    Structure = structures[i],
                });
                p.Stations.Add(new ProposalStation
                {
                    Id = "station-" + (i + 1),
                    Name = names[i],
                    X = xs[i],
                    Z = zs[i],
                    DistanceFromBoundaryMeters = distance,
                    Entrances = 1,
                    Platforms = 2,
                });
                p.Buildings.Add(new ProposalBuilding
                {
                    Kind = "station-building",
                    X = xs[i],
                    Z = zs[i],
                    Floors = 3,
                    FootprintSquareMeters = 2_400f,
                });
                p.Buildings.Add(new ProposalBuilding
                {
                    Kind = i == names.Length - 1 ? "retail" : "housing",
                    X = xs[i],
                    Z = zs[i],
                    Floors = i == names.Length - 1 ? 6 : 8,
                    FootprintSquareMeters = 3_600f,
                });
                prevX = xs[i];
                prevZ = zs[i];
            }
            return p;
        }

        /// <summary>
        /// Tender link: build the review proposal for a land-office offer.
        /// The demo alignment is shifted so its terminus station sits on
        /// the tendered parcel, and the bidding company becomes the
        /// proposer — selecting an offer in the Land Office and pressing
        /// "Review" opens this proposal with its ghost on the map.
        /// </summary>
        public static PrivateRailwayProposal CreateProposalForOffer(
            string companyName, int parcelX, int parcelZ, int offerPrice)
        {
            var p = CreateDemoProposal();
            float centreX = parcelX * 128f + 64f;
            float centreZ = parcelZ * 128f + 64f;
            var terminus = p.Stations[p.Stations.Count - 1];
            float dx = centreX - terminus.X;
            float dz = centreZ - terminus.Z;
            p.AnchorX += dx; p.AnchorZ += dz;
            p.DepotX += dx; p.DepotZ += dz;
            foreach (var s in p.Segments)
            {
                s.FromX += dx; s.FromZ += dz; s.ToX += dx; s.ToZ += dz;
            }
            foreach (var s in p.Stations) { s.X += dx; s.Z += dz; }
            foreach (var b in p.Buildings) { b.X += dx; b.Z += dz; }
            p.Id = "tender-" + parcelX + "-" + parcelZ;
            p.CompanyName = companyName;
            terminus.Name = "Parcel " + parcelX + "/" + parcelZ + " (tendered)";
            // The tendered parcel itself is one of the secured plots.
            if (p.Land.ParcelsSecured < p.Land.ParcelsTotal)
                p.Land.ParcelsSecured++;
            return p;
        }

        /// <summary>Geometry subset the ghost overlay draws.</summary>
        public static GhostPreviewData ToGhost(PrivateRailwayProposal p)
        {
            var data = new GhostPreviewData
            {
                ProposalId = p.Id,
                Version = p.Version,
                CompanyName = p.CompanyName,
                AnchorX = p.AnchorX,
                AnchorZ = p.AnchorZ,
                DepotX = p.DepotX,
                DepotZ = p.DepotZ,
                DepotAreaSquareMeters = p.DepotAreaSquareMeters,
                DepotNoiseMitigation = p.DepotNoiseMitigation,
            };
            foreach (ProposalSegment s in p.Segments)
            {
                data.Segments.Add(new GhostSegment
                {
                    FromX = s.FromX,
                    FromZ = s.FromZ,
                    ToX = s.ToX,
                    ToZ = s.ToZ,
                    Structure = s.Structure,
                });
            }
            foreach (ProposalStation st in p.Stations)
            {
                data.Stations.Add(new GhostStation
                {
                    Name = st.Name,
                    X = st.X,
                    Z = st.Z,
                    Entrances = st.Entrances,
                });
            }
            foreach (ProposalBuilding b in p.Buildings)
            {
                data.Buildings.Add(new GhostBuilding
                {
                    Kind = b.Kind,
                    X = b.X,
                    Z = b.Z,
                    Floors = b.Floors,
                    FootprintSquareMeters = b.FootprintSquareMeters,
                });
            }
            return data;
        }

        /// <returns>Diff/status lines for the panel log.</returns>
        public static List<string> Approve(PrivateRailwayProposal p, bool conditional)
        {
            var diff = new List<string>();
            if (!PrivateRailwayRules.ConsentPasses(p.Land))
            {
                diff.Add("Approval blocked: " + ConsentReason(p));
                return diff;
            }
            p.Status = ProposalStatus.Approved;
            diff.Add(conditional && p.AppliedConditions.Count > 0
                ? $"Approved with {p.AppliedConditions.Count} condition(s) at version {p.Version}. " +
                  "Construction is NOT implemented in this spike."
                : $"Approved at version {p.Version}. Construction is NOT implemented in this spike.");
            return diff;
        }

        public static List<string> Reject(PrivateRailwayProposal p)
        {
            p.Status = ProposalStatus.Rejected;
            return new List<string>
            {
                $"Rejected at version {p.Version}. The preview leaves the city untouched.",
            };
        }

        /// <summary>
        /// Impose the checked conditions and return the next version in
        /// place, with a diff summary. A revision round also means the
        /// company keeps negotiating: owner consent rises (spike rule) so a
        /// blocked proposal can become approvable.
        /// </summary>
        public static List<string> RequestRevision(
            PrivateRailwayProposal p, IList<ReviewCondition> conditions)
        {
            var diff = new List<string>();
            if (conditions == null || conditions.Count == 0)
            {
                diff.Add("Requesting a revision requires at least one checked condition.");
                return diff;
            }

            long beforeCost = ComputeCosts(p).Total;
            int beforeFare = FareToStation(p, p.Stations[p.Stations.Count - 1]);
            int beforeVersion = p.Version;

            foreach (ReviewCondition condition in conditions)
            {
                if (p.AppliedConditions.Contains(condition))
                {
                    diff.Add("Condition already applied, skipped: " + ConditionLabel(condition));
                    continue;
                }
                p.AppliedConditions.Add(condition);
                switch (condition)
                {
                    case ReviewCondition.StationShift:
                    {
                        ProposalStation station = p.Stations[p.Stations.Count / 2];
                        station.X += 200f;
                        diff.Add(station.Name + " shifted 200 m laterally to avoid the shopping street.");
                        break;
                    }
                    case ReviewCondition.ElevatedInsteadOfLevelCrossing:
                    {
                        int converted = 0;
                        foreach (ProposalSegment s in p.Segments)
                        {
                            if (s.Structure == StructureType.LevelCrossing)
                            {
                                s.Structure = StructureType.Elevated;
                                converted++;
                            }
                        }
                        diff.Add(converted + " level-crossing segment(s) converted to elevated structure.");
                        break;
                    }
                    case ReviewCondition.DepotNoiseMitigation:
                        p.DepotNoiseMitigation = true;
                        diff.Add("Depot gains noise barriers and a buffer strip.");
                        break;
                    case ReviewCondition.FareCap:
                        diff.Add("Fares capped at " + FareCapCredits + " credits for the first five years (spike figure).");
                        break;
                    case ReviewCondition.AddStationEntrance:
                    {
                        ProposalStation station = p.Stations[0];
                        station.Entrances += 1;
                        diff.Add(station.Name + " gains a second entrance toward the old town.");
                        break;
                    }
                }
            }

            double beforeOwners = p.Land.ConsentingOwnerRatio;
            p.Land.ConsentingOwnerRatio = Math.Min(0.95, p.Land.ConsentingOwnerRatio + 0.08);
            p.Land.ParcelsSecured = (int)Math.Round(
                p.Land.ParcelsTotal * p.Land.ConsentingAreaRatio);
            diff.Add(
                $"Further negotiation: consenting owners {beforeOwners:P1} -> " +
                $"{p.Land.ConsentingOwnerRatio:P1}.");

            p.Version += 1;
            p.Status = ProposalStatus.Preview;
            long afterCost = ComputeCosts(p).Total;
            int afterFare = FareToStation(p, p.Stations[p.Stations.Count - 1]);
            diff.Add(
                $"Version {beforeVersion} -> {p.Version}; total cost " +
                $"{beforeCost:N0} -> {afterCost:N0} credits; terminus fare " +
                $"{beforeFare} -> {afterFare} credits.");
            return diff;
        }
    }
}
