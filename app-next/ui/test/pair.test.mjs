// Run by "npm test": the merged table of the Transfer view (UI-63).
import { after, before, test } from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { createServer } from 'vite';

let server;
let pair;
let view;
let store;
let shell;
let sort;
before(async () => {
  server = await createServer({ root: fileURLToPath(new URL('..', import.meta.url)), server: { middlewareMode: true, ws: false }, appType: 'custom', logLevel: 'error' });
  globalThis.window ??= {};
  pair = await server.ssrLoadModule('/src/pages/chats/transfer/pair.ts');
  view = await server.ssrLoadModule('/src/pages/chats/view.ts');
  store = await server.ssrLoadModule('/src/pages/chats/store.ts');
  shell = await server.ssrLoadModule('/src/shell/store.ts');
  sort = await server.ssrLoadModule('/src/pages/chats/sort.ts');
});
after(() => server.close());

const row = (id, activity, more = {}) => ({ id, title: id, activity, when: `at ${activity}`, depth: 0, hasChildren: false, project: 'C:\\work\\a', cli: 'c', parentId: '', archived: false, ...more });
const project = (key, count = 1) => ({ key, name: key.split('\\').pop(), count, missing: false });
const list = (chats, ...projects) => ({ chats, projects, loadedAt: null, fromCache: false });
const A = 'C:\\work\\a';
const shape = (rows) => rows.map((r) => `${'-'.repeat(r.depth)}${r.id}${r.only ? '*' : ''}`);
const byId = (data) => new Map(data.chats.map((c) => [c.id, c]));

test('a pair is two Claude lists', () => {
  assert.equal(pair.claudePair('A', 'B'), true);
  assert.equal(pair.claudePair('A', 'codex|work'), false);
  assert.equal(pair.claudePair('codex|work', 'A'), false);
});

test('rows pair by id only: one row per id, two for one title under two ids', () => {
  const here = list([row('a', 9, { title: 'same' }), row('r', 8, { title: 'old name' }), row('t', 7, { cli: 'x' })], project(A, 3));
  const there = list([row('a', 1, { title: 'same' }), row('b', 2, { title: 'same' }), row('r', 3, { title: 'new name' }), row('t', 4, { cli: 'y' })], project(A, 4));
  const data = pair.pairData(here, there);
  assert.deepEqual(data.chats.map((c) => c.id), ['a', 'r', 't', 'b']);
  assert.equal(byId(data).get('r').there.title, 'new name');
  assert.equal(byId(data).get('t').there.cli, 'y');
  assert.equal(byId(data).get('b').only, true);
  // the source side of a target-only row is blank
  assert.deepEqual([byId(data).get('b').activity, byId(data).get('b').when], [null, '—']);
  assert.equal(data.projects[0].count, 4);
});

test('a target-only chat joins the project of the same key in any case, not one that only shares its name', () => {
  const here = list([row('a', 9)], project(A));
  const there = list([row('b', 5, { project: 'c:\\WORK\\A' }), row('c', 4, { project: 'D:\\other\\a' })], project('c:\\WORK\\A'), project('D:\\other\\a'));
  const data = pair.pairData(here, there);
  assert.equal(byId(data).get('b').project, A);
  assert.equal(byId(data).get('c').project, 'D:\\other\\a');
  assert.deepEqual(data.projects.map((p) => [p.key, p.count]), [[A, 2], ['D:\\other\\a', 1]]);
});

test('a target-only chat goes under its parent when that is in the table, its own siblings ordered by their time there', () => {
  const here = list([row('p', 9, { hasChildren: false }), row('k', 2, { depth: 1, parentId: 'p' }), row('z', 1)], project(A, 3));
  const there = list(
    [row('new', 50, { parentId: 'p' }), row('mid', 1, { parentId: 'p' }), row('top', 6, { project: 'E:\\x' }), row('leaf', 3, { parentId: 'top' }), row('lost', 1, { parentId: 'gone' })],
    project(A, 3), project('E:\\x', 2),
  );
  const data = pair.pairData(here, there);
  // across projects the order says nothing: the table groups the rows by project
  assert.deepEqual(shape(data.chats), ['p', '-new*', '-k', '-mid*', 'z', 'top*', '-leaf*', 'lost*']);
  assert.equal(byId(data).get('p').hasChildren, true);
  // a child takes the group of its parent, whatever its own folder
  assert.equal(byId(data).get('leaf').project, 'E:\\x');
  assert.deepEqual(data.projects.map((p) => [p.key, p.count]), [[A, 6], ['E:\\x', 2]]);
});

// the host sends the rows group by group, so their times fall only inside a project
test('a target-only chat at the top is ordered among the rows of its own project', () => {
  const Q = 'C:\\work\\q';
  const source = list([row('p100', 100), row('p50', 50), row('q90', 90, { project: Q }), row('q10', 10, { project: Q }), row('z80', 80, { project: 'C:\\work\\z' })], project(A, 2), project(Q, 2), project('C:\\work\\z'));
  const target = list([row('x60', 60, { project: Q }), row('x5', 5, { project: Q }), row('y1', 1)], project(Q, 2), project(A));
  const data = pair.pairData(source, target);
  const rows = view.viewOf(data, [], '', new Set()).groups.map((g) => g.rows.map((r) => r.id));
  assert.deepEqual(rows, [['p100', 'p50', 'y1'], ['q90', 'x60', 'q10', 'x5'], ['z80']]);
});

