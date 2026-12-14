const {readFileSync}=require('node:fs'),{join}=require('node:path'),assert=require('node:assert/strict'),vm=require('node:vm');
const page=readFileSync(join(__dirname,'../../desktop-v1/Phone/index.html'),'utf8');
const code=page.split('// BEGIN EFFECT CONTRACT')[1].split('// END EFFECT CONTRACT')[0].split('\n').slice(1).join('\n');
const {effectStep,effectInput,effectKey,effectDemo,effectFront}=vm.runInNewContext(code+';({effectStep,effectInput,effectKey,effectDemo,effectFront})');
let motion={energy:0,phase:0,moving:false};
for(const {name,wire,mode,turn,gas,brake,energy} of JSON.parse(readFileSync(join(__dirname,'effect-sequence.json'),'utf8'))){
 const normalized=effectInput(wire);
 assert.deepEqual({...normalized},{mode,turn,gas,brake},name);
 const prior=motion.energy;motion=effectStep(motion,normalized,.04);
 assert(energy==='zero'?motion.energy===0:energy==='down'?motion.energy<prior:motion.energy>0,name);
}
assert(!motion.moving && motion.phase===0);
assert.equal(effectKey(undefined),'classic');
for(const old of ['pulse','road','wind','rain'])assert.equal(effectKey(old),'classic');
for(const active of ['warp','off'])assert.equal(effectKey(active),active);
assert.equal(effectInput({stage:4,fresh:true,angle:10,fxPedals:true,gas:99,brake:NaN}).brake,null);
console.log('PASS: same cross-platform visual sequence plus malformed inputs; no residual on reconnect');

for(const [ms,turn,gas,brake] of [[0,0,0,0],[1050,0,.84,0],[1730,-.72,.84,0],[2700,-.20571428571428574,0,.8],[4000,0,0,0]]){
 const got=effectDemo(ms);
 assert.equal(got.mode,3);
 for(const [k,v] of Object.entries({turn,gas,brake}))assert(Math.abs(got[k]-v)<1e-8,ms+' '+k+' = '+got[k]);
}

const far=effectFront(.41,.15,0,0),near=effectFront(.41,.8,0,0);
assert(near[0]-.5 > 3*(far[0]-.5),'far-to-near expansion');
const left=effectFront(.41,.8,-.6,0),right=effectFront(Math.PI-.41,.8,.6,0);
assert(Math.abs(left[0]+right[0]-1)<1e-9 && Math.abs(left[1]-right[1])<1e-9,'left/right symmetry');
assert(effectFront(.75,.8,0,.8)[1]<effectFront(.75,.8,0,0)[1],'brake compresses visual field');
const slowBrake=effectStep({phase:.25,energy:.8},{mode:3,gas:0,brake:.94},.03);
assert(slowBrake.phase>.25 && slowBrake.energy<.8,'brake slows front motion without reversal');
