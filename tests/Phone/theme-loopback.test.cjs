// Actual embedded client + TLS/WSS + source fixture. No physical hardware.
// Only the browser motion sensor and drive-session pad are deterministic.
const {chromium}=require('playwright');
const {spawn}=require('node:child_process');
const {createInterface}=require('node:readline');
const {once}=require('node:events');
const assert=require('node:assert/strict');
const path=require('node:path');
const themes=['mono-dark','classic-dark','apex-light','mono-light','classic-light','apex-dark'];
(async()=>{
  const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH||undefined,headless:true,args:['--no-sandbox']});
  try{
    for(const mode of ['--browser-fixture','--browser-fixture-steering-only','--browser-fixture-theme-touch']){
      const full=mode.endsWith('theme-touch');
      const app=spawn('dotnet',[process.env.PHONE_TEST_BIN||path.join(__dirname,'bin/Release/net10.0/PhoneTests.dll'),mode],{stdio:['pipe','pipe','inherit']});
      const lines=createInterface({input:app.stdout});const exited=once(app,'exit');
      let page;
      try{
        const [link]=await Promise.race([once(lines,'line'),exited.then(()=>{throw Error('theme fixture ended before connection')})]);
        assert(/^https:\/\/127\.0\.0\.1:38671\/#/.test(link));
        page=await browser.newPage({hasTouch:true,isMobile:true,viewport:{width:844,height:390},ignoreHTTPSErrors:true});
        const faults=[];page.on('pageerror',e=>faults.push(e.message));
        await page.addInitScript(()=>{
          window.themeSocketCount=0;window.themeSocketClosed=0;window.themePackets=[];
          const NativeSocket=window.WebSocket;
          window.WebSocket=class extends NativeSocket{
            constructor(url){super(url);window.themeSocketCount++;this.addEventListener('close',()=>window.themeSocketClosed++);}
            send(data){try{const x=JSON.parse(data);if(Array.isArray(x))window.themePackets.push(x);}catch{};return super.send(data);}
          };
          Object.defineProperty(window,'DeviceMotionEvent',{value:{requestPermission:async()=> 'granted'}});
          setInterval(()=>{
            const e=new Event('devicemotion');Object.assign(e,{rotationRate:{alpha:0,beta:0,gamma:0},accelerationIncludingGravity:{x:9.81,y:0,z:0}});window.dispatchEvent(e);
          },16);
        });
        await page.goto(link);await page.locator('#connect').tap();
        await page.waitForFunction(()=>active&&echo>0&&document.documentElement.dataset.phoneTheme==='apex-dark');
        let cdp, start, heldGas;
        if(full){
          await page.waitForFunction(()=>!document.querySelector('#touch-center').disabled);
          await page.locator('#touch-center').tap();
          await page.waitForFunction(()=>document.querySelector('#touch-cockpit').dataset.ready==='true');
          cdp=await page.context().newCDPSession(page);
          const r=await page.locator('#touch-gas .touch-pedal-meter').boundingBox();
          assert.equal(await page.locator('#touch-style').textContent(),'滑动','default slider in actual embedded WSS');
          const y=Math.round(r.y+r.height/2);
          heldGas=Math.round(255*(r.y+r.height-y)/r.height);
          assert.ok(heldGas>0&&heldGas<255);
          await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x:Math.round(r.x+r.width/2),y,id:1}]});
          await page.waitForFunction(v=>themePackets.filter(x=>x.length===6&&x[1]===2).at(-1)?.[3]===v,heldGas);
          start=await page.evaluate(()=>themePackets.filter(x=>x.length===6&&x[1]===2).length);
        }
        for(const theme of themes){
          app.stdin.write('theme '+theme+'\n');
          await page.waitForFunction(k=>document.documentElement.dataset.phoneTheme===k,theme);
          assert.deepEqual(await page.evaluate(()=>[themeSocketCount,themeSocketClosed,active]),[1,0,true]);
          if(full)assert.equal(await page.evaluate(()=>themePackets.filter(x=>x.length===6&&x[1]===2).at(-1)?.[3]),heldGas,
            'held pedal is not released or reconnected by appearance');
        }
        app.stdin.write('theme invalid-color\n');await page.waitForTimeout(150);
        assert.equal(await page.locator('html').getAttribute('data-phone-theme'),'apex-dark');
        if(full){
          const during=await page.evaluate(n=>themePackets.filter(x=>x.length===6&&x[1]===2).slice(n),start);
          assert.ok(during.length>3&&during.every(x=>x[3]===heldGas),'all pedal snapshots stay held across palette changes');
          for(let i=1;i<during.length;i++)assert.equal(during[i][2],during[i-1][2]+1,'touch sequence is not reset by palette');
          await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
          await page.waitForFunction(()=>themePackets.filter(x=>x.length===6&&x[1]===2).at(-1)?.[3]===0);
        }
        assert.deepEqual(faults,[]);
        console.log('PASS: actual same-socket six desktop-theme statuses parsed by embedded browser '+mode+(full?' with held pedal, strict sequence and release':'')+'; invalid key ignored');
      }finally{if(page)await page.close();app.stdin.end('quit\n');lines.close();await exited;}
    }
  }finally{await browser.close()}
})().catch(e=>{console.error(e.message.replace(/#[a-fA-F0-9]{32}/g,'#redacted'));process.exitCode=1});
