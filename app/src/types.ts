export type Role = 'Guest' | 'Member' | 'Lead' | 'Admin' | 'Owner'
/** What a status means to the app. People see the workspace's own names (work.tsx). */
export type TaskStatus = 'ToDo' | 'InProgress' | 'InReview' | 'Waiting' | 'Done' | 'Cancelled'
export type Priority = 'Low' | 'Normal' | 'High' | 'Urgent'
export interface Status { key: string; name: string; color: string; group: TaskStatus }
export interface WorkStyle { statuses: Status[]; priorities: Record<Priority, string> }
export interface PhaseName { id: string; name: string }
export interface Phase extends PhaseName { startDate: string | null; endDate: string | null; finished: boolean; /** Said to be finished by hand. */ byHand: boolean; done: number; total: number; daysLate: number }
export interface Phases { phases: Phase[]; /** A dated checklist that can become phases. */ plan: { taskId: string; title: string; steps: number } | null }
export interface Template { id: string; name: string; phases: number; tasks: number; days: number | null; canDelete: boolean }

export interface Me {
  userId: string; memberId: string; name: string; email: string; role: Role; workspaceId: string
  workspaceName: string; avatarColor: string; themeOptOut: boolean
  /** The workspace asks for a second step, and this person has none yet: from then on nothing opens without it. */ secondStepBy?: string | null
  /** What the role allows in this workspace (names in the server's Permissions.cs). */ can: string[]
  /** Someone reports to them, or they stand in for a manager today. */ managesPeople: boolean; /** Who can allow more. */ ask: string | null
  /** The workspace's one clock: what "today", weeks and deadlines mean. */ timeZone?: string
  /** Its statuses and the names of its priorities. */ work?: WorkStyle
}
export interface WorkspaceChoice { id: string; name: string; role: Role }
export interface Session { accessToken: string; me: Me; workspaces: WorkspaceChoice[]; /** Set once: what to congratulate this person on. */ welcome?: 'created' | 'joined' | null; /** Not answered yet. */ invitations?: Invitation[] }
export interface Invitation { id: string; workspace: string; invitedBy: string | null; role: Role }
/** After the right code, when something is still to do: the second step, or saying yes to an invitation. */
export interface NextStep { ticket: string; secondStep: boolean; invitations: Invitation[]; name?: string | null }

export interface Member {
  id: string; userId: string; name: string; email: string; role: Role; status: 'Invited' | 'Active' | 'Removed'
  title: string; reportsToMemberId: string | null; backupApproverMemberId: string | null; teamId: string | null
  officeId: string | null; weeklyHours: number; avatarColor: string; phone: string | null; whatsAppOptIn: boolean
}

export type Visibility = 'Everyone' | 'Team'
export interface Project {
  id: string; name: string; key: string; goal: string; color: string; leadMemberId: string | null; memberIds: string[]
  startDate: string | null; endDate: string | null; hoursBudget: number | null; /** Empty when it holds hours of someone this person may not see. */ loggedHours: number | null; openTasks: number
  doneTasks: number; progress: number; health: 'Late' | 'AtRisk' | 'OnTrack'; budgetWarning: boolean
  /** Team: only its team, the managers above them, owners and admins. */ visibility: Visibility
  /** Keys of statuses its board has no column for. */ hiddenStatuses: string[]; phases: PhaseName[]
}

