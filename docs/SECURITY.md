# Security

This page explains how Project Tracker protects data, in plain words first and then in detail. Report a vulnerability to **support@projecttracker.in** with the subject "Security"; please don't open a public issue.

> We say "in India" publicly and don't name the exact cloud region, to give attackers less to aim at. The region is set in `infra/terraform` only; the scripts in `deploy/side-by-side` look it up.

> **Two setups.** Below, "load balancer", "Cloud Armor", "Cloud Run", "Cloud SQL" and "HSM" describe the bigger setup in `infra/terraform`,
> which is **not** what runs today. Today everything runs on one server (`deploy/side-by-side`); see "What runs today".

## What runs today

| Point | On the one server |
|---|---|
| HTTPS | Caddy, TLS 1.2 and 1.3. Post-quantum key exchange **only after** `go-live.sh edge` has replaced the earlier site's Caddy 2.8, which doesn't have it. |
| Limits | The API's own (below). Caddy sets `X-Forwarded-For` itself and ignores what a visitor sends, so `Network__ForwardLimit=1` is right. In front of it the server's firewall (`firewall.sh`) limits connections from one address: 1,500 open, and 60 new ones a second after the first 1,200. A whole office shares an address, so these are far above normal use, and nobody is banned. Caddy can't limit requests without an add-on. |
| Networks | Caddy, the app and the website share a network with no way out. The database is alone with the API on another. Only the API reaches the internet from its own network, and only it can ask Google's metadata server for the server's identity. |
| Master key | Cloud KMS, software-protected (not HSM), a new version every 90 days. |
| Database | PostgreSQL in a container, no published port. The hop from the API to it stays inside the server and has no TLS. The API's login (`pt2_app`) reads and writes rows and nothing else: it can't change tables, make logins, run programs or open another database. Changes to tables run before a release with the owner's login. |
| Releases | Every image is checked for critical security holes that have a fix; one stops the release. If a release doesn't start, the previous one comes back by itself. |
| Backups | Every 6 hours to a private bucket, kept 30 days, encrypted by Google. The server can add and read backups, not delete them (after the step in RUNBOOK.md). A restore test runs every week, and a check of the server every morning. |
| Virus check | ClamAV in a private Cloud Run service. |
| Logs | Cloud Logging: the API, and every web request (time, address asked for without the part after "?", IP address, browser). |

## In plain words

- Your company's data is walled off from every other company's in every query our server makes, not just in the screens.
- Messages, files, comments and leave reasons are encrypted with a key that belongs to your workspace only. That key is itself locked by a master key in Google Cloud KMS, which never leaves Google's key service.
- Connections between browsers and our servers use **post-quantum** encryption where the browser supports it, so recorded traffic can't be decrypted later by a future quantum computer.
- There are no passwords to steal. You sign in with a one-time code sent to your email.
- We never record screens, keystrokes, apps or location.

## What "quantum encryption everywhere" means here

"Quantum encryption" can mean two different things:

1. **Quantum key distribution (QKD)** sends keys over special fibre or satellite links using quantum physics. It needs dedicated hardware at both ends and isn't something a web app can use. **We don't use it, and no web product can.**
2. **Post-quantum cryptography (PQC)** uses new algorithms that stay secure even against large quantum computers, running on normal computers and networks. NIST standardised them in 2024 (ML-KEM, ML-DSA, SLH-DSA). **This is what we use.**

Where each layer stands:

