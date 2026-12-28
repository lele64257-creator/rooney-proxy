// Offline interaction smoke test, with no browser or network required.
const vm = require('node:vm'),assert=require('node:assert/strict')
const html=require('node:fs').readFileSync('index.html','utf8')
const elements={}
const document={querySelector(key){return elements[key]??={showModal(){this.open=true},close(){this.open=false}}}}
const ctx=vm.createContext({document,window:{scrollTo(){}}})
const run=code=>vm.runInContext(code,ctx)
run(html.split('<script>')[1].split('</script>')[0])
run('go(1);node=4;go(0);on=!on;render()')
assert.match(elements.main.innerHTML,/PureIP/)
assert.match(elements.main.innerHTML,/已连接/)
run('go(2);home=1;render();buy(4)')
elements.dialog.close()
assert.equal(run('orders.length'),0)
run('buy(4);pay=1;buy(4)')
elements['#submit'].onclick()
assert.match(elements.main.innerHTML,/支付宝 · ¥28.80/)
assert.equal(run('orders.length'),1)
console.log('PASS')
run('on=false;go(4)')
assert.match(elements.main.innerHTML,/内置分流规则/)
for(const [id,value] of Object.entries({domain:'example.org',kind:'DOMAIN-SUFFIX',policy:'DIRECT'}))elements['#'+id]={value}
run("addRule();setPerfect('github','PROXY')")
assert.equal(run('prefs.rules[0]'),'DOMAIN-SUFFIX,example.org,DIRECT')
assert.equal(run('prefs.perfect[0]'),'github,PROXY')
run("go(5);toggle('silent',true);go(0)")
assert.equal(run('prefs.silent'),true)
assert.match(elements.main.innerHTML,/changeMode\(1\)/)
assert.match(elements.main.innerHTML,/TUN/)
for(let i=0;i<6;i++){
 run('go('+i+')')
 for(const match of elements.main.innerHTML.matchAll(/on(?:change|click)="([^"]*)"/g))new Function(match[1])
}
console.log('PASS settings, rules, handlers')
let receive,sent
const native=vm.createContext({document:{...document,querySelectorAll:()=>[]},window:{chrome:{webview:{postMessage:m=>sent=m,addEventListener:(_,fn)=>receive=fn}},scrollTo(){}}})
vm.runInContext(html.split('<script>')[1].split('</script>')[0],native)
assert.match(elements.main.innerHTML,/登录账号/)
receive({data:{prefs:{node:0,mode:0},account:{email:'sample@example.invalid',balances:[],usage:{total:2**30,used:0}},nodes:[['DMIT','vless']],busy:false,on:false,message:''}})
for(const page of [0,1,2,3]){
 vm.runInContext('go('+page+')',native)
 assert.doesNotMatch(elements.main.innerHTML,/模拟购买|demo@example|DMIT|primary|store|\.win|19\.90/i)
 if(page===1)assert.match(elements.main.innerHTML,/USA2/)
 if(page===2){
  assert.equal(sent[0],'shop')
  assert.equal(vm.runInContext('page',native),2)
  vm.runInContext('go(3)',native);assert.equal(sent[0],'leavePortal')
  vm.runInContext("busy=false;send('orders');go(3);busy=false",native)
  assert.equal(sent[0],'leavePortal')
 }
 if(page===3)assert.match(elements.main.innerHTML,/sample@example.invalid/)
}
console.log('PASS account, authenticated store, hidden routing')
vm.runInContext('go(0)',native)
assert.match(elements.main.innerHTML,/全局代理.*TUN 模式.*class="power-wrap"/)
vm.runInContext('prefs.perfect=[];prefs.rules=[];go(4)',native)
assert.match(elements.main.innerHTML,/跟随后续规则/)
vm.runInContext('go(5)',native)
assert.match(elements.main.innerHTML,/IPv6 双栈/)
console.log('PASS TUN placement, rule label and IPv6 setting')

elements['#mixedPort']={value:'7890'}
vm.runInContext('setPort()',native)
assert.equal(sent[0],'setPort');assert.equal(sent[1],'7890')
receive({data:{prefs:{node:0,mode:0,port:7890},account:{balances:[]},nodes:[],busy:false,on:false,message:'混合端口已保存'}})
vm.runInContext('editPort();setPort(true)',native)
assert.equal(sent[0],'probePort')
assert.match(elements.dialog.innerHTML,/恢复默认 7897/)
elements.dialog.close()
receive({data:{prefs:{node:0,mode:0,port:7890},account:{balances:[]},nodes:[],busy:false,on:false,message:'订阅下载失败 · <test>'}})
assert.match(elements.main.innerHTML,/role="alert".*&lt;test&gt;.*重新同步/)
vm.runInContext("busy=false;go(0)",native)
assert.match(elements.main.innerHTML,/127.0.0.1:7890/)
console.log('PASS mixed port and shop navigation')
assert.match(vm.runInContext("usage('t',40,10)",native),/width:25%/)
assert.match(vm.runInContext("usage('t',0,0)",native),/width:0%/)
console.log('PASS usage card')

