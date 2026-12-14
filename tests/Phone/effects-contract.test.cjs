const {readFileSync}=require('node:fs'),{join}=require('node:path'),assert=require('node:assert/strict'),vm=require('node:vm');
const page=readFileSync(join(__dirname,'../../desktop-v1/Phone/index.html'),'utf8');
const code=page.split('// BEGIN EFFECT CONTRACT')[1].split('// END EFFECT CONTRACT')[0].split('\n').slice(1).join('\n');
const {effectStep,effectInput,effectKey}=vm.runInNewContext(code+';({effectStep,effectInput,effectKey})');
let motion={energy:0,phase:0,moving:false};
for(const {name,wire,mode,turn,gas,brake,energy} of JSON.parse(readFileSync(join(__dirname,'effect-sequence.json'),'utf8'))){
 const normalized=effectInput(wire);
 assert.deepEqual({...normalized},{mode,turn,gas,brake},name);
 const prior=motion.energy;motion=effectStep(motion,normalized,.04);
 assert(energy==='zero'?motion.energy===0:energy==='down'?motion.energy<prior:motion.energy>0,name);
}
assert(!motion.moving && motion.phase===0);
assert.equal(effectKey(undefined),'classic');
assert.equal(effectInput({stage:4,fresh:true,angle:10,fxPedals:true,gas:99,brake:NaN}).brake,null);
console.log('PASS: same cross-platform visual sequence plus malformed inputs; no residual on reconnect');
