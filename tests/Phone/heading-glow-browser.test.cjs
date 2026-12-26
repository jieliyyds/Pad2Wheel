// Actual browser compositor on a deterministic static visual fixture; active
// touch/motion safety is independently covered by modern-hud-browser.
const {chromium}=require('playwright'),fs=require('fs'),assert=require('assert/strict');
const path=require('path');
const html=fs.readFileSync(path.join(__dirname,'../../desktop-v1/Phone/index.html'),'utf8');
const shots=process.env.PHONE_GLOW_SHOTS;if(shots)fs.mkdirSync(shots,{recursive:true});
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.CHROMIUM_PATH,headless:true,args:['--no-sandbox']});
 try{
  let count=0;
  for(const [w,h] of [[915,330],[844,390],[667,320],[1024,768]]){
   const page=await browser.newPage({viewport:{width:w,height:h},hasTouch:true,isMobile:true,deviceScaleFactor:1,reducedMotion:'reduce'});
   await page.route('https://127.0.0.1:38671/',r=>r.fulfill({contentType:'text/html',body:html}));
   await page.goto('https://127.0.0.1:38671/');
   // This is explicitly a visual fixture, not a physical/connected driver.
   await page.evaluate(()=>{
     $('join').hidden=true;$('cockpit').hidden=true;$('dial').hidden=false;
     $('touch-cockpit').hidden=false;document.documentElement.classList.add('touch-driving');
     $('touch-cockpit').dataset.live='true';$('touch-cockpit').dataset.ready='true';$('touch-badge').textContent='输出中';
     $('touch-angle').textContent='-0.8°';$('touch-status').textContent='转向及触控已就绪';$('touch-diag').textContent='59 Hz · 往返 8 ms';
     $('touch-style').hidden=false;$('touch-center').hidden=false;$('touch-haptics').hidden=false;
     $('touch-style').textContent='滑动';$('touch-haptics').textContent='震动关';
     $('touch-range').hidden=false;$('touch-brake').style.visibility=$('touch-gas').style.visibility='visible';$('touch-keys').hidden=false;
     paintHudHeading(-.8,90);paintHudTelemetry(null);
   });
   const geom=()=>page.evaluate(()=>['touch-aim','touch-brake','touch-gas','touch-keys','touch-style','touch-center','touch-haptics'].map(id=>{let r=$(id).getBoundingClientRect();return [id,r.x,r.y,r.width,r.height]}));
   const initial=await geom();
   for(const theme of ['apex-dark','mono-dark','classic-dark','apex-light','mono-light','classic-light']){
    await page.evaluate(t=>applyPhoneTheme(t),theme);
    assert.deepEqual(await geom(),initial);
    const c=await page.evaluate(()=>[getComputedStyle($('touch-aim'),'::before').maskImage,getComputedStyle($('touch-aim'),'::after').maskImage]);
    assert.ok(c.every(x=>x.includes('radial-gradient')&&x.includes('closest-side')),JSON.stringify(c));
    const actual=await page.screenshot();
    if(w===915&&shots){fs.writeFileSync(path.join(shots,'glow-'+theme+'-after.png'),actual);
      const style=await page.addStyleTag({content:'#touch-aim::before,#touch-aim::after{-webkit-mask-image:none!important;mask-image:none!important}'});
      await page.screenshot({path:path.join(shots,'glow-'+theme+'-before.png')});await style.evaluate(el=>el.remove());
      assert.deepEqual(await geom(),initial,'mask has no layout authority');
    }
    count++;
   }
   console.log('mask visual '+w+'x'+h,JSON.stringify(initial[0]));
   await page.close();
  }
  console.log('PASS '+count+' real Chromium theme/size renders, no changes to layout boxes and continuous edge masks on both light fields');
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
