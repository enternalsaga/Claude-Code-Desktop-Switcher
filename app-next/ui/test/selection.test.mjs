import { test } from 'node:test';
import assert from 'node:assert/strict';
import { select } from '../src/components/selection.ts';

const order = ['a', 'b', 'c', 'd', 'e'];
const pick = (set, anchor, id, keys = {}, ids = order) => {
  const r = select(ids, new Set(set), anchor, id, { ctrl: false, shift: false, ...keys });
  return [[...r.set].sort().join(''), r.anchor];
};

test('a plain click selects that row only and anchors it', () => {
  assert.deepEqual(pick(['a', 'b'], 'a', 'd'), ['d', 'd']);
});

test('Ctrl toggles the row and anchors it', () => {
  assert.deepEqual(pick(['a'], 'a', 'c', { ctrl: true }), ['ac', 'c']);
  assert.deepEqual(pick(['a', 'c'], 'c', 'a', { ctrl: true }), ['c', 'a']);
});

test('Shift replaces the set with the range from the anchor, either way, and keeps the anchor', () => {
  assert.deepEqual(pick(['a'], 'b', 'd', { shift: true }), ['bcd', 'b']);
  assert.deepEqual(pick(['e'], 'c', 'a', { shift: true }), ['abc', 'c']);
});

test('Ctrl+Shift adds the range', () => {
  assert.deepEqual(pick(['a'], 'c', 'd', { ctrl: true, shift: true }), ['acd', 'c']);
});

test('the range is in the order of the view', () => {
  assert.deepEqual(pick([], 'e', 'a', { shift: true }, ['c', 'e', 'b', 'a', 'd']), ['abe', 'e']);
});

test('without a visible anchor, Shift is a plain click', () => {
  assert.deepEqual(pick(['a'], undefined, 'c', { shift: true }), ['c', 'c']);
  assert.deepEqual(pick(['a'], 'hidden', 'c', { shift: true }), ['c', 'c']);
  assert.deepEqual(pick(['a'], undefined, 'c', { ctrl: true, shift: true }), ['ac', 'c']);
});
