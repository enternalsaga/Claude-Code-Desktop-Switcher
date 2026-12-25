import { after, before, test } from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';
import { compareOf, fromWords, markTip, newerOf, skipOf, toWords } from '../src/pages/chats/transfer/compare.ts';

const row = (id, activity, title = id) => ({ id, title, activity, when: `at ${activity}` });

test('a chat is compared with its twin by when each was last active', () => {
  assert.equal(compareOf(row('a', 5)), 'new');
  assert.equal(compareOf(row('a', 5), row('a', 4)), 'newer');
  assert.equal(compareOf(row('a', 5), row('a', 5)), 'same');
  assert.equal(compareOf(row('a', 5), row('a', 6)), 'older');
  assert.equal(compareOf(row('a', null), row('a', 6)), 'unknown');
  assert.equal(compareOf(row('a', 5), row('a', null)), 'unknown');
});

test('each pane has its own words, and a chat of unknown time reads as the same', () => {
  assert.deepEqual(['new', 'newer', 'same', 'older', 'unknown'].map((c) => fromWords[c]), ['＋ not there', '▲ newer here', '＝ same', '▼ older here', '＝ same']);
  assert.deepEqual(['newer', 'same', 'older', 'unknown'].map((c) => toWords[c]), ['▼ older', '＝ same', '▲ newer', '＝ same']);
  assert.equal(markTip(row('a', 5), row('a', 4)), 'Last active: at 5 here, at 4 there');
  assert.equal(markTip(row('a', 5)), 'Last active: at 5 here; not there yet');
});

const here = [row('new', 5), row('newer', 5), row('same', 5), row('older', 5), row('renamed', 5, 'another title'), row('dateless', null)];
const there = [row('newer', 4), row('same', 5), row('older', 6), row('renamed', 5), row('dateless', 6)];

test('only chats a move cannot change are skipped: the same or a newer copy there under the same title', () => {
  assert.deepEqual(skipOf(here, here, there), ['same', 'older']);
});

test('Tick newer takes only the chats that are newer here than there', () => {
  assert.deepEqual(newerOf(here, there, new Set()), ['newer']);
  // "new" (not there), "same", "older" and "unknown" (dateless) are not newer
  assert.deepEqual(newerOf([row('n', 9), row('s', 4), row('o', 3), row('u', null)], [row('s', 4), row('o', 5), row('u', 1)], new Set()), []);
});

test('Tick newer leaves out a chat whose move is staged, and takes nothing when the target list is empty', () => {
  const more = [row('x', 9), row('y', 9), row('z', 9)];
  const old = [row('x', 1), row('y', 1), row('z', 1)];
  assert.deepEqual(newerOf(more, old, new Set(['y'])), ['x', 'z']);
  assert.deepEqual(newerOf(more, [], new Set()), []);
});

test('Tick newer only adds: the ticks that were there stay', () => {
  const ticks = new Set(['older', 'x']);
  const next = new Set([...ticks, ...newerOf(here, there, new Set())]);
  assert.deepEqual([...next], ['older', 'x', 'newer']);
  assert.ok([...ticks].every((id) => next.has(id)));
});

let server;
let staging;
let store;
let shell;
before(async () => {
  server = await createServer({ root: fileURLToPath(new URL('..', import.meta.url)), server: { middlewareMode: true, ws: false }, appType: 'custom', logLevel: 'error' });
  globalThis.window ??= {};
  staging = await server.ssrLoadModule('/src/pages/chats/actions/staging.ts');
  store = await server.ssrLoadModule('/src/pages/chats/store.ts');
  shell = await server.ssrLoadModule('/src/shell/store.ts');
});
after(() => server.close());

const target = { harness: 'claude', id: 'B', key: 'claude|B', name: 'XMAI' };
const lists = () => {
  staging.discard();
  shell.notices.value = [];
  store.update('A', { data: { chats: here, projects: [] } });
  store.update('B', { data: { chats: there, projects: [] } });
};
const staged = () => staging.staged.value.moves.map((m) => m.id);
const refs = here.map(({ id, title }) => ({ id, title }));

test('a move of mixed ticks stages the changing ones and says how many it skipped', () => {
  lists();
  assert.deepEqual(staging.stageTo('A', target, refs), ['same', 'older']);
  assert.deepEqual(staged(), ['new', 'newer', 'renamed', 'dateless']);
  assert.deepEqual(shell.notices.value.map((n) => [n.kind, n.text]), [['info', '2 skipped: same or newer in XMAI']]);
});

test('a drop under a chat skips nothing, and neither does a target whose list was not read', () => {
  lists();
  assert.deepEqual(staging.stageTo('A', target, refs, { id: 'p', title: 'p' }), []);
  assert.equal(staged().length, refs.length);
  lists();
  assert.deepEqual(staging.stageTo('A', { ...target, id: 'C', key: 'claude|C' }, refs), []);
  assert.equal(staged().length, refs.length);
  assert.deepEqual(shell.notices.value, []);
});
