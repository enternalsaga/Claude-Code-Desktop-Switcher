// UI-43: what an action would wait for. Pure, so that node can test it.
import type { BatchPlan, QueueEntry, QueueProfile, StorageChatPick, StoragePlanView } from '../bridge';

export type NameOf = (harness: string, id: string) => string;

const once = (profiles: QueueProfile[]) =>
  profiles.filter((p, i) => profiles.findIndex((q) => q.harness === p.harness && q.id === p.id) === i);

export const offerLabel = (profiles: QueueProfile[]) =>
  `Run when ${profiles.map((p) => p.name).join(' and ')} ${profiles.length === 1 ? 'closes' : 'close'}`;

/** The Claude profiles Apply would restart, and the apps a chat is to move into that are open. */
export function pipelineWaits(plan: BatchPlan, name: NameOf): QueueProfile[] {
  const profile = (harness: string, id: string) => ({ harness, id, name: name(harness, id) });
  const targets = plan.rows
    .filter((r) => r.reason === 'close-first')
    .map((r) => plan.steps.find((s) => s.stepId === r.stepId)!)
    .map((s) => profile(s.targetHarness === 'antigravity' ? 'agy' : s.targetHarness!, s.targetProfileId!));
  return once([...plan.willRestart.map((id) => profile('claude', id)), ...targets]);
}

export function storageWaits(plan: StoragePlanView): { profiles: QueueProfile[]; chats: StorageChatPick[] } {
  const waits = plan.blocked.map((r) => r.wait).filter((w) => !!w);
  return { profiles: once(waits.flatMap((w) => w!.profiles)), chats: waits.map((w) => w!.pick) };
}

export const active = (item: QueueEntry) => item.state === 'waiting' || item.state === 'running';

export const waitingFor = (items: QueueEntry[], harness: string, id: string) =>
  items.filter((i) => active(i) && i.profiles.some((p) => p.harness === harness && p.id.toLowerCase() === id.toLowerCase())).length;
