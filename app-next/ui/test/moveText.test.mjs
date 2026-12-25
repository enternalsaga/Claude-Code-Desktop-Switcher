import { test } from 'node:test';
import assert from 'node:assert/strict';
import { copiedText, copyTo, tickNewerTip } from '../src/pages/chats/actions/moveText.ts';

const size = (n) => `${n / 1000} KB`;

test('the preview of a move says how big the record is, and nothing when no record is copied', () => {
  assert.equal(copyTo('XMAI', 293000, size), 'Copy to XMAI · record 293 KB, transcript shared');
  // a rename or an attach copies no record
  assert.equal(copyTo('XMAI', 0, size), 'Copy to XMAI');
});

test('the result says the records and that the transcripts stay shared', () => {
  assert.equal(copiedText(1, 293000, size), '1 copied (record 293 KB; the transcript stays shared)');
  assert.equal(copiedText(3, 1400000, size), '3 copied (records 1400 KB; the transcripts stay shared)');
  // no move, and moves that wrote no record
  assert.equal(copiedText(0, 0, size), '');
  assert.equal(copiedText(2, 0, size), '2 copied');
});

test('"Tick newer" says chat for one and chats for more', () => {
  assert.equal(tickNewerTip(1, 'XMAI'), 'Tick the 1 chat that is newer here than in XMAI');
  assert.equal(tickNewerTip(4, 'XMAI'), 'Tick the 4 chats that are newer here than in XMAI');
});
