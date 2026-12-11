// Open folder, Reveal file, Copy id and Export Markdown of a chat row (UI-42C). The chats are only read.
import { useEffect, useState } from 'preact/hooks';
import { call, runJob, type ChatFileInfo, type ChatFileResult } from '../../../bridge';
import type { MenuEntry } from '../../../components/Menu';
import { failureText, tell } from '../../../dialogs/profile/store';
import { hideNotice, type Harness } from '../../../shell/store';

export interface FileTarget {
  profileId: string;
  chatId: string;
}

const warn = (text: string) => tell('chatfile', 'warn', text);

async function open(run: () => Promise<ChatFileResult>) {
  hideNotice('chatfile');
  try {
    const result = await run();
    if (result.status !== 'done') warn(result.reason ?? 'Could not open it.');
  } catch (error) {
    warn(failureText(error));
  }
}

/** One file per chat into a folder the user picks; every chat that failed is named. */
export async function exportChats(harness: Harness, targets: FileTarget[]) {
  hideNotice('chatfile');
  try {
    const { path } = await call('dialog.pickFolder', { title: 'Export Markdown to', initial: null });
    if (!path) return;
    const chats = targets.map(({ profileId, chatId }) => ({ profileId, chatId }));
    const { rows } = await runJob('chatFile.export', { harness, chats, folder: path }).result;
    const failed = rows.filter((r) => r.status !== 'done');
    const done = rows.length - failed.length;
    const said = `Exported ${done === rows.length ? done : `${done} of ${rows.length}`} chat${rows.length === 1 ? '' : 's'} to ${path}.`;
    if (!failed.length) tell('chatfile', 'ok', said);
    else warn(`${said} ${failed.map((r) => `${r.title}: ${r.reason}`).join(' · ')}`);
  } catch (error) {
    warn(failureText(error));
  }
}

/** The four entries of a row's menu. They are off, saying why, until the host has looked for the folder and the file. */
export function useFileEntries(harness: Harness, target: FileTarget | undefined): MenuEntry[] {
  const [info, setInfo] = useState<ChatFileInfo & { of: string }>();
  const key = target ? `${harness}|${target.profileId}|${target.chatId}` : '';
  useEffect(() => {
    if (!target) return;
    void call('chatFile.info', { harness, profileId: target.profileId, chatId: target.chatId })
      .then((found) => setInfo({ ...found, of: key }))
      .catch((error) => warn(failureText(error)));
  }, [key]);
  if (!target) return [];
  const found = info?.of === key ? info : undefined;
  const why = (reason: string | null | undefined) => (found ? (reason ?? undefined) : 'Looking for the chat…');
  const at = { harness, profileId: target.profileId, chatId: target.chatId };
  return [
    { label: 'Open folder', disabled: why(found?.folderWhy), onSelect: () => void open(() => call('chatFile.openFolder', at)) },
    { label: 'Reveal file', disabled: why(found?.fileWhy), onSelect: () => void open(() => call('chatFile.reveal', at)) },
    { label: 'Copy id', disabled: why(found?.sessionId ? null : found?.fileWhy), onSelect: () => void navigator.clipboard.writeText(found!.sessionId) },
    { label: 'Export Markdown…', disabled: why(found?.fileWhy), onSelect: () => void exportChats(harness, [target]) },
  ];
}
