// Run by "npm test": what a quota bar of the sidebar says and how it is tinted (UI-18).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { barLabel, barLevel } from '../src/shell/quota.ts';

test('a bar carries its window and the rounded percent, a dash when unknown', () => {
  assert.equal(barLabel('5h', 3.4), '5h 3%');
  assert.equal(barLabel('wk', 69), 'wk 69%');
  assert.equal(barLabel('5h', null), '5h —');
});

test('unknown is hatched; from 80% as shown the tint is the stronger one', () => {
  assert.equal(barLevel(null), 'unk');
  assert.equal(barLevel(79.4), undefined);
  assert.equal(barLevel(79.6), 'hi');
  assert.equal(barLevel(100), 'hi');
});
