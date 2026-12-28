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

// Fictional scenario, money in units of 100 million yen.
// Inflows are present values net of operating expenses, before project costs.
const corridors = [
  { id:"direct", name:"中央直達", cost:320, months:36, transit:300, property:160,
    site:{id:"05",owner:"神社",area:5500}, y:190 },
  { id:"north", name:"北田新區", cost:390, months:42, transit:245, property:210,
    site:{id:"06",owner:"北田地主",area:3500}, y:90 },
  { id:"south", name:"南岸工業區", cost:350, months:39, transit:230, property:150,
    site:{id:"07",owner:"倉庫業主",area:2500}, y:284 }
];

function assess(route, budget, protect, compensate) {
  const parcels = [
    {id:"01", owner:"農家", area:2000},
    {id:"02", owner:"農家", area:1000},
    {id:"03", owner:"工場", area:1500},
    {id:"04", owner:"商店街", area:2000},
    {...route.site}
  ];
  const supporters = new Set(["農家","工場","北田地主","倉庫業主"]);
  if (compensate) supporters.add("商店街");
  const consent = tally(parcels, supporters);
  const cost = route.cost + (compensate ? 12 : 0);
  const risk = (consent.owners - consent.votes) * 10;
  const value = route.transit + route.property - cost - risk;
  const reason = protect && route.id === "direct" ? "佔用神社" :
    cost > budget ? "欠款 " + (cost-budget) + " 億" :
    value <= 0 ? "無預期盈利" : "";
  return {...route, protect, compensate, parcels, supporters, ...consent,
    cost, risk, value, reason, months:route.months + (compensate ? 2 : 0)};
}

function plan(budget, protect, compensate) {
  if (!Number.isSafeInteger(budget) || budget < 0) throw new Error("Invalid budget");
  const options = corridors.map(c => assess(c, budget, protect, compensate))
    .sort((a,b) => b.value - a.value || a.cost - b.cost);
  const selected = options.find(c => !c.reason);
  return {budget, protect, compensate, options, selected};
}

function review(budget = 410) {
  const history = [plan(budget, false, false)];
  let status = "pending";
  return {
    get status() { return status; },
    get version() { return history.length; },
    get round() { return history[history.length-1]; },
    get current() { return this.round.selected; },
    get previous() { return history[history.length-2]?.selected; },
    get reserved() { return status === "approved" ? this.current.cost : 0; },
    act(action) {
      if (status !== "pending") throw new Error("Review closed");
      const p = this.round;
      switch (action) {
        case "protect": history.push(plan(budget,!p.protect,p.compensate)); break;
        case "compensate": history.push(plan(budget,p.protect,!p.compensate)); break;
        case "approve":
          if (!this.current?.passes) throw new Error("No eligible proposal");
          status = "approved"; break;
        case "reject": status = "rejected"; break;
        default: throw new Error("Unknown action");
      }
    }
  };
}
if (typeof module !== "undefined") module.exports = { tally, review, plan };
