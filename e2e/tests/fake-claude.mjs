// Stands in for Anthropic's API in the end-to-end tests: same address shape, same JSON shape, canned answers.
import http from 'node:http'

const text = (t, stop = 'end_turn') => ({ stop_reason: stop, content: [{ type: 'text', text: typeof t === 'string' ? t : JSON.stringify(t) }] })
const read = (user, name) => { const m = new RegExp(`<data name="${name}">(.*?)</data>`, 's').exec(user); return m ? JSON.parse(m[1]) : null }
const plus = (day, n) => { const d = new Date(day + 'T00:00:00Z'); d.setUTCDate(d.getUTCDate() + n); return d.toISOString().slice(0, 10) }

function answer(body) {
  for (const no of ['temperature', 'top_p', 'thinking']) if (no in body) return null
  if (body.tool_choice && body.tool_choice.type !== 'none') return null // the real models refuse this too
  const first = body.messages[0].content
  if (body.tools) {
    const last = body.messages.at(-1).content
    if (typeof last === 'string') {
      if (/score|best performer/i.test(last)) return text("I don't judge how people perform. I can show you who has a lot of open work, or what is blocked.")
      return { stop_reason: 'tool_use', content: [{ type: 'thinking', thinking: '', signature: 'x' }, { type: 'tool_use', id: 'tu_1', name: 'find_tasks', input: { late: true } }] }
    }
    const { total, tasks } = JSON.parse(last[0].content)
    return text(total ? `${total} task${total === 1 ? ' is' : 's are'} late.\n` + tasks.map(t => `- ${t.key} ${t.title} is ${t.daysLate} days late${t.waitingFor ? `. It waits for ${t.waitingFor.join(', ')}` : ''}. Owner: ${t.owner ?? 'nobody'}.`).join('\n') + '\n<b>ZZ-99</b> is not a real task.' : 'Nothing is late.')
  }
  const shape = body.output_config.format.schema.properties
  if (shape.tasks) {
    if (/BREAK/.test(first)) return text('{"tasks": "nonsense"')
    const day = /Today is (\S+),/.exec(first)[1], people = read(first, 'people')
    const who = n => people.find(p => p.name.startsWith(n))?.ref ?? ''
    if (read(first, 'notes')) return text({ note: 'Nobody was named for the banner.', tasks: [
      { title: 'Send the price list', description: 'To the client, with the new rates.', priority: 'High', owner: who('Karan'), start: '', due: plus(day, 3), hours: 0, after: [] },
      { title: 'Test the new form on phones', description: '', priority: 'Normal', owner: who('Meera'), start: '', due: '', hours: 0, after: [] }] })
    return text({ note: 'I assumed Android first. The finish date looks tight if design starts late.', tasks: [
      { title: 'Agree what works offline', description: 'A one page list of what people can do without internet, agreed with support.', priority: 'High', owner: who('Karan'), start: plus(day, 1), due: plus(day, 3), hours: 4, after: [] },
      { title: 'Design the offline order screen', description: 'Screens for taking, editing and queuing an order. Done when the team has signed them off.', priority: 'Normal', owner: '', start: plus(day, 4), due: plus(day, 8), hours: 12, after: [0] },
      { title: 'Store orders on the phone', description: 'Orders survive a restart and are sent when the connection is back.', priority: 'High', owner: who('Arjun'), start: plus(day, 8), due: plus(day, 15), hours: 20, after: [0, 1] },
      { title: 'Test on slow and broken connections', description: 'Try each order step with no signal, weak signal and a dropped connection.', priority: 'Normal', owner: who('Meera'), start: plus(day, 15), due: plus(day, 18), hours: 8, after: [2] }] })
  }
  if (shape.lines) { // the timesheet helper: fills each day from the first tasks it was given
    const act = read(first, 'activity')
    return text({ remark: 'One day has little activity, so check it.', lines: read(first, 'days').flatMap((d, i) => act.slice(0, 2).map((t, n) => ({ key: t.key, date: d.date, hours: n ? 1.5 : Math.min(4, d.missingHours), note: i ? '' : t.title }))) })
  }
  if (shape.items?.items.properties.fix) { // the risk scout: one of each kind of fix
    const free = read(first, 'people').toSorted((a, b) => b.freeHoursNext7Days - a.freeHoursNext7Days), day = /Today is (\S+),/.exec(first)[1]
    return text({ note: 'Most of it waits for one release.', items: read(first, 'tasks').slice(0, 6).map(({ task: t }, i) => {
      const fix = !t.owner ? 'assign' : i % 3 === 2 ? 'split' : 'date'
      return { key: t.key, why: fix === 'assign' ? 'Nobody will start it until it has an owner.' : fix === 'split' ? 'Two smaller pieces can be finished and checked sooner.' : 'The old date has passed, so others are planning on something that is not true.', fix,
        owner: fix === 'assign' ? free[0].ref : '', due: fix === 'date' ? plus(day, 5 + i) : '', parts: fix === 'split' ? [{ title: 'Write the first half', hours: 4 }, { title: 'Finish and test it', hours: 3 }] : [] }
    }) })
  }
  if (shape.items) return text({ items: read(first, 'my_open_tasks').slice(0, 5).map(t => ({ key: t.key, reason: t.daysLate ? `It is ${t.daysLate} days late, so finish it or agree a new date.` : 'It is next in line and nothing blocks it.' })), standup: 'Yesterday: worked on the sync queue.\nToday: finish offline cart sync.\nBlocked: Nothing.' })
  if (shape.steps) return text({ steps: ['List the cases where the cart can go out of step', 'Write the sync queue', 'Handle a conflict when two phones edit the same cart', 'Test with the network switched off'] })
  if (shape.description) return text({ description: 'The cart must keep working without internet and catch up later.\n\nDone when:\n- items added offline appear after reconnecting\n- nothing is lost after a restart\n\nTo confirm: which Android versions matter.' })
  if (shape.summary) return text({ summary: 'The team agreed to keep the newest change when two phones disagree. Testing is still to be planned.', decisions: ['The newest change wins.'], open: ['Who tests on old phones?'] })
  if (shape.moved) return text({ moved: [{ text: 'Mobile app finished the login flow.', keys: [] }], stuck: [{ text: 'Offline cart sync is late and the release waits for it.', keys: ['MA-1', 'ZZ-1'] }], risks: [{ text: 'Two tasks have no owner.', keys: [] }], next: [{ text: 'Agree a new date for the cart sync.', keys: ['MA-1'] }] })
  return null
}

http.createServer((req, res) => {
  if (req.method === 'GET') return res.end('ok')
  let raw = ''
  req.on('data', d => { raw += d })
  req.on('end', () => setTimeout(() => {
    const body = JSON.parse(raw), a = req.headers['x-api-key'] === 'test-key' && req.headers['anthropic-version'] ? answer(body) : null
    res.setHeader('content-type', 'application/json')
    if (!a) { res.statusCode = 400; return res.end(JSON.stringify({ type: 'error', error: { type: 'invalid_request_error', message: 'fake' } })) }
    res.end(JSON.stringify({ id: 'msg_fake', type: 'message', role: 'assistant', model: body.model, usage: { input_tokens: 1800, output_tokens: 600 }, ...a }))
  }, Number(process.env.FAKE_CLAUDE_DELAY ?? 500)))
}).listen(Number(process.env.FAKE_CLAUDE_PORT ?? 5082))
