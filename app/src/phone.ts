/* The phone app (mobile/) shows this same web app inside a small native shell. What differs there is kept in this file.
   In an ordinary browser window.Capacitor doesn't exist and nothing here does anything. */
interface Plugin { [method: string]: (o?: object, fn?: (e: any) => void) => Promise<any> }
interface Bridge { isNativePlatform?: () => boolean; Plugins: Record<string, Plugin | undefined> }
const bridge = () => (window as unknown as { Capacitor?: Bridge }).Capacitor

/** True inside the Android or iPhone app. */
export const inApp = () => bridge()?.isNativePlatform?.() === true

const PART = 3 * 512 * 1024 // a multiple of three, so that the base64 parts can be joined
const base64 = (b: Blob) => new Promise<string>((ok, no) => { const r = new FileReader(); r.onload = () => ok(String(r.result).split(',')[1] ?? ''); r.onerror = () => no(r.error); r.readAsDataURL(b) })

/** Gives the person a file: a normal download in a browser; in the phone app the phone's own sheet (save to Files, open with, send). */
export async function handOver(file: Blob, name: string) {
  const { Filesystem, Share } = bridge()?.Plugins ?? {}
  if (inApp() && Filesystem && Share) {
    // One folder that is emptied first, so that files don't pile up on the phone.
    const directory = 'CACHE', path = `shared/${name.replace(/[\\/:*?"<>|\u0000-\u001f]/g, '_').replace(/^\.+/, '') || 'file'}`
    await Filesystem.rmdir({ path: 'shared', directory, recursive: true }).catch(() => {})
    await Filesystem.writeFile({ path, directory, data: await base64(file.slice(0, PART)), recursive: true })
    for (let at = PART; at < file.size; at += PART) await Filesystem.appendFile({ path, directory, data: await base64(file.slice(at, at + PART)) })
    const { uri } = await Filesystem.getUri({ path, directory })
    await Share.share({ files: [uri] }).catch((e: Error) => { if (!/cancel/i.test(e.message)) throw e })
    return
  }
  const url = URL.createObjectURL(file)
  Object.assign(document.createElement('a'), { href: url, download: name }).click()
  setTimeout(() => URL.revokeObjectURL(url), 2000)
}

/* ---------------- Notifications (mobile/native/java) ---------------- */
export type PhoneAlerts = {
  state: () => Promise<{ permission: 'default' | 'granted' | 'denied' }>
  ask: () => Promise<{ permission: 'default' | 'granted' | 'denied' }>
  /** The phone's address at Google, and a new key that only this phone and our server know. */
  register: (firebase: object) => Promise<{ token: string; key: string }>
  forget: () => Promise<void>
  /** Takes away what is on the screen about one page, or everything. */
  clear: (o: { link?: string }) => Promise<void>
  openSettings: () => Promise<void>
  addListener: (event: 'open' | 'came', fn: (e: { link: string }) => void) => unknown
}
/** Missing on iPhone for now, and in the first test version of the Android app. */
export const phoneAlerts = () => (inApp() ? (bridge()!.Plugins.Alerts as unknown as PhoneAlerts | undefined) : undefined)

/** Android's Back closes what is open, then goes back a page, and leaves the app from Home. */
export function startPhone() {
  if (!inApp()) return
  document.documentElement.classList.add('in-app')
  const { App } = bridge()!.Plugins
  void (App as any)?.addListener('backButton', ({ canGoBack }: { canGoBack: boolean }) => {
    if (document.querySelector('[role=dialog], .popover')) document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))
    else if (canGoBack && location.pathname !== '/') history.back()
    else void App!.minimizeApp()
  })
}
