# Presence and notifications

## What others do, and what we take
From general knowledge of these products, not a fresh study of each.

| | Slack | Microsoft Teams | Google Chat | Here |
|---|---|---|---|---|
| States | Active, away, do not disturb | Available, busy, do not disturb, away, offline | Active, away, do not disturb | Available, away, focus, in a call, on leave, offline |
| Away | No activity for a while | Idle or locked computer | No activity | 10 minutes without using **this app** |
| Reason | You type a status | Calendar | Calendar | Approved leave, half day and home days: automatic, because we already hold them |
| Quiet | Notification schedule | Quiet hours | Do not disturb | 10 pm to 8 am by default, in focus, and on leave. After work hours if you choose it |
| Hide | Set yourself away | Appear offline | Set as away | Appear offline, or switch sharing off |

We take a small set of states, a status that clears itself, and quiet hours as the default. We leave out calendar-busy (we have no
meeting calendar) and anything that reads the computer rather than the app.

## Rules
Order, first match wins: hidden, on leave, in a call, focus, available or away, offline. "Working from home" and "half day" are
notes beside the state. "Outside work hours" and "last seen" appear only when someone is offline.

- **Activity** is a click, key press or scroll in this app, reported as "used since the last beat: yes or no". Nothing else is sent.
- **Several tabs and phones:** the most recent one counts. Losing the last connection has a 45 second grace, so a reload or a
  network blip never flickers.
- **A call** starts when someone starts or opens a call from a chat. It ends with "I'm back", after 5 minutes of steady use here
  once they have left and returned, or after an hour.
- **Leave** shows as "On leave", never which kind.

## Privacy
Presence helps you choose a good moment to write. It is not a measure of work.

- No history is stored or shown. The database holds each person's current choice and one date (not time) they were last here.
- No report uses it. Managers, admins and owners see exactly what everybody else sees.
- Anyone can appear offline for a while, or stop sharing altogether. While hidden, no last-seen date is written.
- Alerts outside the app never carry message text, leave type or leave reasons.

## How it runs
`IPresence` keeps connections in memory. A client calls `Here(device, active)` on the chat hub when it connects, once a minute,
and on the first use after a quiet minute. Every 2 seconds the server compares each workspace with what it last sent and sends only
the differences, in one message. With more than one API server, `IPresence` needs a shared store (Redis); the chat backplane already
carries the events.

`LiveChanges` watches saved rows. A new `Notification` becomes an alert after it is saved, so every kind, now and later, gets live
updates, sound and desktop alerts without extra code.

- **App open:** the server sends `alert` to all of that person's tabs. The tabs agree through a browser lock on the one that
  handles it: a tab showing that chat first (silent, marks it read), then a visible tab, then a hidden one.
- **App closed:** Web Push (RFC 8291 and 8292), only to devices without a live connection. Keys are made once and kept in the
  platform settings with the private half wrapped by the key service. Addresses are accepted only for the browser makers' own push
  services. Dead ones are removed; unused ones stop after 30 days, like a sign-in.
- **Quiet** alerts still count on the bell. Calls, and direct messages and mentions, can be let through.

## Sounds
`tools/sounds.py` makes them. One motif, a rising D5 to A5 (a perfect fifth), played on a soft wood-and-glass mallet:

| Sound | Shape |
|---|---|
| Message | the two notes |
| Mention | the two notes and a D6 on top |
| Task or approval | the two notes, lower and rounder |
| Good news | A, then a D major chord, quieter |
| Call | the motif, answered lower, then rest; a calm 3 second loop |

A sound plays once per burst (2.5 seconds) and in one tab. It never plays for your own actions or while you are in a call.

## Sent, delivered, seen
Each chat member has three marks, so one row says it for every message:

- `LastDeliveredAt`: the app was open on some device, or fetched the chat. Every open page answers the `inbox` event.
- `LastSeenAt`: it was on the screen of a window in use. Only moves forward; the time is when something new was first seen.
- `LastReadAt`: private, for the unread count. "Mark as unread" sets it back without taking back what others saw.

`Receipts` gathers marks for 300 ms, then saves and sends them together. In a group the tick changes once everyone has it, or has seen
it; "Message info" names people. When someone has been back since for newer messages, the time says "Before".

"Let others see when I've read messages" works both ways and is decided on the server: `LastSeenAt` doesn't move while it is off, and
that person's pages are not told about others. A message carries a `ClientId`, so trying again never doubles it.

## Extras
- **Tell me when they're back:** added. One row, used once, and only for what you could already see.
- **Scheduled send:** left out. Quiet hours already keep a late message from disturbing anyone, which is most of the reason for it,
  and doing it properly needs a list of waiting messages with edit, cancel and failure states.
