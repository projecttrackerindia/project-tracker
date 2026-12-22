# Roadmap

## Done in this version

Everything in the approved mockups: sign up and sign in, invites, home dashboard, My work, tasks (list and board), task detail, new task and new project, time and timer, timesheets and approvals, messages with threads, weekly report (screen and email), notifications, leave, org chart, holidays and festival themes, settings, privacy and your data, help. Also: search on every screen, a sample project, CSV export of hours, CSV import of tasks, WhatsApp reminders (opt-in), phone-browser layout, India hosting, encryption, post-quantum TLS, DPDP features, uptime and error alerts, CI.

## Next

1. **Public website and pricing** (Next.js, `website/`), from the website mockup. Replace the `[YOUR PRICE]` placeholders once pricing is decided.
2. **Before launch:** legal review of `/legal/privacy` and `/legal/terms` (fill the `[brackets]`), set the support and security emails, set up SPF, DKIM and DMARC for the sending domain, and get the WhatsApp `timesheet_reminder` template approved by Meta.
3. **Google sign-in**, then company single sign-on (Google Workspace and Microsoft Entra ID, via OIDC/SAML).
4. **Excel files directly** (`.xlsx` import as well as CSV), with size and zip-bomb limits.
5. **Billing** (Razorpay: UPI, cards, GST invoices) once pricing is set.

## Later

- **Scale beyond one API instance:** move the scheduler and retention jobs to Cloud Run Jobs triggered by Cloud Scheduler, turn on the Redis live-chat link (`Redis:ConnectionString` with Memorystore), then raise `max_instance_count`.
- Installable app (PWA) with push notifications, then native Android and iOS apps.
- Recurring tasks, task templates, file attachments (Cloud Storage in Mumbai, virus-scanned).
- Hindi and other Indian languages.
- ML-DSA (post-quantum) HTTPS certificates when browsers and Google Cloud support them.
- SOC 2 / ISO 27001 readiness.
