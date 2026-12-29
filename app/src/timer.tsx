import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { post } from './api'
import { useAction, useToast } from './lib'
import type { Timer } from './types'
import { Icon } from './ui'

/** The running time, on its own so only this text redraws every second. */
export function Elapsed({ since }: { since: string }) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => { const t = setInterval(() => setNow(Date.now()), 1000); return () => clearInterval(t) }, [])
  const s = Math.max(0, Math.floor((now - new Date(since).getTime()) / 1000))
  return <span className="tm-elapsed">{Math.floor(s / 3600)}:{String(Math.floor((s % 3600) / 60)).padStart(2, '0')}:{String(s % 60).padStart(2, '0')}</span>
}

export function StopButton({ timer, className, onStopped }: { timer: Timer; className: string; onStopped: () => void }) {
  const { run, busy } = useAction()
  const toast = useToast()
  return <button type="button" className={className} disabled={busy} onClick={() => run(async () => {
    const r = await post<{ minutes: number }>('/timer/stop'); onStopped()
    toast(r.minutes ? 'Timer stopped and time logged.' : 'Timer stopped. Under a minute, so nothing was logged.')
  })}><Icon name="stop" />Stop timer<Elapsed since={timer.startedAt} /></button>
}

export function TimerCard({ timer, onStopped }: { timer: Timer; onStopped: () => void }) {
  return <section className="tm-timer" aria-label="Running timer"><span className="timer-live small"><span className="pulse" />Timer running</span>
    <Link to={`/tasks/${timer.taskId}`}><b>{timer.taskTitle}</b><small>{timer.projectName}</small></Link>
    <StopButton timer={timer} className="btn light" onStopped={onStopped} /></section>
}
