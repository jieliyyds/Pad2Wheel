// Real embedded page + authenticated TLS/WSS + actual FH4-format UDP.
// No physical motor, game, driver or phone; the browser API is a spy.
const {chromium}=require('playwright');
const {spawn}=require('node:child_process');
const {createInterface}=require('node:readline');
const {once}=require('node:events');
const assert=require('node:assert/strict');
const path=require('node:path');
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH||undefined,headless:true,args:['--no-sandbox']});
 try{
  for(const full of [false,true]){
   const app=spawn('dotnet',[process.env.PHONE_TEST_BIN||path.join(__dirname,'bin/Release/net10.0/PhoneTests.dll'),
      full?'--browser-fixture-phone-haptics-off-full':'--browser-fixture-phone-haptics-off-dashboard'],{stdio:['pipe','pipe','inherit']});
   const lines=createInterface({input:app.stdout}),exited=once(app,'exit');let page;
   try{
    const [link]=await Promise.race([once(lines,'line'),exited.then(()=>{throw Error('production-off fixture exited')})]);
    assert(/^https:\/\/127\.0\.0\.1:38671\/#/.test(link));
    page=await browser.newPage({hasTouch:true,isMobile:true,viewport:{width:844,height:390},ignoreHTTPSErrors:true,
      userAgent:'Mozilla/5.0 (Linux; Android 14; Pixel 7) AppleWebKit/537.36 Chrome/151.0.0.0 Mobile Safari/537.36'});
    const errors=[];page.on('pageerror',e=>errors.push(e.message));
    await page.addInitScript(()=>{
     window.vibrations=[];window.phoneFrames=[];window.phoneAuth=null;window.phoneStatus=null;window.closes=0;
     const Native=window.WebSocket;
     window.WebSocket=class extends Native{
      constructor(url){super(url);this.addEventListener('message',e=>{try{const m=JSON.parse(e.data);if(m.key)phoneAuth=m;else phoneStatus=m}catch{}});this.addEventListener('close',()=>closes++)}
      send(raw){try{const m=JSON.parse(raw);if(Array.isArray(m))phoneFrames.push(m)}catch{}return super.send(raw)}
     };
     Object.defineProperty(navigator,'vibrate',{value:n=>{vibrations.push(n);return true},configurable:true});
     Object.defineProperty(window,'DeviceMotionEvent',{value:{requestPermission:async()=>'granted'}});
     setInterval(()=>{const e=new Event('devicemotion');Object.assign(e,{rotationRate:{alpha:0,beta:0,gamma:0},accelerationIncludingGravity:{x:9.81,y:0,z:0}});window.dispatchEvent(e)},16);
    });
    async function noButtons(){assert.equal(await page.locator('#haptic-toggle').isVisible(),false);assert.equal(await page.locator('#touch-haptics').isVisible(),false);}
    await page.goto(link);await noButtons();await page.locator('#connect').tap();
    await page.waitForFunction(()=>active&&phoneStatus?.echo>0);
    assert.equal(await page.evaluate(()=>phoneAuth.haptics),false,'actual controller denies optional capability');
    assert.equal(await page.evaluate(()=>phoneAuth.steering),full);
    assert.equal(await page.evaluate(()=>phoneAuth.dashboard),true);
    await noButtons();
    if(full){
     await page.waitForFunction(()=>!$('touch-center').disabled);await page.locator('#touch-center').tap();
     await page.waitForFunction(()=>$('touch-cockpit').dataset.live==='true');
    }
    // Even a forged legacy request delivered on the authenticated socket
    // is ignored; the UI's own hidden buttons must not send one or vibrate.
    await page.evaluate(()=>{$('haptic-toggle').click();$('touch-haptics').click();ws.send(JSON.stringify([echo,3,1,1]));ws.send(JSON.stringify([echo,3,1,2,1,1,0,1,1,0,0,0,0]))});
    app.stdin.write('data-on\n');
    await page.waitForFunction(()=>phoneStatus?.race?.state==='live'&&phoneStatus.haptics===null);
    app.stdin.write('gear 4\n');await page.waitForFunction(()=>phoneStatus?.race?.gear===4);
    assert.equal(await page.locator(full?'#touch-live-gear':'#gear').textContent(),'4');
    assert.equal(await page.locator(full?'#touch-live-speed':'#speed').textContent(),'72');
    if(full){
     assert.equal(await page.locator('#touch-style').textContent(),'滑动');
     const cdp=await page.context().newCDPSession(page),r=await page.locator('#touch-gas .touch-pedal-meter').boundingBox();
     const y=Math.round(r.y+r.height/2),id=1,x=Math.round(r.x+r.width/2),gas=Math.round(255*(r.y+r.height-y)/r.height);
     await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x,y,id}]});
     await page.waitForFunction(v=>phoneFrames.filter(m=>m[1]===2&&m.length===6).at(-1)?.[3]===v,gas);
     app.stdin.write('theme mono-light\n');await page.waitForFunction(()=>document.documentElement.dataset.phoneTheme==='mono-light');
     assert.equal(await page.evaluate(()=>phoneFrames.filter(m=>m[1]===2&&m.length===6).at(-1)?.[3]),gas,'theme does not change held default sliding input');
     await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
     await page.waitForFunction(()=>phoneFrames.filter(m=>m[1]===2&&m.length===6).at(-1)?.[3]===0);
    }
    await noButtons();
    assert.deepEqual(await page.evaluate(()=>vibrations),[],'no production browser motor API call at all');
    assert.deepEqual(await page.evaluate(()=>phoneFrames.filter(m=>m[1]===3&&(m.length===4||m.length===13)).map(m=>m.length)),[4,13], 'only deliberately forged haptic packets, no UI request');
    assert.equal(await page.evaluate(()=>closes),0);assert.deepEqual(errors,[]);
    console.log('PASS: actual default-off '+(full?'phone full control':'read-only dashboard')+' browser, hidden haptic UI, zero motor API, denied forged packets, live FH4 telemetry'+(full?', default sliding and held theme/release':''));
   }finally{if(page)await page.close();app.stdin.end('quit\n');lines.close();await exited;}
  }
 }finally{await browser.close()}
})().catch(e=>{console.error(e.message.replace(/#[a-fA-F0-9]{32}/g,'#redacted'));process.exitCode=1});
