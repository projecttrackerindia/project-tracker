import { useCallback, useEffect, useRef, type RefObject } from 'react'
import { del } from '../api'
import { MAX_FILE } from '../chat/secure'
import { changed, useData, useToast } from '../lib'
import type { FileNews, FileRow } from '../types'
import { Icon, Section } from '../ui'
import { lookInside } from './inspect'
import { FileLine, PickFiles, programsOf, UpRows, useDrop, useRemoveFile, useSpace } from './parts'
import { send, useHome } from './store'

const erase = (id: string) => del(`/attachments/${id}`)

/** Files on a task: dropped anywhere on its main column, pasted, or picked. */
export function TaskFiles({ taskId, label, dropRef }: { taskId: string; label: string; dropRef: RefObject<HTMLElement | null> }) {
  const { data, reload } = useData<{ items: FileRow[] }>(`/files?taskId=${taskId}`)
  const { data: space } = useSpace()
  const toast = useToast()
  const ups = useHome(`task:${taskId}`)
  const rows = data?.items ?? []
  const rules = useRef(space)
  useEffect(() => { rules.current = space })
  const add = useCallback(async (list: File[]) => {
    const ok = list.filter(f => f.size > 0 && f.size <= MAX_FILE)
    if (ok.length < list.length) toast('Files can be up to 99 MB, and not empty.', true)
    const good: File[] = []
    for (const f of ok.slice(0, 20)) { const l = await lookInside(f, f.name, programsOf(rules.current)).catch(() => null); if (l?.verdict === 'blocked') toast(`${f.name}: ${l.note}`, true); else good.push(f) }
    if (good.length) send({ task: taskId }, label, '', good.map(file => ({ file })))
  }, [taskId, label, toast])
  useDrop(dropRef, add)
  useEffect(() => {
    const paste = (e: ClipboardEvent) => { const f = [...(e.clipboardData?.files ?? [])]; if (f.length && !document.querySelector('.modal')) { e.preventDefault(); void add(f) } }
    const mine = (e: Event) => { if ((e as CustomEvent<string>).detail === taskId) { reload(); changed() } }
    const news = (e: Event) => { if ((e as CustomEvent<FileNews>).detail.taskId === taskId) reload() }
    addEventListener('paste', paste); addEventListener('pt:file-added', mine); addEventListener('pt:file', news)
    return () => { removeEventListener('paste', paste); removeEventListener('pt:file-added', mine); removeEventListener('pt:file', news) }
  }, [add, reload, taskId])
  // A teammate's file still being checked: look again until it is done.
  const checking = rows.some(r => r.file.state === 'Checking')
  useEffect(() => { if (checking) { const t = setInterval(reload, 4000); return () => clearInterval(t) } }, [checking, reload])
  const remove = useRemoveFile(useCallback(() => { reload(); changed() }, [reload]), erase)
  return (
    <Section title={rows.length ? `Files ${rows.length}` : 'Files'} white action={<PickFiles className="text-btn" label="Add files" onPick={add}><Icon name="plus" size={15} />Add files</PickFiles>}>
      <UpRows ups={ups} />
      {rows.length > 0 ? <ul className="f-lines">{rows.map(r => <FileLine key={r.file.id} row={r} onRemove={remove} />)}</ul>
        : !ups.length && <p className="muted flat f-none">{data ? 'Drop files here, paste a screenshot, or add them. Any kind, up to 99 MB each.' : '\u00a0'}</p>}
    </Section>
  )
}
