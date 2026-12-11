// Run by "npm test": the filters of the Storage page (UI-21).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { matches, noFilter, profileOptions, sortValues, sourceOptions } from '../src/pages/storage/filter.ts';
import { sortBy } from '../src/pages/chats/sort.ts';

const MB = 1024 * 1024;
const row = (key, profiles, extra = {}) => ({ key, title: key, harness: 'claude', profiles, bytes: MB, lastActivity: 1, when: '', folder: '', state: 'idle', source: 'CLI', ...extra });
const rows = [
  row('a', ['NBA', 'XMAI']),
  row('b', []),
  row('c', ['Default'], { harness: 'codex' }),
  row('d', ['XMAI']),
  row('e', ['Studio'], { harness: 'antigravity' }),
];
const keys = (filter) => rows.filter((r) => matches(r, { ...noFilter, ...filter })).map((r) => r.key).join('');

test('no filter keeps every row', () => {
  assert.equal(keys({}), 'abcde');
});

test('the options are All and every profile that occurs, sorted, with CLI only for a row of none', () => {
  assert.deepEqual(profileOptions(rows), ['CLI only', 'Default', 'NBA', 'Studio', 'XMAI']);
  assert.deepEqual(profileOptions([]), []);
});

test('a row shared by several profiles matches each of them', () => {
  assert.equal(keys({ profile: 'NBA' }), 'a');
  assert.equal(keys({ profile: 'XMAI' }), 'ad');
});

test('CLI only matches the rows with no profile', () => {
  assert.equal(keys({ profile: 'CLI only' }), 'b');
});

test('the profile adds to the other filters', () => {
  assert.equal(keys({ profile: 'XMAI', harness: 'claude', search: 'd' }), 'd');
  assert.equal(keys({ profile: 'Default', harness: 'claude' }), '');
});

test('a profile that is no longer listed leaves nothing', () => {
  assert.equal(keys({ profile: 'Gone' }), '');
});

const made = [row('f', [], { source: 'vscode' }), row('g', ['NBA'], { source: 'Desktop' }), row('h', [], { source: 'CLI' })];
const from = (sources) => made.filter((r) => matches(r, { ...noFilter, sources })).map((r) => r.key).join('');

test('the source filter keeps the rows of any chosen source, and every row with none chosen', () => {
  assert.deepEqual(sourceOptions(made), ['CLI', 'Desktop', 'vscode']);
  assert.equal(from([]), 'fgh');
  assert.equal(from(['CLI']), 'h');
  assert.equal(from(['Desktop', 'vscode']), 'fg');
});

test('rows sort by source, both ways', () => {
  const sorted = (choice) => sortBy(made, choice, sortValues).map((r) => r.key).join('');
  assert.equal(sorted('source:asc'), 'hgf');
  assert.equal(sorted('source:desc'), 'fgh');
});

test('the source menu lists each name once, whichever harness it is of', () => {
  const both = [row('i', [], { source: 'CLI' }), row('j', ['Default'], { source: 'CLI', harness: 'codex' })];
  assert.deepEqual(sourceOptions(both), ['CLI']);
});
