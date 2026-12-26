// A real Chromium presentation-only regression for the desktop palette
// metadata. Synthetic authenticated WSS status and touches, not real hardware.
const {chromium}=require('playwright');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path');
const html=fs.readFileSync(path.join(__dirname,'../../desktop-v1/Phone/index.html'),'utf8');
const baseline=process.env.BASELINE_PHONE_HTML?fs.readFileSync(process.env.BASELINE_PHONE_HTML,'utf8'):null;
const shots=process.env.PHONE_HUD_SHOTS;
const origin='https://127.0.0.1:38671/';
const sizes=[[844,390],[667,375],[568,320],[640,280],[740,320],[1024,768],[896,414],[812,375]];
const canonical={
 'apex-dark':['#0D0F13','#181B20','#101318','#41464F','#F1F3F5','#ADB3BE','#FF6775','#C92941','#FFFFFF','#FF6775','#C7D1DE'],
 'mono-dark':['#080808','#191919','#101010','#454545','#FFFFFF','#BCBCBC','#F8F8F8','#F8F8F8','#101010','#F6F6F6','#E0E0E0'],
 'classic-dark':['#0C1117','#19232D','#111921','#394B5B','#E9EFF3','#A8B3BF','#D7F874','#D7F874','#101713','#D7F874','#83CCDA'],
 'apex-light':['#E9EBEF','#FFFFFF','#F2F3F6','#B7B9C2','#191B21','#545863','#B80D29','#BB122D','#FFFFFF','#FF6775','#364150'],
 'mono-light':['#EAEAEA','#FFFFFF','#F4F4F4','#ADADAD','#101010','#494949','#101010','#101010','#FFFFFF','#F6F6F6','#323232'],
 'classic-light':['#E9EEF2','#FFFFFF','#E1E8EE','#A9B8C5','#141A21','#455563','#315C00','#315C00','#FFFFFF','#D7F874','#16616B']
};
const pick=['canvas','panel','recess','line','ice','mute','acid','solid','chosen','inlay','ready'];
const keys=Object.keys(canonical);
const controls=['#touch-brake','#touch-brake .touch-pedal-meter','#touch-gas','#touch-gas .touch-pedal-meter',
 '#touch-shift-up','#touch-shift-down','#touch-handbrake','#touch-menu','#touch-center','#touch-style','#touch-haptics'];
const colors=['#touch-cockpit','#touch-badge','#touch-style','#touch-haptics','#touch-brake','#touch-gas','#touch-brake-fill','#touch-gas-fill',
 '#touch-brake-value','#touch-gas-value','#touch-heading-trace','#touch-heading-point','#touch-shift-up','#touch-diag',
 '#cockpit','#arc','#sweep','#gear','#haptic-toggle','#gasBar','#brakeBar','#link','#power'];
