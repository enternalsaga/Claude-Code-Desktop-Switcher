import { signal } from '@preact/signals';
import type { ShellProfile } from '../../shell/store';

/** The profile whose dialog is open. */
export const missingFor = signal<ShellProfile | null>(null);

export const openMissing = (p: ShellProfile) => {
  missingFor.value = p;
};
