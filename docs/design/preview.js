// Shows the design boards: node docs/design/preview.js            serves http://localhost:8123/<board>.html
//                          node docs/design/preview.js --shoot DIR  also saves a PNG of every board and state to DIR
// The boards are templates ({{value}}, sc-if, sc-for) with a small script each; RUNTIME fills them in.
const fs = require('fs'), http = require('http'), path = require('path');
const boards = path.join(__dirname, 'boards');
const TYPES = { '.svg': 'image/svg+xml', '.png': 'image/png', '.webp': 'image/webp', '.jpg': 'image/jpeg', '.html': 'text/html; charset=utf-8' };
const RUNTIME = `class DCLogic{constructor(p){this.props=p||{}}setState(u){const n=typeof u==='function'?u(this.state):u;this.state={...this.state,...n};clearTimeout(window.__t);window.__t=setTimeout(draw)}}`;
const DRAW = `const T=document.createElement('template');T.innerHTML=document.getElementById('src').innerHTML;const C=new Component({});
const get=(s,p)=>p.trim().split('.').reduce((o,k)=>o==null?undefined:o[k],s);
function rn(n,s,out){ if(n.nodeType===3){out.append(n.data.replace(/{{(.+?)}}/g,(m,p)=>{const v=get(s,p);return v==null?'':v}));return}
 if(n.nodeType!==1)return; const tg=n.tagName;
 if(tg==='HELMET')return;
 if(tg==='SC-IF'){if(get(s,n.getAttribute('value').slice(2,-2)))n.childNodes.forEach(c=>rn(c,s,out));return}
 if(tg==='SC-FOR'){(get(s,n.getAttribute('list').slice(2,-2))||[]).forEach(it=>n.childNodes.forEach(c=>rn(c,{...s,[n.getAttribute('as')]:it},out)));return}
 const e=n.cloneNode(false); for(const a of [...n.attributes]){const w=a.value.match(/^{{(.+?)}}$/); if(w){const v=get(s,w[1]);e.removeAttribute(a.name); if(a.name.startsWith('on')){const ev={onchange:'input',onclick:'click',onkeydown:'keydown'}[a.name];e.addEventListener(ev,v)} else if(a.name==='value')e.value=v; else if(v!=null)e.setAttribute(a.name,v)} else if(a.value.includes('{{'))e.setAttribute(a.name,a.value.replace(/{{(.+?)}}/g,(m,p)=>get(s,p)))}
 n.childNodes.forEach(c=>rn(c,s,e)); out.append(e)}
function draw(){const r=document.getElementById('r');r.replaceChildren();T.content.childNodes.forEach(c=>rn(c,C.renderVals(),r))} draw()`;

const server = http.createServer((q, r) => {
  const f = path.normalize(path.join(boards, decodeURIComponent(q.url.split('?')[0])));
  if (!f.startsWith(boards + path.sep) || !fs.existsSync(f) || !fs.statSync(f).isFile()) { r.statusCode = 404; return r.end(); }
  r.setHeader('content-type', TYPES[path.extname(f)] || 'application/octet-stream');
  const h = fs.readFileSync(f);
  const x = path.extname(f) === '.html' && h.toString().match(/<x-dc>([\s\S]*)<\/x-dc>/);
  if (!x) return r.end(h);
  const head = x[1].match(/<helmet>([\s\S]*)<\/helmet>/)[1], js = h.toString().match(/data-dc-script[^>]*>([\s\S]*?)<\/script>/)[1];
  r.end(`<!doctype html><html lang=en><head>${head}</head><body><template id=src>${x[1]}</template><div id=r></div><script>${RUNTIME}${js}${DRAW}</script></body></html>`);
});

server.listen(8123, '127.0.0.1', async () => {
  const at = process.argv.indexOf('--shoot');
  if (at < 0) return console.log(fs.readdirSync(boards).filter((f) => f.endsWith('.html')).map((f) => 'http://localhost:8123/' + f).join('\n'));
  const { chromium } = require('playwright'), out = process.argv[at + 1], b = await chromium.launch();
  const click = (sel) => (p) => p.locator(sel).first().click();
  const STATES = {
    '': null,
    '-tags': click('button:has-text("Tags"):not(:has-text("Clear"))'),
    '-dialog': async (p) => { await STATES['-tags'](p); await p.waitForTimeout(150); await click('button:has-text("Clear unused")')(p); },
    '-trash': click('button:has-text("Trash"):not(:has-text("Move"))'),
    '-viewer': click('[aria-label^="Open "]'),
  };
  const shoot = async (board, state, act, file) => {
    const p = await b.newPage({ viewport: { width: 1440, height: 900 } });
    p.on('pageerror', (e) => console.log(file, e.message));
    await p.goto('http://localhost:8123/' + board + '.html'); await p.evaluate(() => document.fonts.ready);
    if (act) await act(p);
    await p.waitForTimeout(500); await p.screenshot({ path: path.join(out, file + '.png') }); await p.close();
  };
  const light = click('[aria-label*="theme is on"]');
  for (const f of fs.readdirSync(boards).filter((f) => f.endsWith('.html'))) {
    const n = f.slice(0, -5);
    if (n === 'settings-appearance') { await shoot(n, '', null, n); continue; }
    await Promise.all(Object.entries(STATES).map(([s, act]) => shoot(n, s, act, n + s)));
    if (n === 'curio-default') await shoot(n, '', light, n + '-light');
  }
  await b.close(); process.exit();
});
