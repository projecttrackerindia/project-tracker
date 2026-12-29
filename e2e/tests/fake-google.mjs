// Stands in for Google in the end-to-end tests: the consent page says yes at once, tokens and meetings are made up.
import http from 'node:http'

let n = 0
const phones = []
const code = i => { let s = '', x = i * 7919 + 12345; for (let k = 0; k < 10; k++) { s += String.fromCharCode(97 + (x % 26)); x = Math.floor(x / 3) + 31 * (k + 1) + i } return `${s.slice(0, 3)}-${s.slice(3, 7)}-${s.slice(7)}` }
http.createServer((req, res) => {
  const url = new URL(req.url, 'http://x'), json = (o, status = 200) => { res.writeHead(status, { 'content-type': 'application/json' }); res.end(JSON.stringify(o)) }
  let body = ''
  req.setEncoding('utf8').on('data', x => { body += x }).on('end', () => {
    // Notifications for the Android app: kept, so that a test can look at what Google got.
    if (url.pathname.endsWith('/service-accounts/default/token')) return json({ access_token: 'm', expires_in: 3600 })
    if (url.pathname.endsWith('/messages:send')) { if (phones.push(JSON.parse(body).message) > 200) phones.shift(); return json({ name: 'x' }) }
    if (url.pathname === '/phones') return json(phones)
    if (url.pathname === '/o/oauth2/v2/auth') {
      const back = new URL(url.searchParams.get('redirect_uri')); back.search = new URLSearchParams({ code: 'ok', state: url.searchParams.get('state') })
      res.writeHead(302, { location: back.href }); return res.end()
    }
    if (url.pathname === '/token') return json({ access_token: 'a', refresh_token: 'r' })
    if (url.pathname === '/v2/spaces') return json({ meetingUri: `https://meet.google.com/${code(++n)}`, config: { accessType: 'OPEN' } })
    json({})
  })
}).listen(Number(process.env.PORT ?? 5083))
