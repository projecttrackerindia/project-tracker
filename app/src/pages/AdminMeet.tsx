import { del, post } from '../api'
import { useConfirm } from '../controls'
import { fmtMoment, useAction, useData, useToast } from '../lib'
import { ErrorState, Icon, Loading, Pill, Section } from '../ui'

export interface HostState { configured: boolean; source: 'panel' | 'server' | 'none'; ready: boolean; problem: '' | 'Reconnect' | 'Refused'; connectedAt: string | null; connectedBy: string | null }
/** One line on how calls are doing, for this section and the health list. */
export const hostText = (s: HostState) => !s.configured ? 'Not set up. People start a meeting themselves and paste its link.'
  : s.source === 'none' ? 'No Google account is connected. People start a meeting themselves and paste its link.'
    : s.problem === 'Reconnect' ? 'Google ended the connection. Connect again to bring back one-press calls.'
      : s.problem === 'Refused' ? 'Google refuses to make meetings. Check that the Google Meet API is on, then test again.' : 'One press starts a call for everyone.'

/** The one Google account that hosts everybody's calls. */
export function MeetHostSection() {
  const { data: s, error, reload } = useData<HostState>('/platform/meet')
  const { run, busy } = useAction()
  const toast = useToast(), confirm = useConfirm()
  const connect = () => run(async () => { location.assign((await post<{ url: string }>('/platform/meet/start')).url) })
  const test = () => run(async () => {
    const r = await post<{ url: string | null; open: boolean; problem: string }>('/platform/meet/test')
    reload()
    if (r.url) toast(r.open ? 'It works. A test meeting was made.' : 'It works, but this account makes people ask to be let in.', !r.open, { label: 'Open it', onClick: () => window.open(r.url!, '_blank', 'noopener') })
    else toast(r.problem === 'Busy' ? 'Google is busy. Try again in a minute.' : r.problem === 'Reconnect' ? 'Google ended the connection. Connect again.' : 'Google refused. Check that the Google Meet API is on.', true)
  })
  const disconnect = async () => { if (await confirm({ title: 'Disconnect Google Meet?', body: 'People will have to start a meeting themselves and paste its link.', confirm: 'Disconnect', danger: true })) run(async () => { await del('/platform/meet'); reload() }, 'Google Meet disconnected.') }
  return <Section title="Google Meet calls" white action={s && <Pill tone={s.ready ? 'mint' : s.problem ? 'coral' : 'sand'}>{s.ready ? 'Connected' : s.problem ? 'Needs attention' : 'Not connected'}</Pill>}>
    {error ? <ErrorState error={error} retry={reload} /> : !s ? <Loading rows={1} /> : <>
      <p className="s-flat">{hostText(s)}</p>
      <p className="small muted s-flat">{!s.configured ? 'First run google-meet.sh. The guide, google-meet.md, is beside it.' : s.source === 'panel' ? `Connected ${fmtMoment(s.connectedAt!)}${s.connectedBy ? ` by ${s.connectedBy}` : ''}.` : s.source === 'server' ? 'The account comes from the server settings. Connecting one here replaces it.' : 'Connect one Google account once. It can only create meetings: not read mail, calendar or contacts.'}</p>
      {s.configured && <div className="chips">
        <button className={'btn small' + (s.ready ? ' ghost' : '')} disabled={busy} onClick={connect}>{s.source === 'none' ? 'Connect Google' : 'Reconnect'}</button>
        {s.source !== 'none' && <button className="btn small ghost" disabled={busy} onClick={test}><Icon name="check" size={15} />Test</button>}
        {s.source === 'panel' && <button className="btn small ghost" disabled={busy} onClick={disconnect}>Disconnect</button>}
      </div>}</>}
  </Section>
}
