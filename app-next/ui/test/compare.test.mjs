import { after, before, test } from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';
import { compareOf, diffOf, markTip, markWords, neededOf, needsMove, skipOf } from '../src/pages/chats/transfer/compare.ts';

const row = (id, activity, more = {}) => ({ id, title: id, activity, when: `at ${activity}`, cli: 'c', parentId: '', archived: false, ...more });

test('a chat is compared with its twin by when each was last active', () => {
  assert.equal(compareOf(row('a', 5)), 'new');
  assert.equal(compareOf(row('a', 5), row('a', 4)), 'newer');
  assert.equal(compareOf(row('a', 5), row('a', 5)), 'same');
  assert.equal(compareOf(row('a', 5), row('a', 6)), 'older');
  assert.equal(compareOf(row('a', null), row('a', 6)), 'unknown');
  assert.equal(compareOf(row('a', 5), row('a', null)), 'unknown');
});

test('a twin differs by the fields a move would change, never by when it was last active', () => {
  const a = row('a', 5);
  assert.equal(diffOf(a), 'new');
  assert.deepEqual(diffOf(a, row('a', 99)), []);
  assert.deepEqual(diffOf(a, row('a', 5, { cli: 'other' })), ['transcript']);
  assert.deepEqual(diffOf(a, row('a', 5, { title: 'b' })), ['title']);
  assert.deepEqual(diffOf(a, row('a', 5, { parentId: 'p' })), ['parent']);
  assert.deepEqual(diffOf(a, row('a', 5, { archived: true })), ['archived']);
  // in one order, whatever differs
  assert.deepEqual(diffOf(a, row('a', 5, { archived: true, parentId: 'p', title: 'b', cli: 'other' })), ['transcript', 'title', 'parent', 'archived']);
});

test('the mark names the fields that differ, and reads the same in both panes', () => {
  assert.equal(markWords('new'), '＋ not there');
  assert.equal(markWords([]), '✓ shared');
  assert.equal(markWords(['title']), '≠ title');
  assert.equal(markWords(['title', 'parent']), '≠ title, parent');
});

test('the tooltip says each differing value on both sides and both last-active times', () => {
  const from = [row('a', 5, { title: 'A', parentId: 'p', archived: true }), row('p', 1, { title: 'Plan' })];
  const to = [row('a', 4, { title: 'B' })];
  assert.equal(markTip(row('a', 5)), 'Last active: at 5 here; not there yet');
  assert.equal(markTip(row('a', 5), row('a', 4)), 'The content is one shared file. Last active: at 5 here, at 4 there');
  assert.equal(markTip(from[0], to[0], from, to),
    'Title here: A; there: B\nParent here: Plan; there: top level\nArchived here: yes; there: no\nLast active: at 5 here, at 4 there');
});

test('the tooltip of another transcript says which side opens the older one', () => {
  const tip = (here, there) => markTip(row('a', here, { cli: 'x' }), row('a', there)).split('\n')[0];
  assert.equal(tip(5, 4), 'There it opens an older transcript; a move points it at this one');
  assert.equal(tip(4, 5), 'There it opens a newer transcript; a move would point it back at the older one here');
  assert.equal(tip(null, 5), 'The two sides open different transcripts');
});

const here = [row('new', 5), row('shared', 9), row('renamed', 5, { title: 'x' }), row('same-time', 5, { archived: true }), row('behind', 4, { title: 'x' }), row('ahead-cli', 4, { cli: 'z' }), row('dateless', null, { title: 'x' })];
const there = [row('shared', 1), row('renamed', 4), row('same-time', 5), row('behind', 5), row('ahead-cli', 5), row('dateless', 6)];
const none = new Set();

test('a move is needed for a missing twin, another transcript, or a difference this side is not behind in', () => {
  assert.deepEqual(neededOf(here, there, none), ['new', 'renamed', 'same-time', 'ahead-cli', 'dateless']);
  assert.deepEqual(here.filter((c) => needsMove(c, there.find((t) => t.id === c.id))).map((c) => c.id), neededOf(here, there, none));
});

test('a marked row is left out of the ticks, and an empty target takes every chat', () => {
  assert.deepEqual(neededOf(here, there, new Set(['new', 'ahead-cli'])), ['renamed', 'same-time', 'dateless']);
  assert.deepEqual(neededOf(here, [], none), here.map((c) => c.id));
});

test('a move skips a shared chat and a newer twin of the same transcript, never another transcript', () => {
  assert.deepEqual(skipOf(here, here, there), { shared: ['shared'], newer: ['behind'] });
});

let server;
let staging;
let store;
let shell;
let view;
before(async () => {
  server = await createServer({ root: fileURLToPath(new URL('..', import.meta.url)), server: { middlewareMode: true, ws: false }, appType: 'custom', logLevel: 'error' });
  globalThis.window ??= {};
  staging = await server.ssrLoadModule('/src/pages/chats/actions/staging.ts');
  store = await server.ssrLoadModule('/src/pages/chats/store.ts');
  shell = await server.ssrLoadModule('/src/shell/store.ts');
  view = await server.ssrLoadModule('/src/pages/chats/view.ts');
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

test('a move of mixed ticks stages the changing ones and says how many it skipped of each kind', () => {
  lists();
  assert.deepEqual(staging.stageTo('A', target, refs), ['shared', 'behind']);
  assert.deepEqual(staged(), ['new', 'renamed', 'same-time', 'ahead-cli', 'dateless']);
  assert.deepEqual(shell.notices.value.map((n) => [n.kind, n.text]), [['info', '2 skipped: 1 already shared, 1 newer in XMAI']]);
});

test('the notice names only the kind that was skipped', () => {
  lists();
  assert.deepEqual(staging.stageTo('A', target, [refs[1]]), ['shared']);
  assert.equal(shell.notices.value[0].text, '1 skipped: 1 already shared');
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

test('Show: Needs move keeps the rows Tick needed would tick, and only when the target list is there', () => {
  const data = { chats: here.map((c) => ({ ...c, project: 'p' })), projects: [{ key: 'p', name: 'p' }] };
  const rows = (show, twins) => view.viewOf(data, [], '', new Set(['shared']), show, undefined, view.needsMoveIn(show, twins));
  const shown = (v) => v.groups.flatMap((g) => g.rows.map((c) => c.id));
  assert.deepEqual(shown(rows('move', there)), neededOf(here, there, none));
  assert.equal(rows('move', there).hiddenTicks, 1);
  // the target is not read, or this is no Transfer view: the filter says nothing
  assert.equal(rows('move', undefined).shown, here.length);
  assert.equal(rows('all', there).shown, here.length);
});
