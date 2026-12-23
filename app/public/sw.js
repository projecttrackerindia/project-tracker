/* Shows notifications and opens the right page. It never touches pages, requests or stored data. */
self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', e => e.waitUntil(self.clients.claim()))

/** Only addresses inside this app. */
const inside = link => (typeof link === 'string' && /^\/(?![/\\])/.test(link) ? link : '/')

// Sent only while the app isn't open in this browser. The text is already safe to show on a locked screen.
self.addEventListener('push', e => {
  let n = {}
  try { n = e.data.json() } catch { /* still has to show something */ }
  const call = n.group === 'calls'
  e.waitUntil(Promise.all([
    self.registration.showNotification(n.title || 'Something new in Project Tracker', {
      body: n.body || '', tag: n.tag || 'pt', renotify: true, requireInteraction: call, icon: '/icon-192.png', data: { link: inside(n.link) },
    }),
    self.navigator.setAppBadge ? self.navigator.setAppBadge().catch(() => {}) : null,
    // Settings > Send a test waits to hear that it really came through.
    n.kind === 'test' ? self.clients.matchAll({ type: 'window' }).then(tabs => tabs.forEach(t => t.postMessage({ type: 'pt:test' }))) : null,
  ]))
})

self.addEventListener('notificationclick', e => {
  e.notification.close()
  const link = inside(e.notification.data && e.notification.data.link)
  e.waitUntil((async () => {
    const tabs = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
    const tab = tabs.find(t => t.focused) || tabs.find(t => t.visibilityState === 'visible') || tabs[0]
    if (!tab) return self.clients.openWindow(link)
    tab.postMessage({ type: 'pt:open', link })
    return tab.focus()
  })())
})
