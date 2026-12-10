// Generated from the C# records by app-next/tests/Contracts. Do not edit: see ContractTypesTests.cs.

export interface AppInfo {
  appUserModelId: string | null;
  pid: number;
  writesBlocked: boolean;
}

export interface BridgeError {
  code: string;
  message: string;
}

export interface ChatProject {
  key: string;
  name: string;
  count: number;
  missing: boolean;
}

export interface ChatRow {
  id: string;
  title: string;
  when: string;
  depth: number;
  hasChildren: boolean;
  project: string;
}

export interface ChatsListRequest {
  profileId: string;
}

export interface ChatsListResult {
  chats: ChatRow[];
  projects: ChatProject[];
  loadedAt: string | null;
  fromCache: boolean;
}

export interface ChatsRefreshRequest {
  profileId: string;
}

export interface FileHolder {
  pid: number;
  name: string;
}

export interface JobCancelRequest {
  jobId: string;
}

export interface JobCancelResult {
  cancelled: boolean;
}

export interface JobDoneEvent {
  jobId: string;
  ok: boolean;
  result: unknown;
  error: BridgeError | null;
}

export interface JobProgressEvent {
  jobId: string;
  done: number;
  total: number;
  text: string;
}

export interface JobStarted {
  jobId: string;
}

export interface LockHolders {
  file: string;
  holders: FileHolder[];
}

export interface LocksWhoRequest {
  profileId: string;
}

export interface MissingChat {
  harness: string;
  profileId: string;
  id: string;
  path: string;
  reason: string;
  fixable: boolean;
  title: string;
  lastActivity: string;
}

export interface MissingFindRequest {
  profileId: string;
}

export interface MissingList {
  chats: MissingChat[];
}

export interface PingResult {
  reply: string;
}

export interface ProfileQuota {
  harness: string;
  profileId: string;
  source: string;
  capturedAt: string | null;
  fiveHour: QuotaWindow | null;
  sevenDay: QuotaWindow | null;
  stale: boolean;
  note: string;
}

export interface ProfileSummary {
  id: string;
  name: string;
  isDefault: boolean;
}

export interface QuotaAllResult {
  quotas: ProfileQuota[];
}

export interface QuotaWindow {
  usedPercent: number;
  resetsAt: string | null;
}

export interface UiRendered {
  sinceStartMs: number;
}

export interface UiRenderedRequest {
  rows: number;
  renderMs: number;
}

export interface Methods {
  'app.info': { params: undefined; result: AppInfo };
  'chats.list': { params: ChatsListRequest; result: ChatsListResult };
  'chats.refresh': { params: ChatsRefreshRequest; result: JobStarted; job: ChatsListResult };
  'job.cancel': { params: JobCancelRequest; result: JobCancelResult };
  'locks.who': { params: LocksWhoRequest; result: LockHolders };
  'missing.find': { params: MissingFindRequest; result: JobStarted; job: MissingList };
  'ping': { params: undefined; result: PingResult };
  'profiles.list': { params: undefined; result: ProfileSummary[] };
  'quota.all': { params: undefined; result: QuotaAllResult };
  'ui.rendered': { params: UiRenderedRequest; result: UiRendered };
}

export interface Events {
  'job.done': JobDoneEvent;
  'job.progress': JobProgressEvent;
}