export interface Task {
  id: string; key: string; projectId: string; projectName: string; projectColor: string; title: string; description: string
  status: TaskStatus; statusKey: string; phaseId: string | null; priority: Priority; assigneeMemberId: string | null; startDate: string | null; dueDate: string | null
  estimateHours: number | null; /** Empty when it holds hours of someone this person may not see. */ loggedHours: number | null; checklistDone: number; checklistTotal: number; isLate: boolean
  daysLate: number; sortOrder: number; completedAt: string | null
  createdByMemberId: string; /** The server's own rule: assignee, creator, project lead, leads and admins. */ canEdit: boolean; fileCount: number
  /** The bigger task it is part of. */ parentTaskId: string | null; parentTitle: string | null; subtasksDone: number; subtasksTotal: number
  /** One of a repeating series. */ repeats: boolean; /** Ids of its labels. */ labels: string[]
}
export interface ChecklistItem { id: string; text: string; done: boolean; sortOrder: number }
export interface Comment { id: string; authorMemberId: string; body: string; createdAt: string; editedAt: string | null; canDelete: boolean }
export interface TimeLog { id: string; memberId: string; date: string; hours: number; note: string; source: 'Timer' | 'Manual' }
export interface Dependency { taskId: string; key: string; title: string; status: TaskStatus; direction: 'NeedsFirst' | 'WaitingOnThis' }
export interface TaskDetail {
  task: Task; createdByMemberId: string; checklist: ChecklistItem[]; comments: Comment[]; timeLog: TimeLog[]
  dependencies: Dependency[]; canEdit: boolean; canDelete: boolean; canAssign: boolean; /** It waits for something unfinished, which may be somewhere this person can't see. */ blocked: boolean
  subtasks: Task[]; hoursWithSubtasks: number | null; repeat: Repeat | null; /** Of its project. */ phases: PhaseName[]
}
export interface Repeat { every: 'Day' | 'Week' | 'Month'; /** Monday = 1 ... Sunday = 64. */ days: number; /** 0: the last work day. */ monthDay: number; leadDays: number; next: string }
export interface Label { id: string; name: string; color: string }
/** Who changed what. People are ids, projects and tasks are names. */
export interface TaskEvent { id: number; /** Null: the app did it. */ memberId: string | null; field: string; old: string; new: string; at: string }
export interface TaskHistory { items: TaskEvent[]; more: boolean; createdByMemberId: string; createdAt: string }
export interface DeletedTask { id: string; key: string; title: string; deletedAt: string; deletedByMemberId: string | null; daysLeft: number; subtasks: number; canRestore: boolean }

export interface Timer { taskId: string; taskTitle: string; projectName: string; startedAt: string }
/** One logged entry; day 0 is Monday. Only sent for your own week. */
export interface WeekEntry { id: string; day: number; hours: number; source: 'Timer' | 'Manual'; note: string; projectId: string | null }
export interface WeekRow { taskId: string | null; title: string; projectName: string; projectColor: string; perDay: number[]; total: number; entries: WeekEntry[] }
export interface MyWeek {
  weekStart: string; rows: WeekRow[]; dayTotals: number[]; total: number; expected: number; daysAway: number
  timerHours: number; manualHours: number; timesheetStatus: 'Draft' | 'Submitted' | 'Approved' | 'Returned'
  timesheetId: string | null; reviewNote: string; locked: boolean; byProject: { name: string; color: string; hours: number }[]
}
export interface TeamRow {
  memberId: string; perDay: number[]; total: number; expected: number; daysAway: number; overtime: boolean
  utilization: number; tasksDone: number; timesheetStatus: string; timesheetId: string | null
  canRemind: boolean; remindedToday: boolean
}

