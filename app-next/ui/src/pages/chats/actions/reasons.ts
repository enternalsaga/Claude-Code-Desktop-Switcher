// Core's reason of a row that is not applied, in words. A reason that is already a sentence is shown as it is.
const reasons: Record<string, string> = {
  'no-profile': 'That profile is not there any more',
  'no-chat-folder': 'That profile has no chat folder yet: open it once',
  'row-gone': 'The chat is not there any more',
  'already-listed': 'Already listed there',
  merged: 'Merged by an earlier step',
  archived: 'Archived by an earlier step',
  'parent-gone': 'The chosen parent is not there any more',
  unchanged: 'Already there',
  'moves-with-parent': 'Moves with its parent',
  'summary-unavailable': 'Summary is not available yet',
  'need-two-chats': 'A merge needs two chats',
  // until the new app has its Storage settings (P5), the folder is chosen in the old one
  'needs-archive-target': 'No archive folder is chosen: set one with Change… on the Storage page',
  'no-transcript': 'No transcript on this computer',
  working: 'The chat is working right now',
  'merge-incomplete': 'Another chat of this merge cannot be merged',
  'did-not-quit': 'The profile did not quit',
  'profile-running': 'The profile is running',
  'not-in-plan': 'Changed since the preview',
  'close-first': 'The target app is open: close it first',
  'needs-root': 'The folder of this chat is not known on this computer',
  'kind-mismatch': 'Antigravity and Antigravity IDE chats do not go into each other',
  'no-native': 'This chat has no file to copy',
  empty: 'The new name is empty',
  'transcript-in-use': 'A running profile has this chat too',
  'file-in-use': 'Another program has its file open',
  'already-archived': 'Already archived',
};

export const reasonText = (reason: string) => reasons[reason] ?? reason;
