# Gap analysis: what people expect, and what we have

Checked in the code on 23 December 2026, for teams of 5 to 100 in India, running on one 2 GB server at about ₹3,000 a month.
Nothing was run or built for this page. "Merging" means it is written on the presence or roles branch, or being built now (message receipts), and not yet in this copy.

## Short answer

Yes, things are missing. The base is strong: projects, tasks, board, hours, approvals, chat, email, privacy. The gaps are the small everyday things people only notice when they reach for them.
The four that would make a team go back to their old tool: **no files on tasks, no way to make a group chat, no search inside messages, no leave balance.**

**Why these were missed.** Features came from the approved screens and from requests, one at a time. `docs/ROADMAP.md` says so: "Everything in the approved mockups". The tests prove that what
exists works; they can't notice what was never listed. There was a warning we did not act on: the import from the earlier product (`Services/EarlierImport.cs:53`) names task files, labels, milestones, sprints,
polls and notes as things with no place here, and turns sub-tasks into a line of text. **People who move over lose these.**
From now on: keep the table below as the checklist, and before each release walk through a full day as a member, a manager, an HR person and an owner.

## Promises to correct now (words only, nothing to build)

| Where | It says | The truth in the code and docs |
|---|---|---|
| `website/app/security/page.tsx:16` | Backups kept 7 days, "restorable to any second" | True for Cloud SQL only. Once `cheap.sh` has moved the database, `GO-LIVE.md` says every 6 hours, kept 30 days, and up to 6 hours of work can be lost |
| `website/app/pricing/page.tsx:91` | Add your GSTIN "to get a GST invoice" | `pages/Billing.tsx` says to write to support for one. Nothing makes invoices |
| `/legal/privacy`, `/legal/terms` | "Draft for legal review" and `[brackets]` | Needs the company name, address, Grievance Officer and a lawyer before anyone pays |
| Settings, Delete my account | We remove it and "email you when it's done" | The admin panel's Done button only ticks a box (`PlatformEndpoints.cs:224`). Nothing is erased and no email goes out. See C4 |

---

# Now: 12 gaps in 3 packages

