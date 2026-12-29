# One-press Google Meet calls

One Google account hosts every call. You connect it once; people using the app only press **Call** or **Join**.

## 1. Run the script

In Google Cloud Shell, after `go-live.sh` has put this version live:

    PROJECT_ID=your-project-id ./deploy/side-by-side/google-meet.sh

It gives the app the Google client the earlier site already uses, switches on the Google Meet API, and restarts only the
new app's API. It ends by printing the client's project number and the last 6 characters of its ID.

## 2. Add one address to that client

1. Open <https://console.cloud.google.com/auth/clients> and choose the project with the printed number.
2. Open the client whose ID matches what the script printed.
3. Under **Authorised redirect URIs**, press **Add URI**, enter `https://app.projecttracker.in/meet/connected` and save.
   Leave the addresses that are already there: the earlier site needs them. It can take a few minutes to work.

## 3. Check the consent screen (same project)

1. **Data access → Add or remove scopes**: add `https://www.googleapis.com/auth/meetings.space.created` and save.
   It lets the app make meetings and see only the ones it made.
2. **Audience**: the publishing status must be **In production**. If it says Testing, press **Publish app**. In Testing,
   Google ends the connection after 7 days and calls stop working.

Google calls this scope sensitive. Until the app is verified, connecting shows "Google hasn't verified this app": choose
**Advanced**, then **Go to …**. Only you see this, once. It doesn't affect people who press Call or Join.

## 4. Connect the account

1. Sign in to the app as an owner admin (an address in `ADMINS` of `go-live.sh`).
2. Open **Owner admin panel → Controls → Google Meet calls** and press **Connect Google**.
3. Choose the host account, allow it, then press **Test**.

**Which account?** One that belongs to the company, not to a person who may leave.

| Account | Calls with 3 or more people |
| --- | --- |
| Free Google account | End after 60 minutes. Press Call again to go on. Two people can talk for up to 24 hours. |
| Paid Google Workspace | Longer; the limit depends on the plan. The Workspace admin must allow Meet for this account and let anyone with the link join. |

Google allows one host account to start **10 calls a minute**, across all your customers. Above that, people are asked to
try again or paste a link.

## If calls stop

The panel says **Needs attention**. Press **Reconnect**, then **Test**. Usual causes: the app is still in Testing, someone
removed its access in the Google account, or no call was made for 6 months.

## No client on the earlier site?

In **Clients**, create a **Web application** client with the redirect address above. Save its ID and secret in Secret
Manager as `meet-client-id` and `meet-client-secret`, and run the script again.
