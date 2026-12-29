# Privacy and India's DPDP Act, 2023

How the Digital Personal Data Protection Act maps to the product. Under the Act, the **customer company is the Data Fiduciary** (it decides why staff data is processed) and **we are its Data Processor**. This page isn't legal advice; have the Privacy policy (`/legal/privacy`, with `[bracketed]` placeholders) reviewed by a lawyer before launch.

| Requirement | Where it lives |
|---|---|
| **Notice** in clear language | Sign-up screen; `/legal/privacy`; Settings → Privacy & your data |
| **Consent**, recorded and versioned | Sign-up needs an explicit checkbox. A `ConsentRecord` stores the person, document, version and time. Invited employees are processed on the company's legitimate-use basis (employment, Section 7), which the company's own HR notice should cover. |
| **Purpose limitation** | Data is used only to run the service: no ads, no selling, no AI training on customer content. |
| **Data minimisation** | Name, work email, optional mobile number (WhatsApp only, opt-in). **No screen, keystroke, app or location tracking.** Hours come only from the timer or typed entries. |
| **Right to access** | *Download my data* (`GET /api/me/export`): profile and role, tasks assigned, comments, messages, hours, timesheets, leave, notifications, consent records, own activity log and changes to tasks, decrypted, as JSON. Audited. |
| **Right to correction** | Your profile (name, phone) and Sign-in & devices (email address, with a code to the old and the new one). Admins can correct titles, teams and managers. |
| **Right to erasure** | *Ask to delete my account* makes a request in every workspace the person is in (`ErasureRequest`). An owner sees what goes and what stays, and approves with an emailed code. Nothing is erased for 7 more days, and both sides can still stop it. Then a daily job (`Services/Erasure.cs`) removes the name, email, phone, leave reasons and kinds, allowance notes, sessions, push devices, notices and assistant counts; work, messages and files stay under "Former member". The account goes and the promised email is sent when the last workspace is done. If an owner doesn't answer by day 23, approve it in the owner panel under Privacy requests. |
| **Withdraw consent** | WhatsApp reminders turn off in one tap; festival themes too. Deleting the account withdraws all consent. |
| **Retention** | A daily job removes sign-in codes (1 day), expired sessions (7 days), delivered emails (30 days), deleted tasks (30 days), cleared notifications (1 day), read notifications and closed chat reports (90 days) and audit entries and assistant usage counts (1 year). A workspace its owner closes (Settings, Download & close) is locked for 30 days, can be opened again until then, and is then deleted with its files and its key. Payments keep only amounts and dates. Backups age out within 30 more days. **Ask the lawyer** what must be kept, and for how long. |
| **Security safeguards** (Section 8(5)) | See [SECURITY.md](SECURITY.md): India-only hosting, encryption, isolation, audit log, least privilege. |
| **Breach notification** | Alerts on downtime and server errors reach the on-call email. A daily check of the server emails the owner when something needs a look. Runbook: report to CERT-In within 6 hours, inform affected customers and the Data Protection Board without delay, as the DPDP Rules require. |
| **Grievance redressal** | Grievance Officer contact in the Privacy policy and the Help page. |
| **Data localisation** | Everything is in one Google Cloud region in India: database, files, backups, encryption keys and containers. Calls take place in Google Meet, outside our service. WhatsApp messages go through Meta, only for people who opt in. **The assistant sends data out of India** to Anthropic, only in workspaces where an owner or admin turned it on (see below). |
| **Children's data** | The product is for workplaces. The Terms require users to be 18 or older. |

## The assistant (Claude, by Anthropic)

- **Off by default, per workspace.** An owner or admin turns it on in Settings after a notice that says what is sent, to whom, and that it leaves India. The choice is in the audit log. Members see a short note wherever they use it.
- **Sent:** what the person types, and the projects, tasks, checklists, comments, names, job titles and dates away needed for the answer. The person's own time notes for *Start my day*. Hours only where the hours-visibility setting lets that person see them.
- **Never sent:** chat messages, files, the type of leave or its reason, and the email addresses and phone numbers in profiles. People can still type such things into a task, a comment or a question.
- **Where and how long:** the Claude API offers no processing in India (only "global" or "us"). By Anthropic's published terms, inputs and outputs are normally deleted within 30 days, kept longer for suspected misuse or legal reasons, and not used for training without permission. Anthropic is a sub-processor: name it in customer agreements, and have a lawyer confirm the cross-border transfer.
- **Kept by us:** requests, tokens and estimated cost per person and day, for one year. Never questions or answers, not in the database and not in the logs.
- **No judging people.** It is told never to rate, rank or compare people and to offer workload or blocked work instead. Done and late counts per person are not sent for the weekly summary.

## Hours visibility

Admins choose who can see whose hours: *only admins*, *managers see their own team* (the default), or *everyone*. Each person always sees their own hours. These rules apply everywhere: dashboards, the weekly report, team hours and CSV exports.
