// Run by "npm test": what a quota bar of the sidebar says and how it is tinted (UI-18).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { barLabel, barLevel, staleNotice } from '../src/shell/quota.ts';
import { stamp } from '../src/shell/time.ts';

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

test('an old reading of a running profile asks for a right-click on its tray icon', () => {
  assert.equal(staleNotice('XMAI', true, '14:02'), "Claude updates this only when its tray icon is used: right-click XMAI's Claude icon in the tray, and the bars update by themselves.");
});

test('a profile that is not running says so, with the time of the numbers when there are any', () => {
  assert.equal(staleNotice('DL1', false, '22:47'), 'DL1 is not running, and Claude records usage only while it runs. These numbers are from 22:47.');
  assert.equal(staleNotice('Account 4', false, null), 'Account 4 is not running, and Claude records usage only while it runs.');
});

test('the time of a reading carries its date when it is not from today', () => {
  const now = new Date(2026, 11, 11, 12, 0);
  assert.equal(stamp(new Date(2026, 11, 11, 0, 54), now), '00:54');
  assert.equal(stamp(new Date(2026, 11, 9, 22, 47), now), 'Dec 9, 22:47');
});