export interface Leave {
  id: string; memberId: string; type: 'Leave' | 'Sick' | 'HalfDay' | 'WorkFromHome'; startDate: string; endDate: string
  status: 'Pending' | 'Approved' | 'Declined' | 'Cancelled'; approverMemberId: string | null; reason: string | null
  workingDays: number; canDecide: boolean
  /** Which allowance. Only for the person and whoever decides. */ kind?: LeaveKind | null; /** Days they would have left after this one. Empty when leave isn't counted. */ leftAfter?: number | null
}
export type LeaveKind = 'Paid' | 'Casual' | 'Sick' | 'CompOff' | 'Unpaid'
export interface LeaveRules { on: boolean; yearStartMonth: number; rules: { kind: LeaveKind; label: string; active: boolean; daysPerYear: number; monthly: boolean; carryOver: number }[] }
/** `left` is empty for leave without a limit. */
export interface LeaveBalance { kind: LeaveKind; label: string; allowance: number; carried: number; corrections: number; taken: number; waiting: number; left: number | null }
export interface LeaveBalances { on: boolean; year: string | null; balances: LeaveBalance[]; lines: { id: string; kind: LeaveKind; days: number; reason: 'CarriedOver' | 'Correction'; note: string; by: string | null; on: string }[] }
/** What still hangs on someone before they are removed. */
export interface Handover { tasks: number; leads: string[]; reports: number; reportsMoveTo: string | null; approvals: number; backupFor: number; timerRunning: boolean; elsewhere: boolean }
export interface HolidayList { code: string; name: string; year: number; source: string; days: { name: string; date: string; check: boolean; festivalKey: string | null }[] }

export interface Conversation {
  id: string; kind: 'Project' | 'Direct'; projectId: string | null; otherMemberId: string | null; title: string
  color: string | null; memberIds: string[]; unread: number; preview: string; lastAt: string
  alerts: 'All' | 'Mentions' | 'Off'; mutedUntil: string | null; /** Groups only. */ adminIds: string[]; canManage: boolean
  /** Something unread names this person. */ mentioned: boolean; pins: number
}
export interface Attachment {
  id: string; name: string; contentType: string; size: number; protected: boolean; expiresAt: string | null; expired: boolean
  /** Careful: allowed, with a warning in `note`. Blocked: erased, `note` says why. */
  state: 'Ready' | 'Uploading' | 'Checking' | 'Careful' | 'Blocked'; note: string; realType: string; hasThumb: boolean
  /** No antivirus engine has seen it (yet), only our own rules. */ rulesOnly: boolean
  uploaderMemberId: string; createdAt: string
}
/** Something about a file changed, sent to everyone who may have it on screen. */
export interface FileNews { conversationId: string | null; messageId: string | null; taskId: string | null; file: Attachment }
export interface FileRow { file: Attachment; place: string; link: string; canRemove: boolean }
export interface FileSpace { /** Empty for guests, like files and quota. */ used: number | null; files: number | null; quota: number | null; maxFile: number; programs: 'NotAllowed' | 'LockedZipOnly' | 'Warn'; antivirus: boolean }
/** The message being answered, as it is now. */
export interface Quote { id: string; authorMemberId: string; text: string; deleted: boolean; parentMessageId: string | null }
export interface Reaction { emoji: string; memberIds: string[] }
export interface Message {
  id: string; conversationId: string; authorMemberId: string; body: string; parentMessageId: string | null
  sharedTask: { id: string; key: string; title: string; status: TaskStatus } | null; createdAt: string; deleted: boolean
  replyCount: number; lastReplyAt: string | null; repliers: string[]
  sticker: string | null; callUrl: string | null; attachments: Attachment[]; reactions: Reaction[]; editedAt: string | null; /** Made up by the page that sent it. */ clientId?: string | null
  mentionIds?: string[]; mentionsAll?: boolean; quote?: Quote | null; forwarded?: boolean; pinned?: boolean
}

export interface Notification {
  id: string; kind: string; title: string; body: string; link: string; createdAt: string; readAt: string | null
}

export interface Team { id: string; name: string; color: string; headMemberId: string | null }
export interface Office { id: string; city: string; stateCode: string }
export interface Holiday { id: string; name: string; date: string; officeId: string | null; isDayOff: boolean; festivalKey: string | null }
export interface Festival { key: string; name: string; stateCodes: string[]; garland: string[]; enabled: boolean }
export interface Theme { key: string; name: string; background: string; pattern: string; garland: string[]; accent: string; greeting: string }

