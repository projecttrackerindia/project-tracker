import { expect, test } from '@playwright/test'
import { deflateRawSync } from 'node:zlib'
import { inspectFile, saveAs, type ProgramFiles } from '../../app/src/files/inspect'

// The browser's own file check (app/src/files/inspect.ts), run directly: no page needed.
// Every "program" here is only the right first bytes; nothing can run.
const t = (s: string) => Buffer.from(s, 'latin1')
const exe = Buffer.alloc(256); exe.write('MZ'); exe[60] = 128; exe.write('PE', 128)
const png = Buffer.concat([t('\x89PNG\r\n\x1a\n'), Buffer.alloc(40)])
const eicar = 'X5O!P%@AP[4\\PZX54(P^)7CC)7}$' + 'EICAR-STANDARD-' + 'ANTIVIRUS-TEST-FILE' + '!$H+H*'

function zip(files: [string, Buffer][], change: { locked?: boolean; size?: number; at?: number } = {}) {
  const parts: Buffer[] = [], list: Buffer[] = []; let at = 0
  for (const [name, data] of files) {
    const packed = deflateRawSync(data), n = Buffer.from(name), local = Buffer.alloc(30), entry = Buffer.alloc(46)
    local.writeUInt32LE(0x04034b50); local.writeUInt16LE(8, 8); local.writeUInt32LE(packed.length, 18); local.writeUInt16LE(n.length, 26)
    entry.writeUInt32LE(0x02014b50); entry.writeUInt16LE(change.locked ? 1 : 0, 8); entry.writeUInt16LE(8, 10); entry.writeUInt32LE(packed.length, 20)
    entry.writeUInt32LE(change.size ?? data.length, 24); entry.writeUInt16LE(n.length, 28); entry.writeUInt32LE(change.at ?? at, 42)
    parts.push(local, n, packed); list.push(entry, n); at += 30 + n.length + packed.length
  }
  const dir = Buffer.concat(list), end = Buffer.alloc(22)
  end.writeUInt32LE(0x06054b50); end.writeUInt16LE(files.length, 8); end.writeUInt16LE(files.length, 10); end.writeUInt32LE(dir.length, 12); end.writeUInt32LE(at, 16)
  return Buffer.concat([...parts, dir, end])
}
const office = (...more: [string, Buffer][]) => zip([['[Content_Types].xml', t('<Types/>')], ['word/document.xml', t('<w/>')], ...more])
const rels = (type: string, target: string) => t(`<Relationships><Relationship Id="1" Type="http://x/${type}" Target="${target}" TargetMode="External"/></Relationships>`)

const table: [string, Buffer, string, string][] = [
  ['notes.txt', t('Hello'), 'Clean', 'ok'], ['empty', Buffer.alloc(0), 'Clean', 'ok'], ['photo.png', png, 'Clean', 'ok'], ['రిపోర్ట్.pdf', t('%PDF-1.7 x'), 'Clean', 'ok'],
  ['a.docx', office(), 'Clean', 'ok'], ['a.docx', office(['word/_rels/document.xml.rels', rels('hyperlink', 'https://example.com')]), 'Clean', 'ok'], ['a.zip', zip([['a.png', png], ['b.txt', t('hi')]]), 'Clean', 'ok'],
  ['logo.svg', t('<svg><path/></svg>'), 'Clean', 'ok'], ['app.ts', t('let a = 1'), 'Clean', 'ok'], ['app.js', t('let a = 1'), 'Careful', 'code'],
  ['setup.exe', t('x'), 'Blocked', 'program'], ['a.lnk', t('x'), 'Blocked', 'program'], ['a.exe. ', t('x'), 'Blocked', 'program'], ['setup', exe, 'Blocked', 'program'], ['a.zip', zip([['setup.exe', exe]]), 'Blocked', 'program'],
  ['invoice.zip', zip([['invoice.js', t('x')]]), 'Blocked', 'scripts-inside'],
  ['invoice.pdf', exe, 'Blocked', 'disguised'], ['invoice.pdf.exe', exe, 'Blocked', 'disguised'], ['invoice\u202efdp.exe', exe, 'Blocked', 'disguised'], ['invoice.\u0435x\u0435', exe, 'Blocked', 'disguised'],
  ['a.zip', zip([['photo.jpg', exe]]), 'Blocked', 'disguised'], ['a.docx', office(['word/vbaProject.bin', t('x')]), 'Blocked', 'disguised'], ['a.docm', office(['word/vbaProject.bin', t('x')]), 'Careful', 'macro'],
  ['photo.png', Buffer.concat([png, zip([['a.txt', t('x')]])]), 'Blocked', 'two-in-one'], ['a.txt', t(eicar), 'Blocked', 'virus'],
  ['a.zip', zip([['a.txt', t('x')]], { size: 0xf0000000 }), 'Blocked', 'bomb'], ['a.zip', zip([['a.txt', t('x')], ['b.txt', t('x')], ['c.txt', t('x')]], { at: 0 }), 'Blocked', 'bomb'],
  ['a.zip', zip([['pay.xlsx', t('x')]], { locked: true }), 'Careful', 'archive-locked'], ['a.7z', t('7z\xbc\xaf\x27\x1c......'), 'Careful', 'archive-unread'], ['a.zip', zip([['a.txt', t('x')]]).subarray(0, 32), 'Careful', 'damaged'],
  ['a.docx', office(['word/_rels/settings.xml.rels', rels('attachedTemplate', 'https://example.com/a')]), 'Blocked', 'remote-template'],
  ['a.pdf', t('%PDF-1.7 <</S/JavaScript/JS(1)>>'), 'Careful', 'pdf-script'], ['a.pdf', t('%PDF-1.7 <</S/Launch/F(x)>>'), 'Blocked', 'pdf-launch'],
  ['logo.svg', t('<svg onload="x()"/>'), 'Blocked', 'active-drawing'], ['page.html', t('<html><script>1</script>'), 'Careful', 'page-script'], ['photo.png', t('<html><script>1</script>'), 'Blocked', 'disguised'],
]

test('the browser judges files as the server does', async () => {
  for (const [name, data, verdict, code] of table) {
    const c = await inspectFile(new Blob([new Uint8Array(data)]), name)
    expect.soft(`${c.verdict} ${c.code}`, `${name}: ${c.message}`).toBe(`${verdict} ${code}`)
  }
  const locked = new Blob([new Uint8Array(zip([['setup.exe', exe]], { locked: true }))])
  for (const [choice, verdict] of [['NotAllowed', 'Blocked'], ['LockedZipOnly', 'Careful'], ['Warn', 'Careful']] as [ProgramFiles, string][]) expect((await inspectFile(locked, 'a.zip', choice)).verdict).toBe(verdict)
  expect([saveAs('app.js'), saveAs('a.pdf')]).toEqual(['app.js.txt', 'a.pdf'])
})

test('damaged files never stop it', async () => {
  let seed = 7; const r = (n: number) => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return seed % Math.max(1, n) }
  let slowest = 0
  for (let i = 0; i < 4000; i++) {
    const [name, data] = table[r(table.length)]; let b = Buffer.from(data)
    if (i % 3 === 0) b = b.subarray(0, r(b.length + 1))
    else if (b.length) for (let k = r(12); k >= 0; k--) b[r(b.length)] = i % 3 === 1 ? r(256) : 255
    const from = performance.now(), c = await inspectFile(new Blob([new Uint8Array(b)]), name)
    slowest = Math.max(slowest, performance.now() - from)
    expect(['Clean', 'Careful', 'Blocked']).toContain(c.verdict)
  }
  expect(slowest).toBeLessThan(2000)
})
