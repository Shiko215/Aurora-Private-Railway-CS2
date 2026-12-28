const test = require("node:test");
const assert = require("node:assert/strict");
const { tally, review } = require("./review.js");
const votes = (areas, yes) => tally(areas.map((area,i)=>({id:String(i),owner:String(i),area})),new Set(yes));
test("exact two thirds",()=>assert.ok(votes([1,1,1],["0","1"]).passes));
test("empty, area-only or headcount-only support fails",()=>{
  assert.ok(!votes([],[]).passes);
  assert.ok(!votes([8,1,1],["0"]).passes);
  assert.ok(!votes([8,1,1],["1","2"]).passes);
});
test("one vote per owner",()=>assert.equal(review().current.owners,4));
test("compensation alone cannot release shrine land",()=>{
  const r=review(); r.act("compensate");
  assert.equal(r.current.votes,3);
  assert.throws(()=>r.act("approve"));
});
test("revised alignment passes and keeps previous costs",()=>{
  const r=review(); r.act("protect");
  assert.equal(r.current.cost-r.previous.cost,70);
  assert.equal(r.current.agreed,8000);
  r.act("approve"); assert.throws(()=>r.act("reject"));
});
test("rejection is final",()=>{
  const r=review();r.act("reject");assert.throws(()=>r.act("protect"));
});
