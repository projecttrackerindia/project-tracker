# Roles and permissions

Who may do what, how it is decided, and what was wrong before. The code: `Services/Permissions.cs` (rules), `Features/RoleEndpoints.cs`
(settings), `Data/AppDbContext.cs` (hidden projects). The proof: `RolesTests.cs` calls every route as nine kinds of people, and fails when
a new route has no row.

## The model

1. **Role**: Owner, Admin, Lead, Member, Guest. Stored as 3, 2, 1, 0 and -1, so comparisons such as `role >= Lead` stay right.
2. **Switches**: what each role can do in this workspace. Only differences from the defaults are stored (`Workspace.RolePermissions`), and
   the defaults equal what the app did before. Owners can do everything. Admins change the roles below them; only an owner changes admins.
   Billing is always for owners and admins.
3. **Reporting line**: a manager, whatever their role, sees the hours (unless switched off), approves the timesheets and time off, and can
   remind everyone below them at any depth. If the workspace allows it they also change the job title and weekly hours. The backup approver has the same
   while the manager is away on approved leave, and keeps any request that was sent to them.
4. **Project lead**: runs their own project (edit, team, archive, tasks, import), whatever their role. Guests can't lead.
5. **Project visibility**: everyone in the workspace, or only its team. Team-only means its members, its lead, managers above any of them, owners
   and admins. Guests see only projects they were added to, whatever the setting.

Nobody can change or remove someone above them, or give a role higher than their own. There is always an owner. Ownership is handed over by
typing the workspace name.

### Defaults

| Switch | Owner | Admin | Lead | Member | Guest |
|---|---|---|---|---|---|
| Create projects | yes | yes | yes | | never |
| Edit any project; archive any project | yes | yes | | | never |
| Create tasks | yes | yes | yes | yes | yes |
| Give tasks to others | yes | yes | yes | yes | |
| Edit other people's tasks | yes | yes | yes | | |
| Delete other people's tasks | yes | yes | yes | | never |
| See everyone's hours | yes | yes | with "Everyone sees everyone" | with "Everyone sees everyone" | never |
| Approve anyone's timesheet; anyone's time off | yes | yes | | | never |
| Invite; manage people and roles; teams, offices, holidays | yes | yes | | | never |
| Weekly report; download hours; assistant | yes | yes | yes | yes | never |
| Start calls and group chats | yes | yes | yes | yes | |
| Workspace settings | yes | yes | | | never |
| Billing (fixed) | yes | yes | never | never | never |

## How it is enforced

- **Per request**: the middleware reads the member and workspace once. `me.Can(...)` and `me.CanIn(projectLead, ...)` need no more queries.
- **Hidden projects**: the middleware works out which projects and chats this person may not see, and a database query filter named `visible`
  leaves them out of every query: lists, search, dashboard, report, AI facts, export, chats, files. New endpoints are covered without doing anything.
  `IgnoreQueryFilters(AppDbContext.AlsoHidden)` is for bookkeeping only (unique keys, blockers, storage quota); never show what it returns.
- **Notices** say which project, task and chat they are about (`Notifier`, `About`) and are left out once that is hidden (`Viewer.NoticesAsync`). One that points
  at a task or project without saying so stays hidden. Notices about someone's hours or time off show only while the reader decides about that person.
- **Changes to people** in a workspace wait for each other and look again at who is asking (`PeopleTurn`). A removal or a new role ends open connections.
- **Handled separately**: notices to people outside, time rows ("Private project"), blockers in a hidden project (only "Blocked"), tasks shared in a chat,
  open chat connections, and the weekly email (one per reader).
- **App**: `/me` returns `can`, `managesPeople` and `ask` (whom to ask). Screens hide or explain; the server decides.

## Every action

"Task people" are the assignee, the creator, the project's lead and roles with Edit other people's tasks. "Line" is the manager at any depth and the stand-in.
Everything on a team-only project is also limited to people who can see it (others get "not found").

