// One vote per affected owner. All affected parcels contribute to area.
function tally(parcels, supporters) {
  const owners = new Set();
  const ids = new Set();
  let total = 0, agreed = 0;
  for (const { id, owner, area } of parcels) {
    if (!id || ids.has(id) || !owner || !Number.isSafeInteger(area) || area <= 0)
      throw new Error("Invalid parcel");
    ids.add(id);
    owners.add(owner);
    total += area;
    if (supporters.has(owner)) agreed += area;
  }
  const votes = [...owners].filter(owner => supporters.has(owner)).length;
  return { votes, owners: owners.size, agreed, total,
    passes: total > 0 && votes * 3 >= owners.size * 2 && agreed * 3 >= total * 2 };
}

function proposal(protect, compensate) {
  const parcels = [
    { id: "01", owner: "農家", area: 2000 },
    { id: "02", owner: "農家", area: 1000 },
    { id: "03", owner: "工場", area: 1500 },
    { id: "04", owner: "商店街", area: 2000 },
    protect ? { id: "06", owner: "北田地主", area: 3500 }
            : { id: "05", owner: "神社", area: 5500 }
  ];
  const supporters = new Set(["農家", "工場", "北田地主"]);
  if (compensate) supporters.add("商店街");
  return { protect, compensate, parcels, supporters, ...tally(parcels, supporters),
    cost: 320 + (protect ? 70 : 0) + (compensate ? 12 : 0),
    months: 36 + (protect ? 6 : 0) + (compensate ? 2 : 0) };
}

function review() {
  const history = [proposal(false, false)];
  let status = "pending";
  return {
    get status() { return status; },
    get version() { return history.length; },
    get current() { return history[history.length - 1]; },
    get previous() { return history[history.length - 2]; },
    act(action) {
      if (status !== "pending") throw new Error("Review closed");
      const p = this.current;
      switch (action) {
        case "protect": history.push(proposal(!p.protect, p.compensate)); break;
        case "compensate": history.push(proposal(p.protect, !p.compensate)); break;
        case "approve":
          if (!p.passes) throw new Error("Insufficient consent");
          status = "approved"; break;
        case "reject": status = "rejected"; break;
        default: throw new Error("Unknown action");
      }
    }
  };
}
if (typeof module !== "undefined") module.exports = { tally, review };
