// Embedded shipped page, actual TLS/WSS, source DriveSession and a loopback
// FH4-format UDP feed. Browser motor and physical motion alone are simulated.
const {chromium}=require('playwright');
const {spawn}=require('node:child_process');
const {createInterface}=require('node:readline');
const {once}=require('node:events');
const assert=require('node:assert/strict');
const path=require('node:path');
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH||undefined,headless:true,args:['--no-sandbox']});
 const app=spawn('dotnet',[process.env.PHONE_TEST_BIN||path.join(__dirname,'bin/Release/net10.0/PhoneTests.dll'),'--browser-fixture-haptics'],{stdio:['pipe','pipe','inherit']});
 const lines=createInterface({input:app.stdout});const exited=once(app,'exit');let page;
 try{
   const [link]=await Promise.race([once(lines,'line'),exited.then(()=>{throw Error('haptic fixture exited')})]);
   assert(/^https:\/\/127\.0\.0\.1:38671\/#/.test(link));
   page=await browser.newPage({hasTouch:true,isMobile:true,viewport:{width:844,height:390},ignoreHTTPSErrors:true,
     userAgent:'Mozilla/5.0 (Linux; Android 14; Pixel 7) AppleWebKit/537.36 Chrome/151.0.0.0 Mobile Safari/537.36'});
   const errors=[];page.on('pageerror',e=>errors.push(e.message));
   await page.addInitScript(()=>{
     window.vibrations=[];window.requests=[];window.closes=0;window.blockOptionalQueue=false;window.lastHapticStatus=null;
     const Native=window.WebSocket;
     window.WebSocket=class extends Native{
       constructor(url){super(url);this.addEventListener('close',()=>closes++);this.addEventListener('message',e=>{try{const m=JSON.parse(e.data);if(m.haptics)lastHapticStatus=m.haptics}catch{}});}
       get bufferedAmount(){return blockOptionalQueue?Math.max(300,super.bufferedAmount):super.bufferedAmount}
       send(raw){try{const x=JSON.parse(raw);if(Array.isArray(x)&&x.length===4&&x[1]===3)requests.push(x)}catch{}return super.send(raw);}
     };
     Object.defineProperty(navigator,'vibrate',{value:n=>{vibrations.push(n);return true},configurable:true});
     Object.defineProperty(window,'DeviceMotionEvent',{value:{requestPermission:async()=>'granted'}});
     setInterval(()=>{
       const e=new Event('devicemotion');Object.assign(e,{rotationRate:{alpha:0,beta:0,gamma:0},accelerationIncludingGravity:{x:9.81,y:0,z:0}});window.dispatchEvent(e);
     },16);
   });
   const button=page.locator('#touch-haptics'),text=str=>page.waitForFunction(v=>document.querySelector('#touch-haptics').textContent===v,str,{timeout:5000});
   const pulse=()=>page.evaluate(()=>vibrations.filter(n=>n>0));
   const command=s=>app.stdin.write(s+'\n');
   async function center(){
     await page.waitForFunction(()=>!document.querySelector('#touch-center').disabled);
     await page.locator('#touch-center').tap();
     await page.waitForFunction(()=>document.querySelector('#touch-cockpit').dataset.live==='true');
   }
   await page.goto(link);await page.locator('#connect').tap();await center();
   await text('震动关');
   await button.tap();await text('等待FH4');
   assert.deepEqual(await pulse(),[]);
   command('data-on');await text('震动开');
   assert.deepEqual(await pulse(),[],'real UDP initial data only primes');
   command('gear 4');
   await page.waitForFunction(()=>vibrations.filter(n=>n>0).length===1);
   assert.deepEqual(await pulse(),[24]);
   command('game-pause');await text('震动暂停');
   assert.equal(await button.getAttribute('aria-pressed'),'true','driver pause preserves intention');
   assert.equal(await page.evaluate(()=>vibrations.at(-1)),0);
   command('gear 5');
   await page.waitForTimeout(450);command('game-play');await text('震动开');
   assert.deepEqual(await pulse(),[24],'gear changed while paused never replayed');
   command('gear 6');await page.waitForFunction(()=>vibrations.filter(n=>n>0).length===2);
   assert.deepEqual(await pulse(),[24,24]);
   command('data-off');await page.waitForFunction(()=>document.querySelector('#touch-haptics').textContent!=='震动开');
   assert.equal(await button.getAttribute('aria-pressed'),'true');
   command('gear 7');await page.waitForTimeout(400);command('data-on');await text('震动开');
   assert.deepEqual(await pulse(),[24,24],'telemetry recovery re-primes the current gear');
   await page.evaluate(()=>window.dispatchEvent(new Event('blur')));
   await page.waitForFunction(()=>!active);
   await page.locator('#connect').tap();await page.waitForFunction(()=>active);
   assert.equal(await button.getAttribute('aria-pressed'),'true');
   assert.notEqual(await button.textContent(),'震动开');
   await center();await text('震动开');
   assert.deepEqual(await pulse(),[24,24],'reconnect/recenter re-primes too');
   // Model congestion precisely at the real trusted OFF handler. Extending
   // artificial backlog over Playwright's scheduling stopped the *real*
   // touch lease, correctly; this event-local injection isolates OFF retry.
   await page.evaluate(()=>{
     const target=document.querySelector('#touch-haptics');
     target.addEventListener('click',()=>{blockOptionalQueue=true},{capture:true,once:true});
     target.addEventListener('click',()=>{
       window.blockedOffProof={pending:hapticDisablePending,last:requests.at(-1)?.[3]};
       blockOptionalQueue=false;
     },{once:true});
   });
   await button.tap();await text('震动关');
   assert.deepEqual(await page.evaluate(()=>blockedOffProof),{pending:true,last:1});
   await page.waitForFunction(()=>requests.at(-1)?.[3]===0&&lastHapticStatus?.request===requests.at(-1)?.[2]&&lastHapticStatus?.enabled===false);
   assert.equal(await page.evaluate(()=>hapticDisablePending),false);
   command('gear 8');await page.waitForTimeout(400);
   assert.deepEqual(await pulse(),[24,24],'explicit off controls the motor even with ongoing game');
   assert.deepEqual(errors,[]);
   console.log('PASS: embedded Android-proxy Chromium + real TLS/WSS + actual 324-byte UDP parser; opt-in, no data wait, fresh shift, game pause/reprime, telemetry pause/reprime, same-key reconnect + actual center, queued explicit off acknowledged by real server. Physical motor/IMU simulated.');
 }finally{if(page)await page.close();app.stdin.end('quit\n');lines.close();await exited;await browser.close()}
})().catch(e=>{console.error(e.message.replace(/#[a-fA-F0-9]{32}/g,'#redacted'));process.exitCode=1});
