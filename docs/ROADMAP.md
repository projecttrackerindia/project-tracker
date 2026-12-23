# Roadmap

## Done in this version

Everything in the approved mockups: sign up and sign in, invites, home dashboard, My work, tasks (list and board), task detail, new task and new project, time and timer, timesheets and approvals, messages with threads, weekly report (screen and email), notifications, leave, org chart, holidays and festival themes, settings, privacy and your data, help. Also: the public website and pricing page (`website/`), search on every screen, a sample project, CSV export of hours, CSV import of tasks, sub-tasks, repeating tasks, task history, 30 days to bring back a deleted task, labels, changing many tasks at once, tasks as Excel or CSV, the assistant (plan a project, notes to tasks, start my day, questions, weekly summary, task helpers), WhatsApp reminders (opt-in), phone-browser layout, India hosting, encryption, post-quantum TLS, DPDP features, uptime and error alerts, CI.

## Next

1. **GST invoices made by the app** and plan-only features. Payment by Razorpay, seats and plan limits on people are built; for now every plan includes every feature.
2. **Before launch:** legal review of `/legal/privacy` and `/legal/terms` (fill the `[brackets]`), confirm support@projecttracker.in is set up to receive mail, set up SPF, DKIM and DMARC for the sending domain, and get the WhatsApp `timesheet_reminder` template approved by Meta.
3. **Google sign-in**, then company single sign-on (Google Workspace and Microsoft Entra ID, via OIDC/SAML).
4. **Excel files directly** (`.xlsx` import as well as CSV), with size and zip-bomb limits.

## Later

- **Scale beyond one API instance:** move the scheduler and retention jobs to Cloud Run Jobs triggered by Cloud Scheduler, turn on the Redis live-chat link (`Redis:ConnectionString` with Memorystore), then raise `max_instance_count`.
- Installable app (PWA) with push notifications, then native Android and iOS apps.
- Task templates, file attachments (Cloud Storage in India, virus-scanned).
- Hindi and other Indian languages.
- ML-DSA (post-quantum) HTTPS certificates when browsers and Google Cloud support them.
- SOC 2 / ISO 27001 readiness.
