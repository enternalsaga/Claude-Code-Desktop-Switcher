// Run by "npm test": the sort of the chat tables (UI-16).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { cycle, parseSort, sortBy, sortGroups } from '../src/pages/chats/sort.ts';

const row = (id, title, activity, depth = 0) => ({ id, title, activity, depth, project: '', hasChildren: false });
const group = (name, ...rows) => ({ project: { key: name, name }, rows });
const shape = (groups) => groups.map((g) => `${g.project.name}: ${g.rows.map((r) => '-'.repeat(r.depth) + r.id).join(' ')}`);
const values = { title: (r) => r.title, active: (r) => r.activity ?? 0 };

// beta holds the newest chat; in alpha, p has two children
const groups = [
  group('beta', row('n', 'mango', 90), row('o', 'apple', 10)),
  group('alpha', row('p', 'zulu', 50), row('c1', 'yak', 40, 1), row('g', 'gnu', 5, 2), row('c2', 'bee', 30, 1), row('q', 'cat', 20)),
];

test('a click goes ascending, then descending, then back to the default', () => {
  const up = cycle(undefined, 'title');
  assert.equal(up, 'title:asc');
  assert.equal(cycle(up, 'title'), 'title:desc');
  assert.equal(cycle('title:desc', 'title'), undefined);
  assert.equal(cycle('title:desc', 'active'), 'active:asc');
});

test('a saved choice that is no choice means the default', () => {
  assert.deepEqual(parseSort('drive:desc'), { key: 'drive', desc: true });
  for (const bad of [undefined, null, '', 'title', 'bytes:asc', 'title:up']) assert.equal(parseSort(bad), undefined);
});

test('the default leaves the groups as they were read', () => {
  assert.equal(sortGroups(groups, undefined, values), groups);
});

test('by title: groups by project name, siblings by title, children stay under their parent', () => {
  assert.deepEqual(shape(sortGroups(groups, 'title:asc', values)), ['alpha: q p -c2 -c1 --g', 'beta: o n']);
  assert.deepEqual(shape(sortGroups(groups, 'title:desc', values)), ['beta: n o', 'alpha: p -c1 --g -c2 q']);
});

test('by last active: a group goes by its newest chat', () => {
  assert.deepEqual(shape(sortGroups(groups, 'active:asc', values)), ['alpha: q p -c2 -c1 --g', 'beta: o n']);
  assert.deepEqual(shape(sortGroups(groups, 'active:desc', values)), ['beta: n o', 'alpha: p -c1 --g -c2 q']);
});

test('by a state column: a group goes by its first row, ties newest first either way', () => {
  const rank = { n: 0, o: 0, p: 0, c1: 0, c2: 4, g: 0, q: 3 };
  const by = { ...values, drive: (r) => rank[r.id] };
  assert.deepEqual(shape(sortGroups(groups, 'drive:desc', by)), ['alpha: q p -c2 -c1 --g', 'beta: n o']);
  assert.deepEqual(shape(sortGroups(groups, 'drive:asc', by)), ['beta: n o', 'alpha: p -c1 --g -c2 q']);
});

test('a column the table does not have leaves the default', () => {
  assert.equal(sortGroups(groups, 'mirror:asc', values), groups);
});

test('a child whose parent the filter keeps out does not move under another chat', () => {
  const all = [row('a', 'b', 1), row('other', 'c', 3), row('mid', 'd', 4, 1), row('orphan', 'a', 2, 2)];
  const found = [group('x', all[0], all[3])];
  assert.deepEqual(shape(sortGroups(found, 'title:asc', values, all)), ['x: --orphan a']);
});

test('a flat table sorts its rows, ties as they were', () => {
  const rows = [{ t: 'b', n: 1 }, { t: 'A', n: 2 }, { t: 'a', n: 3 }];
  assert.deepEqual(sortBy(rows, 'title:asc', { title: (r) => r.t }).map((r) => r.n), [2, 3, 1]);
  assert.deepEqual(sortBy(rows, 'title:desc', { title: (r) => r.t }).map((r) => r.n), [1, 2, 3]);
  assert.equal(sortBy(rows, undefined, {}), rows);
});
