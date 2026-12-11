import { test } from 'node:test';
import assert from 'node:assert/strict';
import { addAll, hiddenOf, highlight, keyTicks, lit, seeView, select, tickedText, tickRows } from '../src/components/selection.ts';

const order = ['a', 'b', 'c', 'd', 'e'];
const sorted = (set) => [...set].sort().join('');
const click = (highlight, anchor, id, keys = {}, ids = order) => {
  const r = select(ids, new Set(highlight), anchor, id, { ctrl: false, shift: false, ...keys });
  return [sorted(r.set), r.anchor];
};
const box = (ticks, highlight, id) => sorted(tickRows(new Set(ticks), highlight, id));

test('a click highlights that row only and anchors it; ticks are another set', () => {
  const ticks = new Set(['b']);
  assert.deepEqual(click(['a', 'b'], 'a', 'd'), ['d', 'd']);
  assert.equal(sorted(ticks), 'b');
});

test('Ctrl toggles the highlight of a row', () => {
  assert.deepEqual(click(['a'], 'a', 'c', { ctrl: true }), ['ac', 'c']);
  assert.deepEqual(click(['a', 'c'], 'c', 'a', { ctrl: true }), ['c', 'a']);
});

test('Shift highlights anchor..row in view order, Ctrl+Shift adds it', () => {
  assert.deepEqual(click(['a'], 'b', 'd', { shift: true }), ['bcd', 'b']);
  assert.deepEqual(click(['e'], 'c', 'a', { shift: true }), ['abc', 'c']);
  assert.deepEqual(click([], 'e', 'a', { shift: true }, ['c', 'e', 'b', 'a', 'd']), ['abe', 'e']);
  assert.deepEqual(click(['a'], 'c', 'd', { ctrl: true, shift: true }), ['acd', 'c']);
  assert.deepEqual(click(['a'], 'hidden', 'c', { shift: true }), ['c', 'c']);
});

test('a box outside the highlight, or on its only row, toggles that row', () => {
  assert.equal(box(['a'], ['b', 'c'], 'e'), 'ae');
  assert.equal(box(['a'], ['a'], 'a'), '');
  assert.equal(box([], [], 'b'), 'b');
});

test('a box in a highlight of several rows gives them all its new state', () => {
  assert.equal(box(['b', 'x'], ['a', 'b', 'c'], 'a'), 'abcx');
  assert.equal(box(['a', 'c', 'x'], ['a', 'b', 'c'], 'a'), 'x');
});

test('Enter and Space tick the highlighted rows, or the focused one', () => {
  const key = (ticks, highlight, id) => sorted(keyTicks(new Set(ticks), highlight, id));
  assert.equal(key([], [], 'b'), 'b');
  assert.equal(key(['b'], ['b'], 'b'), '');
  assert.equal(key(['a'], ['a', 'b'], 'b'), 'ab');
  assert.equal(key(['a'], ['a', 'b'], 'e'), 'ab');
  assert.equal(key(['a', 'b'], ['a', 'b'], 'e'), '');
});

test('ticks stay across a filter: Ctrl+A, filter, untick the highlighted two', () => {
  const all = addAll(order, new Set(['x']));
  assert.equal(sorted(all), 'abcdex');
  const shown = ['b', 'd'];
  // Ctrl+A highlighted every row; the box acts on the ones still on screen
  const left = tickRows(all, shown, 'b');
  assert.equal(sorted(left), 'acex');
  assert.equal(hiddenOf(left, shown), 4);
});

test('the count says how many ticked rows the filter hides', () => {
  assert.equal(tickedText(5, 0), '5 ticked');
  assert.equal(tickedText(5, 2), '5 ticked (2 hidden by the filter)');
});

test('a view change clears the highlight, so the next box acts on one row; ticks stay', () => {
  seeView('chats', 'all');
  highlight('chats', new Set(['a', 'b', 'c']));
  seeView('chats', 'all'); // a repaint of the same view
  assert.equal(lit('chats', 'b'), true);
  seeView('chats', 'search the');
  assert.deepEqual(['a', 'b', 'c'].filter((id) => lit('chats', id)), []);
  assert.equal(box(['a', 'b', 'c'], ['a', 'b', 'c'].filter((id) => lit('chats', id)), 'b'), 'ac');
});
