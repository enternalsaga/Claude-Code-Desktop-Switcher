// How narrow a ListView can be before it has to scroll sideways, read from its column template.

/** The px of every fixed column and every minmax() minimum; a column with no minimum counts as nothing. */
export const minWidth = (cols: string) => cols.split(' ').reduce((sum, track) => sum + (parseFloat(/^(?:minmax\()?(\d+px)/.exec(track)?.[1] ?? '0')), 0);
