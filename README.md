# Project Tracker

Plan projects, see who is doing what, track hours fairly and send a weekly report, built for Indian teams.

- **Projects and tasks** with owners, start and due dates, estimates, checklists, dependencies, a list view (with *Only my tasks*) and a drag-and-drop board.
- **Time** from a one-tap timer or typed hours. Weekly timesheets go to each person's manager for approval.
- **Fair hours.** Holidays (per office and state) and approved leave lower the weekly target automatically. Part-timers get their own target.
- **Messages.** Every project has a chat, plus direct messages and reply threads, with live updates.
- **Weekly report by email** every Friday: hours, tasks done, what's late, who is overloaded. Each person also gets their own summary.
- **Org chart** with managers, backup approvers and loop protection. **Leave calendar**, **holidays** and **festival themes** (Diwali, Onam, Pongal, Durga Puja and more, by office state).
- **Privacy built in.** Data stays in India, sensitive text is encrypted with a per-workspace key, connections use post-quantum TLS where the browser supports it, and DPDP Act rights (export, correction, erasure) are in the product. There is **no screen, keystroke or app tracking**.

## Repository layout

| Folder | What it is |
|---|---|
| `backend/` | .NET 10 API (ASP.NET Core minimal APIs, EF Core, PostgreSQL, SignalR) and its tests |
| `app/` | The signed-in web app: React 19 + Vite + TypeScript, works on phone browsers |
| `website/` | Public website and pricing: Next.js static site with real product screenshots. Prices and contact emails live in `website/lib/site.ts` |
| `infra/terraform/` | Google Cloud setup in an India region (see infra/README.md): Cloud Run, Cloud SQL, Cloud KMS, load balancer with post-quantum TLS, Cloud Armor, uptime alerts |
| `.github/workflows/` | CI (build, tests against PostgreSQL, type-check, dependency audit) and a manual deploy |
| `docs/` | Architecture, security, privacy and roadmap |

## Run it locally

**With Docker** (everything in one command):

```bash
docker compose up --build
# open http://localhost:8080 — sign-in codes are printed in: docker compose logs -f api
```

**Without Docker** (for development):

```bash
# 1. PostgreSQL 16 running on localhost:5432 with user/password postgres/postgres
# 2. API (creates the database and tables on first start)
cd backend/src/ProjectTracker.Api && dotnet run          # http://localhost:5080
# 3. Web app
cd app && npm install && npm run dev                     # http://localhost:5173
# 4. Website (optional)
cd website && npm install && npm run dev                 # http://localhost:3000
```

In development, emails aren't sent; the sign-in code appears in the API console (`DEV EMAIL to …`).

## Tests

```bash
cd backend && dotnet test          # unit + integration tests (needs local PostgreSQL)
cd app && npx tsc -p tsconfig.app.json --noEmit && npm run build
```

The integration tests run the real API against a throwaway database (`project_tracker_test`). They check, among other things, that one company can never read another company's data, that comments are stored encrypted, that sign-in codes lock after five wrong tries, and that a submitted timesheet is locked.

## Deploy

See [`infra/README.md`](infra/README.md). In short: `terraform apply` in `infra/terraform`, point your domain at the IP it prints, then run the **Deploy** workflow.

## More

- [Architecture](docs/ARCHITECTURE.md)
- [Security, including what "quantum-safe" means here](docs/SECURITY.md)
- [Privacy and the DPDP Act](docs/PRIVACY.md)
- [Roadmap](docs/ROADMAP.md)
