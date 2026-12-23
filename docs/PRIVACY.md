# Privacy and India's DPDP Act, 2023

How the Digital Personal Data Protection Act maps to the product. Under the Act, the **customer company is the Data Fiduciary** (it decides why staff data is processed) and **we are its Data Processor**. This page isn't legal advice; have the Privacy policy (`/legal/privacy`, with `[bracketed]` placeholders) reviewed by a lawyer before launch.

| Requirement | Where it lives |
|---|---|
| **Notice** in clear language | Sign-up screen; `/legal/privacy`; Settings → Privacy & your data |
| **Consent**, recorded and versioned | Sign-up needs an explicit checkbox. A `ConsentRecord` stores the person, document, version and time. Invited employees are processed on the company's legitimate-use basis (employment, Section 7), which the company's own HR notice should cover. |
| **Purpose limitation** | Data is used only to run the service: no ads, no selling, no AI training on customer content. |
| **Data minimisation** | Name, work email, optional mobile number (WhatsApp only, opt-in). **No screen, keystroke, app or location tracking.** Hours come only from the timer or typed entries. |
| **Right to access** | *Download my data* (`GET /api/me/export`): profile and role, tasks assigned, comments, messages, hours, timesheets, leave, notifications, consent records and own activity log, decrypted, as JSON. Audited. |
| **Right to correction** | Your profile (name, phone). Admins can correct titles, teams and managers. |
| **Right to erasure** | *Ask to delete my account* (`POST /api/me/delete-request`) records the request and notifies the workspace owners. Fulfil within 30 days; work records needed by law can be kept without the name. |
| **Withdraw consent** | WhatsApp reminders turn off in one tap; festival themes too. Deleting the account withdraws all consent. |
| **Retention** | A daily job removes sign-in codes (1 day), expired sessions (7 days), delivered emails (30 days), read notifications (90 days) and audit entries (1 year). Workspace data is deleted within 30 days of the company closing its workspace. |
| **Security safeguards** (Section 8(5)) | See [SECURITY.md](SECURITY.md): India-only hosting, encryption, isolation, audit log, least privilege. |
| **Breach notification** | Alerts on downtime and server errors reach the on-call email. Runbook: inform affected customers and the Data Protection Board without delay, as the DPDP Rules require. |
| **Grievance redressal** | Grievance Officer contact in the Privacy policy and the Help page. |
| **Data localisation** | Everything is in one Google Cloud region in India: database, backups, secrets, encryption keys and containers. Calls take place in Google Meet, outside our service. The other exception is WhatsApp messages, which go through Meta, and only for people who opt in. |
| **Children's data** | The product is for workplaces. The Terms require users to be 18 or older. |

## Hours visibility

Admins choose who can see whose hours: *only admins*, *managers see their own team* (the default), or *everyone*. Each person always sees their own hours. These rules apply everywhere: dashboards, the weekly report, team hours and CSV exports.
