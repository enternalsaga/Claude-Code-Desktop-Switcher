// What a quota bar of the sidebar says and how it is tinted (UI-18).
export const percent = (v: number | null) => (v === null ? '—' : `${Math.round(v)}%`);

export const barLabel = (window: '5h' | 'wk', v: number | null) => `${window} ${percent(v)}`;

/** What "Refresh quota" says when Claude's reading is old; asOf is its time, null before the first one. */
export const staleNotice = (name: string, running: boolean, asOf: string | null) =>
  running
    ? `Claude updates this only when its tray icon is used: right-click ${name}'s Claude icon in the tray, and the bars update by themselves.`
    : `${name} is not running, and Claude records usage only while it runs.${asOf ? ` These numbers are from ${asOf}.` : ''}`;

/** "unk" is hatched; "hi" is the stronger tint, from 80% as the label shows it. */
export const barLevel = (v: number | null) => (v === null ? 'unk' : Math.round(v) >= 80 ? 'hi' : undefined);
