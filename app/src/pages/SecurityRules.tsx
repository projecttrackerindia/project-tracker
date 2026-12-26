import { useState } from 'react'
import { post, put } from '../api'
import { Select, useConfirm } from '../controls'
import { fmtMoment, useAction, useAuth, useData, useToast } from '../lib'
import { SaveBar, SetRow, useDraft } from '../settings-ui'
import { ErrorState, Icon, Loading, Section } from '../ui'

/* Settings, Security: the rules an owner sets for the whole workspace. The server checks every one of them. */

interface Rules { inviteDomains: string[]; secondStep: 'Nobody' | 'Admins' | 'Everyone'; secondStepBy: string | null; sessionLength: 'Standard' | 'Week' | 'Day'; without: { role: string; people: number }[] }
/** Mailboxes anybody can open: allowing one of these lets everybody in the world be invited. */
const FREE = ['gmail.com', 'googlemail.com', 'yahoo.com', 'yahoo.co.in', 'yahoo.in', 'outlook.com', 'hotmail.com', 'live.com', 'rediffmail.com', 'icloud.com', 'proton.me', 'zoho.com']
const STEP = [
  { value: 'Nobody', label: 'Nobody has to', hint: 'People can turn it on for themselves' },
  { value: 'Admins', label: 'Owners and admins', hint: 'Recommended' },
  { value: 'Everyone', label: 'Everyone' },
]
const STAY = [
  { value: 'Standard', label: 'As usual', hint: 'Up to 60 days, and 30 for owners and admins' },
  { value: 'Week', label: 'Up to a week', hint: 'Or 3 days without using it' },
  { value: 'Day', label: 'Up to a day', hint: 'Or 12 hours without using it' },
]

function DomainsInput({ id, value, onChange }: { id: string; value: string[]; onChange: (v: string[]) => void }) {
  const [text, setText] = useState('')
  const add = (s: string) => { const all = s.split(/[\s,;]+/).map(d => d.trim().replace(/^.*@/, '').toLowerCase()).filter(Boolean); if (all.length) onChange([...new Set([...value, ...all])]); setText('') }
  return <div className="email-box domains">
    {value.map(d => <span key={d} className="s-email"><span className="s-cut">{d}</span><button type="button" aria-label={`Take out ${d}`} onClick={() => onChange(value.filter(x => x !== d))}><Icon name="x" size={12} /></button></span>)}
    <input id={id} value={text} placeholder={value.length ? 'Add another' : 'Any address'} autoCapitalize="none" autoComplete="off" spellCheck={false}
      onChange={e => (/[\s,;]/.test(e.target.value) ? add(e.target.value) : setText(e.target.value))} onBlur={() => add(text)}
      onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); add(text) } if (e.key === 'Backspace' && !text && value.length) onChange(value.slice(0, -1)) }} />
  </div>
}

export default function SecurityRules() {
  const { data, error, setData, reload } = useData<Rules>('/workspace/security')
  const { me, reloadMe } = useAuth()
  const { form: f, set, patch, dirty, reset } = useDraft(data)
  const { run, busy } = useAction()
  const confirm = useConfirm()
  const toast = useToast()
  if (error && !data) return <ErrorState error={error} retry={reload} />
  if (!f || !data) return <Loading rows={3} />
  const mine = me?.email.split('@')[1] ?? ''
  const free = f.inviteDomains.filter(d => FREE.includes(d))
  const without = data.without.filter(w => f.secondStep === 'Everyone' || w.role === 'Owner' || w.role === 'Admin').reduce((n, w) => n + w.people, 0)
  const save = () => run(async () => {
    setData(await put<Rules>('/workspace/security', { inviteDomains: f.inviteDomains, secondStep: f.secondStep, sessionLength: f.sessionLength }))
    reset(); await reloadMe()
  }, 'Saved.')
  const out = async () => {
    if (!await confirm({ title: 'Sign everyone out?', body: 'Everybody in this workspace has to sign in again, on every device. You stay signed in here.', confirm: 'Sign everyone out', danger: true })) return
    run(async () => { const { ended } = await post<{ ended: number }>('/workspace/security/sign-out-everyone'); toast(ended === 1 ? '1 device was signed out.' : `${ended} devices were signed out.`) })
  }
  const step = f.secondStep === 'Nobody' ? 'A code from an app on the phone, after the one from the email.'
    : patch.secondStep && patch.secondStep !== data.secondStep ? `${without === 0 ? 'All of them have it already.' : `${without} ${without === 1 ? 'person has' : 'people have'} to set it up.`} They get 7 days.`
      : without === 0 ? 'All of them have set it up.' : `${without} ${without === 1 ? 'person hasn\'t' : 'people haven\'t'} set it up yet. Needed from ${fmtMoment(f.secondStepBy)}.`
  return <>
    <Section title="Who can be invited" white><div className="set-rows">
      <SetRow label="Only addresses at these domains" hint={free.length ? `Anybody can have an address at ${free.join(' and ')}, so this lets everybody be invited.` : 'Leave it empty to allow any address. People who are here already stay.'}>{id => <DomainsInput id={id} value={f.inviteDomains} onChange={inviteDomains => set({ inviteDomains })} />}</SetRow>
    </div>{!f.inviteDomains.length && mine && !FREE.includes(mine) && <p className="s-flat"><button type="button" className="link-btn" onClick={() => set({ inviteDomains: [mine] })}>Only allow {mine}</button></p>}</Section>
    <Section title="Signing in" white><div className="set-rows">
      <SetRow label="Second step" hint={step}>{id => <Select id={id} value={f.secondStep} onChange={v => set({ secondStep: v as Rules['secondStep'] })} options={STEP} />}</SetRow>
      <SetRow label="How long people stay signed in" hint="Then they need a new code from their email.">{id => <Select id={id} value={f.sessionLength} onChange={v => set({ sessionLength: v as Rules['sessionLength'] })} options={STAY} />}</SetRow>
      <div className="set-row act"><span><b>Sign everyone out</b><small>For example after a lost laptop. It works at once, on every device.</small></span><button className="btn small ghost remove" disabled={busy} onClick={out}>Sign everyone out</button></div>
    </div><p className="small muted s-flat">Changes here are written to the activity log.</p></Section>
    <SaveBar dirty={dirty} busy={busy} onSave={save} onReset={reset} />
  </>
}
