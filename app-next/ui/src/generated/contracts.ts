// Generated from the C# records by app-next/tests/Contracts. Do not edit: see ContractTypesTests.cs.

export interface AgyAddAccountRequest {
  name: string;
}

export interface AgyChatsListRequest {
  profileId: string;
}

export interface AgyChatsRefreshRequest {
  profileId: string;
}

export interface AgyChatsSizesRequest {
  profileId: string;
}

export interface AgyLaunchRequest {
  profileId: string;
}

export interface AgyQuotaRequest {
  profileId: string;
}

export interface AgyQuotaResult {
  capturedAt: string | null;
  groups: AgyUsageGroup[];
}

export interface AgyRemoveRequest {
  profileId: string;
}

export interface AgyRenameRequest {
  profileId: string;
  name: string;
}

export interface AgyShortcutsRequest {
  profileId: string;
}

export interface AgyUsageGroup {
  name: string;
  gemini: boolean;
  fiveHour: QuotaWindow | null;
  sevenDay: QuotaWindow | null;
}

export interface AllChatRow {
  id: string;
  title: string;
  when: string;
  depth: number;
  hasChildren: boolean;
  project: string;
  activity: number | null;
  profileId: string;
  profileName: string;
  source: string;
  hiddenInDesktop: boolean;
}

export interface AllChatsListRequest {
  harness: string;
}

export interface AllChatsRefreshRequest {
  harness: string;
}

export interface AllChatsResult {
  chats: AllChatRow[];
  projects: ChatProject[];
  loadedAt: string | null;
  fromCache: boolean;
  unread: string[];
}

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
  transfer: TransferResult | null;
  bytes: number;
}

export interface BridgeError {
  code: string;
  message: string;
}

export interface ChatExportItem {
  profileId: string;
  chatId: string;
}

export interface ChatExportRequest {
  harness: string;
  chats: ChatExportItem[];
  folder: string;
}

export interface ChatExportResult {
  rows: ChatExportRow[];
}

export interface ChatExportRow {
  chatId: string;
  title: string;
  status: string;
  file: string | null;
  reason: string | null;
}

export interface ChatFileInfo {
  sessionId: string;
  folderWhy: string | null;
  fileWhy: string | null;
}

export interface ChatFileInfoRequest {
  harness: string;
  profileId: string;
  chatId: string;
}

export interface ChatFileResult {
  status: string;
  reason: string | null;
}

export interface ChatOpenFolderRequest {
  harness: string;
  profileId: string;
  chatId: string;
}

export interface ChatProject {
  key: string;
  name: string;
  count: number;
  missing: boolean;
}

export interface ChatRevealRequest {
  harness: string;
  profileId: string;
  chatId: string;
}

export interface ChatRow {
  id: string;
  title: string;
  when: string;
  depth: number;
  hasChildren: boolean;
  project: string;
  activity: number | null;
  hiddenInDesktop: boolean;
  cli: string | null;
  parentId: string;
  archived: boolean;
}

