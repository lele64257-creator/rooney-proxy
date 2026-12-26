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
