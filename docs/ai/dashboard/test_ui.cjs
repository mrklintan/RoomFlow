const fs = require('fs');
const vm = require('vm');
const assert = require('assert');
const code = fs.readFileSync(__dirname + '/app.js', 'utf8');
class Element {
  constructor(){this.textContent='';this.children=[];this.dataset={theme:'dark'};}
  append(...children){this.children.push(...children);}
  replaceChildren(...children){this.children=children;}
  addEventListener(type,fn){this[type]=fn;}
}
const base = {schemaVersion:1,generatedAt:new Date().toISOString(),packages:[{
  id:'WP-X',title:'<img src=x onerror=alert(1)>',status:'done',criteriaDone:1,criteriaTotal:1}],
  jobs:[],alerts:[],currentJob:null,budget:{currency:'USD',amount:100,estimatedCost:80,
    knownSubtotal:80,pricedJobs:1,jobs:1},scope:'fixture'};
async function run(response, saved){
  const elements=new Map();const get=id=>{if(!elements.has(id))elements.set(id,new Element());return elements.get(id);};
  const storage=new Map(saved?[['roomflow-status',JSON.stringify({data:saved,fetched:new Date().toISOString()})]]:[]);
  const context={document:{getElementById:get,createElement:()=>new Element(),documentElement:new Element()},
    fetch:async()=>response,AbortController,Date,Intl,Number,Math,String,JSON,Error,SyntaxError,
    setTimeout,clearTimeout,setInterval:()=>{},localStorage:{getItem:()=>null,setItem:()=>{}},
    sessionStorage:{getItem:key=>storage.get(key),setItem:(key,value)=>storage.set(key,value)}};
  vm.runInNewContext(code,context);
  await new Promise(resolve=>setImmediate(resolve));return elements;
}
(async()=>{
  let dom=await run({ok:true,json:async()=>structuredClone(base)});
  assert.equal(dom.get('totalProgress').textContent,'100%');
  assert.equal(dom.get('budgetCard').className,'card warning');
  assert.equal(dom.get('packages').children[0].children[1].textContent,base.packages[0].title);
  const over=structuredClone(base);over.budget.estimatedCost=100;
  dom=await run({ok:true,json:async()=>over});assert.equal(dom.get('budgetCard').className,'card danger');
  dom=await run({ok:false,status:404},base);
  assert.match(dom.get('alerts').children[0].textContent,/Last valid data is retained/);
  assert.equal(dom.get('totalProgress').textContent,'100%');
  dom=await run({ok:true,json:async()=>{throw new SyntaxError('fixture');}});
  assert.match(dom.get('alerts').children[0].textContent,/not valid JSON/);
  dom=await run({ok:true,json:async()=>({schemaVersion:99})});
  assert.match(dom.get('alerts').children[0].textContent,/unsupported/);
  const unknown=structuredClone(base);
  unknown.budget={amount:null,estimatedCost:null,knownSubtotal:null,creditsRemaining:null};
  unknown.jobs=[{id:'fixture',status:'handoff_ready',outcome:'APPROVED_WORKFLOW_SOURCE',
    actualModel:null,actualEffort:null,tokens:null,estimatedCost:null}];
  dom=await run({ok:true,json:async()=>unknown});
  assert.equal(dom.get('cost').textContent,'Unknown');
  assert.match(dom.get('jobs').children[0].children[2].textContent,/unknown/);
  assert.equal(dom.get('jobs').children[0].children[6].textContent,'APPROVED_WORKFLOW_SOURCE');
  unknown.jobs[0].outcome=null;
  dom=await run({ok:true,json:async()=>unknown});
  assert.equal(dom.get('jobs').children[0].children[6].textContent,'handoff_ready');
  assert.match(dom.get('jobs').children[0].children[6].children[0].textContent,/not a review verdict/);
  for(const value of [NaN,Infinity,-Infinity]){
    unknown.budget.amount=value;unknown.budget.estimatedCost=value;
    dom=await run({ok:true,json:async()=>unknown});
    assert.equal(dom.get('cost').textContent,'Unknown');
    assert.equal(dom.get('budget').textContent,'Budget not configured');
  }
  console.log('UI controls PASS: progress, 80/100% budget, inert text, missing/malformed/schema rejection, retained data.');
})().catch(error=>{console.error(error);process.exitCode=1;});
