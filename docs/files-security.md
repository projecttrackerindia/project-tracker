# Files: what is checked, what is stopped, what is left

Any type of file up to 99 MB is accepted. What is refused is dangerous content, judged by looking inside, not by a list of endings.

| Layer | Where | What it does |
|---|---|---|
| Our own rules | API, `Services/Files/FileInspector.cs` | Real type against the name, tricks in names, what is inside archives, Office files, PDFs, drawings and web pages. Reads pieces, stops after 20 seconds, never writes to disk. |
| The same, lighter | Browser, `app/src/files/inspect.ts` | Instant answer while picking a file, and the only check for files locked with a password in the browser. |
| ClamAV | Own Cloud Run service, `deploy/scanner` | Known viruses, by signatures. Sleeps when unused. |

Answers: **Clean**, **Careful** (allowed, with one sentence of warning), **Blocked** (erased, the sender is told why), **Unknown** (couldn't be checked; it is said, and asked again). Whatever could not be read completely is Careful, never Clean.

## What an attacker tries

| Attempt | What stops it | What remains |
|---|---|---|
| Send a program, installer, script, shortcut or disk image | Endings and first bytes; Blocked unless the workspace chose otherwise | An unknown type of program with an unknown ending |
| Name a program "invoice.pdf" | First bytes against the name; always Blocked, whatever the workspace chose | |
| "invoice.pdf.exe", long gaps, turned-around text, look-alike letters | Name rules on the name exactly as sent | Names that mislead in ordinary words |
| Hide it in a zip, tar, tar.gz or RAR | The list is read without unpacking; in zips and tars also each file's first bytes; zips in zips up to 3 deep | In RAR only names are judged by us; ClamAV unpacks it |
| 7z, xz, bz2, zst | Careful by our rules; ClamAV unpacks most of them | Without ClamAV nobody looks inside |
| Zip locked with a password | Names inside are still visible and judged; otherwise Careful | The content can't be checked by anyone. The usual way around every scanner |
| Zip bomb, overlapping entries, endless nesting | Judged from the numbers; our own unpacking stops at 256 MB in total | |
| One name in the zip's list, another in front of the data | Both are read; Blocked | |
| Office macros | Careful in .docm/.xlsm and old files; Blocked if the name says .docx/.xlsx | A person who presses "Enable content" |
| Office file that fetches a template or object, DDE fields, a program inside | Blocked | A new weakness in Office itself |
| Old Excel 4 macros in .xls | ClamAV only | Our rules don't read that format's cells |
| PDF that starts a program, or has one inside | Blocked, also when packed or written with escapes | PDFs with scripts are only Careful: many forms have them |
| Drawing (SVG) with script | Blocked | |
| Web page that builds a program or asks for a password | Blocked, or Careful | A convincing fake sign-in page without scripts |
| Two files in one (picture + zip, picture + PDF) | Blocked | Hidden data inside a picture that nothing runs |
| Known virus | ClamAV; Blocked | A new virus not yet in the signatures |
| A damaged file meant to crash the check | Every loop has an end; tested with thousands of damaged files | |
| Run something from our own address | Every file is a plain download with no-sniff and a sandbox rule | |

## Honest limits

- No check finds everything. New, targeted malware can pass both layers. "Checked" means "nothing known or suspicious found", so the app should not say "safe".
- **Files locked in the browser** can't be checked by the server at all. The browser's check runs on the sender's computer, so a determined sender can skip it. That is why it runs again when the receiver unlocks, and why the label says it can't be checked.
- Signatures are as old as the last weekly build (`EVERY=day` makes it nightly). The date is in every answer, so files checked with older ones can be checked again.
- Source code that runs on a double-click (.js, .py, .sh…) is allowed, with a warning, and saved with .txt added. A zip with a single .js file is refused, because that is how it is sent to victims. In a zip that looks like a project, build scripts such as gradlew.bat are Careful; someone could dress up a harmful zip that way.
- If the scanner is asleep, waking it takes about 20 to 30 seconds. If it is down, files are judged by our rules, are labelled so, and are asked about again.

## Privacy

The scanner is in the same region as the app. It is told no file name, person or workspace, keeps a file only in memory while checking it, and logs neither content nor findings. Only the app server's own Google identity may call it; no key is stored. Its account has no permissions.

## Why HTTP/2

Cloud Run refuses requests over 32 MiB when the container speaks HTTP/1, and has [no such limit with HTTP/2](https://docs.cloud.google.com/run/quotas). So the service runs with `--use-http2` and the app's client insists on HTTP/2. The self-test sends 40 MB to prove it. Nothing has to be put in a bucket for the scanner.

## Cost, for 50 people and 300 files a day

Measured in the container on a 2-core test machine: 14 to 17 s to start, 0.95 GB of memory at rest, 1.2 GB with a 99 MB file, 7 s for a 99 MB file, well under a second for small ones.

| | A month | [Price](https://cloud.google.com/run/pricing) without the free amount |
|---|---|---|
| Usual day: 300 files at 5 s, 20 wake-ups at 25 s | 60,000 s: 1 CPU, 2 GiB | about $1.75, inside the free amount |
| Worst case: every file wakes it (30 s each) | 270,000 s | about $7.85; about $2.60 after the free amount |
| Weekly build (about 6 minutes) | 25 to 30 minutes | [free up to 2,500 minutes](https://cloud.google.com/build/pricing) |
| Three stored images | under 1 GB | a few cents |

Prices are from October 2026 and change; the free amounts are shared with everything else on the same billing account.
