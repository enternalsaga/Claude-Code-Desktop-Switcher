import './style.css';
import { call, on, type Chat, type Profile } from './bridge';

const MIN_ROWS = 600; // the spike always draws at least this many: real rows are repeated when there are fewer
const $ = <T extends HTMLElement>(id: string) => document.getElementById(id) as T;
const picker = $<HTMLSelectElement>('profile');
const list = $<HTMLUListElement>('chats');
const status = $('status');

const percent = (v: number | null) => (v === null ? '-' : `${Math.round(v)}%`);

function showQuota(profiles: Profile[]) {
  $('quota').replaceChildren(...profiles.map((p) => {
    const card = document.createElement('div');
    card.className = p.quota.stale ? 'quota stale' : 'quota';
    card.textContent = `${p.name}: 5h ${percent(p.quota.fiveHour)}, 7d ${percent(p.quota.sevenDay)}`;
    card.title = [p.quota.capturedAt ?? '', p.quota.note].join(' ').trim();
    return card;
  }));
}

function row(chat: Chat): HTMLLIElement {
  const li = document.createElement('li');
  for (const [cls, text] of [
    ['title', chat.title],
    ['folder', chat.folder],
    ['when', new Date(chat.activity).toLocaleString()],
    ['parent', chat.parent ?? chat.spawnedFrom ?? ''],
  ]) {
    const span = document.createElement('span');
    span.className = cls;
    span.textContent = text;
    li.append(span);
  }
  return li;
}

const painted = () => new Promise<void>((done) => requestAnimationFrame(() => setTimeout(done)));

async function load(profileId: string) {
  list.replaceChildren();
  status.textContent = 'Reading chats...';
  const { chats, readMs, uiThreadLongestGapMs } = await call('chats.list', { profileId });
  if (picker.value !== profileId) return;
  const rows: Chat[] = [];
  while (chats.length && rows.length < Math.max(MIN_ROWS, chats.length)) rows.push(...chats.slice(0, Math.max(MIN_ROWS, chats.length) - rows.length));

  const start = performance.now();
  const fragment = document.createDocumentFragment();
  for (const chat of rows) fragment.append(row(chat));
  list.replaceChildren(fragment);
  await painted();
  const renderMs = performance.now() - start;

  const { sinceStartMs } = await call('ui.rendered', { rows: rows.length, renderMs });
  status.textContent = `${chats.length} chats (${rows.length} rows), read ${readMs} ms, render ${renderMs.toFixed(0)} ms, UI thread gap ${uiThreadLongestGapMs} ms, ${sinceStartMs} ms since start`;
  list.dataset.stats = JSON.stringify({ chats: chats.length, rows: rows.length, readMs, renderMs, uiThreadLongestGapMs, sinceStartMs });
}

on('chats.progress', ({ done, total }) => { status.textContent = `Reading chats ${done}/${total}...`; });
picker.onchange = () => void load(picker.value).catch(fail);
$('locks').onclick = () => void call('locks.who', { profileId: picker.value })
  .then(({ holders }) => { status.textContent = holders.length ? holders.map((h) => `${h.name} (${h.pid})`).join(', ') : 'No process holds the lockfile.'; })
  .catch(fail);

function fail(e: unknown) { status.textContent = String(e); }

async function start() {
  const profiles = await call('profiles.list');
  showQuota(profiles);
  picker.replaceChildren(...profiles.map((p) => new Option(p.name, p.id)));
  await load(picker.value);
}

void start().catch(fail);
