// Execute the shipped page's own JS with deterministic sensor + transport fixtures.
// This is not a test of a physical handset, browser certificate trust or Wake Lock support.
const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const html = readFileSync(join(__dirname, '../../desktop-v1/Phone/index.html'), 'utf8');
const source = html.match(/<script>([\s\S]+?)<\/script>/)[1];
async function simulate(steering,dashboard=true,legacy=false) {
  const fields = Object.fromEntries([...html.matchAll(/id="([^"]+)"/g)].map(m => [m[1], {style:{},dataset:{},value:'',setAttribute(){},addEventListener(){}}]));
  let sock, tick, n=0, hidden, disconnected=false, awake=false, requested=0, closeCode;
  const events = {}, packets = [];
  const window = {
    isSecureContext:true, addEventListener:(k,v)=>events[k]=v,
    removeEventListener:k=>delete events[k],
  };
  const ctx = {
    document: {getElementById:id=>fields[id], addEventListener:(key,val)=>{if(key==='visibilitychange') hidden=val}},
    location: {hash:'#fixture',host:'127.0.0.1:38671',pathname:'/'},history:{replaceState(){}},
    performance:{now:()=>n}, window,
    setTimeout:()=>1, clearTimeout:()=>{},setInterval:cb=>{tick=cb;return 1},clearInterval:()=>{},
    navigator:{wakeLock:{request:async()=>{awake=true;return {release:async()=>{awake=false}}}}},
    DeviceMotionEvent:{requestPermission:async()=>{requested++;return 'granted'}},
    WebSocket:class{constructor(url){assert.equal(url,'wss://127.0.0.1:38671/wheel');sock=this;this.readyState=1;this.bufferedAmount=0}
      send(value){packets.push(value)}close(code){disconnected=true;closeCode=code}}
  };
  vm.runInNewContext(steering ? source : source.replace("const needsMotion=true;", "const needsMotion=false;"), ctx);
  assert.equal(fields.compat.hidden,!steering);
  fields.legacyAxis.checked=legacy;
  await fields.connect.onclick();
  fields.legacyAxis.checked=!legacy; // changing the hidden input cannot switch a live session
  sock.onopen();assert.equal(packets.shift(),'fixture');
  const message = m=>sock.onmessage({data:JSON.stringify(m)});
  message({key:'fixture',steering,dashboard});
  await new Promise(resolve=>setImmediate(resolve));
  const frame = {echo:700, angle:45, live:true, ready:true, fresh:true, stage:4, gas:255, brake:0, hz:60, ping:14};
  message({...frame,live:false,ready:false,running:false,fresh:false});
  assert.match(fields.msg.textContent,steering?/启动/:/仪表已连接 · 暂无驾驶输入/);assert.equal(fields.center.disabled,true);
  if(!dashboard){
    message({echo:701,running:true});
    assert.equal(fields.angle.hidden,true);assert.equal(fields.center.hidden,true);
    assert.equal(fields.stats.hidden,true);assert.match(fields.msg.textContent,/状态见电脑/); // older host: do not claim recenter is required
    for (const [steeringState,expected] of [
      ['input','等待有效输入'],['release','松开扳机和按键'],['mount','屏幕朝向自己'],['moving','保持静止'],
      ['ready','点「一键回中」'],['centered','已回中'],['paused','转向已暂停'],['input','等待有效输入']
    ]) {
      message({echo:701,running:true,steeringState});
      assert.ok(fields.msg.textContent.includes(expected),steeringState+': '+fields.msg.textContent);
      assert.equal(fields.center.hidden,true);assert.equal(fields.angle.hidden,true);
    }
    n=500;events.devicemotion({timeStamp:200,rotationRate:{alpha:4,beta:5,gamma:-90},accelerationIncludingGravity:{x:1,y:9.7,z:0}});
    assert.equal(disconnected,true);assert.match(fields.guide.textContent,/积压/);assert.equal(closeCode,4206);
    return;
  }
  message({...frame,ready:false,live:false,stage:3,preview:-26});
  assert.equal(fields.angle.textContent,'-26.0°');assert.match(fields.msg.textContent,steering?/预览.*不输出/:/仪表已连接 · 电脑转向预览/);
  const race={state:'live',kmh:184,rpm:6870,gear:5,limit:8050};
  for (const [gear,label] of [[0,'R'],[11,'N'],[5,'5']]) {
    message({...frame,race:{...race,gear}});
    assert.equal(fields.gear.textContent,label);assert.equal(fields.drive.hidden,false);
    assert.equal(fields.speed.textContent,'184');assert.equal(fields.rpm.textContent,'6870 RPM');assert.equal(fields.feed.textContent,'FH4  /  实时');
  }
  for (const state of ['paused','stale','busy','waiting',undefined]) {
    message({...frame,race:{...race,state}});
    assert.equal(fields.drive.hidden,true);assert.equal(fields.speed.textContent,'—');assert.ok(!fields.feed.textContent.includes('实时'));
    assert.match(fields.rpm.textContent,/右转/);assert.equal(fields.sweep.style.strokeDasharray,'10 100');assert.equal(fields.angle.textContent,'45.0°');
  }
  message(frame);
  assert.equal(fields.angle.textContent,'45.0°'); assert.match(fields.stats.textContent,/14 ms/);
  assert.equal(awake,true); assert.equal(fields.center.disabled,false);
  assert.equal(fields.level.hidden,!steering);
  if(steering){
    fields.upright.checked=false;fields.upright.onchange();assert.equal(fields.dial.style.transform,'');
    message({...frame,angle:-45});assert.equal(fields.angle.textContent,'-45.0°');assert.match(fields.rpm.textContent,/左转/);
    fields.upright.checked=true;fields.upright.onchange();assert.equal(fields.dial.style.transform,'rotate(45deg)');
    message(frame);
  }
  sock.bufferedAmount=500;
  fields.center.onclick();assert.match(fields.msg.textContent,/未发送/);assert.equal(fields.center.disabled,false);
  sock.bufferedAmount=0;
  fields.center.onclick(); assert.deepEqual(JSON.parse(packets.pop()),[700,1,2]);
  assert.equal(fields.center.disabled,true);
  message({...frame,centerId:1,centerState:'accepted'});assert.equal(fields.center.disabled,true);
  message({...frame,centerId:2,centerState:'queued'});assert.match(fields.msg.textContent,/已收到/);
  message({...frame,centerId:2,centerState:'release'});assert.match(fields.msg.textContent,/请松开/);
  fields.center.onclick();assert.deepEqual(JSON.parse(packets.pop()),[700,1,3]);
  message({...frame,centerId:3,centerState:'accepted'});assert.equal(fields.msg.textContent,'已回中');
  if(steering) {
    assert.equal(fields.dial.style.transform,'rotate(-45deg)');
    assert.equal(requested,1);
    function move(t,z=-90,x=4,y=5,gravity={x:1,y:9.7,z:0}){
      const rotationRate=legacy?{alpha:z,beta:x,gamma:y}:{alpha:x,beta:y,gamma:z};
      n=t;events.devicemotion({timeStamp:t,rotationRate,accelerationIncludingGravity:gravity});
      return JSON.parse(packets.at(-1))[3];
    }
    move(100);sock.bufferedAmount=4096;move(150);move(200);sock.bufferedAmount=0;move(250);
    assert.deepEqual(JSON.parse(packets.at(-1)),[700,4,250,13.5,4,5,-90,1,9.7,0,0]);
    let time=270;
    const start=move(time,0,0,0);
    const near=(actual,expected)=>assert.ok(Math.abs(actual-expected)<1e-7,actual+' vs '+expected);
    const step=(z,x=0,y=0,g)=>move(time+=1000/60,z,x,y,g);
    // Physical +60 degree sweep: 12 samples at -300°/s then a stop. Inject
    // simultaneous tilt/acceleration; neither can replace the screen-normal gyro.
    for(let i=0;i<12;i++)step(-300,21,-14);
    near(step(0),start+60);
    for(let i=0;i<10;i++)near(step(0,125,-115,{x:3,y:9.3,z:0}),start+60);
    for(let i=0;i<90;i++)step(300);
    near(step(0),start+60-450);
    for(let i=0;i<90;i++)step(-300);
    near(step(0),start+60);
    move(time+251); assert.equal(disconnected,true);assert.equal(closeCode,4205);assert.equal(events.devicemotion,undefined);
  } else {
    assert.equal(requested,0);assert.equal(events.devicemotion,undefined);assert.equal(fields.dial.style.transform,'');
    n=80;tick();assert.deepEqual(JSON.parse(packets.pop()),[700,0]);
    ctx.document.hidden=true;hidden();assert.equal(disconnected,true);assert.equal(closeCode,4201);
  }
  assert.equal(awake,false);assert.equal(fields.dial.hidden,true);
  await fields.connect.onclick();sock.onopen();
  message({key:'fixture',steering,dashboard});message(frame);
  sock.onclose({code:4101,reason:'untrusted'});
  assert.match(fields.guide.textContent,/回执超时.*4101/);
  assert(!fields.guide.textContent.includes('untrusted'));
}
(async()=>{await simulate(true);await simulate(false);await simulate(true,false);await simulate(true,true,true);console.log('PASS: shipped HTML / gamma Z + legacy alpha / +60 and ±450 / no tilt cross-talk / sensor integration across dropped sends / dashboard / recenter / wake lock / disconnect')})().catch(e=>{console.error(e);process.exitCode=1});
