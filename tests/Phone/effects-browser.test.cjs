// Shipped browser page with synthetic WSS and real headless Canvas, no handset.
const { chromium }=require('playwright'),assert=require('node:assert/strict'),fs=require('node:fs');
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH || undefined,headless:true});
 try{
  const p=await browser.newPage({viewport:{width:844,height:390},hasTouch:true,isMobile:true});
  const faults=[];p.on('pageerror',e=>faults.push(e.message));
  await p.route('https://127.0.0.1:38671/',r=>r.fulfill({contentType:'text/html',body:fs.readFileSync(__dirname+'/../../desktop-v1/Phone/index.html','utf8')}));
  await p.addInitScript(()=>{
   window.sends=[];
   window.frame={echo:1,angle:0,gas:0,brake:0,hz:60,ping:6,ready:true,live:true,running:true,stage:4,fresh:true,fxPedals:true};
   window.WebSocket=class{constructor(){window.sock=this;this.readyState=1;this.bufferedAmount=0;setTimeout(()=>this.onopen(),0)}
     send(s){if(s==='fixture')this.onmessage({data:JSON.stringify({steering:false,dashboard:true,key:'demo'})});else sends.push(JSON.parse(s))}close(){}};
   window.deliver=(m)=>sock.onmessage({data:JSON.stringify(m)});
   window.publish=true;
   setInterval(()=>{if(window.publish && window.sock?.onmessage)deliver(frame)},50);
   const ctx=HTMLCanvasElement.prototype.getContext;
   window.paints=0;window.drawTimes=[];
   HTMLCanvasElement.prototype.getContext=function(...args){
    const real=ctx.apply(this,args);if(this.id!=='effect-scene'||!real || real.instrumented)return real;
    real.instrumented=true;const clear=real.clearRect;
    real.clearRect=function(...values){window.paints++;const start=performance.now();queueMicrotask(()=>window.drawTimes.push(performance.now()-start));return clear.apply(this,values)};
    return real;
   };
  });
  await p.goto('https://127.0.0.1:38671/#fixture');
  await p.locator('#connect').tap();
  const select=p.locator('#effect-choice'),scene=p.locator('#effect-scene');
  assert.equal(await select.inputValue(),'classic');assert(!await scene.isVisible());
  await p.evaluate(()=>Object.assign(frame,{gas:230,angle:-48}));
  await p.waitForTimeout(350);assert.equal(await p.evaluate(()=>paints),0,'default canvas cost');
  for(const id of (process.env.FX_EXTRA==='1'?['pulse','warp','road','wind','rain']:['pulse','warp'])){
   await select.selectOption(id);
   await p.waitForFunction(()=>{const c=document.querySelector('#effect-scene'),d=c.getContext('2d').getImageData(0,0,c.width,c.height).data;return d.some((v,i)=>i%4===3&&v>30)});
   await p.waitForTimeout(350);
   await p.evaluate(()=>window.drawTimes.length=0);
   await p.waitForTimeout(800);
   const perf=await p.evaluate(()=>{
    const a=drawTimes.slice().sort((x,y)=>x-y),c=document.getElementById('effect-scene');
    return {n:a.length,p95:a[Math.floor(a.length*.95)]||0,pixels:c.width*c.height, alpha: Array.from(c.getContext('2d').getImageData(0,0,c.width,c.height).data).filter((v,i)=>i%4===3&&v>30).length}
   });
   assert(perf.n>5 && perf.n<35 && perf.pixels<=181000 && perf.alpha>0,id+' no budget/sample');
   assert.equal(await scene.evaluate(e=>getComputedStyle(e).pointerEvents),'none');
   const link=await p.locator('#link').boundingBox(),dial=await p.locator('#dial').boundingBox();
   assert(link.x>=dial.x+dial.width,id+' link label overlaps dial scale');
   assert.equal(await p.locator('#angle').innerText(),'-48.0°');
   const stage=process.env.EFFECT_SHOTS;
   if(stage)await p.screenshot({path:stage+'/'+id+'-landscape.png'});
   await p.setViewportSize({width:320,height:568});
   await p.waitForTimeout(180);
   const bounds=await select.boundingBox();assert(bounds.x>=0 && bounds.x+bounds.width<=321,id+' clipped picker');
   if(stage)await p.screenshot({path:stage+'/'+id+'-portrait.png'});
   await p.setViewportSize({width:844,height:390});
   await p.locator('#center').tap();
   assert(await p.evaluate(()=>sends.some(a=>Array.isArray(a)&&a[1]===1)),id+' blocked recenter');
   await p.evaluate(()=>{publish=false;deliver({echo:2,sync:true})});
   await p.waitForTimeout(105);
   const stationary=await p.evaluate(()=>paints);
   await p.waitForTimeout(190);assert.equal(await p.evaluate(()=>paints),stationary,id+' redraws while sync unavailable');
   assert.equal(await p.locator('#angle').innerText(),'—');
   await p.evaluate(()=>{publish=true;Object.assign(frame,{angle:-48,gas:230});deliver(frame)});
   await p.waitForFunction(()=>document.getElementById('angle').textContent==='-48.0°');
   console.log('HEADLESS ONLY:',id,JSON.stringify(perf));
  }
  await p.emulateMedia({reducedMotion:'reduce'});
  await scene.waitFor({state:'hidden'});
  await p.emulateMedia({reducedMotion:'no-preference'});
  await p.emulateMedia({forcedColors:'active'});
  await scene.waitFor({state:'hidden'});
  await p.emulateMedia({forcedColors:'none'});
  await select.selectOption('off');await scene.waitFor({state:'hidden'});
  await p.reload();assert.equal(await select.inputValue(),'off','local preference not retained');
  assert.deepEqual(faults,[]);
  console.log('PASS: actual Canvas and dashboard controls, peer sync pause, no redraw, DPR cap, local settings and accessibility gates');
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
