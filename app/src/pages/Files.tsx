import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { del, get } from '../api'
import { FileLine, useRemoveFile, useSpace } from '../files/parts'
import { Select } from '../controls'
import { changed, fileSize, useAction, useData, useDirectory } from '../lib'
import { projectOptions } from '../popups'
import { SearchBox } from '../settings-ui'
import { Page } from '../Shell'
import type { Conversation, FileRow, Project } from '../types'
import { Bar, Empty, ErrorState, Icon, Loading } from '../ui'

const KINDS = [['', 'All'], ['pictures', 'Pictures'], ['documents', 'Documents'], ['media', 'Video and audio'], ['other', 'Other']]
const erase = (id: string) => del(`/attachments/${id}`)

/** Every file you can see: all of them, one project's (its chat and its tasks), or one chat's. */
export default function Files() {
  const [params, setParams] = useSearchParams()
  const project = params.get('project') ?? '', chat = params.get('chat') ?? '', kind = params.get('kind') ?? '', q = params.get('q') ?? ''
  const { data: projects } = useData<Project[]>('/projects')
  const { data: chats } = useData<Conversation[]>(chat ? '/conversations' : null)
  const { data: space } = useSpace()
  const { byId } = useDirectory()
  const [text, setText] = useState(q)
  const set = (x: Record<string, string>) => { const p = new URLSearchParams(params); for (const [k, v] of Object.entries(x)) if (v) p.set(k, v); else p.delete(k); setParams(p, { replace: true }) }
  useEffect(() => { const t = setTimeout(() => { if (text.trim() !== q) set({ q: text.trim() }) }, 250); return () => clearTimeout(t) }) // once typing pauses
  const query = new URLSearchParams({ ...(project && { projectId: project }), ...(chat && { conversationId: chat }), ...(kind && { kind }), ...(q && { q }) }).toString()
  const path = '/files?' + query
  const { data, error, reload } = useData<{ items: FileRow[]; next: string | null }>(path)
  const [more, setMore] = useState<{ path: string; items: FileRow[]; next: string | null }>({ path, items: [], next: null })
  const { run, busy } = useAction()
  const extra = more.path === path ? more : null
  const next = extra ? extra.next : data?.next, rows = [...(data?.items ?? []), ...(extra?.items ?? [])]
  const gone = () => { setMore({ path, items: [], next: null }); setMore({ path: '', items: [], next: null }); reload(); changed() }
  const remove = useRemoveFile(gone, erase)
  const p = projects?.find(x => x.id === project), c = chats?.find(x => x.id === chat)
  const name = c ? (c.kind === 'Direct' ? byId(c.otherMemberId)?.name ?? 'this chat' : c.title) : ''
  return (
    <Page back={chat ? { to: `/messages?c=${chat}`, label: name || 'Messages' } : project ? { to: `/tasks?project=${project}`, label: p?.name ?? 'Project' } : { to: '/', label: 'Home' }}
      title="Files" subtitle={chat ? `Shared in ${name || 'this chat'}` : project ? `From the chat and tasks of ${p?.name ?? 'this project'}` : 'From your chats and tasks'}>
      <div className="files-page">
        <div className="files-bar">
          <SearchBox label="Search files" value={text} onChange={setText} placeholder="Search files by name" />
          {!chat && <Select small label="Project" className={project ? 'on' : ''} value={project} onChange={v => set({ project: v })} options={[{ value: '', label: 'All projects' }, ...projectOptions(projects ?? [])]} />}
          <div className="chips" role="group" aria-label="Kind of file">{KINDS.map(([k, l]) => <button key={k} type="button" className={'chip' + (kind === k ? ' on' : '')} aria-pressed={kind === k} onClick={() => set({ kind: k })}>{l}</button>)}</div>
        </div>
        {!data && error ? <ErrorState error={error} retry={reload} /> : !data ? <Loading rows={4} />
          : rows.length === 0 ? (q || kind ? <Empty title="No files match" action={<button type="button" className="btn" onClick={() => { setText(''); set({ q: '', kind: '' }) }}>Clear search</button>}>Try fewer words or another kind.</Empty>
            : <Empty title="No files yet" action={<Link className="btn" to={chat ? `/messages?c=${chat}` : project ? `/messages?p=${project}` : '/messages'}>Open {chat ? 'the chat' : 'Messages'}</Link>}>Files sent in chats and added to tasks are listed here.</Empty>)
            : <section className="panel white"><ul className="f-lines wide" aria-label="Files">{rows.map(r => <FileLine key={r.file.id} row={r} showPlace onRemove={remove} />)}</ul>
              {next && <button type="button" className="btn ghost small f-more" disabled={busy} onClick={() => run(async () => { const n = await get<{ items: FileRow[]; next: string | null }>(`${path}&before=${encodeURIComponent(next)}`); setMore({ path, items: [...(extra?.items ?? []), ...n.items], next: n.next }) })}>Show more</button>}</section>}
        {space?.used != null && space.quota != null && <SpaceUsed used={space.used} quota={space.quota} />}
      </div>
    </Page>
  )
}

export function SpaceUsed({ used, quota }: { used: number; quota: number }) {
  const pct = used / quota * 100
  return <div className="f-space"><span className="small"><Icon name="folder" size={15} /><b>{fileSize(used)}</b> of {fileSize(quota)} used by your workspace</span><Bar value={pct} grey={pct < 90} label="File space used" /></div>
}
