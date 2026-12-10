// Generated from the C# records by app-next/tests/Contracts. Do not edit: see ContractTypesTests.cs.

export interface AppInfo {
  appUserModelId: string | null;
  pid: number;
  writesBlocked: boolean;
}

export interface BatchPlan {
  steps: ChatStep[];
  rows: BatchRow[];
  willRestart: string[];
}

export interface BatchResult {
  rows: BatchRow[];
  restarted: string[];
  notReopened: string[];
}

export interface BatchRow {
  stepId: string;
  kind: string;
  chatId: string;
  profileId: string;
  status: string;
  reason: string;
  result: string | null;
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
  activity: number | null;
}

export interface ChatStep {
  stepId: string;
  kind: string;
  chatIds: string[];
  profileId: string | null;
  targetProfileId: string | null;
  targetParentId: string | null;
  parentId: string | null;
  mode: string | null;
  title: string | null;
}

export interface ChatsApplyRequest {
  plan: BatchPlan;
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

export interface ChatsPlanRequest {
  steps: ChatStep[];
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

export interface PathRoot {
  name: string;
  path: string;
}

export interface PingResult {
  reply: string;
}

export interface ProfileLaunchRequest {
  profileId: string;
}

export interface ProfileOpenFolderRequest {
  profileId: string;
}

export interface ProfileQuitRequest {
  profileId: string;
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

export interface ProfileRestartRequest {
  profileId: string;
}

export interface ProfileRunResult {
  status: string;
  reason: string | null;
}

export interface ProfileStopResult {
  stopped: number;
  failed: number;
}

export interface ProfileStopStuckRequest {
  profileId: string;
}

export interface ProfileStuckRequest {
  profileId: string;
}

export interface ProfileStuckResult {
  stuck: boolean;
}

export interface ProfileSummary {
  id: string;
  name: string;
  isDefault: boolean;
}

export interface ProfilesUpdates {
  from: string | null;
  to: string | null;
  reopened: string[];
}

export interface QuotaAllResult {
  quotas: ProfileQuota[];
}

export interface QuotaWindow {
  usedPercent: number;
  resetsAt: string | null;
}

export interface SettingsSwitches {
  keepInTray: boolean;
  startWithWindows: boolean;
  signInRouting: boolean;
}

export interface SettingsView {
  on: SettingsSwitches;
  driveKind: string;
  drive: string | null;
  folderRoots: PathRoot[];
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
  'chats.pipeline.apply': { params: ChatsApplyRequest; result: JobStarted; job: BatchResult };
  'chats.pipeline.plan': { params: ChatsPlanRequest; result: JobStarted; job: BatchPlan };
  'chats.refresh': { params: ChatsRefreshRequest; result: JobStarted; job: ChatsListResult };
  'job.cancel': { params: JobCancelRequest; result: JobCancelResult };
  'locks.who': { params: LocksWhoRequest; result: LockHolders };
  'missing.find': { params: MissingFindRequest; result: JobStarted; job: MissingList };
  'ping': { params: undefined; result: PingResult };
  'profile.launch': { params: ProfileLaunchRequest; result: ProfileRunResult };
  'profile.openFolder': { params: ProfileOpenFolderRequest; result: ProfileRunResult };
  'profile.quit': { params: ProfileQuitRequest; result: ProfileRunResult };
  'profile.restart': { params: ProfileRestartRequest; result: ProfileRunResult };
  'profile.stopStuck': { params: ProfileStopStuckRequest; result: ProfileStopResult };
  'profile.stuck': { params: ProfileStuckRequest; result: JobStarted; job: ProfileStuckResult };
  'profiles.list': { params: undefined; result: ProfileSummary[] };
  'profiles.updates': { params: undefined; result: ProfilesUpdates };
  'quota.all': { params: undefined; result: QuotaAllResult };
  'settings.read': { params: undefined; result: SettingsView };
  'ui.rendered': { params: UiRenderedRequest; result: UiRendered };
}

export interface Events {
  'job.done': JobDoneEvent;
  'job.progress': JobProgressEvent;
}
