import { signal } from '@preact/signals';

/** The profile whose dialog is open. */
export const missingFor = signal<{ id: string; name: string } | null>(null);

export const openMissing = (p: { key: string; name: string }) => {
  missingFor.value = { id: p.key.slice(p.key.indexOf('|') + 1), name: p.name };
};
