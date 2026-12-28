/**
 * Private-railway proposal domain layer (spike).
 *
 * Pure logic only: no bridge HTTP, no game state, no rendering. This models
 * the review loop from the design draft — a private railway company submits
 * a Preview Proposal from the map boundary (the off-map metropolis) inward,
 * and the player reviews it as chair of the land-stakeholder meeting.
 *
 * All numbers and formulas are spike illustrations, not balance decisions.
 */

export type BoundaryDirection = "north" | "east" | "south" | "west";
export type StructureType = "surface" | "elevated" | "tunnel" | "bridge" | "level-crossing";
export type ProposalStatus =
  | "draft"
  | "preview"
  | "approved"
  | "rejected"
  | "revision-requested";
export type ReviewCondition =
  | "station-shift"
  | "elevated-instead-of-level-crossing"
  | "depot-noise-mitigation"
  | "fare-cap"
  | "add-station-entrance";

export interface Vec2 {
  x: number;
  z: number;
}

export interface BoundaryAnchor {
  direction: BoundaryDirection;
  /** Gateway point on the map edge; the metropolis itself is off-map. */
  position: Vec2;
  /** Unit vector pointing from the boundary into the playable region. */
  inward: Vec2;
  metropolisName: string;
}

export interface RouteSegment {
  id: string;
  from: Vec2;
  to: Vec2;
  lengthMeters: number;
  structure: StructureType;
}

export interface ProposalStation {
  id: string;
  name: string;
  position: Vec2;
  /** Distance from the boundary gateway along the line, in metres. */
  distanceFromBoundaryMeters: number;
  entrances: number;
  platforms: number;
}

export interface ProposalDepot {
  position: Vec2;
  areaSquareMeters: number;
  noiseMitigation: boolean;
}

export interface ProposalBuilding {
  id: string;
  kind: "station-building" | "retail" | "housing" | "office" | "parking";
  stationId: string;
  floors: number;
  footprintSquareMeters: number;
}

export interface FareTable {
  currency: "credits";
  baseFare: number;
  perKilometer: number;
  /** Fare from the boundary gateway to each station, same order as stations. */
  fareToStation: number[];
  monthlyPassToTerminus: number;
  fareCapApplied: boolean;
}

export interface CostBreakdown {
  civilWorks: number;
  stations: number;
  depot: number;
  landAcquisition: number;
  clearingCompensation: number;
  rollingStock: number;
  mitigation: number;
  total: number;
}

export interface LandAcquisition {
  parcelsTotal: number;
  parcelsSecured: number;
  /** Share of relevant owners/leaseholders who consent, 0..1. */
  consentingOwnerRatio: number;
  /** Share of relevant land area held by consenting parties, 0..1. */
  consentingAreaRatio: number;
}

export interface StakeholderSupport {
  group: string;
  /** -1 (opposed) .. 1 (supportive). */
  support: number;
  mainConcern: string;
}

export interface PrivateRailwayProposal {
  id: string;
  version: number;
  status: ProposalStatus;
  company: { name: string; personality: "town-builder" | "destination" | "land-bank" };
  boundaryAnchor: BoundaryAnchor;
  segments: RouteSegment[];
  stations: ProposalStation[];
  depot: ProposalDepot;
  buildings: ProposalBuilding[];
  fareTable: FareTable;
  headwayMinutes: { peak: number; offPeak: number };
  costBreakdown: CostBreakdown;
  landAcquisition: LandAcquisition;
  stakeholderSupport: StakeholderSupport[];
  appliedConditions: ReviewCondition[];
  /** Spike disclaimer carried in the payload so consumers cannot miss it. */
  note: string;
}

export interface GenerateOptions {
  seed?: number;
  direction?: BoundaryDirection;
  stationCount?: number;
  companyName?: string;
  personality?: PrivateRailwayProposal["company"]["personality"];
  /** Test/scenario overrides for the consent check. */
  consentingOwnerRatio?: number;
  consentingAreaRatio?: number;
}

export interface ConsentResult {
  passes: boolean;
  ownerRatio: number;
  areaRatio: number;
  threshold: number;
  reason: string;
}

export interface ReviewResult {
  proposal: PrivateRailwayProposal;
  consent: ConsentResult;
  diffSummary: string[];
}

/** Half of the vanilla playable area side (14,336 m), used as the map edge. */
export const MAP_HALF_EXTENT_METERS = 7168;

/** Dual consent threshold from the design draft: owners AND area, each >= 2/3. */
export const CONSENT_THRESHOLD = 2 / 3;

