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

export interface ChatInfo {
  id: string;
  title: string;
  folder: string;
  activity: number;
  parent: string | null;
  spawnedFrom: string | null;
  account: string;
  org: string;
  projectKey: string;
}

export interface ChatList {
  chats: ChatInfo[];
  readMs: number;
  uiThreadLongestGapMs: number;
}

export interface ChatsListRequest {
  profileId: string;
}

export interface ChatsProgress {
  done: number;
  total: number;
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

export interface ProfileSummary {
  id: string;
  name: string;
  isDefault: boolean;
  quota: Quota;
}

export interface Quota {
  fiveHour: number | null;
  sevenDay: number | null;
  capturedAt: string | null;
  stale: boolean;
  note: string;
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
  'chats.list': { params: ChatsListRequest; result: ChatList };
  'job.cancel': { params: JobCancelRequest; result: JobCancelResult };
  'locks.who': { params: LocksWhoRequest; result: LockHolders };
  'missing.find': { params: MissingFindRequest; result: JobStarted; job: MissingList };
  'ping': { params: undefined; result: PingResult };
  'profiles.list': { params: undefined; result: ProfileSummary[] };
  'ui.rendered': { params: UiRenderedRequest; result: UiRendered };
}

export interface Events {
  'chats.progress': ChatsProgress;
  'job.done': JobDoneEvent;
  'job.progress': JobProgressEvent;
}
