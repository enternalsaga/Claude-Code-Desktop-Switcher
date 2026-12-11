import { test } from 'node:test';
import assert from 'node:assert/strict';
import { offerLabel, pipelineWaits, storageWaits, waitingFor } from '../src/shell/queuePlan.ts';

const name = (harness, id) => `${harness}:${id}`;
const profile = (harness, id) => ({ harness, id, name: `${harness}:${id}` });

test('the offer names the profiles it waits for', () => {
  assert.equal(offerLabel([profile('claude', 'A')]), 'Run when claude:A closes');
  assert.equal(offerLabel([profile('claude', 'A'), profile('codex', 'b')]), 'Run when claude:A and codex:b close');
});

test('a plan waits for what it would restart and for the app a chat is to move into', () => {
  const plan = {
    steps: [{ stepId: '2', targetHarness: 'antigravity', targetProfileId: 'g' }],
    rows: [{ stepId: '1', status: 'would-do', reason: '' }, { stepId: '2', status: 'skipped', reason: 'close-first' }],
    willRestart: ['A'],
  };
  assert.deepEqual(pipelineWaits(plan, name), [profile('claude', 'A'), profile('agy', 'g')]);
  assert.deepEqual(pipelineWaits({ steps: [], rows: [], willRestart: [] }, name), []);
});

test('the rows of a storage confirmation that can wait, with each profile once', () => {
  const wait = (id, chatId) => ({ profiles: [profile('claude', id)], pick: { harness: 'claude', profileId: id, chatId, title: chatId } });
  const waits = storageWaits({ blocked: [{ wait: wait('A', '1') }, { wait: null }, { wait: wait('A', '2') }] });
  assert.deepEqual(waits.profiles, [profile('claude', 'A')]);
  assert.deepEqual(waits.chats.map((c) => c.chatId), ['1', '2']);
});

test('a profile counts the items that still wait for it', () => {
  const items = ['waiting', 'running', 'done', 'failed'].map((state) => ({ state, profiles: [profile('claude', 'A')] }));
  assert.equal(waitingFor(items, 'claude', 'a'), 2);
  assert.equal(waitingFor(items, 'codex', 'A'), 0);
});
