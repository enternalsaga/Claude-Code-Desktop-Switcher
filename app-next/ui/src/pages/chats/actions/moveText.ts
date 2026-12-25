// UI-61: what Move says about what it writes. A Claude to Claude move copies only the chat's record (a few hundred KB); the
// transcript is shared by every profile. Pure, so node tests it; the size formatter is passed in.
type Size = (bytes: number) => string;

/** The preview's change cell of a move row: `Copy to X · record 293 KB, transcript shared`; with no size (a rename, an attach), `Copy to X`. */
export const copyTo = (name: string, bytes: number, size: Size) =>
  bytes > 0 ? `Copy to ${name} · record ${size(bytes)}, transcript shared` : `Copy to ${name}`;

/** The result's copied part: `5 copied (records 1.4 MB; the transcripts stay shared)`. */
export function copiedText(moves: number, bytes: number, size: Size) {
  if (!moves) return '';
  const one = moves === 1;
  return bytes > 0
    ? `${moves} copied (${one ? 'record' : 'records'} ${size(bytes)}; the ${one ? 'transcript stays' : 'transcripts stay'} shared)`
    : `${moves} copied`;
}

/** The title of the "Tick newer" button when it can act. */
export const tickNewerTip = (k: number, target: string) => `Tick the ${k} ${k === 1 ? 'chat' : 'chats'} that ${k === 1 ? 'is' : 'are'} newer here than in ${target}`;