async function fixture(browser,source,w,h,opts={}){
 const role=opts.role||'full',steering=role!=='dashboard',dashboard=role!=='steering',touch=role==='full';
 const page=await browser.newPage({locale:'zh-CN',hasTouch:true,isMobile:true,viewport:{width:w,height:h},reducedMotion:opts.reduced?'reduce':'no-preference',
   userAgent:opts.android?'Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/151.0.0.0 Mobile Safari/537.36':
    'Mozilla/5.0 (iPhone; CPU iPhone OS 18_6 like Mac OS X) AppleWebKit/605.1.15 Version/18.6 Mobile/15E148 Safari/604.1'});
 const errors=[];page.on('pageerror',e=>errors.push(e.message));
 if(role==='dashboard')source=source.replace('const needsMotion=true;','const needsMotion=false;');
 await page.route(origin,r=>r.fulfill({contentType:'text/html',body:source}));
 await page.addInitScript(cfg=>{
   window.sent=[];window.closes=[];window.m={echo:9000,angle:25,gas:0,brake:0,hz:60,ping:7,ready:true,live:true,running:true,stage:4,fresh:true,
      race:{state:'live',kmh:126,rpm:5800,limit:7850,gear:4},haptics:{request:0,ready:false,enabled:false}};
   if(cfg.statusTheme!==undefined)m.theme=cfg.statusTheme;
   if(cfg.android)Object.defineProperty(navigator,'vibrate',{value:()=>true,configurable:true});
   window.WebSocket=class{
     constructor(){this.id=(window.socketId??0)+1;window.socketId=this.id;window.sock=this;this.readyState=1;this.bufferedAmount=0;setTimeout(()=>this.onopen?.(),0)}
     send(raw){
       if(!this.auth){this.auth=true;
         const auth={key:'fixture',steering:cfg.steering,dashboard:cfg.dashboard,haptics:cfg.steering,
           ...(cfg.touch?{touch:true,touchPedals:true,touchButtons:true,handheldRange:180}:{})};
         if(cfg.authTheme!==undefined)auth.theme=cfg.authTheme;
         this.onmessage({data:JSON.stringify(auth)});return}
       const p=JSON.parse(raw);sent.push({p,socket:this.id});
       if(p.length===3&&p[1]===1){m.centerId=p[2];m.centerState='accepted'}
       if(p.length===4&&p[1]===3){m.haptics.request=p[2];m.haptics.enabled=p[3]===1}
     }
     close(code){this.readyState=3;closes.push(code)}
   };
   setInterval(()=>{if(window.sock?.auth&&sock.readyState===1){m.echo++;sock.onmessage({data:JSON.stringify(m)})}},25);
   if(cfg.steering)setInterval(()=>{
     if(!window.sock?.auth||sock.readyState!==1)return;
     const e=new Event('devicemotion');Object.defineProperties(e,{rotationRate:{value:{alpha:0,beta:0,gamma:0}},accelerationIncludingGravity:{value:{x:0,y:9.8,z:0}}});window.dispatchEvent(e);
   },28);
 },{touch,steering,dashboard,statusTheme:opts.statusTheme,authTheme:opts.authTheme,android:opts.android===true});
 await page.goto(origin+'#fixture');
 if(source===html)assert.equal(await page.locator('html').getAttribute('data-phone-theme'),'apex-dark','new page defaults to race red');
 await page.locator('#connect').tap();
 if(touch){
   try {await page.waitForFunction(()=>document.querySelector('#touch-cockpit').dataset.ready==='true'&&!document.querySelector('#touch-cockpit').hidden,undefined,{timeout:5000})}
   catch(error){
     console.error('theme fixture readiness',w,h,opts,errors,await page.evaluate(()=>({
       closes,theme:document.documentElement.dataset.phoneTheme,ready:document.querySelector('#touch-cockpit').dataset.ready,
       guide:document.querySelector('#guide').textContent,layout:touchLayout,geometry:touchReadLayout(),
       status:document.querySelector('#touch-status').textContent,active,touch,touchReady,live:m.live
     })));
     throw error;
   }
 } else await page.waitForSelector('#cockpit:not([hidden])');
 async function status(patch){
   await page.evaluate(p=>{Object.assign(m,p);m.echo++;sock.onmessage({data:JSON.stringify(m)})},patch);
 }
 async function theme(t,expected=t){
   await status({theme:t});
   await page.waitForFunction(e=>document.documentElement.dataset.phoneTheme===e,expected);
 }
 async function geometry(){
   return page.evaluate(selectors=>selectors.map(sel=>{
     const r=document.querySelector(sel).getBoundingClientRect();
     return [sel,...[r.x,r.y,r.width,r.height].map(v=>Math.round(v*64)/64)];
   }),controls);
 }
 async function scheme(t){
   const observed=await page.evaluate(n=>{
     const css=getComputedStyle(document.documentElement);
     return {tokens:n.map(k=>css.getPropertyValue('--'+k).trim().toUpperCase()),colorScheme:css.colorScheme};
   },pick);
   assert.deepEqual(observed.tokens,canonical[t],t+' uses the actual desktop PitPalette values');
   assert.equal(observed.colorScheme,t.endsWith('light')?'light':'dark');
   // Detect a fluorescent/chartreuse green from computed color/stroke/fill/
   // shadows/gradients on either cockpit (including hidden/legacy elements).
   // Original fluorescence is available ONLY if the desktop chose classic.
   if(!t.startsWith('classic')){
     const observedColors=await page.evaluate(ids=>ids.flatMap(sel=>{
       const el=document.querySelector(sel);if(!el)return [];
       const c=getComputedStyle(el);
       return ['color','backgroundColor','backgroundImage','borderColor','boxShadow','stroke','fill','filter'].map(k=>[sel,k,c[k]]);
     }),colors);
     const nonNeutralGreen=[];
     for(const [sel,prop,value] of observedColors)
       for(const m of String(value).matchAll(/rgba?\(\s*(\d+)\s*[, ]\s*(\d+)\s*[, ]\s*(\d+)/g)){
         const [,r,g,b]=m.map(Number);if(g>r+40&&g>b+28)nonNeutralGreen.push([sel,prop,value]);
       }
     assert.deepEqual(nonNeutralGreen,[],t+' no fluorescent green');
   }
 }
 async function pointer(id,selector,type='pointerdown',y=.5){
   const rect=await page.locator(selector).evaluate(el=>{
     const r=(el.querySelector('.touch-pedal-meter')||el).getBoundingClientRect();
     return {x:(r.left+r.right)/2,y:r.top+r.height*.5};
   });
   await page.evaluate(({id,selector,type,rect})=>{
     const target=type==='pointerdown'?document.querySelector(selector):window;
     target.dispatchEvent(new PointerEvent(type,{pointerId:id,pointerType:'touch',clientX:rect.x,clientY:rect.y,bubbles:true,cancelable:true,button:0}));
   },{id,selector,type,rect});
 }
 async function values(g,b,k){
   await page.waitForFunction(v=>sent.filter(x=>x.p.length===6&&x.p[1]===2).at(-1)?.p.slice(3).join(',')===v.join(','),[g,b,k]);
 }
 async function shot(name){if(shots)await page.screenshot({path:path.join(shots,name)})}
 return {page,errors,status,theme,scheme,geometry,pointer,values,shot};
}

async function actualDynamics(browser){
 const f=await fixture(browser,html,844,390,{android:true}),p=f.page;
 const cdp=await p.context().newCDPSession(p),frames=[];
 const capture=process.env.PHONE_HUD_VIDEO_FRAMES;
 if(capture){
   await cdp.send('Page.enable');
   cdp.on('Page.screencastFrame',e=>{
     cdp.send('Page.screencastFrameAck',{sessionId:e.sessionId}).catch(()=>{});
     frames.push({data:e.data,ts:e.metadata.timestamp});
   });
   await cdp.send('Page.startScreencast',{format:'jpeg',quality:76,maxWidth:844,maxHeight:390,everyNthFrame:5});
 }
 let recorded=false;
 try{
   // Absolute known angle from the genuine status handler, including negative,
   // center, saturation and invalidation. The SVG edge is not an eased guess.
   const checkAngle=async angle=>{
     await f.status({angle});
     const expected=Math.max(-1,Math.min(1,angle/90));
     const actual=await p.evaluate(()=>({
       trace:document.querySelector('#touch-heading-trace').getAttribute('stroke-dasharray'),
       point:document.querySelector('#touch-heading-point').getAttribute('transform'),
       known:document.querySelector('#touch-heading-hud').dataset.known,
       label:document.querySelector('#touch-angle').textContent,closes,guide:document.querySelector('#guide').textContent,active,ready:touchReady,motionAge:performance.now()-lastMotion,statusAge:performance.now()-lastStatus
     }));
     assert.equal(actual.known,'true',JSON.stringify(actual));assert.equal(actual.label,angle.toFixed(1)+'°');
     assert.ok(Math.abs(parseFloat(actual.trace)-Math.abs(expected)*100)<.000001);
     assert.equal(actual.point,'rotate('+(expected*65)+' 140 130)');
   };
   for(const value of [-90,-45,0,45,90])await checkAngle(value);
   await checkAngle(0);
   assert.equal(await p.locator('#touch-style').textContent(),'滑动','default slider');
   const gas=await p.locator('#touch-gas .touch-pedal-meter').boundingBox();
   const brake=await p.locator('#touch-brake .touch-pedal-meter').boundingBox();
   const xy=(rect,portion,id)=>({x:Math.round(rect.x+rect.width/2),y:Math.round(rect.y+rect.height*(1-portion)),id});
   const physical=(rect,point)=>Math.max(0,Math.min(255,Math.round(255*(rect.y+rect.height-point.y)/rect.height)));
   let g=xy(gas,.23,1),b=xy(brake,.69,2);
   if(capture)await p.waitForTimeout(450);
   await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[g]});
   await f.values(physical(gas,g),0,0);
   const anim=await p.evaluate(()=>{
      const box=document.querySelector('#touch-gas');
      // Sample real CSS animation at midpoint/end on its own browser timeline.
      // Only a decorative glow is animated; numeric value and actual field do
      // not lag or interpolate the current pointer.
      const a=document.getAnimations().find(x=>x.animationName==='hud-touch-energy');
      if(!a)return null;
      a.pause();a.currentTime=70;
      const middle=Number(getComputedStyle(box,'::before').opacity);
      a.currentTime=140;
      const end=Number(getComputedStyle(box,'::before').opacity);
      a.play();return {middle,end};
   });
   // Non-recorded execution checks the actual compositor animation. The
   // midpoint uses getComputedStyle; no screenshot-driven timing.
   assert.ok(anim&&anim.middle>.12&&anim.middle<1&&anim.end===1,'real glow midpoint and end '+JSON.stringify(anim));
   for(let i=1;i<=10;i++){
     g=xy(gas,.23+i*.065,1);
     await cdp.send('Input.dispatchTouchEvent',{type:'touchMove',touchPoints:[g]});
     await checkAngle(i*5.5);
     if(capture)await p.waitForTimeout(85);
   }
   await f.values(physical(gas,g),0,0);
   const visual=await p.evaluate(()=>({
     fill:document.querySelector('#touch-gas-fill').style.transform,
     label:document.querySelector('#touch-gas-value').textContent
   }));
   assert.ok(Math.abs(parseFloat(visual.fill.slice(7))-physical(gas,g)/255)<.000001);
   assert.equal(visual.label,String(Math.round(physical(gas,g)*100/255)));
   const key=await p.locator('#touch-shift-up').boundingBox();
   const k={x:Math.round(key.x+key.width/2),y:Math.round(key.y+key.height/2),id:3};
   await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[g,b,k]});
   await f.values(physical(gas,g),physical(brake,b),2);
   assert.equal(await p.locator('#touch-live-gear').textContent(),'4','button does not fabricate the game gear');
   await f.status({race:{state:'live',kmh:149,rpm:6280,limit:7850,gear:5}});
   assert.equal(await p.locator('#touch-live-gear').textContent(),'5');
   assert.equal(await p.locator('#touch-live-speed').textContent(),'149');
   if(capture)await p.waitForTimeout(350);
   await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
   await f.values(0,0,0);
   assert.equal(await p.locator('#touch-gas-fill').evaluate(e=>e.style.transform),'scaleY(0)','no release easing');
   for(let i=1;i<=10;i++){
     await checkAngle(55-i*8);
     if(capture)await p.waitForTimeout(70);
   }
   await f.status({race:{state:'stale'}});
   assert.equal(await p.locator('#touch-race').evaluate(e=>e.hidden),true,'stale game state hides speed/gear immediately');
   assert.equal(await p.locator('#touch-live-speed').textContent(),'—');
   if(capture)await p.waitForTimeout(400);
   // Sync uses the actual safety handler: no previous arc, speed, pedal or
   // active highlight remains. Nothing visual can reanimate a stale input.
   await f.status({sync:true});
   await f.values(0,0,0);
   assert.equal(await p.locator('#touch-heading-hud').getAttribute('data-known'),'false');
   assert.equal(await p.locator('#touch-cockpit').getAttribute('data-live'),'false');
   assert.equal(await p.locator('#touch-diag').textContent(),'— Hz · — ms','paused transport must not show old healthy telemetry');
   if(capture)await p.waitForTimeout(550);
   assert.deepEqual(await p.evaluate(()=>closes),[],'rendering playback did not cause a transport close');
   recorded=true;
 }finally{
   if(capture){
     await cdp.send('Page.stopScreencast');
     if(recorded){
       // Static sync-pause hold is captured after the live test ended, while
       // all controls are confirmed neutral. It avoids a missing last frame
       // when the compositor stops drawing on the final static panel.
       const final=await cdp.send('Page.captureScreenshot',{format:'jpeg',quality:85});
       frames.push({data:final.data,ts:frames.at(-1).ts+.55});
       fs.mkdirSync(capture,{recursive:true});
       for(let i=0;i<frames.length;i++)fs.writeFileSync(path.join(capture,String(i).padStart(4,'0')+'.jpg'),Buffer.from(frames[i].data,'base64'));
       fs.writeFileSync(path.join(capture,'timestamps.json'),JSON.stringify(frames.map(f=>f.ts)));
     }
   }
   assert.deepEqual(f.errors,[]);await p.close();
 }
 // Reduced motion and explicit local off prevent decorative animation while
 // preserving direct button/axis and actual telemetry.
 for(const reduced of [true,false]){
   const r=await fixture(browser,html,844,390,{reduced});
   await r.page.locator('#touch-style').tap();await r.page.waitForFunction(()=>touchReady);
   if(!reduced)await r.page.evaluate(()=>{document.querySelector('#hud-motion').checked=false;document.querySelector('#hud-motion').dispatchEvent(new Event('change'))});
   await r.pointer(7,'#touch-gas');await r.values(255,0,0);
   assert.equal(await r.page.locator('#touch-gas-value').textContent(),'100');
   assert.ok(await r.page.evaluate(()=>!document.getAnimations().some(x=>x.animationName?.startsWith('hud-'))));
   await r.pointer(7,'#touch-gas','pointerup');await r.values(0,0,0);
   assert.deepEqual(r.errors,[]);await r.page.close();
 }
 console.log('PASS: exact heading SVG endpoint, real CSS animation midpoint/end, trusted CDP analog/multi-touch, exact numeric/pedal output, no fake gear, stale telemetry and sync blank immediately, no animation-caused disconnect, reduced motion and off');
}
(async()=>{
 const launch=()=>chromium.launch({executablePath:process.env.CHROMIUM_PATH||undefined,headless:true,args:['--no-sandbox']});
 let browser=await launch();
 try{
   if(shots)fs.mkdirSync(shots,{recursive:true});
   if(!process.env.HUD_DYNAMICS_ONLY){
   // One authenticated page per physical viewport; all six live color
   // switches preserve exactly the same pointer/analog target rectangles.
   for(const [w,h] of sizes){
     // Measure and close the baseline first. Opening a second page while
     // a live driver is connected could legitimately deliver a blur fault.
     let priorBoxes=null;
     if(baseline){
       const prior=await fixture(browser,baseline,w,h);
       priorBoxes=await prior.geometry();
       assert.deepEqual(prior.errors,[]);await prior.page.close();
     }
     const f=await fixture(browser,html,w,h);
     await f.page.locator('#touch-style').tap();await f.page.waitForFunction(()=>touchReady);
     const boxes=await f.geometry();
     if(priorBoxes)for(let i=0;i<6;i++)assert.deepEqual(boxes[i],priorBoxes[i],w+'x'+h+' original pedal/meter/shift geometry');
     await f.pointer(11,'#touch-gas');await f.pointer(12,'#touch-brake');await f.pointer(13,'#touch-shift-up');
     await f.values(255,255,2);
     const initial=await f.page.evaluate(()=>({socket:socketId,seq:sent.filter(x=>x.p.length===6).at(-1).p[2]}));
     for(const t of keys){
       await f.theme(t);await f.scheme(t);await f.values(255,255,2);
       assert.deepEqual(await f.geometry(),boxes,t+' '+w+'x'+h+' exact unchanged targets');
       const scene=await f.page.evaluate(()=>{
         const rect=id=>document.getElementById(id).getBoundingClientRect(),race=document.getElementById('touch-race');
         if(race.hidden||getComputedStyle(race).display==='none')return true;
         const r=rect('touch-race'),aim=rect('touch-aim'),keys=rect('touch-keys');
         return r.left>=aim.left-1&&r.right<=aim.right+1&&r.top>=aim.top-1&&r.bottom<=keys.top+1;
       });
       assert.ok(scene,'visible speed/gear stay inside the center HUD at '+w+'x'+h);
       const held=await f.page.evaluate(({socket,seq})=>({
         ok:socketId===socket&&closes.length===0&&touchContacts.size===3&&touchReady===true&&
           sent.filter(x=>x.p.length===6).at(-1).p[2]>=seq,
         closes,contacts:touchContacts.size,ready:touchReady,active,queueSince:touchQueueSince,
         layout:touchLayout,current:touchReadLayout(),statusAge:performance.now()-lastStatus,
         motionAge:performance.now()-lastMotion,latest:sent.filter(x=>x.p.length===6).at(-1)?.p
       }),initial);
       assert.ok(held.ok,'theme must not interrupt or release the three existing contacts at '+w+'x'+h+' '+t+' '+JSON.stringify(held));
       for(const [sel,x,y,bw,bh] of boxes){
         assert.ok(bw>=44&&bh>=44,sel+' target at '+w+'x'+h);
         assert.ok(x>=0&&y>=0&&x+bw<=w+.5&&y+bh<=h+.5,sel+' clipped at '+w+'x'+h);
       }
       if(shots&&w===844)await f.shot('touch-'+t+'.png');
       if(shots&&w===640)await f.shot('touch-small-'+t+'.png');
     }
     await f.theme('evil-css-value','classic-light');await f.values(255,255,2);
     await f.status({theme:null});
     assert.equal(await f.page.locator('html').getAttribute('data-phone-theme'),'classic-light');
     await f.pointer(11,'#touch-gas','pointerup');await f.pointer(12,'#touch-brake','pointerup');await f.pointer(13,'#touch-shift-up','pointerup');
     await f.values(0,0,0);
     assert.ok(await f.page.evaluate(()=>closes.length===0&&sent.every(x=>!(x.p.length===4&&x.p[1]===3))),'theme changes send no haptic action or extra protocol');
     assert.deepEqual(f.errors,[]);await f.page.close();
   }
   // Auth applies valid metadata on the first response, not local preference.
   const auth=await fixture(browser,html,844,390,{authTheme:'mono-light'});
   assert.equal(await auth.page.locator('html').getAttribute('data-phone-theme'),'mono-light');
   await auth.theme('apex-light');await auth.status({theme:'classic-dark',sync:true});
   assert.equal(await auth.page.locator('html').getAttribute('data-phone-theme'),'classic-dark','sync early-return still applies theme');
   await auth.values(0,0,0);assert.deepEqual(auth.errors,[]);await auth.page.close();
   // Dashboard-only, legacy mixed/steering-only all see the same metadata
   // before their existing status-role early returns.
   for(const role of ['legacy','dashboard','steering']){
     const f=await fixture(browser,html,844,390,{role,authTheme:'invalid'});
     assert.equal(await f.page.locator('html').getAttribute('data-phone-theme'),'apex-dark');
     for(const t of keys){
       await f.theme(t);await f.scheme(t);
       if(role!=='steering'){
         assert.equal(await f.page.locator('#speed').textContent(),'126');
         assert.equal(await f.page.locator('#gear').textContent(),'4');
         if(shots&&role==='legacy')await f.shot('dashboard-'+t+'.png');
       }
     }
     assert.ok(await f.page.evaluate(()=>closes.length===0));
     assert.deepEqual(f.errors,[]);await f.page.close();
   }
   console.log('PASS: all 6 exact desktop palettes × 8 viewports, unchanged three-contact driving state and hit geometry, no fluorescent green outside classic, auth/sync/legacy/dashboard/steering paths, invalid theme rejected'+(baseline?', exact prior HTML geometry':''));
   // Layout matrix creates many independent renderers. Fully retire that
   // browser before the time-sensitive dynamic control test. It still runs
   // every original real gesture and every production safety deadline.
   await browser.close();
   browser=await launch();
   }
   await actualDynamics(browser);
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
