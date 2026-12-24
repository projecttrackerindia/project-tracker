# Architecture

> What runs today is smaller than the picture below, which is the setup in `infra/terraform`. Today one server runs Caddy (HTTPS), the app, the
> website, the API and PostgreSQL as containers (`deploy/side-by-side`). Only Caddy is open to the internet; only the API reaches the database
> and Google's services. See SECURITY.md, "What runs today".

```
Browser (phone or desktop)
  │  HTTPS, TLS 1.3 + X25519MLKEM768 where supported
  ▼
Google Cloud HTTPS load balancer ── Cloud Armor (edge rate limits)
  ├── /api/*, /hubs/*, /health ──▶ Cloud Run "pt-api"  (.NET 10)
  │                                   ├── Cloud SQL PostgreSQL 16 (India region, daily backups, point-in-time recovery)
  │                                   ├── Cloud KMS (wraps per-workspace data keys)
  │                                   ├── Secret Manager (DB password, token keys, SMTP, WhatsApp)
  │                                   ├── Anthropic Claude API (the assistant, outside India, off until a workspace turns it on)
  │                                   ├── SMTP provider (sign-in codes, reports)
  │                                   └── WhatsApp Business Cloud API (opt-in reminders)
  └── everything else ────────────▶ Cloud Run "pt-app"  (static React app on nginx)
```

## Backend (`backend/src/ProjectTracker.Api`)

| Folder | Contents |
|---|---|
| `Domain/Entities.cs` | All entities and enums. Every company-owned entity implements `ITenantOwned`. |
| `Data/AppDbContext.cs` | EF Core context: tenant query filters, cross-workspace write guard, indexes. `Data/Migrations` holds the schema. |
| `Security/` | `Auth.cs` (email codes, tokens, current member), `Encryption.cs` (envelope encryption, KMS) |
| `Services/Rules.cs` | Business rules: work calendar, fair-hours calculator, approval routing, org chart, hours privacy, festival catalogue |
| `Services/Messaging.cs` | Email outbox and senders, WhatsApp, notifications, audit log, email templates |
| `Services/Reports.cs` | Weekly report builder and email, the scheduler (weekly report, timesheet reminders), data retention |
| `Services/Ai.cs`, `AiFacts.cs`, `AiAssistant.cs` | The assistant: Claude client, prices, limits and usage; the facts and read-only tools it may use; its jobs, instructions and checks on answers. Tests use a fake `IAiClient` |
| `Features/*Endpoints.cs` | HTTP endpoints grouped by area: auth, workspace and people, work (projects, tasks), time, people (leave, messages, notifications), insights (dashboard, reports, privacy), extras (search, sample project, CSV) |
| `Program.cs` | Wiring: services, authentication, rate limits, security headers, SignalR, health check, production guard |

**Key rules**

- *Fair hours:* expected hours = person's weekly hours, minus office holidays and approved leave on work days (leave and sick = 1 day, half day = 0.5, work from home = 0). Overtime = above the workspace limit (45h by default), scaled for part-timers.
- *Approval routing:* the person's manager → that manager's backup if the manager is on leave → the next manager up → owner or admin. An owner with no one above approves their own timesheet.
- *Festival themes:* a holiday can carry a festival key. On the day and the day before, the header uses that festival's colours for people in offices whose state celebrates it. Status colours (coral = late, yellow = due, lavender = hours, mint = done, pink = away) never change.

**Background work** runs inside the API process: the email outbox (retries up to 8 times), the scheduler (checks every minute, in each workspace's time zone) and the retention job (daily). Because of this, the API runs as a single Cloud Run instance for now; see the roadmap for scaling out.

## Web app (`app/`)

React 19 + TypeScript + Vite, no UI framework. The design system is in `src/styles.css`, taken from the approved mockups. `src/api.ts` is the API client (access token kept in memory, silent renewal through the cookie). `src/lib.tsx` holds session, toasts, data loading, the team directory, festival theme and Indian date formatting. `src/Shell.tsx` is the header, navigation, search and phone tab bar. Pages live in `src/pages/` and are loaded on demand.

## Data model (main tables)

`Users` (people, across companies) → `Members` (a person in a workspace: role, manager, backup, team, office, weekly hours) → `Workspaces`.
Work: `Projects`, `ProjectMembers`, `Tasks`, `ChecklistItems`, `TaskDependencies`, `Comments`* .
Time: `TimeEntries`, `RunningTimers`, `Timesheets`. People: `LeaveRequests`*, `Holidays`, `Offices`, `Teams`.
Chat: `Conversations`, `ConversationMembers`, `Messages`*. System: `Notifications`, `AuditLogs`, `LoginCodes`, `RefreshTokens`, `DataKeys`, `OutboxEmails`, `ConsentRecords`, `DataRequests`, `AiUsage` (counts and cost only).
\* has encrypted fields.
