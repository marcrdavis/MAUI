// Native dialog lifecycle and production shared scroll resets in Edge; no MOVEit calls.
'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os'),http=require('node:http');
const {spawn}=require('node:child_process');
const stopBrowser=require('./rename-browser-cleanup.cjs');
const root=path.resolve(__dirname,'../..'),read=file=>fs.readFileSync(path.join(root,file),'utf8');
const output=path.join(root,'TestResults/ModalScroll');fs.mkdirSync(output,{recursive:true});
const candidates=[process.env.MAUI_BROWSER_EXECUTABLE,process.env['ProgramFiles(x86)']&&path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe'),process.env.ProgramFiles&&path.join(process.env.ProgramFiles,'Microsoft/Edge/Application/msedge.exe'),'/usr/bin/chromium'];
const executable=candidates.find(file=>file&&fs.existsSync(file));
assert.match(read('Views/Shared/_Layout.cshtml'),/src="~\/js\/modal-ui.js"/,'Shared behavior is loaded by the application layout');
const shared=read('wwwroot/js/modal-ui.js');new(require('node:vm').Script)(shared);
const rows=Array.from({length:80},(_,i)=>`<div style="height:30px">File or option ${i+1}</div>`).join('');
const html=`<!doctype html><html data-theme="light"><head><meta charset="utf-8"><style>${read('wwwroot/css/site.css')}
body{min-width:0;min-height:2400px}dialog.scroll-fixture{padding:16px;width:min(540px,calc(100vw - 40px));max-height:90vh;overflow-y:auto}
.scroll-fixture .scroll-surface{height:110px;max-height:110px;min-height:0;overflow-y:auto;flex:none}.scroll-fixture [hidden]{display:none!important}
.scroll-fixture textarea{width:90%;height:90px}.scroll-fixture .horizontal{width:180px;height:30px;overflow:auto}.wide{width:1000px}
</style></head><body><button id="pageFocus">Page</button>
<dialog id="modal" class="settings-dialog scroll-fixture"><button id="modalFocus" autofocus>Modal heading</button>
<div id="list" class="settings-body scroll-surface">${rows}</div><div id="second" class="table-scroll scroll-surface">${rows}</div>
<section id="tabPanel" hidden><div id="tab" class="host-editor-workspace scroll-surface">${rows}</div></section>
<section id="asyncPanel" hidden><div id="asyncList" class="scroll-surface">${rows}</div></section>
<textarea id="code">${Array.from({length:80},(_,i)=>'Script line '+i).join('\n')}</textarea>
<div id="horizontal" class="horizontal"><div class="wide">Wide row</div></div><div id="additions"></div>
<dialog id="child" class="scroll-fixture"><button autofocus>Child heading</button><div id="childList" class="scroll-surface">${rows}</div></dialog>
</dialog><dialog id="rootModal" class="scroll-fixture" style="height:240px"><button autofocus>Root heading</button>${rows}</dialog>
<script>
window.errors=[];window.addEventListener('error',e=>errors.push(e.message));window.addEventListener('unhandledrejection',e=>errors.push(String(e.reason)));
window.byId=id=>document.getElementById(id);window.dialog=byId('modal');window.list=byId('list');window.second=byId('second');
window.settle=()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)));
window.scrollToMiddle=(...ids)=>ids.forEach(id=>byId(id).scrollTop=600);
window.positions=(...ids)=>ids.map(id=>byId(id).scrollTop);
window.loadShared=()=>new Promise((resolve,reject)=>{const script=document.createElement('script');script.src='/modal-ui.js';script.onload=resolve;script.onerror=reject;document.head.append(script);});
window.ready=true;
</script></body></html>`;
for(const [,script]of html.matchAll(/<script>([\s\S]*?)<\/script>/g))new(require('node:vm').Script)(script);
if(process.argv.includes('--syntax-only')){console.log('PASS shared modal scroll browser fixture syntax');process.exit(0);}
assert.ok(executable,'Edge or Chromium is required');
const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'maui-modal-scroll-'));
let browser, socket, server;
let requestId = 0;
const pending = new Map();
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
async function command(method, params = {}) {
    const id = ++requestId;
    const result = new Promise((resolve, reject) => {
        const timer = setTimeout(() => { pending.delete(id); reject(new Error('CDP timeout: ' + method)); }, 15000);
        pending.set(id, { resolve, reject, timer });
    });
    socket.send(JSON.stringify({ id, method, params }));
    return await result;
}
async function evaluate(expression) {
    // CDP retains global lexical declarations; each command needs its own block scope.
    const result = await command('Runtime.evaluate', { expression: expression.includes('await ') ? '(async()=>{' + expression + '})()' : '{' + expression + '}', awaitPromise: true, returnByValue: true });
    if (result.exceptionDetails) throw new Error(JSON.stringify(result.exceptionDetails));
    return result.result.value;
}
async function screenshot(name) {
    const image = await command('Page.captureScreenshot', { format: 'png' });
    fs.writeFileSync(path.join(output, name + '.png'), Buffer.from(image.data, 'base64'));
}
(async () => {
    server = http.createServer((request, response) => { const script=request.url==='/modal-ui.js';response.setHeader('Content-Type',script?'text/javascript':'text/html; charset=utf-8');response.end(script?shared:html); });
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    browser = spawn(executable, ['--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check',
        '--no-sandbox', '--remote-debugging-port=0', '--remote-allow-origins=*', '--user-data-dir=' + profile, 'about:blank'], { stdio: 'ignore' });
    let launchError;
    browser.on('error', error => { launchError = error; });
    const portFile = path.join(profile, 'DevToolsActivePort');
    let port = '';
    for (let attempt = 0; attempt < 200 && !port; attempt++) {
        if (launchError) throw launchError;
        if (browser.exitCode !== null) throw new Error('Browser exited before CDP became available');
        try {
            const candidate = fs.readFileSync(portFile, 'utf8').split(/\r?\n/)[0];
            if (/^\d+$/.test(candidate) && Number(candidate) > 0 && Number(candidate) <= 65535) port = candidate;
        } catch (error) {
            if (!['ENOENT','EBUSY','EACCES'].includes(error.code)) throw error;
        }
        if (!port) await pause(100);
    }
    assert.ok(port, 'Browser CDP startup timed out');
    const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
    socket = new WebSocket(targets.find(target => target.type === 'page').webSocketDebuggerUrl);
    await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once: true }); socket.addEventListener('error', reject, { once: true }); });
    socket.addEventListener('message', event => {
        const message = JSON.parse(event.data), task = pending.get(message.id);
        if (!task) return;
        pending.delete(message.id); clearTimeout(task.timer);
        if (message.error) task.reject(new Error(JSON.stringify(message.error))); else task.resolve(message.result);
    });
    await command('Page.enable');
    await command('Page.navigate', { url: `http://127.0.0.1:${server.address().port}/` });




    async function until(expression,label){for(let i=0;i<100;i++){if(await evaluate(expression))return;await pause(30);}throw new Error('Timed out: '+label);}
    await until('window.ready','fixture ready');
    let checks=0;const check=async(expression,expected,label)=>{assert.deepEqual(await evaluate(expression),expected,label);checks++;};
    // Reproduce native retention before installing the production shared handler.
    await evaluate(`dialog.showModal();await settle();scrollToMiddle('list','second');dialog.close();await settle();dialog.showModal();await settle();`);
    await check(`positions('list','second').every(p=>p>0)`,true,'Native dialog reopens with the previous inner scroll offsets');
    await evaluate(`dialog.close();await settle();await loadShared();`);
    for(const theme of ['light','dark'])for(const width of [1400,400]){
        await command('Emulation.setDeviceMetricsOverride',{width,height:900,deviceScaleFactor:1,mobile:false});
        await evaluate(`document.documentElement.dataset.theme='${theme}';dialog.showModal();await settle();`);
        await check(`positions('list','second','code')`,[0,0,0],'Reopening resets every visible vertical scroll surface');
        await evaluate(`scrollToMiddle('list','second','code');byId('horizontal').scrollLeft=300;window.keptHorizontal=byId('horizontal').scrollLeft;`);
        await check(`positions('list','second','code').every(p=>p>0)`,true,'Lists and code areas remain scrollable');
        await evaluate(`list.append(document.createElement('div'));list.classList.add('edited');window.MauiModalUI.showError('Correct this value',dialog);await settle();`);
        await check(`positions('list','second','code').every(p=>p>0)`,true,'Rendering, class changes and validation preserve scrolling during an opening');
        await check(`byId('horizontal').scrollLeft===keptHorizontal`,true,'Horizontal scrolling is preserved');
        await screenshot(theme+'-'+width);
        await evaluate(`dialog.close();await settle();`);
    }
    // Hidden panels retain browser offsets too; reset only on their first visit in a new opening.
    await evaluate(`dialog.showModal();byId('tabPanel').hidden=false;byId('asyncPanel').hidden=false;await settle();scrollToMiddle('tab','asyncList');byId('tabPanel').hidden=true;byId('asyncPanel').hidden=true;dialog.close();await settle();dialog.showModal();await settle();scrollToMiddle('list');byId('tabPanel').hidden=false;await settle();`);
    await check(`byId('tab').scrollTop`,0,'Previously hidden tab starts at top on its first visit after reopening');
    await check(`list.scrollTop>0`,true,'Showing a tab does not move an already visited surface');
    await evaluate(`scrollToMiddle('tab');byId('tabPanel').hidden=true;await settle();byId('tabPanel').hidden=false;await settle();`);
    await check(`byId('tab').scrollTop>0`,true,'Returning to a tab during the same opening preserves user position');
    await evaluate(`await new Promise(resolve=>setTimeout(()=>{byId('asyncPanel').hidden=false;resolve();},25));await settle();`);
    await check(`byId('asyncList').scrollTop`,0,'Asynchronously revealed body starts at top');
    await evaluate(`scrollToMiddle('asyncList');byId('asyncList').replaceChildren(...Array.from({length:100},()=>{const row=document.createElement('div');row.style.height='30px';return row;}));await settle();`);
    await check(`byId('asyncList').scrollTop>0`,true,'Refreshing visible rows retains user scroll');
    // Native close events are queued: a rapid reopen must own its own reset state.
    await evaluate(`dialog.close();dialog.showModal();await settle();scrollToMiddle('list');await settle();`);
    await check(`list.scrollTop>0`,true,'A stale close event cannot reset or detach the new opening');
    await evaluate(`byId('asyncPanel').hidden=true;dialog.close();dialog.showModal();dialog.close();dialog.showModal();await settle();scrollToMiddle('list');byId('asyncPanel').hidden=false;await settle();`);
    await check(`byId('asyncList').scrollTop`,0,'Rapid reopen still resets a later revealed panel');
    await check(`list.scrollTop>0`,true,'Old opening work does not move the current list');
    // Nested modal and background positions are independent.
    await evaluate(`window.scrollTo(0,400);window.pageOffset=scrollY;window.parentOffset=list.scrollTop;byId('child').showModal();await settle();scrollToMiddle('childList');byId('child').close();await settle();byId('child').showModal();await settle();`);
    await check(`byId('childList').scrollTop`,0,'Child dialog resets its own list');
    await check(`list.scrollTop===parentOffset&&scrollY===pageOffset`,true,'Child dialog leaves parent and background scrolling unchanged');
    await evaluate(`byId('child').close();await settle();dialog.close();await settle();`);
    // The dialog itself can be the scroll surface; show() uses the same shared path.
    await evaluate(`byId('rootModal').showModal();await settle();scrollToMiddle('rootModal');`);
    await check(`byId('rootModal').scrollTop>0`,true,'Root dialog has a real vertical scrollbar');
    await evaluate(`byId('rootModal').close();await settle();byId('rootModal').showModal();await settle();`);
    await check(`byId('rootModal').scrollTop`,0,'Root dialog scroll resets');
    await evaluate(`byId('rootModal').close();await settle();dialog.show();await settle();`);
    await check(`positions('list','second')`,[0,0],'Non-modal show also resets the opening');
    await evaluate(`dialog.close();await settle();`);
    // Dynamic dialogs need no per-feature registration; focus, caret, contents and x offset survive.
    await evaluate(`window.dynamic=document.createElement('dialog');dynamic.className='scroll-fixture';dynamic.innerHTML='<button autofocus>Dynamic</button><div class="scroll-surface" id="dynamicList">'+list.innerHTML+'</div>';document.body.append(dynamic);dynamic.showModal();await settle();scrollToMiddle('dynamicList');dynamic.close();await settle();dynamic.showModal();await settle();`);
    await check(`byId('dynamicList').scrollTop`,0,'Dynamically created dialog resets');
    await evaluate(`dynamic.close();dynamic.remove();dialog.showModal();await settle();byId('code').value='unchanged\\n'.repeat(100);byId('code').setSelectionRange(10,20);window.textBefore=byId('code').value;window.focusBefore=document.activeElement;scrollToMiddle('code');dialog.close();dialog.showModal();await settle();`);
    await check(`byId('code').value===textBefore&&byId('code').selectionStart===10&&byId('code').selectionEnd===20`,true,'Reset does not change editor contents or selection');
    await check(`document.activeElement===byId('modalFocus')`,true,'Native autofocus is retained');
    await check(`byId('code').scrollTop`,0,'Code editor returns to top without changing selection');
    await evaluate(`dialog.close();await settle();window.cancelOpen=e=>e.preventDefault();dialog.addEventListener('beforetoggle',cancelOpen,{once:true});dialog.showModal();await settle();`);
    await check(`dialog.open`,false,'Canceled opening remains closed');
    await evaluate(`dialog.showModal();await settle();scrollToMiddle('list');await settle();`);
    await check(`list.scrollTop>0`,true,'Canceled opening cannot disturb the next session');
    await check('errors',[],'No browser errors');
    const result={result:'PASS',checks};fs.writeFileSync(path.join(output,'results.json'),JSON.stringify(result,null,2));console.log('Shared modal scroll: '+JSON.stringify(result));
})().catch(async error=>{console.error(error);try{if(socket){console.error(await evaluate('({ready:window.ready,errors,positions:positions("list","second")})'));await screenshot('FAILED');}}catch{}process.exitCode=1;}).finally(()=>{
 socket?.close();stopBrowser(browser);
 server?.close();for(const task of pending.values()){clearTimeout(task.timer);task.reject(new Error('Browser closed'));}try{fs.rmSync(profile,{recursive:true,force:true});}catch{}
});
