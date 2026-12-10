// Which Drive dialog is open. The preview is opened by the chats page (Push, Pull) and the Drive page (Pull to…).
import { signal } from '@preact/signals';

export interface SyncRequest {
  profileId: string;
  tab: 'pull' | 'push';
  /** Chat keys the Pull tab plans; empty for every chat on Drive. */
  keys: string[];
  /** Chat ids ticked in the profile, for the Push tab. */
  ticked: string[];
}

export const syncFor = signal<SyncRequest | null>(null);
export const setupOpen = signal(false);

export const openSync = (request: SyncRequest) => (syncFor.value = request);
export const openSetup = () => (setupOpen.value = true);
