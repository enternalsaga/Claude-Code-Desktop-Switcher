// How numbers read on the pages.
const MB = 1024 * 1024;

/** "1.5 KB", "72 MB", "3.3 GB". */
export function size(bytes: number) {
  if (bytes < 1024) return `${bytes} B`;
  const [value, unit] = bytes < MB ? [bytes / 1024, 'KB'] : bytes < 1024 * MB ? [bytes / MB, 'MB'] : [bytes / MB / 1024, 'GB'];
  return `${Number(value.toFixed(1))} ${unit}`;
}