// Exercise the same-origin session fetch without a live user or password.
async function testSessionFetch(){
 const source=require('node:fs').readFileSync(__dirname+'/Account.cs','utf8')
 const js=source.split('const string SessionFetch=@"')[1].split('";')[0]
 const origin='https://example.invalid'
 for(const code of [200,401,403,503,0]){
  let count=0
  const ctx=vm.createContext({window:{},location:{origin,pathname:'/login'},ORIGIN:origin,ENDPOINT:'me',
   fetch:async (url,options)=>{
    count++
    assert.equal(url,'/api/me')
    assert.equal(options.credentials,'same-origin')
    assert.equal(options.redirect,'error')
    assert.equal(options.cache,'no-store')
    if(!code)throw Error('network')
    return {ok:code===200,status:code,text:async()=>'{"email":"sample@example.invalid"}'}
   }})
  assert.equal(vm.runInContext(js,ctx),true)
  await new Promise(resolve=>setImmediate(resolve))
  assert.equal(ctx.window.__rpResult.status,code)
  if(code===200)assert.equal(ctx.window.__rpResult.body.email,'sample@example.invalid')
  ctx.location.origin='https://other.invalid'
  assert.equal(vm.runInContext(js,ctx),false)
  assert.equal(count,1)
 }
 let request
 const anonymous=vm.createContext({window:{},location:{origin,pathname:'/login'},ORIGIN:origin,ENDPOINT:'client-version',
  fetch:async(url,opts)=>{request={url,opts};return {ok:true,status:200,text:async()=>'{"rooney":{"version":"0.3.8","size":12345}}'}}
 })
 assert.equal(vm.runInContext(js,anonymous),true)
 await new Promise(resolve=>setImmediate(resolve))
 assert.equal(request.url,'/api/client-version')
 assert.equal(request.opts.credentials,'omit')
 assert.equal(anonymous.window.__rpResult.body.rooney.version,'0.3.8')
 console.log('PASS anonymous version query')
 console.log('PASS session GET, origin, 401/403/503 and interrupted response')
}
testSessionFetch().catch(error=>{console.error(error);process.exitCode=1})

receive({data:{prefs:{node:0,mode:0},account:{balances:[]},nodes:[],busy:false,on:false,resuming:true,message:'等待验证'}})
assert.match(elements.main.innerHTML,/取消自动重连/)
vm.runInContext("send('cancelResume')",native)
assert.equal(sent[0],'cancelResume')
console.log('PASS cancel automatic reconnect')

const shopSource=require('node:fs').readFileSync('Shop.cs','utf8')
assert.doesNotMatch(shopSource,/new WebView2|NavigateToString|dashboard\/(orders|plans)/)
assert.doesNotMatch(require('node:fs').readFileSync('Account.cs','utf8'),/dashboard\/(orders|plans)/)
for(const path of ['catalog','purchase','traffic/purchase','orders/report','orders/cancel'])assert.ok(shopSource.includes('"'+path+'"'))
console.log('PASS native shop routing')

// Connected users can toggle access modes through the same native dispatch as the tray.
vm.runInContext('busy=false;on=true;toggle("tun",false)',native)
assert.deepEqual(Array.from(sent),['tun','false'])
vm.runInContext('busy=false;on=true;toggle("systemProxy",true)',native)
assert.deepEqual(Array.from(sent),['systemProxy','true'])
vm.runInContext('page=5;prefs.systemProxy=true;render()',native)
assert.match(elements.main.innerHTML,/systemProxyToggle/)
assert.match(elements.main.innerHTML,/连接后将浏览器/)
console.log('PASS live native system proxy and TUN commands')

