import assert from 'node:assert/strict';
import { test } from 'node:test';
import { noticeSlot } from '../src/shell/noticeSlot.ts';

// in the order showNotice keeps them: the newest last; "todo…" is an info that asks the user to do something
const list = (...ids) => ids.map((id) => ({
  id, kind: id[0] === 'w' ? 'warn' : id[0] === 'o' ? 'ok' : 'info', needsAction: id.startsWith('todo') || undefined, text: id,
}));
const slot = (...ids) => {
  const { shown, rest, restUrgent } = noticeSlot(list(...ids));
  return { shown: shown?.id, rest: rest.map((n) => n.id), restUrgent };
};

test('no notices show nothing', () => {
  assert.deepEqual(slot(), { shown: undefined, rest: [], restUrgent: false });
});

test('one notice is shown and none waits', () => {
  assert.deepEqual(slot('ok1'), { shown: 'ok1', rest: [], restUrgent: false });
});

test('the newest notice is shown and the others wait, newest first', () => {
  assert.deepEqual(slot('ok1', 'info1', 'ok2'), { shown: 'ok2', rest: ['info1', 'ok1'], restUrgent: false });
});

test('a warning is shown over newer notices', () => {
  assert.deepEqual(slot('ok1', 'warn1', 'ok2', 'info1'), { shown: 'warn1', rest: ['info1', 'ok2', 'ok1'], restUrgent: false });
});

test('of two warnings the newest is shown, and the other one is told as waiting', () => {
  assert.deepEqual(slot('warn1', 'warn2', 'ok1'), { shown: 'warn2', rest: ['ok1', 'warn1'], restUrgent: true });
});

test('a notice that asks for something is shown over newer notices', () => {
  assert.deepEqual(slot('ok1', 'todo1', 'ok2'), { shown: 'todo1', rest: ['ok2', 'ok1'], restUrgent: false });
});

test('the newest of the urgent notices is shown, warning or not', () => {
  assert.deepEqual(slot('warn1', 'todo1', 'ok1'), { shown: 'todo1', rest: ['ok1', 'warn1'], restUrgent: true });
});

test('a waiting notice that asks for something is told as waiting', () => {
  assert.deepEqual(slot('todo1', 'warn1'), { shown: 'warn1', rest: ['todo1'], restUrgent: true });
});
