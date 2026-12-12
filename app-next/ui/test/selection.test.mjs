import { test } from 'node:test';
import assert from 'node:assert/strict';
import { dragGroup, dropHighlight, hiddenOf, highlight, keyTicks, lit, seeView, select, selectionKey, tickBox, tickedText, tickRows } from '../src/components/selection.ts';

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

test('ticks stay across a filter: tick all, filter, untick the highlighted two', () => {
  const all = tickRows(new Set(['x']), order, 'a');
  assert.equal(sorted(all), 'abcdex');
  const shown = ['b', 'd'];
  const left = tickRows(all, shown, 'b');
  assert.equal(sorted(left), 'acex');
  assert.equal(hiddenOf(left, shown), 4);
});

// a list of rows 'a', 'b', 'c' as the keys and the boxes see it
const list = { querySelectorAll: () => ['a', 'b', 'c'].map((sel) => ({ dataset: { sel } })), closest: () => list };
const press = (key, { inside = null, field = false, ctrl = true } = {}) => {
  globalThis.document = { querySelector: () => inside, getElementById: () => list };
  selectionKey({ key, ctrlKey: ctrl, target: { matches: () => field }, preventDefault: () => {} }, 'rows');
};
const litRows = () => ['a', 'b', 'c'].filter((id) => lit('rows', id)).join('');

test('Ctrl+A highlights every row on screen and ticks none; one box then ticks them all', () => {
  highlight('rows', new Set());
  let ticks = new Set(['x']);
  press('a');
  assert.equal(litRows(), 'abc');
  assert.equal(sorted(ticks), 'x');
  tickBox({ currentTarget: list }, 'b', { list: 'rows', set: ticks, save: (next) => (ticks = next) });
  assert.equal(sorted(ticks), 'abcx');
});

test('Ctrl+A is left alone while typing, in a dialog or in a menu; Esc drops the highlight', () => {
  highlight('rows', new Set());
  press('a', { field: true });
  press('a', { inside: {} });
  assert.equal(litRows(), '');
  press('a');
  press('Escape', { ctrl: false });
  assert.equal(litRows(), '');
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

// UI-46: a drag takes the group it is held in
const drag = (lit, ticks, id) => dragGroup(order, lit, new Set(ticks), id);

test('a drag inside a highlight of 2 or more rows takes every highlighted row, in list order', () => {
  assert.deepEqual(drag(['d', 'b'], [], 'b'), { ids: ['b', 'd'], by: 'highlight' });
});

test('a drag of a ticked row outside the highlight takes every tick', () => {
  assert.deepEqual(drag(['a', 'b'], ['c', 'e'], 'c'), { ids: ['c', 'e'], by: 'ticks' });
});

test('a drag of an unmarked row takes that row alone, whatever is highlighted or ticked', () => {
  assert.deepEqual(drag(['a', 'b'], ['c'], 'd'), { ids: ['d'], by: 'row' });
});

test('the highlight wins over ticks when the row is in both', () => {
  assert.deepEqual(drag(['a', 'b', 'c'], ['b', 'e'], 'b'), { ids: ['a', 'b', 'c'], by: 'highlight' });
});

test('a highlight of one row drags like a normal drag', () => {
  assert.deepEqual(drag(['a'], [], 'a'), { ids: ['a'], by: 'row' });
  assert.deepEqual(drag(['b'], ['b', 'c'], 'b'), { ids: ['b', 'c'], by: 'ticks' });
});

test('highlighted rows that are not in the list are not taken', () => {
  assert.deepEqual(drag(['a', 'zz'], [], 'a'), { ids: ['a'], by: 'row' });
});

test('after a drop the highlight is gone and the ticks are not touched', () => {
  highlight('t46', new Set(['a', 'b']));
  dropHighlight('t46');
  assert.equal(lit('t46', 'a'), false);
});