const STRUCTURE_COST_PER_KM: Record<StructureType, number> = {
  surface: 18_000_000,
  "level-crossing": 16_000_000,
  elevated: 42_000_000,
  bridge: 65_000_000,
  tunnel: 95_000_000,
};

const STATION_NAMES = [
  "Boundary Gate",
  "Old Village",
  "River Terrace",
  "Shrine Town",
  "New Town Centre",
  "Hillfoot",
];

/** Deterministic PRNG (mulberry32) so proposals are reproducible in tests. */
function rng(seed: number): () => number {
  let a = seed >>> 0;
  return () => {
    a |= 0;
    a = (a + 0x6d2b79f5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function anchorFor(direction: BoundaryDirection): BoundaryAnchor {
  const e = MAP_HALF_EXTENT_METERS;
  switch (direction) {
    case "north":
      return { direction, position: { x: 0, z: -e }, inward: { x: 0, z: 1 }, metropolisName: "Metropolis (north)" };
    case "south":
      return { direction, position: { x: 0, z: e }, inward: { x: 0, z: -1 }, metropolisName: "Metropolis (south)" };
    case "east":
      return { direction, position: { x: e, z: 0 }, inward: { x: -1, z: 0 }, metropolisName: "Metropolis (east)" };
    case "west":
      return { direction, position: { x: -e, z: 0 }, inward: { x: 1, z: 0 }, metropolisName: "Metropolis (west)" };
  }
}

function dist(a: Vec2, b: Vec2): number {
  return Math.hypot(a.x - b.x, a.z - b.z);
}

function round10(n: number): number {
  return Math.round(n / 10) * 10;
}

/** Fare formula (spike): base + per-km * distance, rounded to 10 credits. */
export function fareForDistanceMeters(
  meters: number,
  baseFare = 160,
  perKilometer = 18,
  cap?: number,
): number {
  const fare = round10(baseFare + perKilometer * (meters / 1000));
  return cap === undefined ? fare : Math.min(fare, cap);
}

export function checkConsent(land: LandAcquisition): ConsentResult {
  const ownerOk = land.consentingOwnerRatio >= CONSENT_THRESHOLD;
  const areaOk = land.consentingAreaRatio >= CONSENT_THRESHOLD;
  const passes = ownerOk && areaOk;
  return {
    passes,
    ownerRatio: land.consentingOwnerRatio,
    areaRatio: land.consentingAreaRatio,
    threshold: CONSENT_THRESHOLD,
    reason: passes
      ? "Dual threshold met: consenting owners and consenting land area are each at least 2/3."
      : `Dual threshold not met: owners ${(land.consentingOwnerRatio * 100).toFixed(1)}% ` +
        `(${ownerOk ? "pass" : "below 2/3"}), land area ${(land.consentingAreaRatio * 100).toFixed(1)}% ` +
        `(${areaOk ? "pass" : "below 2/3"}).`,
  };
}

function computeFareTable(p: Pick<PrivateRailwayProposal, "stations" | "appliedConditions">): FareTable {
  const fareCapApplied = p.appliedConditions.includes("fare-cap");
  const cap = fareCapApplied ? 320 : undefined;
  const fareToStation = p.stations.map((s) =>
    fareForDistanceMeters(s.distanceFromBoundaryMeters, 160, 18, cap),
  );
  const terminusFare = fareToStation[fareToStation.length - 1] ?? 160;
  return {
    currency: "credits",
    baseFare: 160,
    perKilometer: 18,
    fareToStation,
    // Spike assumption: a monthly commuter pass costs ~36 single trips.
    monthlyPassToTerminus: round10(terminusFare * 36),
    fareCapApplied,
  };
}

function computeCosts(
  p: Pick<
    PrivateRailwayProposal,
    "segments" | "stations" | "depot" | "buildings" | "landAcquisition" | "appliedConditions"
  >,
): CostBreakdown {
  const civilWorks = p.segments.reduce(
    (sum, s) => sum + (s.lengthMeters / 1000) * STRUCTURE_COST_PER_KM[s.structure],
    0,
  );
  const stations = p.stations.reduce(
    (sum, s) => sum + 900_000_000 + (s.entrances - 1) * 180_000_000,
    0,
  );
  const depot = p.depot.areaSquareMeters * 4_500;
  const parcelsToBuy = Math.max(0, p.landAcquisition.parcelsTotal - p.landAcquisition.parcelsSecured);
  const landAcquisition = parcelsToBuy * 42_000_000;
  // Buying title is not buying vacant possession: clearing occupied parcels
  // costs extra (relocation, business loss, attachment/holdout premium).
  const clearingCompensation = parcelsToBuy * 26_000_000;
  const rollingStock = 6 * 480_000_000;
  let mitigation = 0;
  if (p.depot.noiseMitigation) mitigation += 240_000_000;
  if (p.appliedConditions.includes("station-shift")) mitigation += 150_000_000;
  const parts = { civilWorks, stations, depot, landAcquisition, clearingCompensation, rollingStock, mitigation };
  const total = Object.values(parts).reduce((a, b) => a + b, 0);
  return { ...parts, total };
}

function refreshDerived(p: PrivateRailwayProposal): PrivateRailwayProposal {
  p.fareTable = computeFareTable(p);
  p.costBreakdown = computeCosts(p);
  return p;
}

/**
 * Generate a deterministic demo proposal: a line entering from the boundary
 * metropolis, 3-6 stations inward, depot beyond the terminus.
 */
export function generateProposal(options: GenerateOptions = {}): PrivateRailwayProposal {
  const seed = options.seed ?? 215;
  const stationCount = Math.min(6, Math.max(3, options.stationCount ?? 4));
  const direction = options.direction ?? "north";
  const rand = rng(seed);
  const anchor = anchorFor(direction);
  const lateral = { x: anchor.inward.z, z: anchor.inward.x };

  const stations: ProposalStation[] = [];
  let travelled = 0;
  for (let i = 0; i < stationCount; i++) {
    // Station spacing 900-1,400 m (spike illustration).
    travelled += 900 + Math.floor(rand() * 500);
    const lateralOffset = Math.round((rand() - 0.5) * 600);
    stations.push({
      id: `station-${i + 1}`,
      name: STATION_NAMES[i] ?? `Station ${i + 1}`,
      position: {
        x: Math.round(anchor.position.x + anchor.inward.x * travelled + lateral.x * lateralOffset),
        z: Math.round(anchor.position.z + anchor.inward.z * travelled + lateral.z * lateralOffset),
      },
      distanceFromBoundaryMeters: travelled,
      entrances: i === stationCount - 1 ? 2 : 1,
      platforms: 2,
    });
  }

  const points = [anchor.position, ...stations.map((s) => s.position)];
  const structures: StructureType[] = ["elevated", "surface", "level-crossing", "surface", "bridge", "surface"];
  const segments: RouteSegment[] = [];
  for (let i = 0; i < points.length - 1; i++) {
    segments.push({
      id: `segment-${i + 1}`,
      from: points[i],
      to: points[i + 1],
      lengthMeters: Math.round(dist(points[i], points[i + 1])),
      structure: structures[i % structures.length],
    });
  }

  const terminus = stations[stations.length - 1];
  const depot: ProposalDepot = {
    position: {
      x: Math.round(terminus.position.x + anchor.inward.x * 700 + lateral.x * 450),
      z: Math.round(terminus.position.z + anchor.inward.z * 700 + lateral.z * 450),
    },
    areaSquareMeters: 62_000,
    noiseMitigation: false,
  };

  const buildings: ProposalBuilding[] = stations.flatMap((s, i) => [
    {
      id: `building-${s.id}-station`,
      kind: "station-building" as const,
      stationId: s.id,
      floors: 3,
      footprintSquareMeters: 2_400,
    },
    {
      id: `building-${s.id}-development`,
      kind: i === stations.length - 1 ? ("retail" as const) : ("housing" as const),
      stationId: s.id,
      floors: i === stations.length - 1 ? 6 : 8,
      footprintSquareMeters: 3_600,
    },
  ]);

  const parcelsTotal = 40 + stationCount * 18;
  const consentingOwnerRatio = options.consentingOwnerRatio ?? 0.72;
  const consentingAreaRatio = options.consentingAreaRatio ?? 0.75;

  const proposal: PrivateRailwayProposal = {
    id: `proposal-${seed}-${direction}-${stationCount}`,
    version: 1,
    status: "preview",
    company: {
      name: options.companyName ?? "Aurora Electric Railway (demo)",
      personality: options.personality ?? "town-builder",
    },
    boundaryAnchor: anchor,
    segments,
    stations,
    depot,
    buildings,
    fareTable: undefined as unknown as FareTable,
    headwayMinutes: { peak: 5, offPeak: 10 },
    costBreakdown: undefined as unknown as CostBreakdown,
    landAcquisition: {
      parcelsTotal,
      parcelsSecured: Math.floor(parcelsTotal * consentingAreaRatio),
      consentingOwnerRatio,
      consentingAreaRatio,
    },
    stakeholderSupport: [
      { group: "Small landowners", support: 0.35, mainConcern: "Compensation price and relocation" },
      { group: "Shopping-street businesses", support: -0.2, mainConcern: "Station bypassing the old street" },
      { group: "Farmers near depot", support: -0.45, mainConcern: "Depot noise and irrigation channels" },
      { group: "Commuters to the metropolis", support: 0.8, mainConcern: "Fare and peak headway" },
      { group: "Municipal finance", support: 0.1, mainConcern: "Subsidy request and land-sale timing" },
    ],
    appliedConditions: [],
    note: "Spike illustration only: geometry, fares and costs are transparent formulas, not balance decisions. Nothing has been built in-game.",
  };
  return refreshDerived(proposal);
}

function clone(p: PrivateRailwayProposal): PrivateRailwayProposal {
  return JSON.parse(JSON.stringify(p)) as PrivateRailwayProposal;
}

function bumpSupport(p: PrivateRailwayProposal, group: string, delta: number): void {
  const entry = p.stakeholderSupport.find((s) => s.group === group);
  if (entry) entry.support = Math.max(-1, Math.min(1, Math.round((entry.support + delta) * 100) / 100));
}

/**
 * Apply a review action. Approve is blocked when the dual consent threshold
 * is not met. Requesting a revision applies preset conditions and returns a
 * new version (v2, v3, ...) with a human-readable diff summary.
 */
export function reviewProposal(
  current: PrivateRailwayProposal,
  action: "approve" | "reject" | "request-revision",
  conditions: ReviewCondition[] = [],
): ReviewResult {
  const consent = checkConsent(current.landAcquisition);
  const next = clone(current);
  const diff: string[] = [];

  if (action === "approve") {
    if (!consent.passes) {
      diff.push(`Approval blocked: ${consent.reason}`);
      return { proposal: next, consent, diffSummary: diff };
    }
    next.status = "approved";
    diff.push(`Approved at version ${next.version}. Construction is NOT implemented in this spike.`);
    return { proposal: next, consent, diffSummary: diff };
  }

  if (action === "reject") {
    next.status = "rejected";
    diff.push(`Rejected at version ${next.version}. The preview leaves the city untouched.`);
    return { proposal: next, consent, diffSummary: diff };
  }

  // request-revision
  if (conditions.length === 0) {
    throw new Error("request-revision requires at least one preset condition");
  }
  const beforeCost = next.costBreakdown.total;
  const beforeTerminusFare = next.fareTable.fareToStation[next.fareTable.fareToStation.length - 1];

  for (const condition of conditions) {
    if (next.appliedConditions.includes(condition)) {
      diff.push(`Condition already applied, skipped: ${condition}`);
      continue;
    }
    next.appliedConditions.push(condition);
    switch (condition) {
      case "station-shift": {
        const station = next.stations[Math.floor(next.stations.length / 2)];
        const lateral = { x: next.boundaryAnchor.inward.z, z: next.boundaryAnchor.inward.x };
        station.position.x += lateral.x * 200;
        station.position.z += lateral.z * 200;
        diff.push(`${station.name} shifted 200 m laterally to avoid the shopping street.`);
        bumpSupport(next, "Shopping-street businesses", 0.35);
        break;
      }
      case "elevated-instead-of-level-crossing": {
        let converted = 0;
        for (const segment of next.segments) {
          if (segment.structure === "level-crossing") {
            segment.structure = "elevated";
            converted++;
          }
        }
        diff.push(`${converted} level-crossing segment(s) converted to elevated structure.`);
        bumpSupport(next, "Small landowners", 0.15);
        break;
      }
      case "depot-noise-mitigation": {
        next.depot.noiseMitigation = true;
        diff.push("Depot gains noise barriers and a buffer strip.");
        bumpSupport(next, "Farmers near depot", 0.4);
        break;
      }
      case "fare-cap": {
        diff.push("Fares capped at 320 credits for the first five years (spike figure).");
        bumpSupport(next, "Commuters to the metropolis", 0.15);
        break;
      }
      case "add-station-entrance": {
        const station = next.stations[0];
        station.entrances += 1;
        diff.push(`${station.name} gains a second entrance toward the old town.`);
        bumpSupport(next, "Shopping-street businesses", 0.2);
        break;
      }
    }
  }

  next.version += 1;
  next.status = "preview";
  refreshDerived(next);
  const afterTerminusFare = next.fareTable.fareToStation[next.fareTable.fareToStation.length - 1];
  diff.push(
    `Version ${current.version} -> ${next.version}; total cost ${beforeCost.toLocaleString("en-US")} -> ` +
      `${next.costBreakdown.total.toLocaleString("en-US")} credits; terminus fare ${beforeTerminusFare} -> ${afterTerminusFare} credits.`,
  );
  return { proposal: next, consent: checkConsent(next.landAcquisition), diffSummary: diff };
}

/**
 * Ghost-preview payload: the compact geometry subset of a proposal that the
 * in-game bridge draws as a per-frame overlay (see
 * CS2MCP.Bridge/PrivateRailwayGhostPreviewSystem.cs). Coordinates are CS2
 * world metres (x east, z north); y is sampled from terrain in-game, with a
 * per-structure height offset applied bridge-side. Buildings carry their
 * station's position (offset bridge-side) because the domain model only
 * anchors them to a station, not to an exact parcel yet.
 */
export interface GhostPreviewPayload {
  proposalId: string;
  version: number;
  companyName: string;
  anchor: Vec2;
  segments: { from: Vec2; to: Vec2; structure: StructureType }[];
  stations: { id: string; name: string; position: Vec2; entrances: number }[];
  depot: { position: Vec2; areaSquareMeters: number; noiseMitigation: boolean };
  buildings: {
    id: string;
    kind: ProposalBuilding["kind"];
    position: Vec2;
    floors: number;
    footprintSquareMeters: number;
  }[];
}

const STRUCTURE_TYPES: StructureType[] = [
  "surface",
  "elevated",
  "tunnel",
  "bridge",
  "level-crossing",
];

function isFiniteVec2(v: unknown): v is Vec2 {
  const p = v as Vec2;
  return !!p && Number.isFinite(p.x) && Number.isFinite(p.z);
}

export function buildGhostPayload(proposal: PrivateRailwayProposal): GhostPreviewPayload {
  const stationById = new Map(proposal.stations.map((s) => [s.id, s]));
  return {
    proposalId: proposal.id,
    version: proposal.version,
    companyName: proposal.company.name,
    anchor: proposal.boundaryAnchor.position,
    segments: proposal.segments.map((s) => ({ from: s.from, to: s.to, structure: s.structure })),
    stations: proposal.stations.map((s) => ({
      id: s.id,
      name: s.name,
      position: s.position,
      entrances: s.entrances,
    })),
    depot: {
      position: proposal.depot.position,
      areaSquareMeters: proposal.depot.areaSquareMeters,
      noiseMitigation: proposal.depot.noiseMitigation,
    },
    buildings: proposal.buildings
      .filter((b) => stationById.has(b.stationId))
      .map((b) => ({
        id: b.id,
        kind: b.kind,
        position: stationById.get(b.stationId)!.position,
        floors: b.floors,
        footprintSquareMeters: b.footprintSquareMeters,
      })),
  };
}

/** Structural validation shared by the MCP tool and its tests. */
export function validateGhostPayload(payload: unknown): string[] {
  const errors: string[] = [];
  const p = payload as GhostPreviewPayload;
  if (!p || typeof p !== "object") return ["payload must be an object"];
  if (typeof p.proposalId !== "string" || p.proposalId.length === 0) {
    errors.push("proposalId is required");
  }
  if (!isFiniteVec2(p.anchor)) errors.push("anchor must have finite x/z");
  if (!Array.isArray(p.segments) || p.segments.length === 0) {
    errors.push("segments must be a non-empty array");
  } else {
    p.segments.forEach((s, i) => {
      if (!isFiniteVec2(s.from) || !isFiniteVec2(s.to)) {
        errors.push(`segments[${i}] must have finite from/to`);
      }
      if (!STRUCTURE_TYPES.includes(s.structure)) {
        errors.push(`segments[${i}].structure '${s.structure}' is not a known structure type`);
      }
    });
  }
  if (!Array.isArray(p.stations) || p.stations.length === 0) {
    errors.push("stations must be a non-empty array");
  } else {
    p.stations.forEach((s, i) => {
      if (!isFiniteVec2(s.position)) errors.push(`stations[${i}] must have finite position`);
    });
  }
  if (!p.depot || !isFiniteVec2(p.depot.position) || !(p.depot.areaSquareMeters > 0)) {
    errors.push("depot must have finite position and positive areaSquareMeters");
  }
  if (!Array.isArray(p.buildings)) {
    errors.push("buildings must be an array");
  } else {
    p.buildings.forEach((b, i) => {
      if (!isFiniteVec2(b.position)) errors.push(`buildings[${i}] must have finite position`);
      if (!(b.footprintSquareMeters > 0)) {
        errors.push(`buildings[${i}].footprintSquareMeters must be positive`);
      }
    });
  }
  return errors;
}
