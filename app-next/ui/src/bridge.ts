// The typed contract with the C# host (host/Api.cs): request/response by id, and events the host pushes.
export interface Quota { fiveHour: number | null; sevenDay: number | null; capturedAt: string | null; stale: boolean; note: string }
export interface Profile { id: string; name: string; isDefault: boolean; quota: Quota }
export interface Chat { id: string; title: string; folder: string; activity: number; parent: string | null; spawnedFrom: string | null; account: string; org: string }

export interface Methods {
  'ping': { params: undefined; result: { reply: string } };
  'app.info': { params: undefined; result: { appUserModelId: string | null; pid: number } };
  'profiles.list': { params: undefined; result: Profile[] };
  'chats.list': { params: { profileId: string }; result: { chats: Chat[]; readMs: number; uiThreadLongestGapMs: number } };
  'locks.who': { params: { profileId: string }; result: { file: string; holders: { pid: number; name: string }[] } };
  'ui.rendered': { params: { rows: number; renderMs: number }; result: { sinceStartMs: number } };
}

export interface Events {
  'chats.progress': { done: number; total: number };
}

type Message =
  | { id: number; ok: true; result: unknown }
  | { id: number; ok: false; error: string }
  | { event: keyof Events; data: unknown };

interface WebView {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (e: { data: Message }) => void): void;
}

const webview = (window as unknown as { chrome?: { webview?: WebView } }).chrome?.webview;
const pending = new Map<number, { resolve: (v: never) => void; reject: (e: Error) => void }>();
const listeners = new Map<keyof Events, (data: never) => void>();
let nextId = 1;

webview?.addEventListener('message', ({ data }) => {
  if ('event' in data) { listeners.get(data.event)?.(data.data as never); return; }
  const call = pending.get(data.id);
  pending.delete(data.id);
  if (data.ok) call?.resolve(data.result as never);
  else call?.reject(new Error(data.error));
});

export function call<M extends keyof Methods>(method: M, ...[params]: Methods[M]['params'] extends undefined ? [] : [Methods[M]['params']]): Promise<Methods[M]['result']> {
  if (!webview) return Promise.reject(new Error('Open this page in the host window (dev.ps1).'));
  const id = nextId++;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    webview.postMessage({ id, method, params: params ?? {} });
  });
}

// one listener per event: a module reloaded by hot reload replaces it
export function on<E extends keyof Events>(event: E, listener: (data: Events[E]) => void): void {
  listeners.set(event, listener as (data: never) => void);
}