export interface ChatSizesResult {
  bytes: Record<string, number>;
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
  sourceHarness: string | null;
  targetHarness: string | null;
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

export interface ChatsRelocateProfilesRequest {
  items: RelocateItem[];
}

export interface ChatsRelocateRequest {
  items: RelocateItem[];
  folder: string;
}

export interface ChatsRelocateResult {
  rows: RelocateResult[];
}

export interface ChatsRenameProfilesRequest {
  items: RenameItem[];
}

export interface ChatsRenameRequest {
  items: RenameItem[];
}

export interface ChatsRenameResult {
  rows: RenameResult[];
}

export interface ChatsSizesRequest {
  profileId: string;
}

export interface CodexAddAccountRequest {
  name: string;
}

export interface CodexArchiveResult {
  rows: CodexArchiveRow[];
}

export interface CodexArchiveRow {
  profileId: string;
  chatId: string;
  status: string;
  reason: string;
  rollout: string | null;
}

export interface CodexChatsArchiveRequest {
  items: CodexThreadRef[];
}

export interface CodexChatsListRequest {
  profileId: string;
}

export interface CodexChatsRefreshRequest {
  profileId: string;
}

export interface CodexChatsRelocateRequest {
  items: CodexThreadRef[];
  folder: string;
}

export interface CodexChatsRenameRequest {
  items: RenameItem[];
}

export interface CodexChatsSizesRequest {
  profileId: string;
}

export interface CodexLaunchRequest {
  profileId: string;
}

export interface CodexMissingFindRequest {
  profileId: string;
}

export interface CodexMissingRepairRequest {
  profileId: string;
  paths: string[];
}

export interface CodexRelocateResult {
  rows: CodexRelocateRow[];
}

export interface CodexRelocateRow {
  profileId: string;
  chatId: string;
  status: string;
  reason: string;
  oldFolder: string | null;
}

export interface CodexRenameRequest {
  profileId: string;
  name: string;
}

export interface CodexShortcutsRequest {
  profileId: string;
}

export interface CodexStorageUnarchiveRequest {
  keys: string[];
}

export interface CodexThreadRef {
  profileId: string;
  chatId: string;
}

export interface CompactApplyRequest {
  keys: string[];
  compress: boolean;
  chats: boolean;
}

export interface CompactChatsPlanRequest {
  chats: StorageChatPick[];
  compress: boolean;
}

export interface CompactPlanRequest {
  keys: string[];
  compress: boolean;
}

export interface CompactPlanView {
  keys: string[];
  chats: number;
  logicalBytes: number;
  diskBytes: number;
  recent: number;
  locked: number;
  skipped: CompactSkip[];
  orcaChats: number;
}

export interface CompactRunView {
  beforeBytes: number;
  afterBytes: number;
  skipped: CompactSkip[];
  cancelled: boolean;
}

export interface CompactSkip {
  path: string;
  reason: string;
}

export interface CompactStateRequest {
  keys: string[];
}

export interface CompactStateView {
  compacted: string[];
}

export interface CutoverResult {
  blocked: string | null;
  rows: CutoverRow[];
}

export interface CutoverRow {
  kind: string;
  path: string;
  status: string;
  reason: string | null;
}

export interface DriveChoice {
  index: number;
  label: string;
  mounted: boolean;
}

export interface DriveCopy {
  profileId: string;
  chatId: string;
  status: string;
}

export interface DriveRow {
  chatKey: string;
  title: string;
  harness: string;
  from: string;
  when: string;
  activity: number;
  status: string;
  profileId: string | null;
  copies: DriveCopy[];
  parent: string | null;
  project: string;
}

export interface DriveView {
  rows: DriveRow[];
  refreshedAt: string;
}

export interface FileHolder {
  pid: number;
  name: string;
}

export interface HarnessActions {
  rename: boolean;
  shortcuts: boolean;
  remove: boolean;
  launch: boolean;
}

export interface HarnessHandoffRequest {
  harness: string;
  profileId: string;
  prompt: string;
  url: string | null;
}

export interface HarnessProfile {
  id: string;
  name: string;
  isOriginal: boolean;
  running: boolean;
  quota: ProfileQuota | null;
  can: HarnessActions | null;
  signedIn: boolean | null;
  account: string | null;
}

export interface HarnessProfilesResult {
  profiles: HarnessProfile[];
  installed: boolean;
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

export interface ListSort {
  chats: string | null;
  from: string | null;
  to: string | null;
  storage: string | null;
  drive: string | null;
}

export interface LockHolders {
  file: string;
  holders: FileHolder[];
}

export interface LocksWhoRequest {
  profileId: string;
}

export interface McpApplyRequest {
  action: string;
  keys: string[];
}

export interface McpRow {
  key: string;
  name: string;
  state: string;
  target: string;
  note: string;
  reason: string;
  canRegister: boolean;
  canRemove: boolean;
}

export interface McpRows {
  rows: McpRow[];
}

export interface MirrorChatRequest {
  harness: string;
  profileId: string;
  chatId: string;
}

export interface MirrorChatState {
  pinned: boolean;
  canPin: boolean;
  codexSync: boolean;
  canOpen: boolean;
}

export interface MirrorCodexSyncRequest {
  chatId: string;
  codexProfileId: string | null;
}

export interface MirrorOpenRequest {
  harness: string;
  chatId: string;
}

export interface MirrorPinRequest {
  harness: string;
  profileId: string;
  chatId: string;
}

export interface MirrorPinned {
  harness: string;
  chatId: string;
  text: string;
}

export interface MirrorReflectRequest {
  harness: string;
  chatId: string;
  targetHarness: string;
  targetProfileId: string;
}

export interface MirrorReflectResult {
  status: string;
  reason: string | null;
  mode: string | null;
  prompt: string | null;
}

export interface MirrorResult {
  status: string;
  reason: string | null;
}

export interface MirrorStatusResult {
  pins: MirrorPinned[];
}

export interface MirrorUnpinRequest {
  harness: string;
  chatId: string;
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

export interface MissingRepairRequest {
  profileId: string;
  paths: string[];
}

export interface OpenStorageEvent {
  filter: string;
}

export interface OrcaCleanRequest {
  ids: string[];
}

export interface OrcaCleanupPreview {
  reason: string;
  count: number;
  bytes: number;
  rows: OrcaVerdict[];
}

export interface OrcaCleanupReport {
  reason: string;
  lastRunAt: number | null;
  trigger: string;
  removed: number;
  freedBytes: number;
  nextRunAt: number | null;
  chatsDeleted: number;
  chatsFreedBytes: number;
  rows: OrcaVerdict[];
}

export interface OrcaData {
  name: string;
  bytes: number;
}

export interface OrcaLabels {
  ids: string[];
}

export interface OrcaRow {
  id: string;
  name: string;
  role: string;
  project: string;
  state: string;
  harness: string;
  bytes: number | null;
  keys: string[];
  workspace: string;
  runId: string;
}

export interface OrcaSizeView {
  worktrees: number;
  bytes: number;
}

export interface OrcaToggles {
  agentTranscripts: boolean | null;
  orcaChats: boolean | null;
}

export interface OrcaVerdict {
  path: string;
  verdict: string;
}

export interface OrcaView {
  workers: OrcaRow[];
  data: OrcaData[];
  worktrees: OrcaWorktreeRow[];
  problem: string;
  off: string;
  cleanup: OrcaCleanupReport;
  toggles: OrcaToggles;
}

export interface OrcaWorktreeRemoveRequest {
  worktreeId: string;
}

export interface OrcaWorktreeRow {
  id: string;
  path: string;
  blocked: string;
}

export interface PathRoot {
  name: string;
  path: string;
}

export interface PickFolderRequest {
  title: string;
  initial: string | null;
}

export interface PickedFolder {
  path: string | null;
}

export interface PingResult {
  reply: string;
}

export interface ProfileAddRequest {
  sendSignIns?: boolean | null;
}

export interface ProfileAddResult {
  status: string;
  id: string | null;
  name: string | null;
  reason: string | null;
  pickNeeded: boolean;
}

export interface ProfileDeleteRequest {
  profileId: string;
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

export interface ProfileRenameRequest {
  profileId: string;
  name: string;
}

export interface ProfileRestartRequest {
  profileId: string;
}

export interface ProfileRunResult {
  status: string;
  reason: string | null;
}

export interface ProfileShortcutsRequest {
  profileId: string;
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
  account: string | null;
}

export interface ProfileWriteResult {
  status: string;
  reason: string | null;
}

export interface ProfilesUpdates {
  from: string | null;
  to: string | null;
  reopened: string[];
}

export interface QuarantineDone {
  message: string;
}

export interface QuarantinePurgeRequest {
  confirm: string;
}

export interface QuarantineRestoreRequest {
  id: string;
}

export interface QuarantineRow {
  id: string;
  title: string;
  bytes: number;
  purgeAfter: string;
  partial: boolean;
  elsewhere: boolean;
  folder: string;
}

export interface QuarantineView {
  rows: QuarantineRow[];
  bytes: number;
}

export interface QueueAddRequest {
  title: string;
  profiles: QueueProfile[];
  plan?: BatchPlan | null;
  rename?: QueueRename | null;
  storage?: QueueStorage | null;
  relocate?: QueueRelocate | null;
}

export interface QueueAdded {
  id: string;
}

export interface QueueCancelRequest {
  id: string;
}

export interface QueueChangedEvent {
  items: QueueEntry[];
}

export interface QueueDiscardRequest {
  id: string | null;
}

export interface QueueDiscarded {
  count: number;
}

export interface QueueEntry {
  id: string;
  title: string;
  profiles: QueueProfile[];
  state: string;
  text: string;
  plan: BatchResult | null;
  rename: ChatsRenameResult | null;
  storage: StorageApplyView | null;
  relocate: ChatsRelocateResult | null;
}

export interface QueuePendingEntry {
  id: string;
  title: string;
  profiles: QueueProfile[];
  queuedAt: string;
}

export interface QueuePendingView {
  items: QueuePendingEntry[];
  note: string | null;
}

export interface QueueProfile {
  harness: string;
  id: string;
  name: string;
}

export interface QueueProfiles {
  profiles: QueueProfile[];
}

export interface QueueRelocate {
  harness: string;
  items: RelocateItem[];
  folder: string;
}

export interface QueueRename {
  harness: string;
  items: RenameItem[];
}

export interface QueueResumeRequest {
  id: string | null;
}

export interface QueueResumed {
  queued: number;
  refused: string[];
}

export interface QueueStorage {
  action: string;
  chats: StorageChatPick[];
}

export interface QueueView {
  items: QueueEntry[];
}

export interface QuotaAllResult {
  quotas: ProfileQuota[];
}

export interface QuotaChangedEvent {
  profileKey: string;
  quota: ProfileQuota;
}

export interface QuotaRefreshRequest {
  profileKey: string;
}

export interface QuotaRefreshResult {
  quota: ProfileQuota;
  trayHint: boolean;
  running: boolean;
}

export interface QuotaWindow {
  usedPercent: number;
  resetsAt: string | null;
}

export interface RelocateItem {
  profileId: string;
  chatId: string;
}

export interface RelocateResult {
  profileId: string;
  chatId: string;
  status: string;
  reason: string;
  waitFor: string[] | null;
  oldFolder: string | null;
}

export interface RenameItem {
  profileId: string;
  chatId: string;
  title: string;
}

export interface RenameResult {
  profileId: string;
  chatId: string;
  status: string;
  reason: string;
  waitFor: string[] | null;
}

export interface RepairResult {
  rows: RepairRow[];
  refused: string;
}

export interface RepairRow {
  id: string;
  path: string;
  action: string;
  status: string;
  reason: string;
  newChatId: string | null;
}

export interface RoutingOpened {
  opened: boolean;
}

export interface RoutingResult {
  on: boolean;
  pickNeeded: boolean;
  done: string[];
}

export interface RoutingSetRequest {
  on: boolean;
}

export interface SettingsSetRequest {
  keepInTray?: boolean | null;
  startWithWindows?: boolean | null;
  listSort?: ListSort | null;
  theme?: string | null;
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
  sorts: ListSort;
  theme: string;
}

export interface StorageActionItem {
  key: string;
  title: string;
  note: string;
}

export interface StorageApplyRequest {
  action: string;
  keys: string[];
  include: string[];
}

export interface StorageApplyView {
  results: StorageResultItem[];
  cancelled: boolean;
}

export interface StorageArchivedApplyRequest {
  action: string;
  source: string;
  key: string;
  archivedAt: string;
}

export interface StorageArchivedPlanRequest {
  action: string;
  source: string;
  key: string;
  archivedAt: string;
}

export interface StorageArchivedRow {
  key: string;
  title: string;
  harness: string;
  bytes: number;
  saved: number;
  archivedAt: string;
  source: string;
}

export interface StorageArchivedView {
  rows: StorageArchivedRow[];
  notes: string[];
}

export interface StorageBlockedItem {
  key: string;
  title: string;
  reason: string;
  wait: StorageWait | null;
}

export interface StorageChatPick {
  harness: string;
  profileId: string;
  chatId: string;
  title: string;
}

export interface StorageChatsApplyRequest {
  action: string;
  keys: string[];
  include: string[];
}

export interface StorageChatsPlanRequest {
  action: string;
  chats: StorageChatPick[];
  include: string[];
}

export interface StoragePlanRequest {
  action: string;
  keys: string[];
  include: string[];
}

export interface StoragePlanView {
  rows: StorageActionItem[];
  blocked: StorageBlockedItem[];
  title: string;
  text: string;
  ok: string;
  needsTarget: boolean;
  waitText: string;
}

export interface StorageProfileRow {
  name: string;
  harness: string;
  sessions: number;
  bytes: number;
  shared: number | null;
  appData: number | null;
}

export interface StorageQueuedApplyRequest {
  action: string;
  chats: StorageChatPick[];
  since: string;
}

export interface StorageQueuedProfilesRequest {
  chats: StorageChatPick[];
}

export interface StorageResultItem {
  key: string;
  title: string;
  status: string;
  reason: string;
}

export interface StorageRow {
  key: string;
  title: string;
  harness: string;
  profiles: string[];
  bytes: number;
  lastActivity: number | null;
  when: string;
  folder: string;
  state: string;
  source: string;
  archived: boolean;
}

export interface StorageSummaryOpenRequest {
  source: string;
  key: string;
  archivedAt: string;
}

export interface StorageSummaryOpened {
  opened: boolean;
}

export interface StorageTargetOptions {
  kind: string | null;
  path: string;
  drive: boolean;
}

export interface StorageTargetSetRequest {
  kind: string;
  path: string;
}

export interface StorageTargetView {
  text: string | null;
}

export interface StorageView {
  profiles: StorageProfileRow[];
  sessions: StorageRow[];
  bytes: number;
  files: number;
  seconds: number;
  scannedAt: string;
  cancelled: boolean;
  warnings: string[];
}

export interface StorageWait {
  profiles: QueueProfile[];
  pick: StorageChatPick;
}

export interface SyncPlanRow {
  chatKey: string;
  title: string;
  action: string;
  reason: string;
  from: string;
}

export interface SyncPullApplyRequest {
  plan: SyncPullPlan;
  choices: Record<string, string>;
}

export interface SyncPullItem {
  chatKey: string;
  title: string;
  action: string;
  bundleId: string;
  machineId: string;
  machineName: string;
  pushedAt: string;
}

export interface SyncPullPlan {
  profileId: string;
  rows: SyncPullItem[];
}

export interface SyncPullPlanRequest {
  profileId: string;
  chatKeys: string[] | null;
}

export interface SyncPullView {
  plan: SyncPullPlan;
  rows: SyncPlanRow[];
}

export interface SyncPushApplyRequest {
  plan: SyncPushPlan;
}

export interface SyncPushItem {
  chatId: string;
  chatKey: string;
  title: string;
  action: string;
  retentionDeletes: string[];
}

export interface SyncPushPlan {
  profileId: string;
  rows: SyncPushItem[];
}

export interface SyncPushPlanRequest {
  profileId: string;
  scope: string;
  chatIds: string[];
}

export interface SyncPushView {
  plan: SyncPushPlan;
  conflicts: SyncPullPlan;
  rows: SyncPlanRow[];
}

export interface SyncResult {
  rows: SyncResultRow[];
}

export interface SyncResultRow {
  chatKey: string;
  status: string;
  reason: string;
  root: string | null;
  path: string | null;
  prompt: string | null;
  cwdMissing: boolean;
}

export interface SyncRootRemoveRequest {
  name: string;
}

export interface SyncRootSetRequest {
  name: string;
  path: string;
}

export interface SyncSetupCheck {
  existing: boolean;
}

export interface SyncSetupCheckRequest {
  accountIndex: number | null;
  customPath: string | null;
}

export interface SyncSetupRequest {
  accountIndex: number | null;
  customPath: string | null;
  passphrase: string;
  confirmation: string;
  acknowledged: boolean;
}

export interface SyncSetupResult {
  problems: string[];
  firstMachine: boolean;
}

export interface SyncStatusView {
  state: string;
  where: string | null;
  machine: string;
  accounts: DriveChoice[];
  roots: PathRoot[];
}

export interface TransferResult {
  mode: string;
  status: string;
  reason: string;
  bundle: string | null;
  threadId: string | null;
  path: string | null;
  prompt: string | null;
  url: string | null;
  root: string | null;
  cwdMissing: boolean;
  targetNewer: boolean;
}

export interface UiRendered {
  sinceStartMs: number;
}

export interface UiRenderedRequest {
  rows: number;
  renderMs: number;
}

export interface Methods {
  'agy.addAccount': { params: AgyAddAccountRequest; result: ProfileRunResult };
  'agy.launch': { params: AgyLaunchRequest; result: ProfileRunResult };
  'agy.profiles': { params: undefined; result: HarnessProfilesResult };
  'agy.quota': { params: AgyQuotaRequest; result: AgyQuotaResult };
  'agy.remove': { params: AgyRemoveRequest; result: ProfileWriteResult };
  'agy.rename': { params: AgyRenameRequest; result: ProfileWriteResult };
  'agy.shortcuts': { params: AgyShortcutsRequest; result: ProfileWriteResult };
  'agyChats.list': { params: AgyChatsListRequest; result: ChatsListResult };
  'agyChats.refresh': { params: AgyChatsRefreshRequest; result: JobStarted; job: ChatsListResult };
  'agyChats.sizes': { params: AgyChatsSizesRequest; result: ChatSizesResult };
  'allChats.list': { params: AllChatsListRequest; result: AllChatsResult };
  'allChats.refresh': { params: AllChatsRefreshRequest; result: JobStarted; job: AllChatsResult };
  'app.info': { params: undefined; result: AppInfo };
  'chatFile.export': { params: ChatExportRequest; result: JobStarted; job: ChatExportResult };
  'chatFile.info': { params: ChatFileInfoRequest; result: ChatFileInfo };
  'chatFile.openFolder': { params: ChatOpenFolderRequest; result: ChatFileResult };
  'chatFile.reveal': { params: ChatRevealRequest; result: ChatFileResult };
  'chats.list': { params: ChatsListRequest; result: ChatsListResult };
  'chats.pipeline.apply': { params: ChatsApplyRequest; result: JobStarted; job: BatchResult };
  'chats.pipeline.plan': { params: ChatsPlanRequest; result: JobStarted; job: BatchPlan };
  'chats.refresh': { params: ChatsRefreshRequest; result: JobStarted; job: ChatsListResult };
  'chats.relocate': { params: ChatsRelocateRequest; result: ChatsRelocateResult };
  'chats.relocate.profiles': { params: ChatsRelocateProfilesRequest; result: QueueProfiles };
  'chats.rename': { params: ChatsRenameRequest; result: ChatsRenameResult };
  'chats.rename.profiles': { params: ChatsRenameProfilesRequest; result: QueueProfiles };
  'chats.sizes': { params: ChatsSizesRequest; result: ChatSizesResult };
  'codex.addAccount': { params: CodexAddAccountRequest; result: ProfileRunResult };
  'codex.launch': { params: CodexLaunchRequest; result: ProfileRunResult };
  'codex.profiles': { params: undefined; result: HarnessProfilesResult };
  'codex.rename': { params: CodexRenameRequest; result: ProfileRunResult };
  'codex.shortcuts': { params: CodexShortcutsRequest; result: ProfileRunResult };
  'codexChats.archive': { params: CodexChatsArchiveRequest; result: CodexArchiveResult };
  'codexChats.list': { params: CodexChatsListRequest; result: ChatsListResult };
  'codexChats.refresh': { params: CodexChatsRefreshRequest; result: JobStarted; job: ChatsListResult };
  'codexChats.relocate': { params: CodexChatsRelocateRequest; result: CodexRelocateResult };
  'codexChats.rename': { params: CodexChatsRenameRequest; result: ChatsRenameResult };
  'codexChats.sizes': { params: CodexChatsSizesRequest; result: ChatSizesResult };
  'codexMissing.find': { params: CodexMissingFindRequest; result: JobStarted; job: MissingList };
  'codexMissing.repair': { params: CodexMissingRepairRequest; result: JobStarted; job: RepairResult };
  'codexStorage.unarchive': { params: CodexStorageUnarchiveRequest; result: StorageApplyView };
  'cutover.apply': { params: undefined; result: CutoverResult };
  'cutover.plan': { params: undefined; result: CutoverResult };
  'dialog.pickFolder': { params: PickFolderRequest; result: PickedFolder };
  'harness.handoff': { params: HarnessHandoffRequest; result: ProfileRunResult };
  'job.cancel': { params: JobCancelRequest; result: JobCancelResult };
  'locks.who': { params: LocksWhoRequest; result: LockHolders };
  'mcp.apply': { params: McpApplyRequest; result: JobStarted; job: McpRows };
  'mcp.rows': { params: undefined; result: JobStarted; job: McpRows };
  'mirror.chat': { params: MirrorChatRequest; result: MirrorChatState };
  'mirror.codexSync': { params: MirrorCodexSyncRequest; result: MirrorResult };
  'mirror.open': { params: MirrorOpenRequest; result: MirrorResult };
  'mirror.pin': { params: MirrorPinRequest; result: MirrorResult };
  'mirror.reflect': { params: MirrorReflectRequest; result: MirrorReflectResult };
  'mirror.status': { params: undefined; result: MirrorStatusResult };
  'mirror.unpin': { params: MirrorUnpinRequest; result: MirrorResult };
  'missing.find': { params: MissingFindRequest; result: JobStarted; job: MissingList };
  'missing.repair': { params: MissingRepairRequest; result: JobStarted; job: RepairResult };
  'ping': { params: undefined; result: PingResult };
  'profile.add': { params: ProfileAddRequest; result: ProfileAddResult };
  'profile.delete': { params: ProfileDeleteRequest; result: ProfileWriteResult };
  'profile.launch': { params: ProfileLaunchRequest; result: ProfileRunResult };
  'profile.openFolder': { params: ProfileOpenFolderRequest; result: ProfileRunResult };
  'profile.quit': { params: ProfileQuitRequest; result: ProfileRunResult };
  'profile.rename': { params: ProfileRenameRequest; result: ProfileWriteResult };
  'profile.restart': { params: ProfileRestartRequest; result: ProfileRunResult };
  'profile.shortcuts': { params: ProfileShortcutsRequest; result: ProfileWriteResult };
  'profile.stopStuck': { params: ProfileStopStuckRequest; result: ProfileStopResult };
  'profile.stuck': { params: ProfileStuckRequest; result: JobStarted; job: ProfileStuckResult };
  'profiles.list': { params: undefined; result: ProfileSummary[] };
  'profiles.updates': { params: undefined; result: ProfilesUpdates };
  'queue.add': { params: QueueAddRequest; result: QueueAdded };
  'queue.cancel': { params: QueueCancelRequest; result: JobCancelResult };
  'queue.discard': { params: QueueDiscardRequest; result: QueueDiscarded };
  'queue.list': { params: undefined; result: QueueView };
  'queue.pending': { params: undefined; result: QueuePendingView };
  'queue.resume': { params: QueueResumeRequest; result: QueueResumed };
  'quota.all': { params: undefined; result: QuotaAllResult };
  'quota.refresh': { params: QuotaRefreshRequest; result: QuotaRefreshResult };
  'routing.openDefaultApps': { params: undefined; result: RoutingOpened };
  'routing.set': { params: RoutingSetRequest; result: RoutingResult };
  'settings.read': { params: undefined; result: SettingsView };
  'settings.set': { params: SettingsSetRequest; result: SettingsView };
  'storage.apply': { params: StorageApplyRequest; result: JobStarted; job: StorageApplyView };
  'storage.archived': { params: undefined; result: JobStarted; job: StorageArchivedView };
  'storage.archived.apply': { params: StorageArchivedApplyRequest; result: JobStarted; job: StorageApplyView };
  'storage.archived.plan': { params: StorageArchivedPlanRequest; result: JobStarted; job: StoragePlanView };
  'storage.chats.apply': { params: StorageChatsApplyRequest; result: JobStarted; job: StorageApplyView };
  'storage.chats.compact.plan': { params: CompactChatsPlanRequest; result: JobStarted; job: CompactPlanView };
  'storage.chats.plan': { params: StorageChatsPlanRequest; result: JobStarted; job: StoragePlanView };
  'storage.compact.apply': { params: CompactApplyRequest; result: JobStarted; job: CompactRunView };
  'storage.compact.plan': { params: CompactPlanRequest; result: JobStarted; job: CompactPlanView };
  'storage.compact.state': { params: CompactStateRequest; result: JobStarted; job: CompactStateView };
  'storage.orca.clean': { params: OrcaCleanRequest; result: JobStarted; job: StorageApplyView };
  'storage.orca.cleanup.preview': { params: undefined; result: JobStarted; job: OrcaCleanupPreview };
  'storage.orca.labels': { params: undefined; result: JobStarted; job: OrcaLabels };
  'storage.orca.size': { params: undefined; result: JobStarted; job: OrcaSizeView };
  'storage.orca.view': { params: undefined; result: JobStarted; job: OrcaView };
  'storage.orca.worktree.remove': { params: OrcaWorktreeRemoveRequest; result: JobStarted; job: StorageApplyView };
  'storage.plan': { params: StoragePlanRequest; result: JobStarted; job: StoragePlanView };
  'storage.quarantine.list': { params: undefined; result: QuarantineView };
  'storage.quarantine.purge': { params: QuarantinePurgeRequest; result: JobStarted; job: QuarantineDone };
  'storage.quarantine.restore': { params: QuarantineRestoreRequest; result: QuarantineDone };
  'storage.queued.apply': { params: StorageQueuedApplyRequest; result: JobStarted; job: StorageApplyView };
  'storage.queued.profiles': { params: StorageQueuedProfilesRequest; result: QueueProfiles };
  'storage.scan': { params: undefined; result: JobStarted; job: StorageView };
  'storage.summary.open': { params: StorageSummaryOpenRequest; result: StorageSummaryOpened };
  'storage.target': { params: undefined; result: StorageTargetView };
  'storage.target.options': { params: undefined; result: StorageTargetOptions };
  'storage.target.set': { params: StorageTargetSetRequest; result: StorageTargetView };
  'sync.pull.apply': { params: SyncPullApplyRequest; result: JobStarted; job: SyncResult };
  'sync.pull.plan': { params: SyncPullPlanRequest; result: JobStarted; job: SyncPullView };
  'sync.push.apply': { params: SyncPushApplyRequest; result: JobStarted; job: SyncResult };
  'sync.push.plan': { params: SyncPushPlanRequest; result: JobStarted; job: SyncPushView };
  'sync.refresh': { params: undefined; result: JobStarted; job: DriveView };
  'sync.roots.remove': { params: SyncRootRemoveRequest; result: SyncStatusView };
  'sync.roots.set': { params: SyncRootSetRequest; result: SyncStatusView };
  'sync.setup': { params: SyncSetupRequest; result: JobStarted; job: SyncSetupResult };
  'sync.setup.check': { params: SyncSetupCheckRequest; result: SyncSetupCheck };
  'sync.status': { params: undefined; result: SyncStatusView };
  'ui.rendered': { params: UiRenderedRequest; result: UiRendered };
}

export interface Events {
  'job.done': JobDoneEvent;
  'job.progress': JobProgressEvent;
  'queue.changed': QueueChangedEvent;
  'quota.changed': QuotaChangedEvent;
  'storage.open': OpenStorageEvent;
}
