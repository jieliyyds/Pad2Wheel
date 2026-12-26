// Build tests/Phone first. Chromium runs the actual embedded page / local HTTPS /
// WebSocket / input mailbox / DriveSession. Only DeviceMotion and the pad are fixtures.
const {chromium}=require('playwright');
const {spawn}=require('node:child_process');
const {createInterface}=require('node:readline');
const {once}=require('node:events');
const assert=require('node:assert/strict');
const path=require('node:path');
(async()=>{
 const b=await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined,headless:true});
 const steeringOnly=process.argv.includes('--steering-only');
 const app=spawn('dotnet',[process.env.PHONE_TEST_BIN || path.join(__dirname,'bin/Debug/net10.0/PhoneTests.dll'),
   steeringOnly?'--browser-fixture-steering-only':'--browser-fixture'],
   {stdio:['pipe','pipe','inherit']});
 const lines=createInterface({input:app.stdout});
 const exit=once(app,'exit');
 let p;
 try{
   const [link]=await Promise.race([once(lines,'line'),exit.then(()=>{throw Error('fixture closed')})]);
   assert(/^https:\/\/127\.0\.0\.1:38671\/#/.test(link));
   p=await b.newPage({hasTouch:true,isMobile:true,viewport:{width:844,height:390},ignoreHTTPSErrors:true});
   p.setDefaultTimeout(4000);
   const errors=[];p.on('pageerror',e=>errors.push(e.message));
   await p.addInitScript(()=>{
     // Delay only PC -> phone status delivery, leaving sensor uplink, JS timers
     // and the underlying WSS connection running. Replay in original order.
     const NativeSocket=window.WebSocket;
     window.WebSocket=class extends NativeSocket{
       constructor(url){
         super(url);
         this.addEventListener('close',e=>window.fixtureClose={code:e.code,reason:e.reason,at:performance.now()});
         const held=[];
         this.addEventListener('message',e=>{
           if(!window.delayDownlink)return;
           e.stopImmediatePropagation();held.push(e.data);
           if(held.length===1)setTimeout(()=>{
             window.delayDownlink=0;
             for(const data of held.splice(0))this.dispatchEvent(new MessageEvent('message',{data}));
           },window.delayDownlink);
         });
       }
     };
     Object.defineProperty(window,"DeviceMotionEvent",{value:{requestPermission:async()=>"granted"}});
     window.degrees=0;window.spin=0;window.sampling=true;window.sent=0;
     window.fixtureMotionAt=0;window.fixtureMaxMotionGap=0;
     setInterval(()=>{
       if(!window.sampling){window.fixtureMotionAt=0;return;}
       const now=performance.now();
       if(window.fixtureMotionAt)window.fixtureMaxMotionGap=Math.max(window.fixtureMaxMotionGap,now-window.fixtureMotionAt);
       window.fixtureMotionAt=now;
       const ev=new Event('devicemotion');
       const a=window.degrees*Math.PI/180;
       Object.assign(ev,{rotationRate:{alpha:0,beta:0,gamma:window.spin},
         accelerationIncludingGravity:window.flat?{x:0,y:0,z:9.81}:{x:9.81*Math.cos(a),y:9.81*Math.sin(a),z:0}});
       window.dispatchEvent(ev);window.sent++;
     },16);
   });
   await p.goto(link);
   const wait=fragment=>p.waitForFunction(f=>document.querySelector('#msg').textContent.includes(f),fragment);
   const center=()=>p.locator('#center').tap();
   async function connect(){
     await p.locator('#connect').tap();
     await p.waitForSelector('#level');
     await wait('摆正后点回中');
     assert.equal(await p.locator('#center').isEnabled(),true);
   }
   async function leave(){
     await p.evaluate(()=>window.dispatchEvent(new Event('pagehide')));
     await p.waitForSelector('#join');
   }
   if(steeringOnly){
     await p.locator('#connect').tap();
     await wait('点「一键回中」');
     assert(await p.isVisible('#link'));
     for(const id of ['center','angle','pedals','stats'])assert(!await p.isVisible('#'+id),id);
     app.stdin.write('hold\n');await wait('松开扳机和按键');
     async function requestPcCenter(outcome){
       const reported=once(lines,'line');
       app.stdin.write('pc-center\n');
       const [line]=await Promise.race([reported,exit.then(()=>{throw Error('fixture closed before local center')})]);
       assert.equal(line,'pc-center '+outcome);
     }
     await requestPcCenter('rejected');
     assert.match(await p.textContent('#msg'),/松开扳机和按键/);
     app.stdin.write('release\n');await wait('点「一键回中」');
     await requestPcCenter('accepted');await wait('已回中');
     assert(!await p.isVisible('#center'));
     await leave();
     await p.locator('#connect').tap();await wait('点「一键回中」');
     await requestPcCenter('accepted');await wait('已回中');
     assert.deepEqual(errors,[]);
     console.log('PASS: shipped page + real WSS and DriveSession, PC center rejection/acceptance and recenter after reconnect, no dashboard');
     return;
   }
   await connect();
   assert(await p.isChecked('#upright'));
   app.stdin.write('hold\n');await wait('请松开');
   await center();await wait('请松开');await p.waitForFunction(()=>document.querySelector('#center').disabled===false);
   app.stdin.write('release\n');await wait('摆正后点回中');
   await center();await wait('已回中');await wait('输出中');
   const poseBefore=Number.parseFloat(await p.locator('#angle').textContent());
   await p.locator('#effect-choice').tap();
   await p.locator('.effect-play').tap();
   await p.waitForTimeout(400);
   assert(Math.abs(Number.parseFloat(await p.locator('#angle').textContent())-poseBefore)<1,'preview must not change real steering reference');
   await wait('输出中');
   await p.locator('[data-effect="warp"]').tap();
   await p.locator('#effect-apply').tap();
   app.stdin.write('accelerate\n');
   await p.waitForFunction(()=>document.getElementById('gasValue').textContent==='29');
   assert(await p.isVisible('#effect-scene'), 'real socket effect not rendered');
   for(const sign of [1,-1]){
     await p.evaluate(k=>{window.spin=-k*120},sign);
     await p.waitForFunction(k=>parseFloat(document.querySelector('#angle').textContent)*k>8,sign);
     await p.evaluate(()=>{window.spin=0});
     await p.waitForFunction(k=>document.querySelector('#rpm').textContent.includes(k>0?'右转':'左转'),sign);
     const valid=await p.evaluate(k=>parseFloat(document.querySelector('#dial').style.transform.slice(7))*k<0,sign);
     assert(valid);
   }
   if(process.env.COCKPIT_SHOTS)await p.screenshot({path:process.env.COCKPIT_SHOTS+'/level-on.png'});
   await p.locator('#upright').uncheck();
   if(process.env.COCKPIT_SHOTS)await p.screenshot({path:process.env.COCKPIT_SHOTS+'/level-off.png'});
   assert.equal(await p.evaluate(()=>document.querySelector('#dial').style.transform),'');
   await p.evaluate(()=>{window.spin=-150});
   await p.waitForFunction(()=>parseFloat(document.querySelector('#angle').textContent)>6);
   await p.evaluate(()=>{window.spin=0});
   app.stdin.write('release\n');
   await p.locator('#effect-choice').tap();
   await p.locator('.effect-play').tap();
   await leave();
   assert(!await p.isVisible('#effect-picker'),'preview stayed open after disconnect');
   assert.equal(await p.locator('.effect-play[aria-pressed=true]').count(),0,'preview still playing after disconnect');
   assert(!await p.isVisible('#effect-scene'),'effect remained after disconnect');
   for(let n=1;n<=3;n++){
     await p.setViewportSize(n===2?{width:390,height:844}:{width:844,height:390});
     await connect();
     assert.equal(await p.textContent('#angle'),'—','a newly integrated stream has no shared zero');
     assert.match(await p.textContent('#msg'),/基准失效/);
     assert.equal(await p.isChecked('#upright'),false);
     if(n===2 && process.env.COCKPIT_SHOTS)await p.screenshot({path:process.env.COCKPIT_SHOTS+'/level-portrait.png'});
     await center(); await wait('已回中');
     if(n<3)await leave();
   }
   await wait('输出中');
   const duration=Number(process.env.IDLE_SECONDS || 5);
   await p.evaluate(()=>{window.flat=true});
   await p.waitForTimeout(duration*1000);
   assert(await p.isVisible('#cockpit'),'foreground flat stationary session remains connected');
   assert.equal(await p.textContent('#msg'),'输出中');
   // Hold a known +30° physical pose through a status interruption. The pre-fix
   // build discarded the display origin and misreported the first recovered sample as 0°.
   await p.evaluate(()=>{window.flat=false;window.degrees=30;window.spin=-120});
   await p.waitForTimeout(250);
   await p.evaluate(()=>{window.spin=0});
   await p.waitForFunction(()=>document.querySelector('#angle').textContent==='30.0°');
   const held=Number(process.env.HOLD_SECONDS || 1);
   await p.waitForTimeout(held*1000);
   assert.equal(await p.textContent('#angle'),'30.0°');
   assert.equal(await p.textContent('#msg'),'输出中');
   await p.evaluate(()=>{window.delayDownlink=425});
   await wait('同步暂停');
   assert(await p.isDisabled('#center'));
   await p.evaluate(()=>{window.flat=false});
   await wait('摆正后点回中');
   assert(await p.isVisible('#cockpit'));
   assert.match(await p.textContent('#msg'),/未回中/);
   assert.equal(await p.textContent('#angle'),'30.0°','held +30° must remain +30° in preview, not become a new zero');
   await p.evaluate(()=>{window.degrees=0;window.spin=120});
   await p.waitForTimeout(250);
   await p.evaluate(()=>{window.spin=0});
   await p.waitForFunction(()=>document.querySelector('#angle').textContent==='0.0°');
   await wait('摆正后点回中');
   await center();await wait('已回中');await wait('输出中');
   await p.evaluate(()=>{window.sampling=false});
   await p.waitForSelector('#join');
   assert.match(await p.textContent('#guide'),/六轴|中断|断开|停发/);
   await p.evaluate(()=>{window.flat=false;window.sampling=true});
   await connect(); await center(); await wait('已回中');
   await leave();
   await p.reload();await p.waitForSelector('#connect');
   assert.equal(await p.isChecked('#upright'),false);
   assert.deepEqual(errors,[]);
   console.log('PASS: HTTPS/WSS + real DriveSession, release guard, signed pose, upright preference, 3 reconnects, '+
     duration+'s flat stationary, '+held+'s held +30°, 425ms pause keeps reference, manual center, sensor stall + manual recovery');
 }catch(error){
   if(p&&!p.isClosed())try{
     console.error('RECONNECT FIXTURE STATE',JSON.stringify(await p.evaluate(()=>({
       guide:document.querySelector('#guide')?.textContent,msg:document.querySelector('#msg')?.textContent,
       motionGapMs:window.fixtureMaxMotionGap,close:window.fixtureClose,hidden:document.hidden,
       active:typeof active!=='undefined'?active:null,statusAgeMs:typeof lastStatus==='number'?performance.now()-lastStatus:null
     }))));
   }catch{}
   throw error;
 }finally{
   app.stdin.end('quit\n');lines.close();await b.close();await exit;
 }
})().catch(e=>{console.error(e.message.replace(/#[a-fA-F0-9]{32}/g,'#redacted'));process.exitCode=1});