| Action | Before | Now |
|---|---|---|
| `GET /projects`, `/tasks`, `/tasks/{id}`, `/search`, `/dashboard`, `/my-work` | Any member, all projects | Projects they can see |
| `POST /projects`, `/sample-project` | Lead and up | Create projects |
| `PUT /projects/{id}` | Admins, its lead | Edit any project, its lead |
| `POST /projects/{id}/archive` | Admins, its lead | Archive any project, its lead |
| `POST /projects/{id}/import` | Lead and up | Create tasks and Edit other people's tasks, its lead |
| `POST /tasks`, `/tasks/batch` | Any member | Create tasks; someone else as assignee needs Give tasks to others |
| `PATCH /tasks/{id}`, checklist, dependencies | Assignee, creator, project lead, Lead and up | Task people; a new assignee needs Give tasks to others |
| `DELETE /tasks/{id}`, `/tasks/{id}/restore` | Creator, Lead and up | Creator, project lead, Delete other people's tasks. Kept 30 days |
| `GET /tasks/{id}/history`, `/projects/{id}/deleted-tasks` | new | Anyone who sees the project. Names of hidden projects are left out |
| `POST /tasks/bulk` | new | Each task by its own rule above; the answer lists the ones left alone and why |
| `POST /tasks/{id}/duplicate` | new | Create tasks |
| `POST /tasks/{id}/move` | new | Task people, with Create tasks in the other project. Out of a team-only project: only who may edit that project. An assignee who may not be let in there is taken off |
| `PUT`, `DELETE /tasks/{id}/repeat`; `PUT /tasks/{id}/labels` | new | Task people |
| `POST /labels`; `PUT`, `DELETE /labels/{id}` | new | Create tasks; Edit other people's tasks. Never guests. Guests read only labels on tasks they see |
| `GET /tasks/export.csv`, `.xlsx` | new | The tasks they see; the hours column needs Download hours |
| `PATCH`, `DELETE /comments/{id}` | new | Its author; deleting also the project lead, owners and admins |
| `POST /tasks/{id}/comments` | Any member | Anyone who sees the project |
| Timer, `POST /time`, `DELETE /time/{id}` | Own | Own, on projects they can see |
| `GET /time/week`, `/time/history`, `/timesheets/{id}` | Own, managers, admins, or all by setting | Own, line, See everyone's hours, whoever was asked to approve |
| `GET /time/team` | Any member, visible people | The same |
| `GET /time/export.csv` | Any member, visible people | Download hours, visible people |
| `POST /timesheets/submit` | Own | Own |
| `POST /timesheets/remind` | Lead and up, for people they approve | Anyone who approves someone |
| Approve or return a timesheet, decide leave | Asked approver, managers, backup, admins | Asked approver, line, the matching switch |
| `GET /leave` | Any member | Staff; guests only their own |
| `POST /leave`, `/leave/{id}/cancel` | Own | Own |
| Chats, messages, reactions, files | People in the chat | People in the chat who still see its project |
| Edit or delete a message | Author | Author, while they can see the chat |
| `POST /conversations/direct` | Any member | Any member; guests only with people they work with |
| `POST /conversations/{id}/call` | People in the chat | The same, with Start calls |
| `/conversations/{id}/receipts`, `/read`, `/unread` | new | People in the chat who still see its project |
| `GET /messages/{id}/receipts` | new | Its author |
| `GET /presence`, watch someone | Any member | Staff; guests only for people they work with |
| `/presence/*`, `/alerts`, `/push`, `/me/emails`, `/me/receipts` | Own | Own |
| `PUT /work-hours` | Admins | Workspace settings |
| `/meet`, `/me`, `/me/profile`, `/me/export`, `/me/delete-request`, `/notifications` | Own | Own |
| `GET /reports/weekly` | Any member | Open the weekly report |
| `POST /reports/weekly/test` | Admins | Workspace settings |
| `/ai/*` suggestions | Any member (week: Lead and up; on a task: task people) | The same, with Use the assistant |
| `PUT /ai/enabled`, `PUT /workspace` | Admins | Workspace settings; who sees hours: owners and admins only |
| `GET /workspace`, `/holidays`, `/festivals`, `/theme`, `/ai/status` | Any member | The same |
| `GET /members`, `/teams`, `/offices` | Any member | Staff; guests get names of people they work with, and no teams or offices |
| `POST /members/invite` | Admins | Invite people, up to their own role. The answer has the address and role only. Until someone joins, others see "Invited" and the address (guests: "Invited person"), never the name on their account |
| `PUT /members/{id}` | Admins | Manage people, not above themselves; the line for title and hours when allowed. Only owners and admins may change who they themselves or people above them report to, or make themselves or their own team someone's manager or stand-in |
| `DELETE /members/{id}` | Admins, owners only by owners | Manage people, not above themselves. They leave every project and chat; coming back, they start with what they are given then |
| `GET /leave/rules` | new | Staff |
| `GET /files/space` | new | Everyone; how much is used only for staff |
| Teams, offices, holidays: add, change, remove | Admins | Manage teams, offices and holidays |
| `GET /audit` | Admins | Owners and admins |
| `/roles`, `/roles/projects` | new | Owners and admins |
| `/roles/transfer-ownership` | new | Owners |
| `GET /members/{id}/access` | new | Own, line, Manage people |
| `/billing/*` | Admins | Owners and admins (fixed) |
| `/platform/*` | The product's own admins | The same |

## Holes found and fixed

1. **Hours privacy**: opening a task listed who logged which hours on it, to anyone, even with "Only admins". Now only the total is shown to people who may not see those hours.
2. **An admin could change an owner's** manager, backup, title and hours. Now refused.
3. **Someone taken off a project stayed in its chat** and kept reading it. Now they leave the chat too.
4. **Open connections outlived access**: a removed person with the page open still received new messages of the open chat. Now they are dropped at once (per server).
5. **Sick leave was visible to everyone.** To others it now reads "Leave"; the person and whoever decides see the kind.
6. **The backup approver could approve at any time**, not only while the manager is away, and could not see the hours they were approving.
7. **Members who manage people** could approve through a link, but had no Team or To approve tab and could not send reminders.
8. **Project leads with the Member role** could not delete tasks or import into their own project.

## Known limits

- Hours on a task or project are left out when someone worked on it whose hours the reader may not see. So a lead without "See everyone's hours" gets
  no hours total and no budget warning for a project with people outside their line. That hours are left out also says that there are some.
- Whoever was asked to approve a timesheet or time off keeps that request until it is decided, also when the person gets another manager meanwhile.
- With several API servers, an open chat connection on another server is dropped when it next reconnects, not at once.
- Emails already sent before a project was made team-only can't be taken back.
