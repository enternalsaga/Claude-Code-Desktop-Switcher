// Run by "npm test": what each column of the Storage sessions table sorts by (UI-64).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { harnessName, sortValues, stateText } from '../src/pages/storage/filter.ts';
import { parseSort, sortBy } from '../src/pages/chats/sort.ts';

test('a click on any column with a value is a sort that parses', () => {
  for (const key of Object.keys(sortValues)) assert.deepEqual(parseSort(`${key}:desc`), { key, desc: true }, key);
});

const row = (key, extra = {}) => ({ key, title: key, harness: 'claude', profiles: ['NBA'], bytes: 1, lastActivity: 1, when: '', folder: 'work', state: 'idle', source: 'CLI', archived: false, ...extra });

test('harness, profiles and folder sort by the text of their cell', () => {
  assert.equal(sortValues.harness(row('a', { harness: 'antigravity' })), 'Antigravity');
  assert.equal(sortValues.harness(row('a', { harness: 'other' })), 'other');
  assert.equal(sortValues.profiles(row('a', { profiles: ['NBA', 'XMAI'] })), 'NBA, XMAI');
  assert.equal(sortValues.profiles(row('a', { profiles: [] })), 'CLI only');
  assert.equal(sortValues.folder(row('a', { folder: '' })), 'no folder');
  assert.equal(harnessName.codex, 'Codex');
});

test('size sorts by the bytes, both ways', () => {
  const rows = [row('a', { bytes: 9 }), row('b', { bytes: 100 }), row('c', { bytes: 20 })];
  const sorted = (choice) => sortBy(rows, choice, sortValues).map((r) => r.key).join('');
  assert.equal(sorted('size:asc'), 'acb');
  assert.equal(sorted('size:desc'), 'bca');
});

test('an archived session sorts after every other state', () => {
  const rows = [row('a', { archived: true }), row('b', { state: 'unreadable' }), row('c'), row('d', { state: 'recent' }), row('e', { archived: true, state: 'recent' })];
  const byState = [...rows].sort((x, y) => sortValues.state(x).localeCompare(sortValues.state(y))).map((r) => r.key).join('');
  assert.equal(byState, 'cdbae');
  assert.equal(stateText(row('a', { state: 'recent' }), true), 'Recent (included)');
});
