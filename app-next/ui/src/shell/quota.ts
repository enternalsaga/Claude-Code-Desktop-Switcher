// What a quota bar of the sidebar says and how it is tinted (UI-18).
export const percent = (v: number | null) => (v === null ? '—' : `${Math.round(v)}%`);

export const barLabel = (window: '5h' | 'wk', v: number | null) => `${window} ${percent(v)}`;

/** "unk" is hatched; "hi" is the stronger tint, from 80% as the label shows it. */
export const barLevel = (v: number | null) => (v === null ? 'unk' : Math.round(v) >= 80 ? 'hi' : undefined);
