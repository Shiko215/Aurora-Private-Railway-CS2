const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");
const file = name => fs.readFileSync(__dirname+"/"+name,"utf8");
test("budget switch, approval, suspension and recovery in UI handlers",()=>{
  const html=file("index.html");
  const elements={};
  const document={getElementById(id){
    assert(html.includes('id="'+id+'"'));
    return elements[id]??={value:"410",style:{},setAttribute(k,v){this[k]=v}};
  }};
  vm.runInNewContext(file("review.js")+"\n"+html.split("<script>")[1].split("</script>")[0],{document});
  const e=elements;
  assert(e.approve.disabled);
  e.budget.value="390"; e.budget.onchange();
  e.protect.onclick(); assert.equal(e.station.cy,90);
  e.compensate.onclick(); assert.equal(e.station.cy,284);
  assert(!e.approve.disabled);
  e.approve.onclick(); assert.match(e.balance.textContent,/可用 28 億/);
  e.budget.value="350"; e.budget.onchange();
  e.protect.onclick(); e.compensate.onclick();
  assert(e.approve.disabled); assert.equal(e.ghost.style.display,"none");
  e.compensate.onclick(); assert(!e.approve.disabled);
  e.reject.onclick(); assert.equal(e.ghost.style.display,"none");
});
