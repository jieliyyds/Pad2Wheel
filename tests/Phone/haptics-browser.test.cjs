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
    window.vibrations=[];window.requests=[];window.sent=[];window.closes=[];window.pauseStatus=false;
    window.m={echo:1,angle:0,gas:0,brake:0,hz:62,ping:9,ready:true,live:true,running:true,stage:4,fresh:true,
      haptics:{request:0,enabled:false,ready:false,revoked:false,seq:null,kind:null,ageMs:null}};
    Object.defineProperty(navigator,'vibrate',{value:cfg.noApi?undefined:(ms=>{vibrations.push({ms,at:performance.now()});return !window.refuseVibration}),configurable:true});
    window.WebSocket=class{
      constructor(){window.sock=this;this.readyState=1;this.bufferedAmount=0;setTimeout(()=>this.onopen?.(),0)}
      send(raw){
        if(!this.auth){
          this.auth=true;
          this.onmessage({data:JSON.stringify({key:'fixture',steering:cfg.steering,dashboard:cfg.dashboard,
            touch:cfg.touch,touchPedals:cfg.touch,touchButtons:cfg.touch,handheldRange:cfg.touch?180:0,haptics:cfg.steering})});
          return;
        }
        const p=JSON.parse(raw);sent.push(p);
        if(p.length===4&&p[1]===3){
          requests.push(p);
          m.haptics={request:p[2],enabled:p[3]===1,ready:false,revoked:false,seq:null,kind:null,ageMs:null};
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
      if(cfg.layoutOnly||!window.sock?.auth||sock.readyState!==1||!cfg.steering)return;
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
  if(opts.steering!==false)await button.waitFor({state:'visible',...(opts.layoutOnly?{timeout:1500}:{})});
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
    await f.patch({ready:false,seq:100,kind:'slip',ageMs:0});
    assert.deepEqual(await f.pulses(),[],'no valid game data no vibration');
    await f.patch({ready:true,seq:1,kind:'shift',ageMs:5});
    assert.deepEqual(await f.pulses(),[24],'one short shift');
    await p.waitForTimeout(70);assert.deepEqual(await f.pulses(),[24],'same event cannot repeat');
    await f.patch({seq:2,kind:'slip',ageMs:0});
    assert.deepEqual(await f.pulses(),[24],'frequency limit consumes event');
    await p.waitForTimeout(370);assert.deepEqual(await f.pulses(),[24],'no queue after cooldown');
    await f.patch({seq:3,kind:'slip',ageMs:5});
    assert.deepEqual(await f.pulses(),[24,40]);
    await p.evaluate(()=>m.ping=130);
    await f.patch({seq:4,kind:'shift',ageMs:35});
    await p.waitForTimeout(390);
    assert.deepEqual(await f.pulses(),[24,40],'old telemetry/roundtrip dropped and not replayed');
    await p.evaluate(()=>{m.ping=9;pauseStatus=true});
    await p.waitForTimeout(170);
    await p.evaluate(()=>{m.echo+=1;Object.assign(m.haptics,{seq:11,kind:'slip',ageMs:0});sock.onmessage({data:JSON.stringify(m)});pauseStatus=false});
    assert.deepEqual(await f.pulses(),[24,40],'queued old status excess arrival age independently rejected');
    await f.patch({seq:12,kind:'shift',ageMs:2});
    await p.waitForTimeout(360);
    await f.patch({seq:13,kind:'shift',ageMs:2});
    await p.waitForTimeout(360);
    assert.deepEqual(await f.pulses(),[24,40,24,24],'four second budget admits only bounded duration');
    await f.patch({seq:14,kind:'slip',ageMs:2});
    assert.deepEqual(await f.pulses(),[24,40,24,24],'4 second vibration budget rejects excess');
    await b.tap();
    assert.equal((await f.all()).at(-1).ms,0,'manual switch immediately cancels vibrator');
    assert.equal(await b.getAttribute('aria-pressed'),'false');
    assert.deepEqual((await f.req()).at(-1).slice(1),[3,2,0]);
    // Prior-generation fake event cannot revive, regardless of fresh age.
    await f.patch({request:1,enabled:true,ready:true,seq:8,kind:'shift',ageMs:0});
    assert.equal(await f.pulses().then(x=>x.length),4);
    await b.tap();
    await f.patch({request:3,enabled:true,ready:true,seq:null,kind:null,ageMs:null});
    await f.patch({request:3,enabled:true,ready:false,revoked:true});
    assert.equal(await b.getAttribute('aria-pressed'),'false','server revokes and requires real re-enable');
    const requestCount=(await f.req()).length;
    await f.patch({request:3,enabled:true,ready:true,revoked:false,seq:99,kind:'shift',ageMs:0});
    assert.equal(await f.pulses().then(x=>x.length),4);
    assert.equal((await f.req()).length,requestCount,'no automatic re-request');
    await b.tap();
    await f.patch({ready:true,seq:null,kind:null,ageMs:null,revoked:false});
    await p.evaluate(()=>window.dispatchEvent(new Event('blur')));
    await p.waitForFunction(()=>closes.length>0);
    assert.equal((await f.all()).at(-1).ms,0,'loss of focus synchronously cancels');
    await p.locator('#connect').tap();await p.waitForFunction(()=>window.sock?.auth&&document.querySelector('#touch-haptics').getAttribute('aria-pressed')==='false');
    assert.equal(await b.getAttribute('aria-pressed'),'false','reconnect default off');
    assert.ok(await p.evaluate(()=>sent.some(x=>x.length===6&&x[1]===2)),'existing touch snapshots still sent');
    assert.deepEqual(f.errors,[]);await p.close();

    // Steering only consumes the same independently bounded event lane.
    const g=await fixture(browser,{touch:false});
    await g.button.tap();
    await g.patch({ready:true,seq:1,kind:'shift',ageMs:5});
    assert.deepEqual(await g.pulses(),[24]);
    await g.page.evaluate(()=>window.dispatchEvent(new Event('orientationchange')));
    assert.equal((await g.all()).at(-1).ms,0,'orientation invalidates local switch');
    assert.equal(await g.button.getAttribute('aria-pressed'),'false');
    await g.page.close();

    const loss=await fixture(browser,{touch:false});
    await loss.button.tap();
    await loss.patch({ready:true,seq:1,kind:'shift',ageMs:0});
    assert.deepEqual(await loss.pulses(),[24]);
    await loss.page.evaluate(()=>pauseStatus=true);
    await loss.page.waitForFunction(()=>document.querySelector('#haptic-toggle').getAttribute('aria-pressed')==='false',{timeout:1500});
    assert.equal((await loss.all()).at(-1).ms,0,'existing 250ms sync watchdog cancels haptic');
    await loss.page.evaluate(()=>{pauseStatus=false;Object.assign(m.haptics,{ready:true,seq:2,kind:'shift',ageMs:0})});
    await loss.page.waitForTimeout(200);
    assert.deepEqual(await loss.pulses(),[24],'sync recovery never automatically resumes vibration');
    await loss.page.close();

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
        const state=await q.page.evaluate(()=>({active,closes,guide:document.querySelector('#guide').textContent,sensorSamples:sent.filter(x=>x.length===11).length}));
        assert.equal(state.active,true,JSON.stringify({viewport,touch,state}));
        assert.deepEqual(state.closes,[],JSON.stringify({viewport,touch,state}));
        assert.equal(state.sensorSamples,0,'layout fixture never injects fake IMU frames');
        assert.deepEqual(q.errors,[]);
        await q.page.close();
      }
    }
    console.log('PASS actual Chromium page: trusted tap, short pulses, rate/budget, duplicate/stale/disabled/unsupported, live loss/focus/orientation and reconnect off, no automatic requests, 16 layouts. Physical motor stub ONLY.');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
