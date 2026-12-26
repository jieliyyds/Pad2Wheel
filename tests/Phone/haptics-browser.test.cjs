// Real shipped page in actual Chromium; deliberately mocked motor and WSS,
// not physical Android vibration. Trusted browser tap is required.
const {chromium}=require('playwright');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const html=fs.readFileSync(__dirname+'/../../desktop-v1/Phone/index.html','utf8');
const origin='https://127.0.0.1:38671/';
const android='Mozilla/5.0 (Linux; Android 14; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/151.0.0.0 Mobile Safari/537.36';
const iphone='Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1';
async function fixture(browser,opts={}){
  const page=await browser.newPage({locale:'zh-CN',hasTouch:true,isMobile:true,viewport:opts.viewport||{width:844,height:390},userAgent:opts.ios?iphone:android});
  const errors=[];page.on('pageerror',e=>errors.push(e.message));
  await page.route(origin,r=>r.fulfill({contentType:'text/html',body:html}));
  await page.addInitScript(cfg=>{
    window.vibrations=[];window.requests=[];window.sent=[];window.closes=[];window.pauseStatus=false;window.pauseMotion=false;window.authKey='fixture';window.authSteering=cfg.steering;window.authDashboard=cfg.dashboard;window.authTouch=cfg.touch;
    window.m={echo:1,angle:0,gas:0,brake:0,hz:62,ping:9,ready:true,live:true,running:true,stage:4,fresh:true,
      haptics:{request:0,enabled:false,ready:false,eligible:true,revoked:false,resumable:false,source:'waiting',seq:null,kind:null,ageMs:null}};
    Object.defineProperty(navigator,'vibrate',{value:cfg.noApi?undefined:(ms=>{vibrations.push({ms,at:performance.now()});return !window.refuseVibration}),configurable:true});
    window.WebSocket=class{
      constructor(){window.sock=this;this.readyState=1;this.bufferedAmount=0;setTimeout(()=>this.onopen?.(),0)}
      send(raw){
        if(!this.auth){
          this.auth=true;
          m.haptics={request:0,enabled:false,ready:false,eligible:!!m.live,revoked:false,resumable:false,source:'waiting',seq:null,kind:null,ageMs:null};
          this.onmessage({data:JSON.stringify({key:authKey,steering:authSteering,dashboard:authDashboard,
            touch:authTouch,touchPedals:authTouch,touchButtons:authTouch,handheldRange:authTouch?180:0,haptics:authSteering})});
          return;
        }
        const p=JSON.parse(raw);sent.push(p);
        if(p.length===4&&p[1]===3){
          requests.push(p);
          m.haptics={request:p[2],enabled:p[3]===1,ready:false,eligible:!!m.live,revoked:false,resumable:false,source:'waiting',seq:null,kind:null,ageMs:null};
        }
      }
      close(code){this.readyState=3;closes.push(code)}
    };
    setInterval(()=>{
      if(window.sock?.auth&&sock.readyState===1&&!pauseStatus){
        m.echo=Math.floor(performance.now()+100000);
        sock.onmessage({data:JSON.stringify(m)});
      }
    },40);
    // Layout-only fixtures cover authenticated geometry before the first IMU
    // frame, without coupling a screenshot/DOM check to real timer scheduling.
    // Every preceding dynamic test retains the production motion/sync watchdogs.
    setInterval(()=>{
      if(cfg.layoutOnly||window.pauseMotion||!window.sock?.auth||sock.readyState!==1||!cfg.steering)return;
      const e=new Event('devicemotion');
      Object.defineProperties(e,{rotationRate:{value:{alpha:0,beta:0,gamma:0}},accelerationIncludingGravity:{value:{x:0,y:9.8,z:0}}});
      window.dispatchEvent(e);
    },30);
    if(typeof DeviceMotionEvent!=='undefined'&&typeof DeviceMotionEvent.requestPermission==='function'){
      try{DeviceMotionEvent.requestPermission=async()=> 'granted'}catch{}
    }
  },{noApi:opts.noApi||false,steering:opts.steering!==false,touch:opts.touch!==false,dashboard:opts.dashboard||false,layoutOnly:opts.layoutOnly===true});
  await page.goto(origin+'#fixture');
  await page.locator('#connect').tap();
  const selector=opts.touch!==false?'#touch-haptics':'#haptic-toggle';
  await page.waitForFunction(()=>window.sock?.auth&&window.m.echo>1);
  const button=page.locator(selector);
  if(opts.steering!==false)try{await button.waitFor({state:'visible',timeout:5000})}catch(e){
    console.error('fixture initial state',opts,errors,await page.evaluate(()=>({active,closes,guide:document.querySelector('#guide').textContent,motionAge:performance.now()-lastMotion,statusAge:performance.now()-lastStatus})));throw e
  }
  async function patch(values){await page.evaluate(v=>Object.assign(m.haptics,v),values);await page.waitForTimeout(60)}
  const pulses=()=>page.evaluate(()=>vibrations.filter(x=>x.ms>0).map(x=>x.ms));
  const all=()=>page.evaluate(()=>vibrations);
  const req=()=>page.evaluate(()=>requests);
  return {page,button,patch,pulses,all,req,errors};
}
(async()=>{
  const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH||undefined,headless:true,args:['--no-sandbox']});
  try{
    const f=await fixture(browser),p=f.page,b=f.button;
    assert.equal(await b.isVisible(),true);
    assert.equal(await b.getAttribute('aria-pressed'),'false');
    await f.patch({request:0,enabled:true,ready:true,seq:900,kind:'shift',ageMs:0});
    assert.deepEqual(await f.pulses(),[],'default off cannot vibrate even on fake event');
    await b.evaluate(el=>el.dispatchEvent(new MouseEvent('click',{bubbles:true})));
    assert.deepEqual(await f.req(),[],'untrusted click cannot enable');
    await b.tap();
    await p.waitForFunction(()=>requests.length===1);
    assert.deepEqual((await f.req())[0].slice(1),[3,1,1]);
    assert.equal(await b.getAttribute('aria-pressed'),'true');
    await f.patch({ready:false,seq:1,kind:'slip',ageMs:0});
    assert.deepEqual(await f.pulses(),[],'no valid game data no vibration');
    await f.patch({ready:true,seq:2,kind:'shift',ageMs:5});
    assert.deepEqual(await f.pulses(),[50],'one distinct shift');
    await p.waitForTimeout(70);assert.deepEqual(await f.pulses(),[50],'same event cannot repeat');
    await f.patch({seq:3,kind:'slip',ageMs:0});
    assert.deepEqual(await f.pulses(),[50],'frequency limit consumes event');
    await p.waitForTimeout(370);assert.deepEqual(await f.pulses(),[50],'no queue after cooldown');
    // Still 70ms budget left: these negative tests exercise age checks,
    // rather than accidentally passing because the budget is already full.
    await p.evaluate(()=>m.ping=130);
    await f.patch({seq:4,kind:'shift',ageMs:35});
    await p.waitForTimeout(390);
    assert.deepEqual(await f.pulses(),[50],'old telemetry/roundtrip dropped and not replayed');
    await p.evaluate(()=>{m.ping=9;pauseStatus=true});
    await p.waitForTimeout(170);
    await p.evaluate(()=>{m.echo+=1;Object.assign(m.haptics,{seq:11,kind:'slip',ageMs:0});sock.onmessage({data:JSON.stringify(m)});pauseStatus=false});
    assert.deepEqual(await f.pulses(),[50],'queued old status excess arrival age independently rejected');
    await f.patch({seq:12,kind:'slip',ageMs:2});
    assert.deepEqual(await f.pulses(),[50,70],'a shift plus slip make the existing 120 ms budget');
    await p.waitForTimeout(360);
    await f.patch({seq:13,kind:'shift',ageMs:2});
    await p.waitForTimeout(360);
    assert.deepEqual(await f.pulses(),[50,70],'4 second budget rejects further pulses');
    await f.patch({seq:14,kind:'slip',ageMs:2});
    assert.deepEqual(await f.pulses(),[50,70],'4 second vibration budget rejects excess');
    assert.deepEqual(await p.evaluate(()=>hapticDiag.slice(0,5)),[8,6,2,2,0]);
    await b.tap();
    assert.equal((await f.all()).at(-1).ms,0,'manual switch immediately cancels vibrator');
    assert.equal(await b.getAttribute('aria-pressed'),'false');
    assert.deepEqual((await f.req()).at(-1).slice(1),[3,2,0]);
    // Prior-generation fake event cannot revive, regardless of fresh age.
    await f.patch({request:1,enabled:true,ready:true,seq:8,kind:'shift',ageMs:0});
    assert.equal(await f.pulses().then(x=>x.length),2);
    await b.tap();
    await p.waitForFunction(()=>requests.at(-1)?.[3]===1);
    let prior=(await f.req()).at(-1)[2];
    await f.patch({request:prior,enabled:true,ready:true,seq:null,kind:null,ageMs:null,source:'live'});
    await p.evaluate(()=>{m.live=false;m.haptics.eligible=false});
    await f.patch({ready:false,revoked:true,resumable:true,source:'paused'});
    assert.equal(await b.getAttribute('aria-pressed'),'true','temporary pause preserves explicit opt-in');
    assert.match(await b.textContent(),/暂停/);
    assert.equal((await f.all()).at(-1).ms,0,'pause cancels immediately');
    const pausedCount=(await f.req()).length;
    await p.waitForTimeout(400);
    assert.equal((await f.req()).length,pausedCount,'no new claim while game or input invalid');
    await p.evaluate(()=>{m.live=true;m.haptics.eligible=true});
    await p.waitForFunction(n=>requests.length>n&&requests.at(-1)?.[3]===1,pausedCount);
    let renewed=(await f.req()).at(-1)[2];
    assert.ok(renewed>prior);
    await f.patch({request:prior,enabled:true,ready:true,revoked:false,seq:999,kind:'shift',ageMs:0});
    assert.equal(await f.pulses().then(x=>x.length),2,'retired request cannot replay');
    await f.patch({request:renewed,enabled:true,ready:true,seq:null,kind:null,ageMs:null,source:'live'});
    assert.equal(await b.textContent(),'震动开');
    await p.evaluate(()=>window.dispatchEvent(new Event('blur')));
    await p.waitForFunction(()=>closes.length>0);
    assert.equal((await f.all()).at(-1).ms,0,'loss of focus synchronously cancels');
    await p.evaluate(()=>{m.live=false;m.ready=false;m.fresh=false;m.stage=3});
    await p.locator('#connect').tap();
    await p.waitForFunction(()=>window.sock?.auth&&active);
    assert.equal(await b.getAttribute('aria-pressed'),'true','same authenticated role and key retains page-only intention');
    const reconnectCount=(await f.req()).length;
    await p.waitForTimeout(410);
    assert.equal((await f.req()).length,reconnectCount,'reconnect before recenter cannot request');
    await p.evaluate(()=>{m.live=true;m.ready=true;m.fresh=true;m.stage=4;m.haptics.eligible=true});
    await p.waitForFunction(n=>requests.length>n&&requests.at(-1)?.[3]===1,reconnectCount);
    assert.equal((await f.req()).at(-1)[2],1,'new authenticated socket restarts request sequence');
    await f.patch({source:'busy'});
    assert.equal(await b.textContent(),'端口异常');
    await f.patch({source:'waiting'});
    assert.equal(await b.textContent(),'等待FH4');
    await f.patch({ready:true,seq:null,source:'live'});
    assert.equal(await b.textContent(),'震动开');
    await f.patch({revoked:true,resumable:false,ready:false});
    assert.equal(await b.getAttribute('aria-pressed'),'false','ownership loss clears previous permission');
    const hardCount=(await f.req()).length;
    await f.patch({revoked:false,resumable:false,enabled:true,eligible:true,ready:true,seq:9000,kind:'shift',ageMs:0});
    await p.waitForTimeout(400);
    assert.equal((await f.req()).length,hardCount,'ownership change does not auto-request');
    await b.tap();await p.waitForFunction(n=>requests.length>n&&requests.at(-1)?.[3]===1,hardCount);
    await p.evaluate(()=>window.dispatchEvent(new Event('blur')));
    await p.waitForFunction(()=>closes.length>1);
    await p.evaluate(()=>authKey='different-computer-key');
    await p.locator('#connect').tap();await p.waitForFunction(()=>window.sock?.auth&&active);
    assert.equal(await b.getAttribute('aria-pressed'),'false','different key forgets intention');
    await b.tap();await p.waitForFunction(()=>hapticOn);
    await p.evaluate(()=>window.dispatchEvent(new Event('blur')));
    await p.waitForFunction(()=>closes.length>2);
    await p.evaluate(()=>{authTouch=false;authDashboard=true});
    await p.locator('#connect').tap();await p.waitForFunction(()=>window.sock?.auth&&active);
    assert.equal(await p.locator('#haptic-toggle').getAttribute('aria-pressed'),'false','different authorized role forgets intention');
    assert.ok(await p.evaluate(()=>sent.some(x=>x.length===6&&x[1]===2)),'existing touch snapshots still sent');
    assert.deepEqual(f.errors,[]);await p.close();

    // Steering-only orientation and sync suspend the motor. Explicit off
    // while paused also prevents any queued/repeated re-enable.
    const g=await fixture(browser,{touch:false});
    await g.button.tap();
    await g.patch({ready:true,seq:1,kind:'shift',ageMs:5});
    assert.deepEqual(await g.pulses(),[50]);
    await g.page.evaluate(()=>window.dispatchEvent(new Event('orientationchange')));
    assert.equal((await g.all()).at(-1).ms,0,'orientation cancels motor');
    assert.equal(await g.button.getAttribute('aria-pressed'),'true');
    await g.button.tap();
    assert.equal(await g.button.getAttribute('aria-pressed'),'false','explicit off remains off');
    const gCount=(await g.req()).length;
    await g.page.waitForTimeout(430);
    assert.equal((await g.req()).length,gCount);
    await g.page.close();

    const loss=await fixture(browser,{touch:false});
    await loss.button.tap();
    await loss.patch({ready:true,seq:1,kind:'shift',ageMs:0});
    assert.deepEqual(await loss.pulses(),[50]);
    await loss.page.evaluate(()=>pauseStatus=true);
    await loss.page.waitForFunction(()=>document.querySelector('#haptic-toggle').textContent==='震动暂停',{timeout:1500});
    assert.equal((await loss.all()).at(-1).ms,0,'existing 250ms sync watchdog cancels haptic');
    // Emulate the actual host sync probe and stale unqualified old status.
    await loss.page.evaluate(()=>{pauseStatus=false;Object.assign(m.haptics,{eligible:false,ready:true,seq:2,kind:'shift',ageMs:0});m.live=false;m.sync=true});
    await loss.page.waitForTimeout(70);
    await loss.page.evaluate(()=>delete m.sync);
    await loss.page.waitForTimeout(400);
    assert.deepEqual(await loss.pulses(),[50],'sync recovery cannot replay the old event');
    const count=(await loss.req()).length;
    await loss.page.evaluate(()=>{m.live=true;m.haptics.eligible=true});
    await loss.page.waitForFunction(n=>requests.length>n&&requests.at(-1)?.[3]===1,count);
    await loss.patch({ready:true,seq:null,source:'live'});
    assert.equal(await loss.button.textContent(),'震动开','explicit same-page intent recovered with fresh claim');
    await loss.page.reload();
    await loss.page.locator('#pin').fill('12345678');
    await loss.page.locator('#connect').tap();
    await loss.page.waitForFunction(()=>window.sock?.auth&&active);
    assert.equal(await loss.button.getAttribute('aria-pressed'),'false','reload defaults off');
    assert.deepEqual(await loss.req(),[]);
    await loss.page.close();

    // A user closes the optional motor while the socket's send queue is
    // congested. Local cancellation is immediate, the pending remote OFF
    // survives the ordinary false-return, and a healthy status retires it.
    const queued=await fixture(browser,{touch:false});
    await queued.button.tap();
    await queued.patch({ready:true,seq:1,kind:'shift',ageMs:0});
    assert.deepEqual(await queued.pulses(),[50]);
    await queued.page.evaluate(()=>sock.bufferedAmount=300);
    await queued.button.tap();
    assert.equal(await queued.button.getAttribute('aria-pressed'),'false');
    assert.equal((await queued.all()).at(-1).ms,0);
    assert.equal((await queued.req()).length,1,'congested explicit OFF cannot spend reserved queue');
    assert.equal(await queued.page.evaluate(()=>hapticDisablePending),true);
    await queued.patch({ready:true,seq:2,kind:'shift',ageMs:0});
    assert.deepEqual(await queued.pulses(),[50],'old data cannot vibrate after explicit off');
    await queued.page.evaluate(()=>sock.bufferedAmount=0);
    await queued.page.waitForFunction(()=>requests.at(-1)?.[3]===0);
    assert.equal(await queued.page.evaluate(()=>hapticDisablePending),false);
    await queued.page.waitForTimeout(430);
    assert.equal((await queued.req()).length,2,'one eventual off; no resend once accepted');
    assert.deepEqual(await queued.pulses(),[50]);await queued.page.close();

    // A local emergency zero must cancel the motor before a host status
    // still describing old LIVE can arrive. This is driven through actual
    // browser's pointer handler against the deterministic WSS fixture.
    const local=await fixture(browser);const q=local.page;
    await local.button.tap();
    await local.patch({ready:true,seq:1,kind:'shift',ageMs:0});
    assert.deepEqual(await local.pulses(),[50]);
    await q.waitForTimeout(360); // event rate would otherwise mask this regression
    await q.evaluate(()=>{
      const pedal=document.querySelector('#touch-gas'),r=pedal.getBoundingClientRect();
      pedal.dispatchEvent(new PointerEvent('pointerdown',{pointerId:17,pointerType:'touch',button:0,clientX:r.x+r.width/2,clientY:r.y+r.height/2,bubbles:true}));
      sock.bufferedAmount=300;
      window.dispatchEvent(new PointerEvent('pointerup',{pointerId:17,pointerType:'touch',bubbles:true}));
      if(!touchQueueReleased)throw Error('local emergency release not exercised');
      m.echo++;Object.assign(m.haptics,{ready:true,eligible:true,seq:2,kind:'shift',ageMs:0});
      sock.onmessage({data:JSON.stringify(m)}); // actual old ready frame after local zero
      sock.bufferedAmount=0;
    });
    assert.deepEqual(await local.pulses(),[50],'local queue release rejects in-flight old LIVE event');
    await q.waitForFunction(()=>requests.at(-1)?.[3]===0);
    await q.waitForFunction(()=>requests.at(-1)?.[3]===1);
    await local.patch({ready:true,seq:null,source:'live'});
    assert.deepEqual(await local.pulses(),[50],'new generation never replays released event');
    await q.evaluate(()=>{
      if(document.querySelector('#touch-center').disabled)throw Error('center not ready');
      document.querySelector('#touch-center').click();
      if(!pending)throw Error('pending center not exercised');
      m.echo++;Object.assign(m.haptics,{ready:true,eligible:true,seq:3,kind:'slip',ageMs:0});
      sock.onmessage({data:JSON.stringify(m)});
    });
    assert.deepEqual(await local.pulses(),[50],'local pending center also rejects old ready');
    assert.equal((await local.all()).at(-1).ms,0);
    await q.close();

    // Explicit non-driving test uses the same budget and no fake game event.
    const trial=await fixture(browser);
    await trial.page.evaluate(()=>{m.live=false;m.ready=false;m.stage=3;m.haptics.eligible=false;m.haptics.testAllowed=true});
    await trial.page.waitForFunction(()=>document.querySelector('#touch-haptics').textContent==='试震开启');
    await trial.page.evaluate(()=>pauseMotion=true);
    await trial.page.waitForTimeout(135);
    await trial.page.evaluate(()=>pauseMotion=false);
    await trial.page.waitForFunction(()=>hapticQuietSince!==null&&performance.now()-hapticQuietSince<100);
    assert.equal(await trial.page.evaluate(()=>hapticTrialSafe()),false,'100ms sensor gap invalidates prior quiet window without weakening 250ms input');
    try{await trial.page.waitForFunction(()=>document.querySelector('#touch-haptics').textContent==='试震开启',undefined,{timeout:5000})}
    catch(e){console.error('trial fresh sample readiness',await trial.page.evaluate(()=>({active,closes,guide:document.querySelector('#guide').textContent,motionAge:performance.now()-lastMotion,statusAge:performance.now()-lastStatus,quietSince:hapticQuietSince,quietAt:hapticQuietAt,trialAllowed:hapticTrialAllowed,layout:touchLayout,stage:m.stage,ready:m.ready,local:hapticTrialSafe(),label:document.querySelector('#touch-haptics').textContent})));throw e}
    assert.deepEqual(await trial.pulses(),[],'eligible trial never runs automatically');
    await trial.button.evaluate(el=>el.dispatchEvent(new MouseEvent('click',{bubbles:true})));
    assert.deepEqual(await trial.pulses(),[],'synthetic event cannot test the motor');
    await trial.page.evaluate(()=>{
      document.querySelector('#touch-haptics').addEventListener('click',()=>{
        const ongoing=hapticTestUntil>performance.now();
        const e=new Event('devicemotion');
        Object.defineProperties(e,{rotationRate:{value:{alpha:20,beta:0,gamma:0}},accelerationIncludingGravity:{value:{x:0,y:9.8,z:0}}});
        window.dispatchEvent(e);
        window.motionTrialProof=ongoing&&hapticTestUntil===0&&vibrations.at(-1).ms===0;
      },{once:true});
    });
    await trial.button.tap();
    assert.equal(await trial.page.evaluate(()=>motionTrialProof),true,'one nonquiet sensor event cancels ongoing trial before the next WSS status');
    assert.deepEqual(await trial.pulses(),[90],'trusted stationary click makes one requested test');
    assert.equal(await trial.page.evaluate(()=>hapticDiag[5]),1);
    assert.equal(await trial.page.evaluate(()=>hapticDiag[6]),1);
    // No late trial or active-drive test. A real game event before 4s is
    // still suppressed by the original budget (90 + 50 > 120).
    await trial.page.evaluate(()=>{m.live=true;m.ready=true;m.stage=4;m.haptics.eligible=true;m.haptics.testAllowed=false});
    await trial.patch({ready:true,seq:1,kind:'shift',ageMs:0});
    assert.deepEqual(await trial.pulses(),[90]);
    await trial.button.tap();
    assert.equal(await trial.button.textContent(),'震动关');
    await trial.page.close();

    const refused=await fixture(browser);
    await refused.button.tap();await refused.page.evaluate(()=>window.refuseVibration=true);
    await refused.patch({ready:true,seq:1,kind:'shift',ageMs:0});
    assert.match(await refused.button.textContent(),/受限/);
    assert.equal(await refused.page.evaluate(()=>hapticDiag[4]),1);
    const terminal=await refused.page.evaluate(()=>sent.find(x=>x.length===13&&x[1]===3&&x[3]===2&&x[12]===1));
    assert.ok(terminal&&terminal[9]===1,'bounded terminal report attempted before explicit off');
    await refused.page.close();

    const denied=await fixture(browser);
    await denied.page.evaluate(()=>window.refuseVibration=true);
    await denied.button.tap();
    assert.equal(await denied.button.getAttribute('aria-pressed'),'false');
    assert.deepEqual(await denied.req(),[],'browser拒绝vibrate(0)时不订阅');
    await denied.page.close();

    for(const o of [{ios:true},{noApi:true}]){
      const h=await fixture(browser,o);
      assert.equal(await h.button.isVisible(),true);
      assert.equal(await h.button.isDisabled(),true);
      assert.match(await h.button.textContent(),/不可用/);
      assert.deepEqual(await h.all(),[],'unavailable platform makes no vibrator call');
      assert.deepEqual(await h.req(),[]);
      assert.deepEqual(h.errors,[]);await h.page.close();
    }
    const dash=await fixture(browser,{steering:false,touch:false,dashboard:true});
    assert.equal(await dash.button.isVisible(),false,'dashboard-only no optional steering vibration');
    await dash.page.close();

    // Small portrait/landscape and tablet: switch stays in viewport without
    // overlapping steering buttons, pedals or the adjacent header controls.
    for(const viewport of [{width:844,height:390},{width:667,height:375},{width:568,height:320},{width:480,height:270},{width:390,height:844},{width:320,height:568},{width:360,height:640},{width:768,height:1024}]){
      for(const touch of [true,false]){
        const q=await fixture(browser,{viewport,touch,dashboard:!touch,layoutOnly:true});
        const selector=touch?'#touch-haptics':'#haptic-toggle';
        const layout=await q.page.locator(selector).evaluate((el,{touch})=>{
          const r=el.getBoundingClientRect(), others=touch?['#touch-style','#touch-center','#touch-brake','#touch-gas']:['#effect-choice','#level'];
          const overlap=(a,b)=>a.width>0&&a.height>0&&b.width>0&&b.height>0&&a.left<b.right&&a.right>b.left&&a.top<b.bottom&&a.bottom>b.top;
          return {rect:{x:r.x,y:r.y,w:r.width,h:r.height,win:[innerWidth,innerHeight],hidden:el.hidden,style:getComputedStyle(el).display},inside:r.width>0&&r.height>=44&&r.left>=0&&r.top>=0&&r.right<=innerWidth+.5&&r.bottom<=innerHeight+.5,
            overlapping:others.filter(id=>overlap(r,document.querySelector(id).getBoundingClientRect()))};
        },{touch});
        assert.equal(layout.inside,true,JSON.stringify({viewport,touch,layout}));
        assert.deepEqual(layout.overlapping,[],JSON.stringify({viewport,touch,layout}));
        const labelFits=await q.page.locator(selector).evaluate((el,{touch})=>{
          const prior=el.textContent;
          const others=touch?['#touch-style','#touch-center','#touch-brake','#touch-gas']:['#effect-choice','#level'];
          const problem=[];
          for(const label of ['试震开启','震动受限','未停稳','稍后试震']){
            el.textContent=label;const r=el.getBoundingClientRect();
            if(r.width<=0||r.height<44||r.left<0||r.top<0||r.right>innerWidth+.5||r.bottom>innerHeight+.5)problem.push(label+' clipped');
            for(const id of others){const a=document.querySelector(id).getBoundingClientRect();
              if(a.width>0&&a.height>0&&r.left<a.right&&r.right>a.left&&r.top<a.bottom&&r.bottom>a.top)problem.push(label+' '+id)}
          }
          el.textContent=prior;return problem;
        },{touch});
        assert.deepEqual(labelFits,[],JSON.stringify({viewport,touch,labelFits}));
        const state=await q.page.evaluate(()=>({active,closes,guide:document.querySelector('#guide').textContent,sensorSamples:sent.filter(x=>x.length===11).length}));
        assert.equal(state.active,true,JSON.stringify({viewport,touch,state}));
        assert.deepEqual(state.closes,[],JSON.stringify({viewport,touch,state}));
        assert.equal(state.sensorSamples,0,'layout fixture never injects fake IMU frames');
        assert.deepEqual(q.errors,[]);
        await q.page.close();
      }
    }
    console.log('PASS actual Chromium page: trusted tap, 50/70ms + protected trusted 90ms trial, rate/budget, duplicate/stale/disabled/unsupported, safe same-page suspension/reclaim, queued explicit off, local zero/center rejects in-flight events, scope/role/refresh reset, 16 layouts. Physical motor stub ONLY.');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
