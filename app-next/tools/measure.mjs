// Measures the running dev window over the Chrome DevTools Protocol. Start it first:  .\dev.ps1 -CdpPort 9333 -NoDevTools
//   node tools/measure.mjs <port> <dev.log> [load|ui|csharp|rude]
// 'ui', 'csharp' and 'rude' edit source files and put them back.
// Warm starts of the built app, no dev server (run check.ps1 first). Each run starts the host, reads its timings and stops it:
//   node tools/measure.mjs start [runs]
import { spawn } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const [port = '9333', logFile, what = 'load'] = process.argv.slice(2);
const root = new URL('..', import.meta.url);
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
let socket, nextId = 1;
const pending = new Map();

async function startOnce() {
  const exe = fileURLToPath(new URL('host/bin/Debug/net10.0-windows10.0.19041.0/Switcher.Host.exe', root));
  const child = spawn(exe, ['--no-devtools'], { stdio: ['ignore', 'pipe', 'pipe'] });
  let out = '';
  await new Promise((resolve) => {
    const timer = setTimeout(resolve, 60000);
    const done = () => { clearTimeout(timer); resolve(); };
    const read = (chunk) => { out += chunk; if (/after process start|start failed/.test(out)) done(); };
    child.stdout.on('data', read);
    child.stderr.on('data', read);
    child.on('exit', done);
  });
  child.kill(); // only the process started above
  const ms = (re) => Number(out.match(re)?.[1]);
  const times = { windowMs: ms(/window shown after (\d+) ms/), webviewMs: ms(/webview ready after (\d+) ms/), pageMs: ms(/page shown after (\d+) ms/),rowsMs: ms(/(\d+) ms after process start/) };
  if (Number.isNaN(times.rowsMs)) throw new Error(`no timings from the host:\n${out}`);
  return times;
}

if (port === 'start') {
  const runs = [];
  for (let i = 0; i < Number(logFile ?? 5); i++) {
    runs.push(await startOnce());
    console.log(JSON.stringify(runs.at(-1)));
    await sleep(2000);
  }
  for (const key of Object.keys(runs[0])) {
    const sorted = runs.map((r) => r[key]).sort((a, b) => a - b);
    console.log(key, { min: sorted[0], median: sorted[Math.floor(sorted.length / 2)], max: sorted.at(-1) });
  }
  process.exit(0);
}

async function connect() {
  const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
  const page = targets.find((t) => t.type === 'page' && !t.url.startsWith('devtools'));
  if (!page) throw new Error('no page');
  socket = new WebSocket(page.webSocketDebuggerUrl);
  socket.onmessage = (e) => { const m = JSON.parse(e.data); pending.get(m.id)?.(m); pending.delete(m.id); };
  await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
}

function evaluate(expression, timeout = 2000) {
  const id = nextId++;
  return new Promise((resolve) => {
    const timer = setTimeout(() => { pending.delete(id); resolve(undefined); }, timeout);
    pending.set(id, (m) => { clearTimeout(timer); resolve(m.result?.result?.value); });
    socket.send(JSON.stringify({ id, method: 'Runtime.evaluate', params: { expression, awaitPromise: true, returnByValue: true } }));
  });
}

// a bridge call made by hand, so it works whatever the page's own modules are doing
const bridge = (method, params = {}) => `new Promise((res) => { const id = 1e6 + Math.floor(Math.random() * 1e6);
  const on = (e) => { if (e.data.id !== id) return; chrome.webview.removeEventListener('message', on); res(e.data.ok ? e.data.result : { error: e.data.error }); };
  chrome.webview.addEventListener('message', on); chrome.webview.postMessage({ id, method: '${method}', params: ${JSON.stringify(params)} }); })`;

async function until(check, limit = 60000) {
  const start = performance.now();
  while (performance.now() - start < limit) {
    if (await check()) return Math.round(performance.now() - start);
    await sleep(20);
  }
  return `not seen in ${limit} ms`;
}

const log = () => (logFile ? readFileSync(logFile, 'utf8') : '');

// edit a file, time until the check passes, put the file back and wait until the old state is seen again
async function timed(label, file, from, to, check, revertCheck) {
  const url = new URL(file, root);
  const original = readFileSync(url, 'utf8');
  if (!original.includes(from)) throw new Error(`${file}: '${from}' not found`);
  const mark = log().length;
  writeFileSync(url, original.replace(from, to));
  try {
    const ms = await until(check, 40000);
    await sleep(500);
    const watch = log().slice(mark).split(/\r?\n/).filter((l) => /dotnet watch|vite|error/i.test(l)).slice(0, 6);
    console.log(JSON.stringify({ label, ms, watch }));
  } finally {
    writeFileSync(url, original);
    if (revertCheck) await until(revertCheck, 40000);
    await sleep(1500);
  }
}

await until(async () => connect().then(() => true, () => false), 120000);
await until(async () => Boolean(await evaluate("document.getElementById('chats')?.dataset.stats")), 90000);