**Before splitting the work** (one small commit, so the packages don't collide):
1. Merge presence, roles and message receipts first. Package B edits the same chat files as the receipts.
2. Move the leave routes from `PeopleEndpoints.cs` to a new `LeaveEndpoints.cs`, with no change in behaviour. Then B owns `PeopleEndpoints.cs` and C owns leave.

**Rules for all three**
- New tables go in their own file (like `PresenceEntities.cs`). Merge in the order A, B, C. B and C then make their migration again on top, because the model snapshot always collides.
- Everything tied to a project or chat needs the `visible` filter in `AppDbContext`, so team-only projects stay hidden. Every new route needs a row in `RolesTests.cs`, or that test fails.
- Personal data added here also goes into `GET /me/export`. Every new list has "Show more" and works at phone width.

| Package | Owns these files | Leaves alone |
|---|---|---|
| **A. Tasks** | `WorkEndpoints`, `TaskLists`, new `TaskFileEndpoints`, `pages/TaskDetail`, `Tasks`, `Board`, `popups` | Chat, Settings |
| **B. Chat** | `PeopleEndpoints` (chat part), `ChatHub`, `pages/Messages`, `chat/*`, new `mention.tsx` | Tasks, Settings |
| **C. People and account** | `LeaveEndpoints`, `WorkspaceEndpoints`, `AuthEndpoints`, `InsightEndpoints` (privacy part), `pages/Leave`, `Settings` | Tasks, chat |

Two meeting points. A and C each add one line to the scheduler or clean-up job in `Services/Reports.cs`, with the work in their own service file.
B builds `<MentionBox value onChange people />`, which gives text and `mentionIds`; A uses it for comments once B is merged.

## Package A: Tasks

### A1. Files on tasks (M)
- **Screens:** a Files section on the task page: drop, paste or pick, small pictures, open, download, remove. A paper clip with a count on board cards. "Add to a task" on a chat file can come later.
- **API:** `GET` and `POST /tasks/{id}/files`, `GET` and `DELETE /task-files/{id}`. Reuse the 25 MB limit, blocked types, encryption and plain download from `FileEndpoints`.
- **Data:** `TaskFile` (task, project, uploader, encrypted name, type, size). One shared quota sum over chat and task files: today it counts `Attachments` only.
- **Permissions:** whoever sees the task can add and open. The uploader or anyone who can edit the task removes.
- **Tests:** hidden project gives "not found"; quota counts both kinds; deleting the task erases the stored bytes; blocked types refused.

### A2. History, undo delete, and comments you can fix (M)
- **Screens:** "History" under the comments: "Ravi moved the due date from 12 to 19 Dec". Deleting shows a toast with Undo; "Deleted tasks" in the project menu for 30 days. Edit and Delete on your own comment, marked "edited".
- **API:** `GET /tasks/{id}/history?before=`, `POST /tasks/{id}/restore`, `GET /projects/{id}/deleted-tasks`, `PATCH` and `DELETE /comments/{id}`.
- **Data:** `TaskEvent` (task, person, field, old, new, when), written where rows are saved so batch, import, AI and repeats are covered. For the description store only "changed". `TaskItem.DeletedAt` with its own query filter; the daily clean-up removes them for good after 30 days, and only then unlinks the hours.
- **Permissions:** history for whoever sees the task. Restore for whoever may delete. Comments: author only; project lead and admins may delete.
- **Tests:** each field writes one event; no change writes none; a deleted task leaves lists, search, reports and AI facts; restore brings back checklist, comments and hours.

### A3. Sub-tasks (M)
- **Screens:** a Sub-tasks section on the task page with owner, date and tick; "Make this a sub-task" on a checklist step; "2 of 5" on the card; "Part of" link on the child.
- **API:** `parentTaskId` on `POST` and `PATCH /tasks`, `parentId` filter on `GET /tasks`, sub-tasks in the task detail answer.
- **Data:** `TaskItem.ParentTaskId`, one level only, same project. The checklist stays for small steps.
- **Rules:** finishing a parent with open sub-tasks asks first and never closes them silently. Totals show own hours and hours including sub-tasks. Deleting or moving the parent takes them along.
- **Tests:** no second level, no loop, no parent in another project; restore of a parent restores its sub-tasks; the import sets the real parent instead of the "Part of" text.

### A4. Repeating tasks (M)
- **Screens:** "Repeat" under the due date: every day, week on chosen days, month on a date or the last work day. A small loop icon. "Only this one or all later ones?" when changing.
- **API:** `PUT` and `DELETE /tasks/{id}/repeat`.
- **Data:** `TaskRepeat` (rule, next date, what to copy: title, details, checklist, owner, estimate). The scheduler makes the next task when its date comes, in the workspace time zone, moved to the next work day when it falls on a day off.
- **Permissions:** whoever can edit the task. Stops while the project is archived; owner is cleared if that person left.
- **Tests:** 31 January to February; a server that was off makes one task and not ten; two schedulers make one; GST filing on the 20th lands on the right day.

### A5. Select many, duplicate, move, download (M)
- **Screens:** tick boxes in the list (Shift for a range, long press on phones), then a bar: status, person, due date, priority, move, delete. "Duplicate" and "Move to another project" in the task menu. "Download as a spreadsheet" in the project menu, using the filters on screen.
- **API:** `POST /tasks/bulk` (up to 200 ids, one change), `POST /tasks/{id}/duplicate`, `POST /tasks/{id}/move`, `GET /tasks/export.csv` with the same filter as the list.
- **Rules:** bulk applies each task's own permission and blocker rule, and answers "18 changed, 2 skipped: why". A person gets one notice and not 18 (`TellAssigneeAsync` already groups). Move gives a new number, keeps links working and says "12h of logged time moves too"; links to blockers in the old project stay.
- **Permissions:** move needs edit in the old project and create in the new one. Export uses "Download hours as a file" for the hours column; without it the column is left out.
- **Tests:** mixed permissions; moving to a team-only project hides it from outsiders at once; CSV formulas stay harmless (`Csv.Cell`).

## Package B: Chat

### B1. Group chats and per-chat alerts (M)
Groups from the earlier product already show in the list, but nobody can make, rename, change or leave one. The roles page already offers a "Start calls and group chats" switch.
- **Screens:** "New message" lets you pick several people and a name. Chat details: rename, add, remove, leave. Alerts per chat: All, Mentions only, Nothing. Today a group or project message alerts nobody unless they are mentioned.
- **API:** `POST /conversations/group`, `PATCH /conversations/{id}`, `POST` and `DELETE /conversations/{id}/members`, `PUT /conversations/{id}/alerts`.
- **Data:** `Conversation.CreatedByMemberId`; `ConversationMember.Alerts` (new groups start on All, project chats on Mentions). With All, refresh one unread notice per chat instead of adding a row for every message.
- **Permissions:** the existing "Start calls and group chats" switch creates. People in the group add and rename; the creator or an admin who is in the group removes. Guests only join groups with people they work with. Project chats follow the project's team and can't be changed here. The add window says "They will see earlier messages".
- **Tests:** someone removed stops receiving live messages at once; the last person can leave; 100 messages in a busy group make one notice.

### B2. Search inside messages (M)
- **Screens:** the box in Messages also shows "In messages": who, when, which chat, words marked. A click opens the chat at that message with later ones below it. Filters: this chat, from a person, has a file.
- **API:** `GET /messages/search?q=&chat=&from=&before=`; `GET /conversations/{id}/messages?around={messageId}`.
- **How:** message text is encrypted, so the database can't search it, and we should **not** store a readable index. Read the person's own chats newest first, 500 at a time, decrypt in memory and stop at 30 finds, 20,000 messages or 2 seconds. Then offer "Look further back". Measure it on the big test data and lower the numbers if the server feels it.
- **Permissions:** only chats the person is in now. 20 searches a minute each. Never log the words. Skip deleted messages and locked files; match file names too.
- **Tests:** no find from a chat they left or a hidden project; Hindi, Tamil and capital letters; memory stays flat on a long chat.

### B3. Exact @mentions, pin, forward (M)
`Mentions()` matches the first name in the text, so with two Priyas in the chat both are told.
- **Screens:** typing @ opens a list with pictures (arrows, Enter, touch), including "everyone in this chat". The name shows as a chip. "Pin" on a message with a Pinned bar at the top; "Forward" to another chat; unsent text survives a reload.
- **API:** `mentionIds` on messages and comments (the first-name match stays only when exactly one person fits); `PUT` and `DELETE /messages/{id}/pin`; `forwardOf` on send, checked against both chats.
- **Data:** `MessageMention`, `Message.PinnedAt` and `PinnedByMemberId`, up to 20 pins a chat. Unsent text in this browser only, by person and workspace, cleared on sign-out.
- **Permissions:** everyone in the chat may pin. "Everyone" asks first when the chat has more than 20 people. Forwarding copies text and files, and locked files stay locked.
- **Tests:** two Priyas, one notice; a mention of someone outside the chat is refused; forwarding from a chat you are not in fails; deleting the original does not delete the copy.

## Package C: People and account

### C1. Leave balances and rules (L)
Today the Leave page only counts days taken (`pages/Leave.tsx`, `taken`). HR still needs a spreadsheet.
- **Screens:** Settings, Leave rules: kinds (paid, casual, sick, comp-off, unpaid), days a year, given monthly or at once, what carries over, year starts in January or April. On Leave: "8 left, 2 waiting" for each kind, and the balance after this request. For HR: a table of everyone, add or remove days with a reason, ask on someone's behalf, download for payroll.
- **API:** `GET` and `PUT /leave/rules`, `GET /leave/balances`, `POST /leave/adjust`, `onBehalfOf` on `POST /leave`, `GET /leave/export.csv`.
- **Data:** `LeaveRule`, and a `LeaveLedger` line for every credit, carry-over, comp-off and correction. Balance = ledger minus approved working days. Half day becomes a tick on any kind; old rows keep their meaning. Off until an admin sets it up; no numbers filled in as "the law", because they differ by state.
- **Also fix:** cancelling approved leave tells nobody today (`PeopleEndpoints.cs:174`). Tell the approver, and refuse to cancel days already past. Going below zero warns the person and the approver but doesn't block.
- **Permissions:** own balance; managers their line; rules and corrections need Manage people. Others never see the kind of leave.
- **Tests:** joining mid-year; April year; carry-over cap; half days; a holiday added later changes the count; running the credit job twice credits once.

### C2. Handing over when someone leaves (S)
Removing a person ends their access and moves their reports up, but their open tasks, led projects, backup-approver role and running timer stay on them (`WorkspaceEndpoints.cs:159`).
- **Screens:** the Remove window says "Ravi has 14 open tasks and leads 2 projects", with one person for the tasks, one for the projects, or "No one yet". A "Left the team" list with "Bring back".
- **API:** `GET /members/{id}/handover`; `tasksTo` and `projectsTo` on `DELETE /members/{id}`; `POST /members/{id}/restore` (checks seats).
- **Rules:** one notice and one email to the person who receives them. Stop the timer and save its time. Clear backup-approver links. Pending approvals go to the next manager.
- **Permissions:** Manage people, not above yourself. **Tests:** nothing open stays with a removed person; last owner can't go; bringing back needs a free seat.

### C3. Your sign-in: devices and email address (M)
- **Screens:** Settings, Sign-in & devices: "Chrome on Windows, last used today", Sign out, Sign out everywhere else. Change my email: code to the new address, then done. An email when a new device signs in.
- **API:** `GET /auth/sessions`, `DELETE /auth/sessions/{id}`, `POST /auth/sessions/end-others`, `POST /me/email/start` and `/verify`.
- **Data:** each renewal makes a new `RefreshToken` row, so add a `SessionId` that is carried along, a short browser name and last used. No IP address or place is kept.
- **Rules:** changing email needs a fresh code from the **current** address too, and the old address is told. With no access to the old mailbox, support changes it from the owner panel after a check, with an audit entry. Say plainly that another device is out within 15 minutes, the life of its access token.
- **Permissions:** only your own. **Tests:** address already in use gives the same answer as any other; ending one session leaves others; a person in two workspaces changes once.

### C4. Really delete a person, really close a workspace (L)
The privacy policy and Settings promise both, and neither is built: a request is only recorded, and there is no way to close a workspace. The main duties of India's data protection rules are due to start on [13 May 2027](https://www.barandbench.com/law-firms/view-point/meity-notifies-final-digital-personal-data-protection-rules-2025).
- **Screens:** owners see deletion requests with a due date and an Erase button that lists what goes and what stays. Settings, Close workspace: download everything first, type the name, 30 days to change your mind.
- **API:** `POST /privacy/requests/{id}/erase`, `GET /workspace/export` (a zip written straight to the download, not held in memory), `POST /workspace/close` and `/reopen`.
- **Rules:** erase removes name, email, phone, leave reasons, sessions, push devices, notices and assistant counts; work and messages stay under "Former member". The person's account goes when their last workspace does. Then the promised email is sent. Closing cancels the subscription and pauses the workspace; after 30 days a job deletes rows, files and the workspace key. Backups then age out within 30 more days: say so.
- **Permissions:** owners only, with a fresh email code. All in the audit log. **Tests:** after closing, no table with a `WorkspaceId` has a row and no file is left; another workspace is untouched; reopening on day 29 works. **Ask the lawyer** what must be kept and for how long; the same article mentions a one-year minimum for some logs.

---

# Next, in this order

1. **Labels** (S): the earlier product had them. One list per workspace, filter, chips on cards.
2. **Calendar link** (S): a private address for Google, Outlook or iPhone with my tasks, leave and holidays. Google re-reads such links only [every 12 to 24 hours](https://usecarly.com/blog/google-calendar-ics-refresh-rate/), so say that. No Google permission needed.
3. **Google sign-in** (M): fewer codes, and less trouble when email is slow.
4. **State holiday lists** (S): only four fixed national days are filled in, for this year and next (`Seed.NationalHolidays`). A checked list per state each year, added with one press.
5. **Import from Excel, Jira and Trello** (M): choose which column is what, instead of one fixed column order.
6. **Follow a task** (S): be told without being the owner. **Saved filters** (S). **Description in search** (S).
7. **Timeline** (M): bars from the dates and "depends on" links we already store. Read-only on phones.
8. **Project report** (M): any dates, billable hours, a clean PDF for the client. Useful for agencies and IT services.
9. **GST invoices** (M): as soon as the business is registered for GST.
10. **"You are offline" bar and safe retry** (S), **forgotten timer reminder** (S), **monthly test restore of our own backup** (S).

---

# The whole list

Effort: **S** one screen and a route or two. **M** new data and a few screens. **L** many parts of the app.
Paths: `pages/`, `chat/` are in `app/src`; `*Endpoints.cs` in `backend/src/ProjectTracker.Api/Features`.

| Feature | Status | Why it matters, and where it is in the code | Effort | Verdict |
|---|---|---|---|---|
| **Tasks** | | | | |
| Create, edit, delete, priority, dates | have | `/tasks` in `WorkEndpoints.cs`. Delete is final | | A2 for undo |
| Checklist | have | `/tasks/{id}/checklist`. No owner or date on a step | | |
| Sub-tasks | missing | Bigger work has several owners. Zoho Projects has them in its [free plan](https://www.zoho.com/projects/pricing-comparison.html) | M | **now** A3 |
| Files on tasks | missing | Designs, bills, screenshots. `Attachment` belongs to a chat only | M | **now** A1 |
| Repeating tasks | missing | GST, payroll, backups, weekly checks | M | **now** A4 |
| History of a task | missing | "Who moved the date?" Only a deletion is logged | M | **now** A2 |
| Undo | half | Calendar moves and My work ticks only | S | **now** A2 for delete |
| Edit or delete a comment | missing | Only `POST` exists. A typo stays forever | S | **now** A2 |
| Bulk change | missing | Replanning 30 tasks one by one | M | **now** A5 |
| Duplicate, move to another project | missing | No route. `ProjectId` is ignored on change | S | **now** A5 |
| Download tasks | missing | Only hours can be downloaded. Owners fear lock-in | S | **now** A5 |
| @mentions in comments | half | By first name in the text, no list to pick from | S | **now** B3 |
| Labels | missing | "Bug", "Client A". Projects and priority cover part of it | S | next |
| Followers | half | Assignee, creator and mentioned people are told. Nobody else can ask to be | S | next |
| Saved filters | half | Filters live in the address, so a bookmark works | S | next |
| Search | half | Title and key, project, person (`/search`). Not description or comments | S | next |
| Dependencies | have | With loop check and "finish this first" | | |
| Timeline (Gantt) | missing | Dates and links are there, only the picture isn't | M | next |
| Estimate against actual | have | Task page, and hours budget per project | | |
| Links to tasks | half | Stable address and key; `sharedTaskId` works in the API but no button sends it, and there is no "Copy link" | S | next |
| Task and project templates | half | The AI planner and `/tasks/batch` help. Duplicate (A5) covers most of it | M | later |
| Milestones | missing | A task with a date does the job for small teams | S | later |
| Custom statuses | missing | Four fixed ones are used in reports, AI and hours | L | later |
| Rename the four columns per project | missing | A cheap answer to most requests for custom statuses | S | later |
| Sprints and backlog | missing | Only software teams ask; much weight for everyone else | L | later |
| Custom fields | missing | Turns a simple tool into a form builder | L | no |
| **Chat** | | | | |
| Edit, delete, react, threads, typing | have | `PeopleEndpoints.cs`, `chat/MessageItem.tsx` | | |
| Sent, delivered, seen | merging | Being built now | | |
| Files, picture previews, password lock, expiry | have | `chat/parts.tsx`, `chat/secure.ts`. Rare elsewhere | | |
| Make a task from a message | have | `chat/MessageItem.tsx` | | |
| Group chats | half | Show, but can't be made or changed | M | **now** B1 |
| Alerts per chat, mute | missing | All or nothing today, by kind and not by chat | S | **now** B1 |
| Search in messages | missing | "What was the bank detail?" Slack's free plan searches only [90 days](https://slack.com/help/articles/27204752526611-Manage-your-free-workspace); ours could do more | M | **now** B2 |
| Pick a person after @ | missing | Two people with one first name are both told | S | **now** B3 |
| Pin, forward | missing | Everyday on WhatsApp | S | **now** B3 |
| Unsent text kept | half | Between chats, lost on reload (`unsent` in `Messages.tsx`) | S | **now** B3 |
| Quote reply | half | Threads instead | S | later |
| Voice notes | missing | Loved in India, but needs storage and a player, and can't be searched | M | later |
| Polls | missing | The earlier product had them. Reactions do for now | S | later |
| Scheduled send | missing | Quiet hours already do most of this (`presence-and-notifications.md`) | M | no |
| Link previews | missing | The server would open any address someone types: a security risk for little gain | M | no |
| Calls | have | Google Meet, one press. Own video calls would need far more server | | keep |
| **Time and leave** | | | | |
| Timer, week sheet, approve, send back, reminders | have | `TimeEndpoints.cs`. Sending back works as a correction request | | |
| Forgotten timer | half | Capped at 16 hours, nobody is asked | S | next |
| Leave request and approval | have | Also from a phone browser | | |
| Leave balances, carry-over | missing | A basic of [Zoho People](https://www.zoho.com/people/leave-management-system.html) and any HR tool | L | **now** C1 |
| Half day | half | Yes, but not for sick leave, and not which half | S | **now** C1 |
| Comp-off | missing | Common after weekend work. Needs only a ledger line | S | **now** C1 |
| Tell the approver about a cancelled leave | missing | They plan around someone who is back | S | **now** C1 |
| Holidays by office and state | half | Per office, typed one by one | S | next |
| Billable hours, client PDF | half | Weekly report prints; no client or billable mark | M | next |
| Clock-in, GPS, face or finger attendance | missing | Breaks our promise not to track people, and needs devices | L | no |
| Shifts and rosters | missing | Different buyers: shops, factories, call centres | L | no |
| Payroll | missing | PF, ESI and TDS are a product and a risk of their own. We download for payroll instead | L | no |
| **Calendar and reports** | | | | |
| Calendar with tasks, leave, holidays, drag | have | `pages/Calendar.tsx`, `/tasks/calendar` | | |
| Google, Outlook, iPhone link | missing | People live in their own calendar | S | next |
| Two-way Google sync, meeting booking | missing | Heavy, needs Google's review; the link does 80% | L | later |
| Weekly report by screen and email | have | `/reports/weekly` | | |
| Report for a project or any dates | half | Hours as CSV for any range; progress on the project strip | M | next |
| Build-your-own dashboards | missing | A spreadsheet download is enough at this size | L | no |
| **Account** | | | | |
| Sign in with an email code | have | No password to steal. `AuthEndpoints.cs` | | |
| Change email | missing | A changed company domain locks people out | M | **now** C3 |
| See and end sessions | missing | A lost phone stays signed in. Only the platform admin can end it (`/platform/users/{id}/sign-out`) | M | **now** C3 |
| Google sign-in | missing | Expected; on the website as "coming soon" | M | next |
| Passkeys | missing | Fast fingerprint sign-in, no cost per use. Better than a second code | M | later |
| Two-step codes | missing | The code already goes to the mailbox; protect the mailbox. Passkeys are the better next step | M | later |
| Microsoft sign-in, company SSO | missing | Asked for by larger companies. Do it when one pays | M | later |
| Delete account | half | Request only; done by hand | M | **now** C4 |
| Hand over ownership | merging | `/roles/transfer-ownership` | | |
| Several workspaces | have | `/auth/switch` | | |
| **Admin, data and law** | | | | |
| Roles, guests, team-only projects | merging | `permissions.md` | | |
| Hand over work when someone leaves | missing | Tasks stay with a person who is gone | S | **now** C2 |
| Activity log | half | Last 200 entries, no search or download (`/audit`) | S | later |
| Company-wide export, close workspace | missing | The privacy policy says data goes within [30] days of closing | L | **now** C4 |
| Import | half | CSV with five fixed columns (`/projects/{id}/import`), and once from the earlier product | M | next |
| Backups | half | Every 6 hours, listed after making, but our own are not test-restored by a job | S | next |
| GST invoices | missing | Business buyers need them for tax credit | M | next |
| Consent, notice, download my data | have | `PRIVACY.md` | | |
| Breach plan | have | `RUNBOOK.md` says "without delay"; the article linked in C4 says 72 hours for the report to the Board. Have the lawyer confirm, then add it | | |
| Privacy policy and Terms | half | Still a draft with brackets | S | owner, before launch |
| Encryption, separate workspaces, limits | have | `SECURITY.md`. Stronger than most at this size | | |
| Virus scan | missing | A scanner alone would eat most of a 2 GB server. Programs are blocked and files only download | M | later |
| **Notifications** | | | | |
| In the app, by email with choices, daily list | have | `pages/Notifications.tsx`, `Emails.tsx` | | |
| Desktop push, sounds, quiet hours, online status | merging | `presence-and-notifications.md` | | |
| WhatsApp | half | Timesheet reminder only, opt-in | S | later: leave and approvals |
| "Remind me about this" on a task or message | missing | Handy; due dates and the daily list cover most | S | later |
| **App and comfort** | | | | |
| Phone browser | have | Own layouts, phone tests | | |
| Installable app | merging | `manifest.json`, `sw.js` | | |
| Android and iPhone apps | missing | Two more products to run. The installed web app with push is close enough | L | later |
| Working offline | missing | Conflicts when two people edit; people are online at work | L | no |
| Offline message | half | "Network problem" on an action, no bar | S | next |
| Two people editing one task | half | Each field saves alone, so little is lost; the page doesn't refresh live | S | later |
| Keyboard | half | Ctrl+K and / for search, arrows in lists. No list of shortcuts or N for new | S | later |
| Dark mode | missing | No sign of it in the styles. Nice, not a reason to choose a tool; every colour and festival look needs a check | M | later |
| Hindi and other languages | missing | All text is written into the screens. Matters for shop-floor teams, not our first buyers | L | later |
| Accessibility | have | Labels, skip link, less motion, keyboard board moves. No automatic check yet | S | later: add one |
| First steps, sample project, help | have | `pages/Welcome.tsx`, `/sample-project`, `/help`. Help is short: extend it with each feature | S | with each package |
| **Links to other tools** | | | | |
| Google Meet | have | `CallEndpoints.cs` | | |
| GitHub | missing | Only software teams | M | later |
| Open API and webhooks | missing | Lets others connect us to Tally, Zoho or sheets | M | later |
| Email a task in | missing | Needs a receiving mailbox, spam care and sender checks | M | no |
| Docs or wiki | missing | Google Docs links are fine | L | no |
| AI helpers | have | Eight, off until switched on, with a cost limit | | |

## What we leave out on purpose

- **Attendance tracking, shifts, payroll.** Other products, other laws, and tracking breaks our main promise.
- **Our own video calls, a virus scanner, a search server.** Each wants more memory than the whole server has to spare.
- **Custom fields, dashboard builders, automations.** They make Jira hard to learn. Being simple is why someone picks us.
- **Working offline, email-in, link previews, scheduled send.** Real work and real risk for something few would miss.

## Cost of the Now list

No new paid service and no new server. The only things that grow are file storage (already capped at 5 GB a workspace) and short bursts of processor use in message search, which is limited.
If WhatsApp alerts are added later, one reseller lists a service message in India at [about ₹0.12](https://whautomate.com/whatsapp-business-api-pricing-india); check Meta's own price before planning on it.

## How sure this is

"Have", "half" and "missing" come from reading the code, not from using the app. What other products offer comes from the pages linked above and from general knowledge of them, not a full study of each.
Sizes are judgements. No customer was asked: before starting, let three teams put the Now list in order.
