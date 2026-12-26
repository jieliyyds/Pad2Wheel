// Deterministic JS contract against the shipped HTML: no browser/hardware.
const {readFileSync}=require('node:fs'),{join}=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const html=readFileSync(join(__dirname,'../../desktop-v1/Phone/index.html'),'utf8');
const source=html.match(/<script>([\s\S]+?)<\/script>/)[1];
async function fixture({dashboard=false,pedals=true,buttons=true,width=844,height=390,initialStatus={},screenPose=null,legacyPose=null,visual=false}={}){
  let n=10,uid=0,sock=null,hid,closed=[],details=[],packets=[],intervals=new Map(),timeouts=new Map(),events=new Map(),classes=new Set(),screenEvents=new Map(),visualEvents=new Map();
  const fields=Object.fromEntries([...html.matchAll(/id="([^"]+)"/g)].map(m=>{
    const id=m[1],listeners={},hint={getBoundingClientRect:()=>({top:100,bottom:300,height:200})},captures=new Set();
    return [id,{id,style:{},dataset:{},value:'',hidden:true,disabled:false,addEventListener:(ev,fn)=>listeners[ev]=fn,listeners,
      setAttribute(k,v){this[k]=v},querySelector(){return hint},
      setPointerCapture(i){captures.add(i)},hasPointerCapture(i){return captures.has(i)},
      releasePointerCapture(i){captures.delete(i);listeners.lostpointercapture?.({pointerId:i})},
      getBoundingClientRect(){return {left:0,right:200,top:100,bottom:300,height:200,width:200}}}];
  }));
  const window={isSecureContext:true,addEventListener:(k,v)=>events.set(k,v),removeEventListener:k=>events.delete(k)};
  if(screenPose)window.screen={orientation:{...screenPose,addEventListener:(k,v)=>screenEvents.set(k,v)}};
  if(legacyPose!=null)window.orientation=legacyPose;
  if(visual)window.visualViewport={width,height,scale:1,offsetLeft:0,offsetTop:0,addEventListener:(k,v)=>visualEvents.set(k,v)};
  const ctx={
    document:{hidden:false,documentElement:{classList:{add:x=>classes.add(x),remove:x=>classes.delete(x)}},getElementById:id=>fields[id],addEventListener:(key,val)=>{if(key==='visibilitychange')hid=val}},
    window,location:{hash:'#fixture',host:'127.0.0.1:38671',pathname:'/'},history:{replaceState(){}},
    performance:{now:()=>n},innerWidth:width,innerHeight:height,
    setTimeout:(cb,ms)=>{const id=++uid;timeouts.set(id,{cb,at:n+ms});return id},
    clearTimeout:id=>timeouts.delete(id),
    setInterval:(cb,ms)=>{const id=++uid;intervals.set(id,{cb,ms,at:n+ms});return id},
    clearInterval:id=>intervals.delete(id),
    navigator:{wakeLock:{request:async()=>({release:async()=>{}})}},
    DeviceMotionEvent:{requestPermission:async()=> 'granted'},
    WebSocket:class{constructor(url){assert.equal(url,'wss://127.0.0.1:38671/wheel');sock=this;this.readyState=1;this.bufferedAmount=0}
      send(raw){packets.push({raw,at:n,queued:this.bufferedAmount})}close(code,reason){this.readyState=3;closed.push(code);details.push(reason)}}
  };
  vm.runInNewContext(source,ctx);
  let current={echo:701,angle:12.5,live:true,ready:true,fresh:true,running:true,stage:4,gas:0,brake:0,hz:60,ping:4,...initialStatus};
  const send=m=>sock.onmessage({data:JSON.stringify(m)});
  async function connect(){
    await fields.connect.onclick();sock.onopen();send({key:'fixture',steering:true,dashboard,touch:true,touchPedals:pedals,touchButtons:buttons,handheldRange:pedals&&buttons?180:0});
    await new Promise(resolve=>setImmediate(resolve));
    send(current);
  }
  await connect();
  function status(patch={}){
    current={...current,...patch,echo:current.echo+1};send(current)
  }
  function advance(ms){
    const end=n+ms;
    while(true){
      const next=[...timeouts.values(),...intervals.values()].reduce((x,o)=>Math.min(x,o.at),Infinity);
      if(next>end)break;
      n=next;
      for(const [id,t] of [...timeouts])if(t.at<=n&&timeouts.delete(id))t.cb();
      for(const [id,i] of [...intervals])if(i.at<=n&&intervals.has(id)){i.at+=i.ms;i.cb();}
    }
    n=end;
  }
  // Model a suspended browser task queue: timers due during a stall get
  // their first chance to run at the resumed monotonic timestamp, not earlier.
  function stall(ms){
    n+=ms;
    for(const t of [...timeouts.values(),...intervals.values()])if(t.at<n)t.at=n;
  }
  function motion(){
    events.get('devicemotion')?.({timeStamp:n,rotationRate:{alpha:0,beta:0,gamma:0},accelerationIncludingGravity:{x:0,y:9.8,z:0}})
  }
  const frames=()=>packets.filter(x=>x.raw.startsWith('[')).map(x=>({...x,p:JSON.parse(x.raw)})).filter(x=>x.p[1]===2&&x.p.length===6);
  const last=()=>frames().at(-1).p;
  const values=(g,b,k)=>assert.deepEqual(last().slice(3),[g,b,k]);
  function pointer(id,target,type='pointerdown',y=100,trusted=false){
    const ev={pointerId:id,pointerType:'touch',isTrusted:trusted,button:0,clientY:y,clientX:50,preventDefault(){}};
    if(type==='pointerdown'||type==='lostpointercapture')fields[target].listeners[type](ev);
    else events.get(type)(ev);
  }
  function verifySequence(){
    let seq=0;
    for(const {p} of frames()){
      if(p[2]===1){assert.deepEqual(p.slice(3),[0,0,0]);seq=0}
      assert.equal(p[2],++seq);
      assert.ok(Number.isInteger(p[3])&&p[3]>=0&&p[3]<=255&&Number.isInteger(p[4])&&p[4]>=0&&p[4]<=255&&(p[5]&~0x47)===0);
    }
  }
  return {ctx,fields,connect,closed,details,packets,frames,last,values,pointer,status,advance,motion,verifySequence,events,classes,
    setBackpressure:v=>sock.bufferedAmount=v,stall,
    setOrientation:(type,angle,fire=true)=>{Object.assign(window.screen.orientation,{type,angle});if(fire)screenEvents.get('change')?.()},
    setLegacyOrientation:(angle,fire=true)=>{window.orientation=angle;if(fire)events.get('orientationchange')?.()},
    setVisual:(patch,fire=true)=>{Object.assign(window.visualViewport,patch);if(fire)visualEvents.get('resize')?.()},
    hidden:()=>{ctx.document.hidden=true;hid()}};
}
(async()=>{
  const f=await fixture(),{fields,values,pointer,status,advance,motion,frames}=f;
  assert.equal(fields.cockpit.hidden,true);
  assert.equal(fields['touch-cockpit'].hidden,false);
  assert.equal(fields['touch-center'].disabled,false);
  assert.equal(fields['touch-cockpit'].dataset.ready,'true');
  values(0,0,0);assert.equal(frames()[0].p[2],1);
  assert.equal(fields['touch-range'].hidden,false);
  assert.equal(fields['touch-style']['aria-pressed'],'true','new session defaults to slide');
  assert.equal(fields['touch-style'].textContent,'滑动');
  pointer(900,'touch-gas','pointerdown',200);pointer(901,'touch-brake','pointerdown',150);values(128,191,0);
  fields['touch-style'].onclick();values(0,0,0);status();
  assert.equal(fields['touch-style']['aria-pressed'],'false','explicit full-press fallback');
  pointer(900,'touch-gas','pointermove',100);pointer(901,'touch-brake','pointermove',100);values(0,0,0);
  for(const [angle,left] of [[90,'100%'],[0,'50%'],[-90,'0%']]){
    status({angle});assert.equal(fields['touch-needle'].style.left,left);
  }
  advance(50);motion();status();advance(50);motion();
  assert.ok(frames().length>=3,'50ms independent frames while stationary');
  pointer(1,'touch-gas');pointer(2,'touch-brake');pointer(3,'touch-shift-up');values(255,255,2);
  advance(20);pointer(1,'touch-gas','pointerup');values(0,255,2);
  pointer(3,'touch-shift-up','pointerup');values(0,255,2);advance(40);values(0,255,0);
  pointer(2,'touch-brake','pointerup');values(0,0,0);
  // Same-target finger must not replace or prematurely release its owner.
  status();pointer(4,'touch-gas');pointer(5,'touch-gas');pointer(5,'touch-gas','pointerup');values(255,0,0);
  pointer(6,'touch-shift-down');pointer(7,'touch-handbrake');pointer(8,'touch-menu');values(255,0,0x45);
  pointer(7,'touch-handbrake','pointercancel');values(0,0,0);
  status();pointer(4,'touch-gas','pointermove',100);values(0,0,0);
  // Real browser capture failure while another finger is held is an all-zero fault.
  status();pointer(81,'touch-brake');values(0,255,0);
  const originalCapture=fields['touch-gas'].setPointerCapture;
  fields['touch-gas'].setPointerCapture=()=>{throw Error('cannot capture real pointer')};
  pointer(82,'touch-gas','pointerdown',200,true);values(0,0,0);
  fields['touch-gas'].setPointerCapture=originalCapture;status();
  pointer(81,'touch-brake','pointermove',100);values(0,0,0);
  pointer(9,'touch-shift-up');pointer(9,'touch-shift-up','pointerup');values(0,0,2);
  pointer(10,'touch-gas');pointer(10,'touch-gas','pointercancel');values(0,0,0);advance(70);values(0,0,0);
  status();fields['touch-style'].onclick();status();
  assert.equal(fields['touch-style']['aria-pressed'],'true');
  pointer(11,'touch-gas','pointerdown',200);pointer(12,'touch-brake','pointerdown',150);values(128,191,0);
  pointer(11,'touch-gas','pointermove',100);values(255,191,0);
  pointer(11,'touch-gas','pointerup');values(0,191,0);
  pointer(12,'touch-brake','lostpointercapture');values(0,0,0);
  status();pointer(13,'touch-gas','pointerdown',100);values(255,0,0);
  status({fresh:false,ready:false,stage:3});values(0,0,0);assert.equal(fields['touch-cockpit'].dataset.ready,'false');
  pointer(14,'touch-gas','pointerdown',100);values(0,0,0);
  status({fresh:true,ready:true,stage:4});pointer(13,'touch-gas','pointermove',100);values(0,0,0);
  pointer(15,'touch-gas','pointerdown',100);values(255,0,0);status({live:false});values(0,0,0);
  status({live:true});pointer(16,'touch-gas','pointerdown',100);values(255,0,0);status({sync:true});values(0,0,0);
  status({sync:false});pointer(16,'touch-gas','pointermove',100);values(0,0,0);
  pointer(17,'touch-gas','pointerdown',100);values(255,0,0);advance(310);values(0,0,0);
  status({sync:true});status({sync:false});pointer(17,'touch-gas','pointermove',100);values(0,0,0);
  pointer(18,'touch-gas','pointerdown',100);values(255,0,0);f.setBackpressure(4096);advance(50);
  assert.equal(f.closed.at(-1),4211);assert.equal(fields['touch-cockpit'].hidden,true);
  await f.connect();values(0,0,0);assert.equal(f.last()[2],1);assert.equal(fields['touch-style'].textContent,'滑动','reconnect defaults to slide');
  pointer(19,'touch-gas');values(255,0,0);f.events.get('blur')();values(0,0,0);assert.equal(f.closed.at(-1),4201);
  await f.connect();pointer(20,'touch-gas');values(255,0,0);f.ctx.innerWidth=390;f.ctx.innerHeight=844;
  status();values(0,0,0); // Status before resize must clear, but still remember old driving layout.
  f.events.get('resize')();assert.equal(f.closed.at(-1),4210);
  status({ready:false,fresh:false,stage:0,live:false});
  await f.connect();values(0,0,0);assert.equal(fields['touch-cockpit'].dataset.ready,'false');
  const motionCount=()=>f.packets.filter(x=>x.raw.startsWith('[')&&JSON.parse(x.raw).length===11).length;
  const beforeMotion=motionCount();
  advance(80);motion();status();advance(80);motion();
  assert.equal(motionCount(),beforeMotion,'initial portrait sends no IMU for desktop centering');
  f.ctx.innerWidth=844;f.ctx.innerHeight=390;const beforeRotate=f.closed.length;
  status();assert.equal(fields['touch-cockpit'].dataset.ready,'false');
  advance(10);motion();assert.equal(motionCount(),beforeMotion,'unacknowledged landscape sends no IMU');
  pointer(21,'touch-gas');values(0,0,0);
  f.events.get('resize')();assert.equal(f.closed.length,beforeRotate,'first uncentered portrait-to-landscape must not disconnect');
  advance(10);motion();assert.equal(motionCount(),beforeMotion+1,'first acknowledged landscape starts IMU');
  status({ready:true,fresh:true,stage:4,live:true});pointer(22,'touch-gas');values(255,0,0);
  f.hidden();values(0,0,0);assert.equal(f.closed.at(-1),4201);
  assert.equal(f.classes.has('touch-driving'),false);
  f.verifySequence();
  // Even if a desktop status incorrectly reports a center established in
  // portrait, that baseline may not carry across the first orientation change.
  for(const live of [false,true]){
    const g=await fixture({width:390,height:844,initialStatus:{live,ready:true,fresh:true,stage:4}});
    g.ctx.innerWidth=844;g.ctx.innerHeight=390;
    g.status({ready:false,fresh:false,stage:3,live:false}); // status races resize
    g.events.get('resize')();
    assert.equal(g.closed.at(-1),4210,'portrait center must be revoked, live='+live);
    g.values(0,0,0);
  }
  // Same landscape browser toolbar/address-bar or visual viewport changes
  // must release the coordinates but retain the socket and ongoing six-axis.
  const layout=await fixture({screenPose:{type:'landscape-primary',angle:90},visual:true});
  const motionRows=()=>layout.packets.filter(x=>x.raw.startsWith('[')&&JSON.parse(x.raw).length===11).length;
  layout.advance(30);layout.motion();layout.status();
  layout.pointer(31,'touch-gas');layout.pointer(32,'touch-brake');layout.values(255,255,0);
  const oldMotion=motionRows(),oldCloses=layout.closed.length;
  layout.ctx.innerHeight=310;layout.status();layout.values(0,0,0); // server status can precede resize
  layout.advance(20);layout.motion();assert.equal(motionRows(),oldMotion+1,'same physical orientation keeps IMU alive before resize');
  layout.events.get('resize')();assert.equal(layout.closed.length,oldCloses);
  layout.pointer(31,'touch-gas','pointermove',100);layout.values(0,0,0);
  layout.status();layout.pointer(33,'touch-gas');layout.values(0,0,0);
  layout.advance(110);layout.status();assert.equal(layout.fields['touch-cockpit'].dataset.ready,'true');
  layout.pointer(31,'touch-gas','pointermove',100);layout.values(0,0,0);
  layout.pointer(34,'touch-gas');layout.values(255,0,0);
  layout.setVisual({height:266,offsetTop:12});layout.values(0,0,0);assert.equal(layout.closed.length,oldCloses);
  layout.advance(110);layout.status();layout.pointer(34,'touch-gas','pointermove',100);layout.values(0,0,0);
  layout.pointer(35,'touch-gas');layout.values(255,0,0);
  // Physical landscape-primary/secondary orientation flips can keep the same
  // dimensions. They must revoke the centered socket, not be mistaken for bars.
  layout.setOrientation('landscape-secondary',270,false);layout.status();layout.values(0,0,0);
  layout.setOrientation('landscape-secondary',270,true);assert.equal(layout.closed.at(-1),4210);
  assert.equal(layout.details.at(-1),'screen-orientation');
  const oldSafari=await fixture({legacyPose:90});
  oldSafari.pointer(36,'touch-gas');oldSafari.setLegacyOrientation(-90);oldSafari.values(0,0,0);
  assert.equal(oldSafari.closed.at(-1),4210);assert.equal(oldSafari.details.at(-1),'screen-orientation');
  const dormant=await fixture({screenPose:{type:'landscape-primary',angle:90},initialStatus:{ready:false,fresh:false,stage:4,live:false}});
  dormant.setOrientation('landscape-secondary',270);
  assert.equal(dormant.closed.at(-1),4210,'a temporarily unavailable stage-4 baseline cannot survive a real orientation flip');

  // A few queued bytes are neither a disconnect nor license to replay old
  // nonzero events. Preserve a genuinely held control only when a short
  // deferral resolves, and never write nonzero while the queue is crowded.
  const queue=await fixture();
  queue.pointer(40,'touch-gas');queue.values(255,0,0);
  const beforeQueue=queue.frames().length;
  queue.setBackpressure(300);queue.advance(50);
  assert.equal(queue.frames().length,beforeQueue,'short soft queue only defers latest snapshot');
  assert.equal(queue.closed.length,0);queue.setBackpressure(0);queue.advance(20);
  assert.ok(queue.frames().length>beforeQueue);queue.values(255,0,0);
  queue.status();queue.pointer(41,'touch-brake');queue.values(255,255,0);
  queue.setBackpressure(300);queue.pointer(40,'touch-gas','pointerup');queue.values(0,0,0);
  assert.equal(queue.closed.length,0,'urgent release can send bounded reserved zero');
  queue.pointer(41,'touch-brake','pointermove',100);queue.values(0,0,0);
  queue.setBackpressure(0);queue.advance(60);queue.status();
  queue.pointer(41,'touch-brake','pointermove',100);queue.values(0,0,0);
  queue.pointer(42,'touch-brake');queue.values(0,255,0);
  assert.ok(queue.frames().filter(x=>x.queued>256).every(x=>x.p.slice(3).join(',')==='0,0,0'));
  // A hard queue cannot take release: close immediately, not after a retry.
  queue.setBackpressure(900);queue.pointer(42,'touch-brake','pointerup');
  assert.equal(queue.closed.at(-1),4211);assert.equal(queue.details.at(-1),'release-blocked');
  queue.setBackpressure(0);
  await queue.connect();queue.values(0,0,0);queue.pointer(43,'touch-gas');
  queue.setBackpressure(300);queue.advance(150);
  assert.equal(queue.closed.at(-1),4211);assert.equal(queue.details.at(-1),'queue-timeout');
  queue.verifySequence();
  // Real reported jitter reached ~208 ms. Do not introduce a new 125 ms
  // false deadline; the unchanged hard 250ms lease still forbids old input.
  const jitter=await fixture();
  jitter.pointer(44,'touch-gas');jitter.values(255,0,0);
  jitter.stall(208);jitter.setBackpressure(300);jitter.status();jitter.advance(0);
  assert.equal(jitter.closed.length,0,'208ms event stall leads only to brief latest-state deferral');
  jitter.setBackpressure(0);jitter.advance(16);jitter.values(255,0,0);
  assert.equal(jitter.closed.length,0);
  jitter.stall(250);jitter.status();jitter.advance(0);
  assert.equal(jitter.closed.at(-1),4211);assert.equal(jitter.details.at(-1),'lease-expired');
  jitter.values(0,0,0);
  const unknownOrientation=await fixture();
  unknownOrientation.pointer(45,'touch-gas');
  unknownOrientation.events.get('orientationchange')({type:'orientationchange'});
  unknownOrientation.values(0,0,0);assert.equal(unknownOrientation.details.at(-1),'screen-orientation');
  const telemetry=await fixture({dashboard:true});
  telemetry.status({race:{state:'live',kmh:184,rpm:6500,limit:8000,gear:5}});
  assert.equal(telemetry.fields['touch-diag'].textContent,'184 KM/H · 5 档');
  telemetry.status({race:{state:'stale'}});assert.match(telemetry.fields['touch-diag'].textContent,/Hz.*ms/);
  const partial=await fixture({pedals:false,buttons:true});assert.equal(partial.fields['touch-range'].hidden,true);
  partial.pointer(1,'touch-gas');partial.values(0,0,0);
  partial.pointer(2,'touch-shift-down');partial.values(0,0,4);
  partial.pointer(2,'touch-shift-down','pointerup');partial.advance(70);partial.values(0,0,0);
  partial.verifySequence();
  console.log('PASS: shipped touch contract, zero-first strict seq/50ms stationary lease, per-contact ownership/chords, 8-bit analog, 60ms tap pulse/fault cancel, ready/live/sync/stale/backpressure, reconnect/blur/rotate/hidden, independent capability, no dashboard required');
})().catch(e=>{console.error(e);process.exitCode=1});