test('a source chat whose only child is target-only has children in the table', () => {
  const data = pair.pairData(list([row('p', 9)], project(A)), list([row('c', 5, { parentId: 'p' })], project(A)));
  assert.equal(byId(data).get('p').hasChildren, true);
  assert.deepEqual(shape(data.chats), ['p', '-c*']);
});

test('the inputs are not changed, and without the target list there are the source rows alone', () => {
  const here = list([row('a', 9)], project(A));
  const there = list([row('b', 5, { parentId: 'a' })], project('E:\\x'));
  const before = JSON.stringify([here, there]);
  pair.pairData(here, there);
  assert.equal(JSON.stringify([here, there]), before);
  assert.equal(pair.pairData(here), here);
});

const here = list([row('new', 5), row('shared', 9), row('renamed', 4, { title: 'x' })], project(A, 3));
const there = list([row('shared', 1), row('renamed', 3), row('far', 8), row('wide', 7, { project: 'E:\\x' })], project(A, 3), project('E:\\x'));
const rows = (v) => v.groups.flatMap((g) => g.rows.map((r) => r.id));
const table = (show = 'all', markOf, { projects = [], search = '', ticked = new Set(), target = there } = {}) =>
  pair.pairView(pair.pairData(here, target), target, projects, search, ticked, show, markOf);

test('Show: target-only rows come with All only', () => {
  assert.deepEqual(rows(table()), ['far', 'new', 'shared', 'renamed', 'wide']);
  assert.deepEqual(rows(table('move')), ['new', 'renamed']);
  const off = () => ({ tone: 'off', from: '' });
  assert.deepEqual(rows(table('off', off)), ['new', 'shared', 'renamed']);
  assert.deepEqual(rows(table('on', off)), []);
  assert.deepEqual(rows(table('need', () => ({ tone: 'pull', from: '' }))), ['new', 'shared', 'renamed']);
  // Drive not read: the filter says nothing, as the toolbar shows All
  assert.deepEqual(rows(table('off')), ['far', 'new', 'shared', 'renamed', 'wide']);
});

test('search and the project filter apply to the whole table', () => {
  assert.deepEqual(rows(table('all', undefined, { search: 'far' })), ['far']);
  assert.deepEqual(rows(table('all', undefined, { projects: [A] })), ['far', 'new', 'shared', 'renamed']);
});

test('hidden ticks are those of the source view: a tick on a chat the source has not is not counted', () => {
  const ticked = new Set(['shared', 'far']);
  for (const show of ['all', 'move']) {
    const source = view.viewOf(here, [], '', ticked, show, undefined, view.needsMoveIn(show, there.chats));
    assert.equal(table(show, undefined, { ticked }).hiddenTicks, source.hiddenTicks);
  }
});

test('sorting by the target time, both ways, missing times last', () => {
  assert.deepEqual(sort.parseSort('there:desc'), { key: 'there', desc: true });
  const data = pair.pairData(here, there);
  const values = { there: (r) => r.there?.activity ?? undefined, active: (r) => r.activity ?? undefined };
  const order = (choice) => sort.sortGroups(table().groups, choice, values, data.chats).map((g) => g.rows.map((r) => r.id));
  assert.deepEqual(order('there:asc'), [['shared', 'renamed', 'far', 'new'], ['wide']]);
  assert.deepEqual(order('there:desc'), [['far', 'renamed', 'shared', 'new'], ['wide']]);
  // by the source time a group of target-only rows has none, so it is last either way
  assert.deepEqual(order('active:asc'), [['renamed', 'new', 'shared', 'far'], ['wide']]);
  assert.deepEqual(order('active:desc'), [['shared', 'new', 'renamed', 'far'], ['wide']]);
});

test('a swap turns the direction, keeps the filters the other side has and leaves both ticks', () => {
  const from = { harness: 'claude', id: 'A', key: 'claude|A', name: 'NBA' };
  const to = { harness: 'claude', id: 'B', key: 'claude|B', name: 'XMAI' };
  store.update('A', { data: list([], project(A), project('E:\\gone')), projects: [A, 'E:\\gone'], search: 'fix', show: 'move', ticked: new Set(['a1']), target: 'claude|B' });
  store.update('B', { data: list([], project('c:\\WORK\\A')), projects: [], ticked: new Set(['b1']) });
  shell.selected.value = 'claude|A';
  pair.swapSides(from, to);
  const b = store.stateOf('B');
  assert.deepEqual([b.target, b.show, b.search, b.projects], ['claude|A', 'move', 'fix', ['c:\\WORK\\A']]);
  assert.equal(shell.selected.value, 'claude|B');
  assert.deepEqual([...b.ticked], ['b1']);
  assert.deepEqual([...store.stateOf('A').ticked], ['a1']);
});