// Real host messages drive latency rendering and switching while connected.
receive({data:{prefs:{node:0,mode:0},account:{balances:[]},nodes:[['fast','vless'],['dead','hysteria2'],['pending','vless']],delays:[0,-1,null],busy:false,on:true,message:''}})
vm.runInContext('go(1)',native)
assert.match(elements.main.innerHTML,/0 ms/)
assert.match(elements.main.innerHTML,/latency-timeout.*timeout/)
assert.match(elements.main.innerHTML,/未测速/)
assert.match(elements.main.innerHTML,/全部测速/)
vm.runInContext('choose(1)',native)
assert.deepEqual(Array.from(sent),['selectNode','1'])
vm.runInContext('busy=false;changeMode(1)',native)
assert.deepEqual(Array.from(sent),['setMode','1'])
vm.runInContext('busy=false;testNodes(2)',native)
assert.deepEqual(Array.from(sent),['testNodes','2'])
vm.runInContext('busy=false;testNodes()',native)
assert.deepEqual(Array.from(sent),['testNodes','all'])
receive({data:{prefs:{node:0,mode:0},account:{balances:[]},nodes:[['<unsafe>','vless']],delays:[23],busy:true,testing:true,on:true,message:'正在测速'}})
assert.match(elements.main.innerHTML,/停止测速/)
assert.match(elements.main.innerHTML,/&lt;unsafe&gt;/)
vm.runInContext('cancelTest()',native)
assert.deepEqual(Array.from(sent),['cancelTest',''])
vm.runInContext('choose(0)',native)
assert.deepEqual(Array.from(sent),['cancelTest',''])
console.log('PASS real latency states, live selection, batch/single test and cancellation')
// Basic diagnostics stay accessible during a connection, and badges do not imply every node is US.
receive({data:{prefs:{node:0,mode:0,port:7897,systemProxy:true},account:{balances:[]},nodes:[['Tokyo','vless']],busy:false,on:true,message:''}})
vm.runInContext('page=1;render()',native)
assert.doesNotMatch(elements.main.innerHTML,/>US<\/span>/)
vm.runInContext('page=5;render()',native)
assert.match(elements.main.innerHTML,/id="diagnostics"/)
console.log('PASS basic diagnostics and generic node badge')

// Log updates must not replace account state or toggle the busy operation state.
vm.runInContext('busy=false;go(6)',native)
assert.deepEqual(Array.from(sent),['logs',''])
receive({data:{kind:'logs',lines:['test <unsafe>','core ready']}})
assert.equal(elements['#logLines'].textContent,'test <unsafe>\ncore ready')
assert.equal(vm.runInContext('busy',native),false)
vm.runInContext('render()',native)
assert.match(elements.main.innerHTML,/test &lt;unsafe&gt;/)
assert.doesNotMatch(elements.main.innerHTML,/<unsafe>/)
vm.runInContext('page=0;render()',native)
assert.doesNotMatch(elements.main.innerHTML,/<ellipse|class="globe"/)
assert.match(html,/#power\.on\{background:#16834b/)
assert.match(html,/#power\{[^}]*background:#c93434/)
receive({data:{prefs:{node:0,mode:0},account:{balances:[]},nodes:[['fixture','vless']],delays:[-1],errors:['节点认证错误'],busy:false,on:false,message:''}})
vm.runInContext('go(1)',native)
assert.match(elements.main.innerHTML,/节点认证错误/)
const traySource=require('node:fs').readFileSync('Tray.cs','utf8')
for(const label of ['系统代理','检测节点连接','查看连接诊断'])assert.doesNotMatch(traySource,new RegExp('menu\\.Items\\.Add\\("'+label))
console.log('PASS live logs, escaped errors, simple tray and red/green power button')

receive({data:{prefs:{node:0,mode:0},account:{balances:[]},nodes:[['fixture','vless']],delays:[653],busy:false,on:true,message:''}})
vm.runInContext('go(0)',native)
assert.match(elements.main.innerHTML,/代理中/)
assert.match(elements.main.innerHTML,/latency-ok[^>]*>653 ms/)
assert.doesNotMatch(elements.main.innerHTML,/内核运行中/)
receive({data:{prefs:{node:0,mode:0},account:{balances:[]},nodes:[['fixture','vless']],delays:[-1],errors:['节点认证错误'],busy:false,on:false,message:''}})
vm.runInContext('go(1)',native)
assert.match(elements.main.innerHTML,/latency-timeout[^>]*>timeout/)
assert.match(elements.main.innerHTML,/title="节点认证错误"/)
console.log('PASS green latency, red timeout and proxy status')

receive({data:{prefs:{node:1,mode:0},account:{balances:[]},nodes:[['slow','vless'],['fast','vless'],['failed','vless']],delays:[300,80,-1],busy:false,on:false,message:''}})
vm.runInContext('go(1);toggleDelaySort()',native)
assert.equal(Array.from(vm.runInContext('sortedNodeIndices()',native)).join(','),'1,0,2')
vm.runInContext('choose(0)',native)
assert.deepEqual(Array.from(sent),['selectNode','0'])
vm.runInContext('busy=false;toggleDelaySort()',native)
assert.equal(Array.from(vm.runInContext('sortedNodeIndices()',native)).join(','),'0,1,2')
console.log('PASS latency ordering preserves selection identity')
