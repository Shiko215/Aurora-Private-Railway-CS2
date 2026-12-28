import test from "node:test";
import assert from "node:assert/strict";
import {
  generateProposal,
  reviewProposal,
  checkConsent,
  fareForDistanceMeters,
  MAP_HALF_EXTENT_METERS,
  buildGhostPayload,
  validateGhostPayload,
} from "../dist/private-railway.js";

test("generator is deterministic and enters from the boundary metropolis", () => {
  const a = generateProposal({ seed: 215, direction: "north", stationCount: 4 });
  const b = generateProposal({ seed: 215, direction: "north", stationCount: 4 });
  assert.deepEqual(a, b);
  assert.equal(a.status, "preview");
  assert.equal(a.version, 1);
  assert.equal(a.boundaryAnchor.position.z, -MAP_HALF_EXTENT_METERS);
  assert.equal(a.stations.length, 4);
  assert.equal(a.segments.length, 4); // boundary gateway + 4 stations
  // Stations march inward (increasing z from the north edge), spacing sane.
  for (let i = 1; i < a.stations.length; i++) {
    const gap =
      a.stations[i].distanceFromBoundaryMeters - a.stations[i - 1].distanceFromBoundaryMeters;
    assert.ok(gap >= 900 && gap <= 1400, `spacing ${gap}`);
    assert.ok(a.stations[i].position.z > a.stations[i - 1].position.z);
  }
  assert.ok(a.depot.areaSquareMeters > 0);
  assert.ok(a.buildings.length >= a.stations.length);
  assert.ok(a.costBreakdown.total > 0);
  const parts =
    a.costBreakdown.civilWorks +
    a.costBreakdown.stations +
    a.costBreakdown.depot +
    a.costBreakdown.landAcquisition +
    a.costBreakdown.clearingCompensation +
    a.costBreakdown.rollingStock +
    a.costBreakdown.mitigation;
  assert.equal(parts, a.costBreakdown.total);
});

test("station count is clamped to 3-6 and fares rise with distance", () => {
  assert.equal(generateProposal({ stationCount: 99 }).stations.length, 6);
  assert.equal(generateProposal({ stationCount: 1 }).stations.length, 3);
  const p = generateProposal({ seed: 7, stationCount: 6 });
  for (let i = 1; i < p.fareTable.fareToStation.length; i++) {
    assert.ok(p.fareTable.fareToStation[i] >= p.fareTable.fareToStation[i - 1]);
  }
  assert.equal(fareForDistanceMeters(0), 160);
  assert.equal(fareForDistanceMeters(10_000), 340);
  assert.equal(fareForDistanceMeters(10_000, 160, 18, 320), 320);
});

test("dual consent threshold needs owners AND area each >= 2/3", () => {
  const base = { parcelsTotal: 100, parcelsSecured: 50 };
  assert.equal(
    checkConsent({ ...base, consentingOwnerRatio: 2 / 3, consentingAreaRatio: 2 / 3 }).passes,
    true,
  );
  assert.equal(
    checkConsent({ ...base, consentingOwnerRatio: 0.9, consentingAreaRatio: 0.5 }).passes,
    false,
  );
  assert.equal(
    checkConsent({ ...base, consentingOwnerRatio: 0.5, consentingAreaRatio: 0.9 }).passes,
    false,
  );
});

test("approve is blocked below the consent threshold, allowed above it", () => {
  const blocked = generateProposal({ consentingOwnerRatio: 0.6, consentingAreaRatio: 0.9 });
  const blockedResult = reviewProposal(blocked, "approve");
  assert.equal(blockedResult.proposal.status, "preview");
  assert.match(blockedResult.diffSummary[0], /Approval blocked/);

  const ok = generateProposal({});
  const approved = reviewProposal(ok, "approve");
  assert.equal(approved.proposal.status, "approved");
  assert.equal(approved.consent.passes, true);
});

test("revision conditions produce v2 with a diff and higher cost", () => {
  const v1 = generateProposal({ seed: 215, stationCount: 4 });
  assert.ok(v1.segments.some((s) => s.structure === "level-crossing"));
  const { proposal: v2, diffSummary } = reviewProposal(v1, "request-revision", [
    "elevated-instead-of-level-crossing",
    "depot-noise-mitigation",
    "fare-cap",
  ]);
  assert.equal(v2.version, 2);
  assert.equal(v2.status, "preview");
  assert.ok(!v2.segments.some((s) => s.structure === "level-crossing"));
  assert.equal(v2.depot.noiseMitigation, true);
  assert.equal(v2.fareTable.fareCapApplied, true);
  assert.ok(v2.costBreakdown.total > v1.costBreakdown.total);
  assert.ok(diffSummary.some((line) => line.includes("Version 1 -> 2")));
  // Original proposal object is not mutated.
  assert.equal(v1.version, 1);
  assert.ok(v1.segments.some((s) => s.structure === "level-crossing"));
});

test("reject leaves status rejected; revision without conditions throws", () => {
  const p = generateProposal({});
  assert.equal(reviewProposal(p, "reject").proposal.status, "rejected");
  assert.throws(() => reviewProposal(p, "request-revision", []), /at least one/);
});

test("ghost payload carries route, stations, depot and station-anchored buildings", () => {
  const proposal = generateProposal({ seed: 215, direction: "north", stationCount: 4 });
  const payload = buildGhostPayload(proposal);
  assert.equal(payload.proposalId, proposal.id);
  assert.equal(payload.segments.length, proposal.segments.length);
  assert.equal(payload.stations.length, 4);
  assert.deepEqual(payload.anchor, proposal.boundaryAnchor.position);
  assert.ok(payload.depot.areaSquareMeters > 0);
  assert.equal(payload.buildings.length, proposal.buildings.length);
  for (const b of payload.buildings) {
    assert.ok(Number.isFinite(b.position.x) && Number.isFinite(b.position.z));
  }
  assert.deepEqual(validateGhostPayload(payload), []);
});

test("ghost payload validation rejects bad structure and non-finite coordinates", () => {
  const payload = buildGhostPayload(generateProposal({}));
  payload.segments[0].structure = "maglev";
  payload.stations[0].position = { x: Number.NaN, z: 0 };
  payload.depot.areaSquareMeters = 0;
  const errors = validateGhostPayload(payload);
  assert.ok(errors.some((e) => e.includes("structure")));
  assert.ok(errors.some((e) => e.includes("stations[0]")));
  assert.ok(errors.some((e) => e.includes("depot")));
  assert.deepEqual(validateGhostPayload(null), ["payload must be an object"]);
});