| Layer | Protection | Quantum-safe? |
|---|---|---|
| Browser ↔ load balancer | TLS 1.3 with hybrid **X25519MLKEM768** key exchange (classical X25519 plus ML-KEM-768), enabled on the Google Cloud SSL policy (`post_quantum_key_exchange = "ENABLED"`) | **Yes**, for browsers that support it (current Chrome, Edge, Firefox and Safari). Older browsers fall back to classical TLS 1.2/1.3. |
| Stored sensitive fields | AES-256-GCM with a per-workspace data key | **Yes.** Quantum computers weaken symmetric ciphers far less than public-key ones (Grover's algorithm halves the effective key size), so AES-256 keeps a large safety margin. |
| Data keys at rest | Wrapped by a Cloud KMS key (AES-256, HSM-backed by default, rotated every 90 days) | **Yes**, symmetric. |
| Database disks and backups | Google Cloud default encryption (AES-256) | **Yes**, symmetric. |
| Load balancer ↔ Cloud Run, Cloud Run ↔ Cloud SQL | Inside Google's network; Google encrypts this traffic and is moving its internal links to post-quantum key exchange. Not configurable by us. | Depends on Google's rollout. |
| Sign-in tokens | HMAC-SHA-512 (symmetric) | **Yes.** |
| HTTPS certificate signature | Classical (ECDSA or RSA); browsers accept nothing else today | No, but signatures only matter while a connection is live. They can't be broken later from recorded traffic, so this doesn't create a "harvest now, decrypt later" risk. We'll switch to ML-DSA certificates when browsers support them. |

## Details

**Tenant isolation.** Every table that holds company data has a `WorkspaceId`. EF Core global query filters add `WHERE WorkspaceId = <current workspace>` to every query, and default to *no rows* when no workspace is set. A save-time guard refuses to write a row belonging to another workspace (`Cross-workspace write blocked`). A test calls every route as every role and as another company, and fails if marked data shows up; it takes the routes from the app itself, so new ones are covered.

**Links between tables.** The database itself refuses a row that points at a person, project, task or chat of another workspace: foreign keys on `(WorkspaceId, ...)`, checked when a transaction ends. The list is in the migration `SecAccess`; a new column of that kind needs one too, and a test says so. If that migration stops with "These rows point at something that is missing or in another workspace", nothing was changed. `tools/check-links.sql` lists the same rows and only reads: look at each one and correct it by hand. Without a key, because old rows may point at something deleted since: tasks shown under a message, what a notice is about, and who asked to be erased.

**Field encryption.** `Security/Encryption.cs`. Each workspace gets a random 256-bit data key, stored only in wrapped form (wrapped by Cloud KMS in production, or by a local master key in development). Ciphertext format: `version (1) | keyId (16) | nonce (12) | tag (16) | ciphertext`. The workspace ID and key ID are bound in as additional authenticated data, so ciphertext copied into another workspace fails to decrypt. Encrypted fields: comment bodies, message bodies and leave reasons.

**Sign-in.** Six-digit codes, stored as HMAC-SHA-256 with a server-side pepper and a per-code salt, compared in constant time. A code expires after 10 minutes, works once, locks after 5 wrong tries, and works only in the browser that asked for it (a random `pt_browser` cookie, kept as a hash). Reading the email on a phone and typing the code on a computer is fine. Tries are counted under a lock for each address, so many at once can't share one count. Wrong guesses never lock anyone out: after 10 in an hour or 20 in a day for an address, its codes become 10 characters long, with letters. Browsers a person has used before are counted apart from everyone else's. An email tells people about a sign-in from a browser they haven't used. The code is only in the email body, which is erased once sent, never in the subject.

**Sessions.** Each sign-in is a row in `Sessions`, checked on every request in the same query as the membership, so signing out, ending a device or removing someone works at once; live connections are closed too (on other API instances within 30 seconds). Members: 14 days unused, 60 days in all. Owners and admins: 7 and 30. An owner can choose shorter for the company. This is longer than NIST SP 800-63B-4 suggests for AAL2, on purpose: small teams use this all day on their own devices. Access tokens last 15 minutes and live only in memory. The refresh token is in an `HttpOnly`, `Secure`, `SameSite=Strict` cookie scoped to `/api/auth` and changes each time; reusing an old one ends all of that person's sessions, except within 30 seconds (two tabs renewing at once). A tab that shows another workspace than the cookie gets 409 and starts again.

**Second step.** Optional for everyone: an authenticator app (RFC 6238) and ten recovery codes. The secret is encrypted with the key-encryption key, bound to the person; recovery codes are 80 random bits, kept as salted PBKDF2 hashes. No code works twice. Setting it up needs a code from the email; turning it off or making new recovery codes needs the app or a recovery code. Someone who lost both has to write to support: check who is asking before calling `SecondSteps.RemoveAsync`.

**Company rules** (Settings, Security, owners only, in the activity log): domains that can be invited, who needs a second step (7 days to set it up, then nothing opens without it, also after switching workspace), how long people stay signed in, and signing everyone out.

**Signing up and invitations.** Temporary mailboxes and unreachable domains are turned down; gmail.com is fine. At most 3 workspaces for one mailbox (`+tag` and Gmail's dots don't make another), and 10 a day from one network. Nobody is put into a workspace: an invitation has to be accepted, and signing up always makes a workspace of one's own.

**Files.** Up to 99 MB each, any kind, in chats and on tasks. A file comes in parts of 5 MB, each with its SHA-256, so an upload can stop and go on. The API never holds a whole file: it encrypts 64 KB at a time with AES-256-GCM on the way to a private bucket (no public access, no signed links). Every file has its own key, made from the workspace key (HKDF-SHA-256); the file's id, the piece's number and the file's size are bound in, so pieces can't be swapped, repeated, cut off or moved. Files stored before this are one sealed blob and still open.

**Checking files.** Until a file has been checked, only its sender can open it. Our own rules look inside (`IFileInspector`), then an antivirus engine if one is set up (`IVirusScanner`). Dangerous files are erased; the sender is told why, and the activity log gets the reason, never the name or the content. "Be careful" files are allowed with a warning. If the engine doesn't answer, our rules decide, the file is marked "checked by our own rules only", and the engine is asked again every minute, for 30 days. A part that arrives after the file was finished is thrown away, so nothing can be swapped after the check. Programs are refused unless an admin changes that (Settings, General, Files).

**Showing files.** Every download goes through the API, which checks that the caller is in the conversation or can see the task, and is always sent as a plain download with a sandboxing policy, never as a page. Previews are drawn in the browser from bytes in memory, with a type chosen from the first bytes, not from the name; HTML and SVG are only ever shown as text. The small picture in a chat is a new JPEG drawn by the sender's browser and checked by the API. Scripts that Windows would run on a double-click are saved with `.txt` added. Deleting a message, a task or a file erases the bytes; expired and never-sent files are erased daily, unfinished uploads after 24 hours.

**Unfinished uploads on a person's device** are kept in the browser's own storage (IndexedDB) so they can go on after a reload, and are erased when done, cancelled, on signing out, or at the next visit after 7 days. A file being locked with a password is stored only after it is locked.

**Password-locked files.** The sender's browser encrypts the file (AES-256-GCM, key from PBKDF2-SHA-256 with 600,000 rounds and a random salt). Big files are locked 4 MB at a time, with each piece's number and the file's size bound in. The password is never sent to us, so we cannot open or recover the file. The file's name, size and type are not hidden from us. The API believes "locked" only of files our own lock made, and shows them as "Not checked"; the browser looks inside before locking and after opening. The chat box also warns before a message that seems to contain a password, key or token is sent.

**Google Meet.** The only scope is `meetings.space.created`. The refresh token is encrypted with the workspace key, the sign-in state is signed and tied to the person who started it, and only `https://meet.google.com/xxx-xxxx-xxx` links are ever shown behind a Join button.

**Rate limits.** Code sending and checking are limited to 10 per minute per IP in the API, plus 20 per minute at the edge in the bigger setup (Cloud Armor). Session renewal: 120 per minute. Exports, imports, invitations, data exports and test emails: 10 per minute per user. Chat messages and comments: 60 per minute per user. Searching inside messages: 20 per minute per user; there is no index of words, so each search opens at most 20,000 of the person's own messages in memory for at most 2 seconds, two searches at a time, and the words are never in an address or a log. Everything else: 600 per minute per user. Files: 60 new uploads, 240 parts and 120 downloads per minute per user, and at most 20 unfinished ones. Request bodies are capped at 2 MB (8 MB for CSV import, 5 MB for a part of a file). IPv6 visitors count by /64 network. Limits key on the client address from `X-Forwarded-For`; set `Network:ForwardLimit` to the number of proxies in front of the API (2 behind the external load balancer) so one client can't pose as many, and all clients don't share the load balancer's address.

**Assistant.** The Claude key is server-side configuration and is never sent to a browser or logged. All data for the model is read in one place (`Services/AiFacts.cs`), through the workspace filter and the hours-privacy rule. The model has five read-only tools and no way to write: people confirm a preview, and the normal endpoints then create it with their normal checks. Text typed by people is escaped and labelled as data, so it can't pass as instructions by closing its wrapper. That lowers the risk of prompt injection but can't remove it: a planted comment could still skew an answer, which is why nothing is saved without a person. Answers are checked on the server (lengths, dates, people, links between tasks), shown as plain text, and link only to tasks found in the same workspace. Limits: 8 requests per minute and 40 a day per person, a monthly allowance per workspace, and a monthly budget for the whole product, checked under one lock so parallel requests can't pass them. Errors are logged by type and request ID only.

**Workspace boundaries.** Every query is filtered to the caller's workspace, and every person, team or office ID that arrives in a request body is checked against that workspace before it is stored. Colours are stored only as `#RRGGBB`. Names, titles and other short fields are stored on one line with control characters removed, so they can't break email headers.

**Hours privacy everywhere.** The hours-visibility setting applies to the Home summary, the weekly report preview, the weekly report email (each recipient gets only the people they may see) and timesheet lookups, not just the Time screen.

**Production checks.** The API refuses to start in production with a JWT key under 64 bytes, a code pepper under 32 bytes, development keys, a non-HTTPS public URL, or allowed origins that aren't HTTPS.

**Web hardening.** Strict Content-Security-Policy (only our own origin: no third-party scripts, fonts or analytics), HSTS with preload, `X-Frame-Options: DENY` / `frame-ancestors 'none'`, `nosniff`, `Referrer-Policy: no-referrer`, a locked-down Permissions-Policy. Fonts are self-hosted, so no visitor IPs go to Google Fonts. Sign-in redirects accept only same-site paths. CSV exports defuse spreadsheet formulas (`=`, `+`, `-`, `@`).

**Least privilege.** The API runs as a dedicated service account with only these roles: KMS encrypt/decrypt on one key, Cloud SQL client, and read access to its own secrets. Cloud Run services accept traffic only from the load balancer. Containers run as non-root, and the API image is distroless (no shell). Secrets live in Secret Manager, replicated only within India. In production the API refuses to start with development keys (`ProductionGuard`).

**Audit and retention.** Admin actions (invites, removals, role changes, exports, settings) are written to an audit log that admins can read. A daily job deletes old sign-in codes (after 1 day), expired sessions (7 days), delivered email copies (30 days), read notifications (90 days) and audit entries (1 year). Email bodies are erased from the outbox as soon as they are delivered.

**Supply chain.** CI fails on known-vulnerable NuGet or npm packages, and restores exactly the versions in the lock files. Dependabot proposes weekly updates. Deploys use keyless Workload Identity Federation, so no long-lived cloud keys are stored in GitHub.

### Buttons under notifications

A notification sent to a phone or a closed browser may carry one button: approve, reply, mark done, save today's hours. Its key (`Services/Presses.cs`)

- is signed (HMAC-SHA256), names one device, one act and one thing, and ends after 24 hours;
- travels only inside the encrypted notification;
- gives no rights. When pressed, the server looks up that device's sign-in, the person's status and role, the workspace and its second-step rule, and then runs the same checks as the app. Signing out, being removed or a paused workspace ends every key at once.

Pressing twice does it once. "Save today's hours" saves only if the day is still exactly what the notification said. On a locked Android phone the phone asks to be unlocked first; browsers decide this themselves. For a leave request the notification shows the days, never the kind of leave or the reason.

### Reporting and blocking

- A report keeps an encrypted copy of that one message, nothing else from the chat. Owners and admins see it, never the person it is about, also not when that is an owner. Closed reports are deleted after 90 days. The activity log says only that something was reported.
- Blocking ends private messages and calls both ways. Nobody is told. Tasks, approvals and project chats go on.
