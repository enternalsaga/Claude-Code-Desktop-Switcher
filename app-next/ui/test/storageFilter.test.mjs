// Run by "npm test": the filters of the Storage page (UI-21).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { matches, noFilter, profileOptions } from '../src/pages/storage/filter.ts';

const MB = 1024 * 1024;
const row = (key, profiles, extra = {}) => ({ key, title: key, harness: 'claude', profiles, bytes: MB, lastActivity: 1, when: '', folder: '', state: 'idle', ...extra });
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
