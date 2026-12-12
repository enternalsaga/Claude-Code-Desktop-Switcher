import assert from 'node:assert/strict';
import { test } from 'node:test';
import { orcaVerdict, toggleWarnings } from '../src/pages/storage/orcaVerdict.ts';

const report = [{ path: 'C:\\w\\a', verdict: 'no-rule-matched' }, { path: 'C:\\w\\b', verdict: 'pinned' }];

test('the preview wins over the report, whatever the case and the trailing backslash', () => {
  const preview = [{ path: 'c:\\W\\A', verdict: 'would remove' }];
  assert.equal(orcaVerdict('C:\\w\\a\\', preview, report), 'would remove');
  assert.equal(orcaVerdict('C:\\w\\b', preview, report), 'pinned');
});

test('without a row in either, Orca says nothing', () => {
  assert.equal(orcaVerdict('C:\\w\\c', undefined, report), '–');
});

test('a toggle that is on warns, one that is unknown says so, one that is off says nothing', () => {
  assert.deepEqual(toggleWarnings({ agentTranscripts: false, orcaChats: false }), []);
  assert.deepEqual(toggleWarnings({ agentTranscripts: true, orcaChats: null }), [
    'Orca deletes transcripts for good when it removes a workspace (deleteAgentTranscriptsWithWorkspace).',
    'Whether Orca deletes transcripts when it removes a workspace is unknown (deleteOrcaChatsWithWorkspace).',
  ]);
});
