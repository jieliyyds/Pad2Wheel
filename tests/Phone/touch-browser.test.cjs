// Exercise the shipped HTML, with an isolated authenticated WSS fixture. Chromium
// CDP supplies one real multi-touch gesture; synthetic PointerEvents exercise
// selective releases and fault paths deterministically. No physical device/vJoy.
const {chromium}=require('playwright');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const html=fs.readFileSync(__dirname+'/../../desktop-v1/Phone/index.html','utf8');
const origin='https://127.0.0.1:38671/';
async function fixture(browser,opts={}){
  const page=await browser.newPage({locale:'zh-CN',hasTouch:true,isMobile:true,viewport:opts.viewport||{width:844,height:390}});
  const errors=[];page.on('pageerror',e=>errors.push(e.message));
  await page.route(origin,r=>r.fulfill({contentType:'text/html',body:html}));
  await page.addInitScript(cap=>{
    window.framesSent=[];window.motionSent=[];window.closes=[];window.closeDetails=[];window.fixturePointerEvents=[];
    for(const type of ['pointerdown','pointerup','pointercancel','lostpointercapture'])window.addEventListener(type,e=>{
      fixturePointerEvents.push({type,id:e.pointerId,at:performance.now(),target:e.target?.id});
      if(fixturePointerEvents.length>32)fixturePointerEvents.shift();
    },true);
    window.pauseStatus=false;window.m={echo:1000,angle:23.5,gas:0,brake:0,hz:60,ping:9,ready:true,live:true,running:true,stage:4,fresh:true,...cap.initialStatus};
    window.WebSocket=class{
      constructor(){this.id=++window.socketCount||1;window.socketCount=this.id;window.sock=this;this.readyState=1;this.bufferedAmount=0;setTimeout(()=>this.onopen?.(),0)}
      send(raw){
        if(!this.auth){
          this.auth=true;
          this.onmessage({data:JSON.stringify({key:'fixture',steering:true,dashboard:cap.dashboard,touch:true,touchPedals:cap.pedals,touchButtons:cap.buttons,handheldRange:cap.pedals&&cap.buttons?180:0})});
          return;
        }
        const p=JSON.parse(raw);
        if(p.length===6&&p[1]===2){
          if(window.fixtureThrowTouchSend)throw Error('fixture write refused');
          framesSent.push({p,at:performance.now(),socket:this.id,queued:this.bufferedAmount});
        }
        if(p.length===11)motionSent.push({p,socket:this.id});
        if(p.length===3&&p[1]===1){m.centerId=p[2];m.centerState='accepted'}
      }
      close(code,detail){this.readyState=3;closes.push(code);closeDetails.push(detail)}
    };
    if(cap.orientation){
      // Native Chromium browser/event queue, deterministic Screen Orientation
      // values for a same-size landscape flip (actual viewport resize and
      // portrait cases below use Playwright/CDP without this stub).
      const o=new EventTarget();
      Object.assign(o,cap.orientation);
      Object.defineProperty(window.screen,'orientation',{configurable:true,value:o});
      window.fixtureScreenOrientation=o;
    }
    let motionBusy=false;
    setInterval(()=>{
      if(window.sock?.auth&&sock.readyState===1&&!pauseStatus){
        m.echo++;
        sock.onmessage({data:JSON.stringify(m)});
      }
    },25);
    setInterval(()=>{
      if(!window.sock?.auth||sock.readyState!==1||motionBusy)return;
      motionBusy=true;
      const e=new Event('devicemotion');
      Object.defineProperties(e,{rotationRate:{value:{alpha:0,beta:0,gamma:0}},accelerationIncludingGravity:{value:{x:0,y:9.8,z:0}}});
      window.dispatchEvent(e);motionBusy=false;
    },30);
    if(typeof DeviceMotionEvent!=='undefined'&&typeof DeviceMotionEvent.requestPermission==='function'){
      try{DeviceMotionEvent.requestPermission=async()=> 'granted'}catch{}
    }
  },{dashboard:opts.dashboard??false,pedals:opts.pedals??true,buttons:opts.buttons??true,initialStatus:opts.initialStatus??{},orientation:opts.orientation??null});
  await page.goto(origin+'#fixture');
  async function connect(){
    await page.locator('#connect').tap();
    await page.waitForSelector('#touch-cockpit:not([hidden])');
    await page.waitForFunction(()=>framesSent.some(x=>x.socket===window.sock?.id&&x.p[2]===1));
  }
  await connect();
  const choosePress=async()=>{
    assert.equal(await page.locator('#touch-style').textContent(),'滑动','new connection starts in slide mode');
    await page.locator('#touch-style').tap();
    assert.equal(await page.locator('#touch-style').textContent(),'按压');
    await page.waitForFunction(()=>document.querySelector('#touch-cockpit').dataset.ready==='true');
  };
  const last=()=>page.evaluate(()=>framesSent.at(-1)?.p||[]);
  async function waitValues(gas,brake,keys){
    try{await page.waitForFunction(([g,b,k])=>{
      const p=framesSent.at(-1)?.p;
      return p?.[3]===g&&p[4]===b&&p[5]===k;
    },[gas,brake,keys],{timeout:2000})}catch(error){
      console.error('TOUCH FIXTURE STATE',JSON.stringify(await page.evaluate(()=>({
        active,touchReady,closes,closeDetails,guide:document.querySelector('#guide').textContent,
        contacts:[...touchContacts.keys()],current:framesSent.at(-1)?.p,events:fixturePointerEvents,
        statusAge:performance.now()-lastStatus,motionAge:performance.now()-lastMotion
      }))));throw error;
    }
  }
  async function status(patch){
    await page.evaluate(p=>Object.assign(m,p),patch);
    await page.waitForTimeout(60);
  }
  async function point(target,relativeY=.5){
    return page.locator(target).evaluate((el,y)=>{
      const r=(el.querySelector('.touch-pedal-meter')||el).getBoundingClientRect();
      return {x:Math.round((r.left+r.right)/2),y:Math.round(r.top+r.height*y)};
    },relativeY);
  }
  async function pointer(id,target,type='pointerdown',relativeY=.5){
    const p=await point(target,relativeY);
    await page.evaluate(({target,type,id,p})=>{
      const el=document.querySelector(target);
      (type==='pointerdown'||type==='lostpointercapture'?el:window).dispatchEvent(new PointerEvent(type,{pointerId:id,pointerType:'touch',clientX:p.x,clientY:p.y,bubbles:true,cancelable:true,button:0}));
    },{target,type,id,p});
  }
  async function assertOrder(){
    const reports=await page.evaluate(()=>framesSent);
    const ids=[...new Set(reports.map(x=>x.socket))];
    for(const socket of ids){
      const rows=reports.filter(x=>x.socket===socket);
      assert.deepEqual(rows[0].p.slice(2),[1,0,0,0],'first snapshot zero');
      for(let i=1;i<rows.length;i++)assert.equal(rows[i].p[2],rows[i-1].p[2]+1,'strictly increasing snapshot id');
      for(const {p} of rows)assert.ok(Number.isInteger(p[3])&&p[3]>=0&&p[3]<=255&&Number.isInteger(p[4])&&p[4]>=0&&p[4]<=255&&(p[5]&~0x47)===0);
    }
  }
  return {page,errors,connect,last,waitValues,status,point,pointer,assertOrder,choosePress};
}
(async()=>{
  const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH||undefined,headless:true,args:['--no-sandbox']});
  try{
    const f=await fixture(browser),p=f.page;
    const {waitValues,pointer,status,point}=f;
    assert.equal(await p.locator('#cockpit').isVisible(),false,'touch-only may be active without dashboard');
    assert.equal(await p.locator('#touch-center').isEnabled(),true,'remote center in touch-only');
    await waitValues(0,0,0);
    assert.equal(await p.locator('#touch-range').isVisible(),true);
    for(const [angle,left] of [[90,'100%'],[0,'50%'],[-90,'0%']]){
      await status({angle});assert.equal(await p.locator('#touch-needle').evaluate(el=>el.style.left),left);
    }
    // Actual browser CDP multi-touch (two fingers). Both pedals stay down while
    // each contact is active. Remaining release cases use precise pointer ids.
    const cdp=await p.context().newCDPSession(p);
    assert.equal(await p.locator('#touch-style').getAttribute('aria-pressed'),'true','default slider');
    assert.equal(await p.locator('#touch-style').textContent(),'滑动');
    const firstGas=await point('#touch-gas',.75),firstBrake=await point('#touch-brake',.25);
    const gBox=await p.locator('#touch-gas .touch-pedal-meter').boundingBox(),bBox=await p.locator('#touch-brake .touch-pedal-meter').boundingBox();
    const pedal=(r,c)=>Math.max(0,Math.min(255,Math.round(255*(r.y+r.height-c.y)/r.height)));
    await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{...firstGas,id:901},{...firstBrake,id:902}]});
    await waitValues(pedal(gBox,firstGas),pedal(bBox,firstBrake),0);
    await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});await waitValues(0,0,0);
    await f.choosePress(); // keep the legacy press-mode safety cases below explicit
    const a=await point('#touch-brake'),b=await point('#touch-gas');
    await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{...a,id:1},{...b,id:2}]});
    await waitValues(255,255,0);
    await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
    await waitValues(0,0,0);
    // Actual trusted CDP pointers: inject a capture failure on gas while a
    // different real finger holds brake. A refused capture must not latch.
    await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{...a,id:11}]});
    await waitValues(0,255,0);
    await p.evaluate(()=>{
      window.captureFailed=false;
      document.querySelector('#touch-gas').setPointerCapture=()=>{window.captureFailed=true;throw Error('fixture denied capture')};
    });
    await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{...a,id:11},{...b,id:12}]});
    await p.waitForFunction(()=>captureFailed===true);
    await waitValues(0,0,0);
    const afterFailedCapture=await p.evaluate(()=>framesSent.length);
    await p.waitForTimeout(130);
    assert.ok(await p.evaluate(n=>framesSent.slice(n).length>=2&&framesSent.slice(n).every(x=>x.p.slice(3).join(',')==='0,0,0'),afterFailedCapture),'capture failure keeps every control neutral while fingers are still held');
    await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
    await p.evaluate(()=>delete document.querySelector('#touch-gas').setPointerCapture);
    await p.waitForFunction(()=>document.querySelector('#touch-cockpit').dataset.ready==='true'&&!document.querySelector('#touch-cockpit').hidden);
    // Three-finger chord; releasing one never changes another input.
    await pointer(101,'#touch-gas');await pointer(102,'#touch-brake');await pointer(103,'#touch-shift-up');
    await waitValues(255,255,2);
    await pointer(101,'#touch-gas','pointerup');await waitValues(0,255,2);
    await pointer(103,'#touch-shift-up','pointerup');await waitValues(0,255,0);
    await pointer(102,'#touch-brake','pointerup');await waitValues(0,0,0);
    // Hold one pedal with the opposite shift and the handbrake/Menu; no repeat.
    await pointer(104,'#touch-gas');await pointer(105,'#touch-shift-down');await pointer(106,'#touch-handbrake');await pointer(107,'#touch-menu');
    await waitValues(255,0,0x45);
    await pointer(105,'#touch-shift-down','pointercancel');await waitValues(0,0,0);
    await pointer(104,'#touch-gas','pointermove');await waitValues(0,0,0);
    // A genuine, very short gear tap must produce a finite pulse; a fault cancels it.
    await p.waitForTimeout(80);
    const beforeTap=await p.evaluate(()=>framesSent.length);
    const shift=await point('#touch-shift-up');
    await p.evaluate(({x,y})=>{
      const btn=document.querySelector('#touch-shift-up');
      btn.dispatchEvent(new PointerEvent('pointerdown',{pointerId:201,pointerType:'touch',clientX:x,clientY:y,bubbles:true,cancelable:true}));
      window.dispatchEvent(new PointerEvent('pointerup',{pointerId:201,pointerType:'touch',clientX:x,clientY:y,bubbles:true,cancelable:true}));
    },shift);
    await p.waitForFunction(n=>framesSent.slice(n).some(x=>x.p.slice(3).join(',')==='0,0,2'),beforeTap);await waitValues(0,0,0);
    // Analog pedals run as independent unsigned 8-bit axes; touch pressure irrelevant.
    await p.locator('#touch-style').tap();await p.waitForTimeout(100);
    assert.equal(await p.locator('#touch-style').getAttribute('aria-pressed'),'true');
    await pointer(301,'#touch-gas','pointerdown',.5);
    await pointer(302,'#touch-brake','pointerdown',.25);
    let prev=await f.last();
    assert.ok(prev[3]>120&&prev[3]<136,prev.toString());
    assert.ok(prev[4]>180&&prev[4]<200,prev.toString());
    await pointer(301,'#touch-gas','pointermove',0);await p.waitForTimeout(40);
    prev=await f.last();assert.ok(prev[3]>=254&&prev[4]>180&&prev[4]<200);
    await pointer(301,'#touch-gas','pointerup');await p.waitForTimeout(40);
    prev=await f.last();assert.equal(prev[3],0);assert.ok(prev[4]>180);
    await pointer(302,'#touch-brake','lostpointercapture');await waitValues(0,0,0);
    // Ready, fresh, game live and sync transitions clear held contacts and
    // do not resurrect old pointers, while the stationary lease still ticks.
    await p.waitForTimeout(80);await pointer(401,'#touch-gas','pointerdown',0);
    await p.waitForTimeout(60);assert.ok((await f.last())[3]>=254);
    await status({ready:false,stage:3});await waitValues(0,0,0);
    assert.equal(await p.locator('#touch-gas').getAttribute('data-disabled'),'true');
    const n=await p.evaluate(()=>framesSent.length);await p.waitForTimeout(130);
    assert.ok(await p.evaluate(n=>framesSent.length>=n+2,n),'stationary zero lease <=50ms interval');
    await status({ready:true,stage:4});await pointer(401,'#touch-gas','pointermove',0);await waitValues(0,0,0);
    await pointer(402,'#touch-gas','pointerdown',0);await p.waitForTimeout(30);assert.ok((await f.last())[3]>=254);
    await status({live:false});await waitValues(0,0,0);await pointer(402,'#touch-gas','pointermove',0);await waitValues(0,0,0);
    await status({live:true});await pointer(403,'#touch-gas','pointerdown',0);await p.waitForTimeout(30);assert.ok((await f.last())[3]>=254);
    await status({sync:true});await waitValues(0,0,0);
    await status({sync:false});await pointer(403,'#touch-gas','pointermove',0);await waitValues(0,0,0);
    // Loss of host status cuts touch output while existing motion pause protocol
    // requests resync; no stale touch can come back after fresh report.
    await pointer(404,'#touch-gas','pointerdown',0);await p.waitForTimeout(25);assert.ok((await f.last())[3]>=254);
    await p.evaluate(()=>pauseStatus=true);await p.waitForTimeout(340);await waitValues(0,0,0);
    await p.evaluate(()=>{pauseStatus=false;m.sync=true});await p.waitForTimeout(75);
    await status({sync:false});await pointer(404,'#touch-gas','pointermove',0);await waitValues(0,0,0);
    // Persistent backpressure forces closure; reconnect starts with new zero seq.
    await pointer(405,'#touch-gas','pointerdown',0);await p.waitForTimeout(30);
    await p.evaluate(()=>sock.bufferedAmount=4096);
    await p.waitForSelector('#join:not([hidden])');
    assert.ok(await p.evaluate(()=>closes.includes(4211)),'touch backpressure closes socket');
    await f.connect();await waitValues(0,0,0);await f.assertOrder();await f.choosePress();
    await pointer(501,'#touch-gas');
    await waitValues(255,0,0);
    await p.evaluate(()=>window.dispatchEvent(new Event('blur')));
    await p.waitForSelector('#join:not([hidden])');
    await waitValues(0,0,0);
    await f.connect();await f.choosePress();await pointer(502,'#touch-gas');await waitValues(255,0,0);
    await p.setViewportSize({width:390,height:844});await p.waitForSelector('#join:not([hidden])');
    await waitValues(0,0,0);
    await p.evaluate(()=>Object.assign(m,{ready:false,fresh:false,stage:0,live:false}));
    await f.connect();assert.equal(await p.locator('#touch-rotate').isVisible(),true);
    await p.waitForTimeout(170);
    assert.equal(await p.evaluate(()=>motionSent.filter(x=>x.socket===sock.id).length),0,'initial portrait never sends IMU');
    const closesBeforeLandscape=await p.evaluate(()=>closes.length);
    await p.setViewportSize({width:844,height:390});
    await p.waitForFunction(()=>motionSent.some(x=>x.socket===sock.id));
    assert.equal(await p.locator('#touch-cockpit').getAttribute('data-ready'),'false','first horizontal still uncentered');
    await status({ready:true,fresh:true,stage:4,live:true});
    await p.waitForFunction(()=>document.querySelector('#touch-cockpit').dataset.ready==='true'&&!document.querySelector('#touch-cockpit').hidden);
    assert.equal(await p.evaluate(()=>closes.length),closesBeforeLandscape,'first uncentered portrait-to-landscape does not reconnect');
    await f.choosePress();await pointer(503,'#touch-gas');await waitValues(255,0,0);
    await p.evaluate(()=>window.dispatchEvent(new Event('pagehide')));
    await p.waitForSelector('#join:not([hidden])');await waitValues(0,0,0);
    await f.assertOrder();assert.deepEqual(f.errors,[]);
    await p.close();
    // Adversarial status fixture: desktop reports a portrait center (but no
    // real IMU was authorized). Even when not live, changing layout must revoke.
    for(const live of [false,true]){
      const z=await fixture(browser,{viewport:{width:390,height:844},initialStatus:{ready:true,fresh:true,stage:4,live}});
      assert.equal(await z.page.locator('#touch-rotate').isVisible(),true);
      assert.equal(await z.page.evaluate(()=>motionSent.length),0);
      await z.page.setViewportSize({width:844,height:390});
      await z.page.waitForSelector('#join:not([hidden])');
      assert.ok(await z.page.evaluate(()=>closes.includes(4210)),'portrait center revoked, live='+live);
      await z.waitValues(0,0,0);assert.deepEqual(z.errors,[]);await z.page.close();
    }
    // Reproduce the real iPhone 4210 reports: a same-landscape address
    // bar/control area height shift must keep WSS and IMU, but all old
    // pointers and key pulses become neutral until the new layout settles.
    const layout=await fixture(browser,{orientation:{type:'landscape-primary',angle:90}}),l=layout.page;await layout.choosePress();
    await layout.pointer(710,'#touch-gas');await layout.pointer(711,'#touch-brake');await layout.waitValues(255,255,0);
    const beforeSize=await l.evaluate(()=>({closes:closes.length,motion:motionSent.length}));
    await l.setViewportSize({width:844,height:315});
    await layout.waitValues(0,0,0);
    await l.waitForFunction(()=>document.querySelector('#touch-cockpit').dataset.ready==='true'&&!document.querySelector('#touch-cockpit').hidden);
    assert.equal(await l.evaluate(()=>closes.length),beforeSize.closes,'same landscape reflow does not disconnect');
    assert.ok(await l.evaluate(n=>motionSent.length>n,beforeSize.motion),'same landscape reflow keeps IMU samples');
    await layout.pointer(710,'#touch-gas','pointermove',0);await layout.pointer(711,'#touch-brake','pointermove',0);await layout.waitValues(0,0,0);
    await layout.pointer(712,'#touch-gas');await layout.waitValues(255,0,0);
    // Explicit real browser event with mocked screen angle: landscape-to-
    // landscape orientation cannot be inferred from the viewport dimensions.
    await l.evaluate(()=>{fixtureScreenOrientation.type='landscape-secondary';fixtureScreenOrientation.angle=270;
      fixtureScreenOrientation.dispatchEvent(new Event('change'))});
    await l.waitForSelector('#join:not([hidden])');await layout.waitValues(0,0,0);
    assert.equal(await l.evaluate(()=>closes.at(-1)),4210);
    assert.equal(await l.evaluate(()=>closeDetails.at(-1)),'screen-orientation');
    assert.deepEqual(layout.errors,[]);await l.close();

    // Reproduce the real 4211 short queue, now distinguish transient soft
    // backpressure from fault. No old nonzero bytes may enter the socket
    // with >256B queued; urgent release can send ONLY bounded zero.
    const queue=await fixture(browser),u=queue.page;await queue.choosePress();
    await queue.pointer(720,'#touch-gas');await queue.waitValues(255,0,0);
    // Simulate a short observed congested lease tick and clear it in the
    // same Chromium task. The normal real retry timer runs afterward; RPC
    // latency must not accidentally convert this into the 80ms fault case.
    const short=await u.evaluate(()=>{
      sock.bufferedAmount=300;const before=framesSent.length;
      touchSendCurrent();
      const result={before,after:framesSent.length,queued:touchQueueSince!==null,closed:closes.length};
      sock.bufferedAmount=0;return result;
    });
    assert.equal(short.queued,true);assert.equal(short.closed,0);
    assert.equal(short.after,short.before,'soft backlog defers without adding old nonzero frames');
    await u.waitForFunction(n=>framesSent.length>n,short.before);await queue.waitValues(255,0,0);
    await queue.pointer(721,'#touch-brake');await queue.waitValues(255,255,0);
    const softReleasePoint=await queue.point('#touch-gas');
    const reserved=await u.evaluate(({x,y})=>{
      sock.bufferedAmount=300;
      window.dispatchEvent(new PointerEvent('pointerup',{pointerId:720,pointerType:'touch',clientX:x,clientY:y,bubbles:true,cancelable:true}));
      const frame=framesSent.at(-1),closed=closes.length;
      sock.bufferedAmount=0;return {frame,closed};
    },softReleasePoint);
    assert.equal(reserved.closed,0,'bounded reserved zero keeps the short-stall connection');
    assert.equal(reserved.frame.queued,300);assert.deepEqual(reserved.frame.p.slice(3),[0,0,0]);
    await queue.waitValues(0,0,0);
    await u.waitForFunction(()=>document.querySelector('#touch-cockpit').dataset.ready==='true');
    await queue.pointer(721,'#touch-brake','pointermove',0);await queue.waitValues(0,0,0);
    await queue.pointer(722,'#touch-brake');await queue.waitValues(0,255,0);
    assert.ok(await u.evaluate(()=>framesSent.filter(x=>x.queued>256).every(x=>x.p.slice(3).join(',')==='0,0,0')));
    // Make the release-vs-periodic-lease ordering explicit, so a periodic
    // hard queue failure cannot race the release-specific assertion.
    const releasePoint=await queue.point('#touch-brake');
    await u.evaluate(({x,y})=>{
      sock.bufferedAmount=900;
      window.dispatchEvent(new PointerEvent('pointerup',{pointerId:722,pointerType:'touch',clientX:x,clientY:y,bubbles:true,cancelable:true}));
    },releasePoint);
    await u.waitForSelector('#join:not([hidden])');assert.equal(await u.evaluate(()=>closes.at(-1)),4211);
    assert.equal(await u.evaluate(()=>closeDetails.at(-1)),'release-blocked');
    await queue.connect();await queue.waitValues(0,0,0);await queue.choosePress();
    await queue.pointer(723,'#touch-gas');await queue.waitValues(255,0,0);
    await u.evaluate(()=>sock.bufferedAmount=300);
    await u.waitForSelector('#join:not([hidden])');
    assert.equal(await u.evaluate(()=>closeDetails.at(-1)),'queue-timeout');
    await queue.connect();await queue.waitValues(0,0,0);
    await u.evaluate(()=>fixtureThrowTouchSend=true);
    await queue.pointer(724,'#touch-gas');
    await u.waitForSelector('#join:not([hidden])');
    assert.equal(await u.evaluate(()=>closeDetails.at(-1)),'send-error');
    await queue.assertOrder();assert.deepEqual(queue.errors,[]);await u.close();

    // Real layout measurement at small and large screens, normal and analog.
    // Each starts a fresh intended-size pairing. Do not reuse an already
    // centered socket and fake an instantaneous recenter before resize has
    // been acknowledged; the genuine orientation tests above exercise that
    // safety interlock separately.
    let g;
    for(const [width,height] of [[844,390],[667,375],[568,320],[640,280],[740,320],[1024,768],[896,414],[812,375]]){
      if(g){assert.deepEqual(g.errors,[]);await g.page.close()}
      g=await fixture(browser,{dashboard:true,viewport:{width,height}});
      const q=g.page;
      await q.waitForFunction(()=>document.querySelector('#touch-cockpit').dataset.ready==='true'&&!document.querySelector('#touch-cockpit').hidden);
      const errors=await q.evaluate(()=>{
        const ids=['touch-cockpit','touch-top','touch-brake','touch-gas','touch-angle','touch-status','touch-shift-up','touch-shift-down','touch-handbrake','touch-menu','touch-center','touch-style','touch-diag'];
        const errors=[];
        for(const id of ids){
          const el=document.getElementById(id),r=el.getBoundingClientRect();
          if(r.x<0||r.y<0||r.right>innerWidth+.5||r.bottom>innerHeight+.5)errors.push(id+' clipping');
          if(el.tagName==='BUTTON'&&(r.width<43.5||r.height<43.5))errors.push(id+' small target');
        }
        for(const id of ['touch-brake','touch-gas']){
          const a=document.getElementById(id).getBoundingClientRect(),b=document.getElementById('touch-middle').getBoundingClientRect();
          if(a.left<b.right&&a.right>b.left&&a.top<b.bottom&&a.bottom>b.top)errors.push(id+' overlaps center');
        }
        if(document.documentElement.scrollWidth>innerWidth+1||document.documentElement.scrollHeight>innerHeight+1)errors.push('page scrolls');
        return errors;
      });
      assert.deepEqual(errors,[],width+'x'+height+' '+errors);
      if(process.env.PHONE_TOUCH_SHOTS)await q.screenshot({path:process.env.PHONE_TOUCH_SHOTS+'/touch-'+width+'x'+height+'.png'});
    }
    const q=g.page;
    await g.status({race:{state:'live',kmh:184,rpm:6870,limit:8050,gear:5}});
    assert.equal(await q.locator('#touch-diag').textContent(),'184 KM/H · 5 档');
    await g.status({race:{state:'stale'}});
    assert.match(await q.locator('#touch-diag').textContent(),/Hz.*ms/);
    if(process.env.PHONE_TOUCH_SHOTS)await q.screenshot({path:process.env.PHONE_TOUCH_SHOTS+'/touch-analog.png'});
    await g.choosePress();await q.waitForTimeout(80);
    if(process.env.PHONE_TOUCH_SHOTS)await q.screenshot({path:process.env.PHONE_TOUCH_SHOTS+'/touch-press.png'});
    assert.deepEqual(g.errors,[]);await q.close();
    // Independently enabled server capability, no input on absent capabilities.
    const h=await fixture(browser,{pedals:false,buttons:true});assert.equal(await h.page.locator('#touch-gas').isVisible(),false);assert.equal(await h.page.locator('#touch-range').isVisible(),false);
    await h.pointer(601,'#touch-shift-down');await h.waitValues(0,0,4);await h.pointer(601,'#touch-shift-down','pointerup');await h.waitValues(0,0,0);await h.assertOrder();assert.deepEqual(h.errors,[]);await h.page.close();
    console.log('PASS: actual CDP multitouch; per-id 3/4-finger chord & release; 8-bit analog; cancel/lost capture; finite key pulse; initial zero/strict seq/50ms lease; lost ready/live/sync/backpressure/reconnect/blur/rotate/pagehide; 8 landscape viewports, no clipping/overlap/scroll/44px minimum; independent capability');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
