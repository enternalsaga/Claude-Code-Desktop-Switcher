import { test } from 'node:test';
import assert from 'node:assert/strict';
import { oneAtATime } from '../src/pages/chats/oneAtATime.ts';

// a read that ends when the test says so
function reads() {
  const started = [], ends = [];
  const go = oneAtATime((key) => (started.push(key), new Promise((end) => ends.push(end))));
  const end = async () => {
    ends.shift()();
    await new Promise((r) => setImmediate(r));
  };
  return { go, started, end };
}

test('an action that ends during a refresh leads to exactly one more', async () => {
  const { go, started, end } = reads();
  void go('a');
  void go('a', true);
  void go('a', true);
  assert.deepEqual(started, ['a']);
  await end();
  assert.deepEqual(started, ['a', 'a']);
  await end();
  assert.deepEqual(started, ['a', 'a']);
});

test('a call that changed nothing is dropped while one runs, and each list runs by itself', async () => {
  const { go, started, end } = reads();
  void go('a');
  void go('a');
  void go('b');
  assert.deepEqual(started, ['a', 'b']);
  await end();
  await end();
  void go('a');
  assert.deepEqual(started, ['a', 'b', 'a']);
});

test('a read that fails does not leave its list stuck', async () => {
  let runs = 0;
  const go = oneAtATime(async () => {
    runs++;
    throw new Error('no');
  });
  await assert.rejects(go('a'));
  await assert.rejects(go('a'));
  assert.equal(runs, 2);
});
