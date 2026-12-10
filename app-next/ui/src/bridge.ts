// The bridge to the C# host: request/response by id, events the host pushes, and long jobs. The shapes are generated from the
// C# records (generated/contracts.ts).
import type { BridgeError, ChatInfo, Events, Methods, ProfileSummary } from './generated/contracts';

export type * from './generated/contracts';
export type Chat = ChatInfo;
export type Profile = ProfileSummary;

type Message =
  | { id: number; ok: true; result: unknown }
  | { id: number; ok: false; error: BridgeError }
  | { event: keyof Events; data: unknown };

interface WebView {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (e: { data: Message }) => void): void;
}

/** A refused or failed call. `code` picks the text in shell/statusText.ts. */
export class BridgeFailure extends Error {
  readonly code: string;
  constructor(error: BridgeError) {
    super(error.message);
    this.code = error.code;
  }
}

interface Job {
  progress?: (p: Events['job.progress']) => void;
  resolve: (result: never) => void;
  reject: (e: BridgeFailure) => void;
}

const webview = (window as unknown as { chrome?: { webview?: WebView } }).chrome?.webview;
const pending = new Map<number, { resolve: (v: never) => void; reject: (e: Error) => void }>();
const listeners = new Map<keyof Events, (data: never) => void>();
const jobs = new Map<string, Job>();
let nextId = 1;

webview?.addEventListener('message', ({ data }) => {
  if ('event' in data) {
    if (data.event === 'job.progress') {
      const p = data.data as Events['job.progress'];
      jobs.get(p.jobId)?.progress?.(p);
    } else if (data.event === 'job.done') {
      const done = data.data as Events['job.done'];
      const job = jobs.get(done.jobId);
      jobs.delete(done.jobId);
      if (done.ok) job?.resolve(done.result as never);
      else job?.reject(new BridgeFailure(done.error!));
    }
    listeners.get(data.event)?.(data.data as never);
    return;
  }
  const call = pending.get(data.id);
  pending.delete(data.id);
  if (data.ok) call?.resolve(data.result as never);
  else call?.reject(new BridgeFailure(data.error));
});

function send(method: keyof Methods, params: unknown): Promise<unknown> {
  if (!webview) return Promise.reject(new Error('Open this page in the host window (dev.ps1).'));
  const id = nextId++;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    webview.postMessage({ id, method, params: params ?? {} });
  });
}

export function call<M extends keyof Methods>(method: M, ...[params]: Methods[M]['params'] extends undefined ? [] : [Methods[M]['params']]): Promise<Methods[M]['result']> {
  return send(method, params) as Promise<Methods[M]['result']>;
}

type JobMethod = { [M in keyof Methods]: Methods[M] extends { job: unknown } ? M : never }[keyof Methods];
type JobResult<M extends keyof Methods> = Methods[M] extends { job: infer R } ? R : never;

/** Starts a long method. `result` settles on job.done; `cancel` may be called at any time. */
export function runJob<M extends JobMethod>(method: M, params: Methods[M]['params'], progress?: Job['progress']) {
  let jobId: string | undefined;
  let cancelled = false;
  const cancel = () => {
    cancelled = true;
    if (jobId) void call('job.cancel', { jobId });
  };
  const result = send(method, params).then((started) => new Promise<JobResult<M>>((resolve, reject) => {
    // this runs before the next message is delivered, so no event of the job can be missed
    jobId = (started as { jobId: string }).jobId;
    jobs.set(jobId, { progress, resolve, reject });
    if (cancelled) cancel();
  }));
  return { result, cancel };
}

// one listener per event: a module reloaded by hot reload replaces it
export function on<E extends keyof Events>(event: E, listener: (data: Events[E]) => void): void {
  listeners.set(event, listener as (data: never) => void);
}
