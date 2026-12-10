// Screenshots of the running window over the Chrome DevTools Protocol. Start it first:  .\dev.ps1 -CdpPort 9333 -NoDevTools
//   node tools/shoot.mjs [options]
//   --port 9333           the --cdp-port of the window
//   --name shell          file name: <out>/<name>-<scale%>.png
//   --out .shots          folder, relative to app-next (ignored by git: screens can show real chat titles)
//   --scales 1,1.5,2      display scales to emulate (the Windows setting is not touched)
//   --size 1000x720       page size in CSS pixels, i.e. the window at 100 %
//   --eval "<js>"         run in the page first, e.g. click through to a scene
//   --wait "<js>"         wait until this is true, e.g. "document.querySelector('#chats li')"
// Each shot also reports what does not fit: a page wider than the window, and controls outside it.
import { mkdirSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { join, resolve } from 'node:path';
import { parseArgs } from 'node:util';

const { values: opt } = parseArgs({
  options: {
    port: { type: 'string', default: '9333' },
    name: { type: 'string', default: 'screen' },
    out: { type: 'string', default: '.shots' },
    scales: { type: 'string', default: '1,1.25,1.5,1.75,2' },
    size: { type: 'string', default: '1000x720' },
    eval: { type: 'string' },
    wait: { type: 'string' },
  },
});
const [width, height] = opt.size.split('x').map(Number);
const scales = opt.scales.split(',').map(Number);
if (!width || !height || scales.some((s) => !(s > 0))) throw new Error('bad --size or --scales');

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const targets = await (await fetch(`http://127.0.0.1:${opt.port}/json/list`)).json();
const page = targets.find((t) => t.type === 'page' && !t.url.startsWith('devtools'));
if (!page) throw new Error(`no page on port ${opt.port}`);
const socket = new WebSocket(page.webSocketDebuggerUrl);
const pending = new Map();
let nextId = 1;
socket.onmessage = (e) => { const m = JSON.parse(e.data); pending.get(m.id)?.(m); pending.delete(m.id); };
await new Promise((ok, fail) => { socket.onopen = ok; socket.onerror = fail; });

function send(method, params = {}) {
  const id = nextId++;
  return new Promise((ok, fail) => {
    const timer = setTimeout(() => fail(new Error(`${method}: no answer in 30 s`)), 30000);
    pending.set(id, (m) => { clearTimeout(timer); m.error ? fail(new Error(`${method}: ${m.error.message}`)) : ok(m.result); });
    socket.send(JSON.stringify({ id, method, params }));
  });
}

async function evaluate(expression) {
  const { result, exceptionDetails } = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
  if (exceptionDetails) throw new Error(`${expression}: ${exceptionDetails.exception?.description ?? exceptionDetails.text}`);
  return result.value;
}

async function waitFor(expression) {
  for (let i = 0; i < 300; i++) {
    if (await evaluate(`Boolean(${expression})`)) return;
    await sleep(100);
  }
  throw new Error(`not true after 30 s: ${expression}`);
}

// two frames, so that the last change is on screen
const painted = () => evaluate('document.fonts.ready.then(() => new Promise((ok) => requestAnimationFrame(() => requestAnimationFrame(ok))))');

const misfits = `(() => {
  const outside = [...document.querySelectorAll('button, select, input, a[href], [role="button"]')]
    .filter((el) => { const r = el.getBoundingClientRect(); return r.width && (r.right > innerWidth + 0.5 || r.left < -0.5); })
    .map((el) => el.id || el.textContent.trim().slice(0, 40) || el.tagName);
  return { dpr: devicePixelRatio, pageTooWide: document.documentElement.scrollWidth > innerWidth, outside };
})()`;

const dir = resolve(fileURLToPath(new URL('..', import.meta.url)), opt.out);
mkdirSync(dir, { recursive: true });
try {
  await waitFor("document.readyState === 'complete'");
  if (opt.eval) await evaluate(opt.eval);
  if (opt.wait) await waitFor(opt.wait);
  for (const scale of scales) {
    await send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: scale, mobile: false });
    await painted();
    const { data } = await send('Page.captureScreenshot', { format: 'png' });
    const file = join(dir, `${opt.name}-${Math.round(scale * 100)}.png`);
    writeFileSync(file, Buffer.from(data, 'base64'));
    console.log(JSON.stringify({ file, ...(await evaluate(misfits)) }));
  }
} finally {
  await send('Emulation.clearDeviceMetricsOverride');
  socket.close();
}
