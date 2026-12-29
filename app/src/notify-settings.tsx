import { inApp, phoneAlerts } from './phone'
import { useState } from 'react'
import { ApiError, put } from './api'
import { Checkbox, Segmented, TimePicker } from './controls'
import { useAction, useData, useToast } from './lib'
import { play, setHere, soundFor, test, subscribe, turnOff, turnOn, useHere, useReach, usePermission, type Kind, type Tested } from './notify'
import { ReceiptsSwitch } from './chat/receipts'
import { setWorkHours, ShareSwitch, useWorkHours } from './presence'
import { SetRow } from './settings-ui'
import { Icon, Loading, Section, SwitchRow } from './ui'

interface Choice { quiet: 'AfterWork' | 'Custom' | 'Never'; quietFrom: string; quietTo: string; callsThrough: boolean; mentionsThrough: boolean; appOff: Kind[]; desktopOff: Kind[] }
const KINDS: [Kind, string, string][] = [
  ['messages', 'Direct messages', "Someone writes to you, or is back when you asked."], ['mentions', 'Mentions and comments', 'With your name in them, or on your tasks.'],
  ['calls', 'Calls', 'Someone starts a call in a chat you are in.'], ['tasks', 'Tasks', 'Given to you, or done.'],
  ['time', 'Timesheets', 'Approvals and reminders.'], ['leave', 'Leave', 'Requests and answers.'], ['other', 'Everything else', 'Privacy requests and news.'],
]
const clock = (t: string) => { const [h, m] = t.split(':').map(Number); return new Date(2000, 0, 1, h, m).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' }) }

const PHONE: Record<Tested, string> = {
  shown: 'It works. It also reaches you when the app is closed.', here: 'It could not be sent. Turn this off and on again, then try once more.',
  hidden: "It arrived, but your phone isn't showing it.", late: "It hasn't arrived yet. Check your connection and that battery saver isn't stopping the app, then try once more.",
}
const SAYS: Record<Tested, string> = {
  shown: 'It works. It also reaches you when Project Tracker is closed, as long as the browser is running.', here: 'It works while Project Tracker is open. This browser gets nothing when it is closed.',
  hidden: "It arrived, but your computer isn't showing it.", late: "It hasn't arrived yet. Check your connection, turn this off and on again, and try once more.",
}
/** Where each system hides the switch. Browsers can't turn it on for you. */
function howTo() {
  const b = /Edg\//.test(navigator.userAgent) ? 'Microsoft Edge' : /Firefox\//.test(navigator.userAgent) ? 'Firefox' : /Chrome\//.test(navigator.userAgent) ? 'Google Chrome' : 'your browser'
  if (/Windows/.test(navigator.userAgent)) return `Open Windows Settings, System, Notifications. Turn on Notifications, and ${b} in the list below. Also turn off Do not disturb. Then send a test again.`
  if (/Macintosh/.test(navigator.userAgent)) return `Open System Settings, Notifications, ${b}, and turn on Allow notifications. Also check that no Focus is on. Then send a test again.`
  return `Allow notifications for ${b} in the settings of this device, and check that Do not disturb is off. Then send a test again.`
}

/** Settings: what reaches you in the app and on this computer. Emails have their own part beside it. */
export function NotificationSettings() {
  const { data, setData, error } = useData<Choice>('/alerts')
  const here = useHere(), may = usePermission(), reach = useReach(), hours = useWorkHours()
  const toast = useToast()
  const { run, busy } = useAction()
  const [tested, setTested] = useState<Tested | null>(null)
  if (!data) return error ? <p className="err" role="alert">{error.message}</p> : <Loading rows={3} />
  const save = async (p: Partial<Choice>) => {
    const next = { ...data, ...p }
    setData(next)
    try { setData(await put<Choice>('/alerts', next)) } catch (e) { setData(data); toast(e instanceof ApiError ? e.message : "That didn't save. Please try again.", true) }
  }
  const flip = <T,>(list: T[], x: T, off: boolean) => (off ? [...list.filter(y => y !== x), x] : list.filter(y => y !== x))
  const on = may === 'granted' && here.desktop, small = matchMedia('(max-width: 760px)').matches
  return <>
    <Section title={small ? 'On this phone' : 'On this computer'} white><div className="set-rows">
      {may === 'unsupported' ? <div className="set-row act"><span><b>{inApp() ? 'Notifications on this phone' : 'Desktop notifications'}</b><small>{inApp() ? phoneAlerts() ? "They aren't available yet. Important news also reaches you by email." : 'Install the newest version of this app to get them. Until then, important news also reaches you by email.' : "This browser can't show them."}</small></span></div>
        : may === 'install' ? <div className="set-row act"><span><b>Notifications on this phone</b><small>Tap Share, then Add to Home Screen, and open Project Tracker from there. Then turn them on here.</small></span></div>
          : <SwitchRow title={inApp() || small ? 'Notifications on this phone' : 'Desktop notifications'} desc={may === 'denied' ? `Your ${inApp() ? 'phone' : 'browser'} is blocking them.` : inApp() ? 'Also when the app is closed. Only your phone can read them.' : 'Even when Project Tracker is in the background or closed.'} checked={on}
            onChange={v => { void run(async () => { if (!v) await turnOff(); else if (await turnOn() === 'granted') toast('Notifications are on.') }) }} />}
      {may === 'denied' && inApp() && <div className="set-row act"><span><b>Allow them on your phone</b><small>Open the phone's settings for this app and turn on Notifications.</small></span><button type="button" className="btn small ghost" onClick={() => void phoneAlerts()?.openSettings()}>Open settings</button></div>}
      {may === 'denied' && !inApp() && <div className="blocked" role="note"><Icon name="lock" size={17} /><span>To allow them, press the icon to the left of the web address, find Notifications and choose Allow. Then come back here.</span></div>}
      {on && reach === 'no' && <div className="set-row act"><span><b>Not finished yet</b><small role="status">This {small ? 'phone' : 'browser'} couldn't be registered, so nothing arrives while Project Tracker is closed. Check your connection{/Android/.test(navigator.userAgent) ? ', use Chrome,' : ''} and try again.</small></span>
        <button type="button" className="btn small" disabled={busy} onClick={() => run(async () => { try { await subscribe(); toast('Done. It reaches you when the app is closed too.') } catch { toast("It still didn't work.", true) } })}>Try again</button></div>}
      {on && <div className="set-row act"><span><b>Try it</b><small role="status">{tested ? (inApp() ? PHONE : SAYS)[tested] : `Sends one to this ${inApp() || small ? 'phone' : 'computer'} now.`}</small></span>
        <button type="button" className="btn small ghost" disabled={busy} onClick={() => run(async () => { setTested(null); setTested(await test()) })}>{busy ? 'Checking' : 'Send a test'}</button></div>}
      {on && tested === 'hidden' && !inApp() && <div className="blocked" role="note"><Icon name="bell" size={17} /><span>{howTo()}</span></div>}
      <SetRow label="Sound" hint="Our own short chimes. One at a time, never for what you do yourself.">{id => <Segmented id={id} label="Sound" value={here.sound} onChange={sound => { setHere({ sound }); void play('message', sound) }} options={[{ value: 'off', label: 'Off' }, { value: 'soft', label: 'Soft' }, { value: 'normal', label: 'Normal' }]} />}</SetRow>
    </div></Section>

    <Section title="What you hear about" white>
      <div className="kinds" role="table" aria-label="What you hear about">
        <div role="row" className="kinds-head"><span role="columnheader"><span className="sr-only">Kind</span></span><span role="columnheader">Bell</span><span role="columnheader">{inApp() ? 'Phone' : 'Desktop'}</span><span role="columnheader">Sound</span></div>
        {KINDS.map(([k, name, about]) => { const app = !data.appOff.includes(k); return <div role="row" key={k}>
          <span role="rowheader"><b>{name}</b><small>{about}</small></span>
          <span role="cell"><Checkbox label={`${name} on the bell`} checked={app} onChange={v => save({ appOff: flip(data.appOff, k, !v) })} /></span>
          <span role="cell"><Checkbox label={`${name} on the desktop`} disabled={!app} checked={app && !data.desktopOff.includes(k)} onChange={v => save({ desktopOff: flip(data.desktopOff, k, !v) })} /></span>
          <span role="cell"><Checkbox label={`${name} with a sound`} disabled={!app || here.sound === 'off'} checked={app && here.sound !== 'off' && !here.silent.includes(k)} onChange={v => setHere({ silent: flip(here.silent, k, !v) })} />
            <button type="button" className="round-btn" aria-label={`Play the sound for ${name.toLowerCase()}`} title="Play" onClick={() => { void play(soundFor(k), here.sound === 'off' ? 'soft' : here.sound) }}><Icon name="play" size={14} /></button></span></div> })}
      </div>
      <p className="small muted s-flat">What you take off the bell still goes to the Notifications page, marked as read.</p>
    </Section>

    <Section title="Quiet hours" white><div className="set-rows">
      <div className="set-row quiet"><span className="hint">No sounds or desktop notifications then. They still count on the bell.</span>
        <Segmented label="Quiet hours" value={data.quiet} onChange={quiet => save({ quiet })} options={[{ value: 'AfterWork', label: 'After work' }, { value: 'Custom', label: 'My own hours' }, { value: 'Never', label: 'Never' }]} />
        {data.quiet === 'AfterWork' && hours && <span className="small muted">Work is {clock(hours.start)} to {clock(hours.end)} on work days. Days off are quiet too.</span>}
        {data.quiet === 'Custom' && <span className="quiet-times"><TimePicker label="Quiet from" value={data.quietFrom} onChange={quietFrom => save({ quietFrom })} />to<TimePicker label="Quiet to" value={data.quietTo} onChange={quietTo => save({ quietTo })} /></span>}</div>
      <SwitchRow title="Let calls through" desc="Also while you are in focus or on leave." checked={data.callsThrough} onChange={callsThrough => save({ callsThrough })} />
      <SwitchRow title="Let direct messages and mentions through" desc="Also while you are in focus or on leave." checked={data.mentionsThrough} onChange={mentionsThrough => save({ mentionsThrough })} />
    </div></Section>

    <Section title="What others see" white>
      <ShareSwitch>{(share, set) => <SwitchRow title="Show others when I'm available" desc="Off: nobody sees a status for you. Set a status or focus time in your menu, top right." checked={share} onChange={set} />}</ShareSwitch>
      <ReceiptsSwitch />
      <p className="small muted s-flat">Only use of this app counts. We never look at your screen, keys or computer, keep no history, and your manager sees the same as everyone else.</p>
    </Section>
  </>
}

/** Settings, General (admins): when the working day starts and ends. Saves at once. */
export function WorkHoursRow() {
  const hours = useWorkHours()
  const { run } = useAction()
  if (!hours) return null
  const save = (p: Partial<typeof hours>) => { const next = { ...hours, ...p }; setWorkHours(next); void run(async () => { try { setWorkHours(await put('/work-hours', next)) } catch (e) { setWorkHours(hours); throw e } }, 'Work hours saved.') }
  return <div className="set-row wide"><div className="field"><span className="label">Work hours</span><span className="hint">For people who choose to have quiet notifications after work.</span>
    <div className="set-ctl quiet-times"><TimePicker label="Work starts" value={hours.start} onChange={start => save({ start })} />to<TimePicker label="Work ends" value={hours.end} onChange={end => save({ end })} /></div></div></div>
}
