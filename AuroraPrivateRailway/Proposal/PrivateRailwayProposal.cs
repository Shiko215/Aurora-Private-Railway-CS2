using System;
using System.Collections.Generic;

namespace Aurora.PrivateRailway
{
    /// <summary>
    /// Private-railway proposal domain model (spike).
    ///
    /// Deliberately free of Game/Unity references so the pure logic mirrors
    /// mcp-server/src/private-railway.ts and can be reasoned about (and, on a
    /// machine with the game installed, compiled) without touching the ECS
    /// construction pipelines. Nothing here renders a ghost preview or builds
    /// anything; wiring this into BridgeToolSystem/BridgeTransitToolSystem is
    /// the next step, not this spike.
    ///
    /// All numbers are spike illustrations, not balance decisions.
    /// </summary>
    public enum ProposalStatus
    {
        Draft,
        Preview,
        Approved,
        Rejected,
        RevisionRequested,
    }

    public enum StructureType
    {
        Surface,
        Elevated,
        Tunnel,
        Bridge,
        LevelCrossing,
    }

    public sealed class ProposalStation
    {
        public string Id;
        public string Name;
        public float X;
        public float Z;
        public float DistanceFromBoundaryMeters;
        public int Entrances = 1;
        public int Platforms = 2;
    }

    public sealed class ProposalSegment
    {
        public string Id;
        public float FromX;
        public float FromZ;
        public float ToX;
        public float ToZ;
        public float LengthMeters;
        public StructureType Structure;
        /// <summary>Why this structure was chosen for the terrain (set by
        /// terrain adaptation when the proposal is shown in a city).</summary>
        public string TerrainReason = "not yet terrain-checked";
        /// <summary>Civil-works cost multiplier from terrain difficulty.</summary>
        public double TerrainCostFactor = 1.0;
    }

    public sealed class ProposalBuilding
    {
        public string Kind;
        public float X;
        public float Z;
        public int Floors = 1;
        public float FootprintSquareMeters;
    }

    /// <summary>Preset conditions the review chair can impose (mirrors the TS union).</summary>
    public enum ReviewCondition
    {
        StationShift,
        ElevatedInsteadOfLevelCrossing,
        DepotNoiseMitigation,
        FareCap,
        AddStationEntrance,
    }

    public sealed class LandAcquisition
    {
        public int ParcelsTotal;
        public int ParcelsSecured;
        /// <summary>Share of relevant owners/leaseholders who consent, 0..1.</summary>
        public double ConsentingOwnerRatio;
        /// <summary>Share of relevant land area held by consenting parties, 0..1.</summary>
        public double ConsentingAreaRatio;
    }

    public sealed class PrivateRailwayProposal
    {
        public string Id;
        public int Version = 1;
        public ProposalStatus Status = ProposalStatus.Preview;
        public string CompanyName;
        /// <summary>Which map boundary the off-map metropolis lies beyond.</summary>
        public string BoundaryDirection = "north";
        public float AnchorX;
        public float AnchorZ;
        public readonly List<ProposalSegment> Segments = new List<ProposalSegment>();
        public readonly List<ProposalStation> Stations = new List<ProposalStation>();
        public float DepotX;
        public float DepotZ;
        public float DepotAreaSquareMeters;
        public bool DepotNoiseMitigation;
        public int PeakHeadwayMinutes = 5;
        public int OffPeakHeadwayMinutes = 10;
        public LandAcquisition Land = new LandAcquisition();
        /// <summary>Review conditions already imposed (see ReviewCondition).</summary>
        public readonly List<ReviewCondition> AppliedConditions = new List<ReviewCondition>();
        /// <summary>Occupied premises inside the acquisition footprint (spike figures).</summary>
        public int AffectedHouseholds;
        public int AffectedShops;
        public readonly List<ProposalBuilding> Buildings = new List<ProposalBuilding>();
    }

    public static class PrivateRailwayRules
    {
        /// <summary>Dual consent threshold: owners AND area, each at least 2/3.</summary>
        public const double ConsentThreshold = 2.0 / 3.0;

        public static bool ConsentPasses(LandAcquisition land)
        {
            if (land == null) throw new ArgumentNullException(nameof(land));
            return land.ConsentingOwnerRatio >= ConsentThreshold
                && land.ConsentingAreaRatio >= ConsentThreshold;
        }

        /// <summary>Fare formula (spike): base + per-km * distance, rounded to 10.</summary>
        public static int FareForDistanceMeters(
            double meters, int baseFare = 160, int perKilometer = 18, int? cap = null)
        {
            var fare = (int)(Math.Round((baseFare + perKilometer * (meters / 1000.0)) / 10.0) * 10);
            return cap.HasValue ? Math.Min(fare, cap.Value) : fare;
        }
    }
}