if (what === 'load') {
  for (let i = 0; i < 2; i++) {
    console.log('stats', await evaluate("document.getElementById('chats').dataset.stats"));
    // reload with a rAF watcher: the longest gap between frames while the list is read and drawn
    await evaluate("sessionStorage.setItem('probe', '1'); location.reload()");
    await sleep(100);
    await connect();
    await until(async () => Boolean(await evaluate("document.getElementById('chats')?.dataset.stats")));
  }
  console.log('scroll', await evaluate(`new Promise((done) => { const el = document.getElementById('chats'); const gaps = []; let last;
    const step = (now) => { if (last) gaps.push(now - last); last = now; el.scrollTop += 120;
      if (gaps.length < 240) requestAnimationFrame(step); else { gaps.sort((a, b) => a - b);
        done(JSON.stringify({ frames: gaps.length, medianMs: gaps[120].toFixed(1), p95Ms: gaps[228].toFixed(1), maxMs: gaps.at(-1).toFixed(1), rows: el.children.length, end: el.scrollTop })); } };
    requestAnimationFrame(step); })`, 30000));
  console.log('info', JSON.stringify(await evaluate(bridge('app.info'))));
  const profiles = await evaluate(bridge('profiles.list'), 30000);
  console.log('profiles', profiles.map((p) => ({ id: p.id, default: p.isDefault, fh: p.quota.fiveHour, sd: p.quota.sevenDay, stale: p.quota.stale })));
  for (const p of profiles) {
    const r = await evaluate(bridge('chats.list', { profileId: p.id }), 60000);
    const locks = await evaluate(bridge('locks.who', { profileId: p.id }), 30000);
    console.log('profile', p.id, { chats: r.chats?.length, readMs: r.readMs, gapMs: r.uiThreadLongestGapMs, holders: locks.holders, error: r.error ?? locks.error });
  }
}

if (what === 'ui') {
  const color = "getComputedStyle(document.querySelector('.parent')).opacity";
  for (let i = 0; i < 3; i++)
    await timed('css save', 'ui/src/style.css', '.parent { opacity: 0.6; }', '.parent { opacity: 0.5; }',
      async () => (await evaluate(color, 300)) === '0.5', async () => (await evaluate(color, 300)) === '0.6');
  const has = (text) => async () => {
    if (socket.readyState !== 1) await connect().catch(() => {});
    return (await evaluate("document.getElementById('status')?.textContent", 300))?.includes(text);
  };
  for (let i = 0; i < 3; i++)
    await timed('ts save (full reload, list read again)', 'ui/src/main.ts', 'chats (${rows.length} rows)', 'chats* (${rows.length} rows)', has('chats*'), has('chats ('));
}

if (what === 'csharp') {
  const pong = (v) => async () => (await evaluate(bridge('ping'), 500))?.reply === v;
  for (let i = 0; i < 4; i++)
    await timed('method body (hot reload)', 'host/Endpoints/AppEndpoints.cs', 'Pong() => "pong";', `Pong() => "pong${i}";`, pong(`pong${i}`), pong('pong'));
}

if (what === 'rude') {
  const info = async () => (await evaluate(bridge('app.info'), 500))?.pid;
  const reply = async () => (await evaluate(bridge('ping'), 500))?.reply;
  const cases = [
    ['add a method', 'host/Endpoints/AppEndpoints.cs', '    // edited by the hot reload measurement\n', '    private static string Extra() => "x";\n    // edited by the hot reload measurement\n'],
    ['add a field', 'host/Endpoints/AppEndpoints.cs', '    // edited by the hot reload measurement\n', '    private static int counter;\n    private static int Next() => ++counter;\n    // edited by the hot reload measurement\n'],
    ['add a record property', 'core/Claude/RestartManager.cs', 'record FileHolder(int Pid, string Name);', 'record FileHolder(int Pid, string Name) { public int Extra { get; init; } }'],
    ['change a record signature', 'core/Claude/ProfileStore.cs', 'string SessionRoot, string[] UsageDirs);', 'string SessionRoot, string[] UsageDirs, int Extra = 0);'],
    ['add an interface to a type', 'host/Endpoints/AppEndpoints.cs', 'public sealed record PingResult(string Reply);', 'public sealed record PingResult(string Reply) : IComparable<PingResult> { public int CompareTo(PingResult? o) => 0; }'],
    ['change a P/Invoke declaration', 'core/Claude/RestartManager.cs', 'private static extern int RmEndSession(uint session);', 'private static extern long RmEndSession(uint session);'],
    ['change the startup path', 'host/MainForm.cs', 'Text = "Claude Switcher (spike)";', 'Text = "Claude Switcher (spike) 2";'],
  ];
  for (const [label, file, from, to] of cases) {
    const url = new URL(file, root);
    const original = readFileSync(url, 'utf8');
    const eol = original.includes('\r\n') ? '\r\n' : '\n';
    const pid = await info();
    const mark = log().length;
    if (!original.includes(from.replaceAll('\n', eol))) { console.log(label, 'anchor not found'); continue; }
    writeFileSync(url, original.replace(from.replaceAll('\n', eol), to.replaceAll('\n', eol)));
    await sleep(9000);
    if (socket.readyState !== 1 || (await reply()) === undefined) await until(async () => { await connect().catch(() => {}); return (await reply()) !== undefined; });
    const after = await info();
    console.log(JSON.stringify({ label, restarted: pid !== after, watch: log().slice(mark).split(/\r?\n/).filter((l) => /dotnet watch|error/i.test(l)).slice(0, 8) }));
    writeFileSync(url, original);
    await sleep(9000);
    await until(async () => { if (socket.readyState !== 1 || (await reply()) === undefined) await connect().catch(() => {}); return (await reply()) !== undefined; });
  }
}
process.exit(0);
