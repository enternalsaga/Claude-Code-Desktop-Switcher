import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cycle, parseSort, sortGroups } from '../src/pages/chats/sort.ts';

const row = (id, depth = 0) => ({ id, depth, activity: 0 });
const groups = [
  { project: { name: 'a' }, rows: [row('none'), row('small'), row('child-none', 1), row('child-big', 1)] },
  { project: { name: 'b' }, rows: [row('unread')] },
  { project: { name: 'c' }, rows: [row('big')] },
];
const bytes = { small: 10, 'child-big': 500, big: 900 };
const values = { size: (r) => bytes[r.id] };
const shape = (sorted) => sorted.map((g) => `${g.project.name}: ${g.rows.map((r) => r.id).join(' ')}`);

test('size is a column to sort by', () => {
  assert.deepEqual(parseSort('size:desc'), { key: 'size', desc: true });
  assert.equal(cycle(undefined, 'size'), 'size:asc');
});

test('a chat of unknown size goes last, whichever way, and so does a group of them', () => {
  assert.deepEqual(shape(sortGroups(groups, 'size:asc', values)), ['a: small child-big child-none none', 'c: big', 'b: unread']);
  assert.deepEqual(shape(sortGroups(groups, 'size:desc', values)), ['c: big', 'a: small child-big child-none none', 'b: unread']);
});
