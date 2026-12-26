/* Shows notifications, opens the right page, and carries out the button someone pressed. It never touches pages, other requests or stored data. */
self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', e => e.waitUntil(self.clients.claim()))

/** Only addresses inside this app. */
const inside = link => (typeof link === 'string' && /^\/(?![/\\])/.test(link) ? link : '/')

function show(n, silent) {
  const acts = Array.isArray(n.acts) ? n.acts.slice(0, 2) : []
  return self.registration.showNotification(n.title || 'Something new in Project Tracker', {
    body: n.body || '', tag: n.tag || 'pt', renotify: true, silent: !!silent, requireInteraction: n.group === 'calls', icon: '/icon-192.png', data: { link: inside(n.link), acts, tag: n.tag || 'pt' },
    // Browsers without buttons leave them out; a press on the notification itself always opens the app.
    actions: acts.map(a => (a.a === 'reply' ? { action: a.a, type: 'text', title: a.t, placeholder: 'Write a reply' } : { action: a.a, title: a.t })),
  })
}

// Sent only while the app isn't open in this browser. The text is already safe to show on a locked screen.
self.addEventListener('push', e => {
  let n = {}
  try { n = e.data.json() } catch { /* still has to show something */ }
  e.waitUntil(Promise.all([
    show(n),
    self.navigator.setAppBadge ? self.navigator.setAppBadge().catch(() => {}) : null,
    // Settings > Send a test waits to hear that it really came through.
    n.kind === 'test' ? self.clients.matchAll({ type: 'window' }).then(tabs => tabs.forEach(t => t.postMessage({ type: 'pt:test' }))) : null,
  ]))
})

// From an open page of ours.
self.addEventListener('message', e => {
  if (e.source && new URL(e.source.url).origin === self.location.origin && e.data && e.data.type === 'pt:show') e.waitUntil(show(e.data.note, e.data.silent))
})

const tabsOf = async () => {
  const tabs = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
  return tabs.find(t => t.focused) || tabs.find(t => t.visibilityState === 'visible') || tabs[0]
}
async function open(link) {
  const tab = await tabsOf()
  if (!tab) return self.clients.openWindow(link)
  tab.postMessage({ type: 'pt:open', link })
  return tab.focus()
}

/** With a key: straight to the server. Without: the open page does it, as whoever is signed in there. */
async function press(act, text) {
  if (act.k) {
    const r = await fetch('/api/press', { method: 'POST', credentials: 'omit', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ k: act.k, text }) })
    const b = await r.json().catch(() => ({}))
    return { ok: r.ok, says: r.ok ? b.says : b.detail }
  }
  const tab = await tabsOf()
  if (!tab) return { ok: false }
  return new Promise(done => {
    const once = self.crypto.randomUUID()
    let heard = false
    // A page that is still loading doesn't hear it, so it is said again until the page answers "got it". Marked, so it is done only once.
    const say = () => { if (heard) return; const one = new MessageChannel(); one.port1.onmessage = m => { if (m.data.got) heard = true; else done(m.data) }; tab.postMessage({ type: 'pt:press', d: act.d, o: act.o, text, once }, [one.port2]) }
    say(); for (const t of [700, 1500, 3000, 5000, 8000]) setTimeout(say, t)
    setTimeout(() => done({ ok: false }), 15000)
  })
}

self.addEventListener('notificationclick', e => {
  const { link, acts = [], tag } = e.notification.data || {}, title = e.notification.title
  const act = e.action && acts.find(a => a.a === e.action), text = typeof e.reply === 'string' ? e.reply.trim() : ''
  e.notification.close()
  // Some computers show "Reply" without a box to write in: then the chat opens.
  if (!act || (act.a === 'reply' && !text)) { e.waitUntil(open(inside(link))); return }
  e.waitUntil((async () => {
    const r = await press(act, text).catch(() => ({ ok: false, says: 'No connection. Press to open the app.' }))
    // What was pressed is answered in the same place, quietly. Good news goes by itself; a problem stays until it is read.
    await self.registration.showNotification(r.ok ? r.says || 'Done' : "That didn't work", { body: r.ok ? title : r.says || 'Press to open the app.', tag, silent: true, icon: '/icon-192.png', data: { link: inside(link), tag } })
    if (!r.ok) return
    await new Promise(x => setTimeout(x, 3500))
    for (const n of await self.registration.getNotifications({ tag })) if (!(n.data && n.data.acts)) n.close()
  })())
})