export interface WorkspaceSettings {
  name: string; timeZone: string; hoursVisibility: 'AdminsOnly' | 'ManagersSeeTeam' | 'Everyone'; dailyHours: number
  overtimeThresholdHours: number; workDays: number; timesheetDueDay: string; timesheetDueTime: string
  weeklyReportEnabled: boolean; weeklyReportDay: string; weeklyReportTime: string; weeklyReportAudience: string
  festivalThemesEnabled: boolean; allowThemeOptOut: boolean; disabledFestivals: string[]
  programFiles?: FileSpace['programs']
  /** Read only here; set under Roles & permissions. */ newProjects: Visibility
}

export interface Dashboard {
  today: string; weekStart: string; headline: string; /** Where to act on the headline. */ headlineLink?: string | null; headlineAction?: string | null; summary: string[]; overdueCount: number; oldestOverdueDays: number
  overdue: Task[]; dueThisWeek: number; nextDue: string | null; hours: number; capacity: number; done: number; doneDiff: number
  /** Up to 50, the ones that need a look first. The counts are of all of them. */
  projects: Project[]; projectCount?: number; lateProjectCount?: number; teamCount?: number
  team: { memberId: string; name: string; working: string | null; timerRunning: boolean; hours: number; expected: number; overtime: boolean; openTasks: number }[]
  needs: { kind: string; tone: 'coral' | 'yellow' | 'mint' | 'sand'; text: string; action: string; link: string; /** People who can be reminded now. */ remind?: string[] }[]
}

export interface MyWork {
  greeting: string; today: string; weekStart: string; today3: Task[]; allOpen: number
  week: { perDay: number[]; logged: number; expected: number; daysAway: number }
  doneThisWeek: number; onTimePercent: number
  timesheet: { status: string; id: string | null; note: string | null }
  forYou: Notification[]
}

export interface PersonWeek { memberId: string; name: string; hours: number; expected: number; done: number; late: number; overtime: boolean; timesheet: string }
export interface WeeklyReport {
  workspaceName: string; weekStart: string; hours: number; capacity: number; done: number; doneLastWeek: number; late: number
  dueNextWeek: number; people: PersonWeek[]; nextWeek: { title: string; person: string; due: string }[]; summary: string[]
}

export interface AiStatus { available: boolean; enabled: boolean; paused: boolean; used: number; allowance: number; perPerson: boolean; renewsOn: string; /** This workspace has used its part of what the assistant may cost in a month. */ shareUsed: boolean }
export interface TaskLink { id: string; key: string; title: string; status: TaskStatus }
export interface TaskDraft {
  title: string; description: string; priority: Priority; assigneeMemberId: string | null; startDate: string | null; dueDate: string | null
  estimateHours: number | null; after: number[]
}
export interface TaskDrafts { tasks: TaskDraft[]; note: string }
export interface DayPlan { items: { task: TaskLink; reason: string }[]; standup: string }
export interface AiAnswer { answer: string; tasks: TaskLink[] }
export interface WeekLine { text: string; tasks: TaskLink[] }
export interface WeekSummary { moved: WeekLine[]; stuck: WeekLine[]; risks: WeekLine[]; next: WeekLine[] }
export interface SplitPart { title: string; hours: number | null }
export interface RiskFix { kind: 'assign' | 'date' | 'split'; assigneeMemberId: string | null; dueDate: string | null; parts: SplitPart[] }
export interface RiskItem { task: TaskLink; projectId: string; project: string; assigneeMemberId: string | null; startDate: string | null; dueDate: string | null; signs: string[]; why: string; fix: RiskFix | null }
export interface RiskReport { late: number; noOwner: number; overloaded: number; stalled: number; items: RiskItem[]; note: string }
export interface HoursLine { task: TaskLink; project: string; date: string; hours: number; note: string; because: string; /** False when nothing shows work on that very day. */ sure: boolean }
export interface HoursDraft { weekStart: string; gaps: { date: string; missing: number }[]; lines: HoursLine[]; note: string }
export interface AiHint { agent: string; title: string; text: string; projectId: string | null; weekStart: string | null }
