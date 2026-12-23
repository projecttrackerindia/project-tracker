import { useHub } from './chat/live'
import { Alerts } from './notify'
import { PresenceLink } from './presence'

/** Everything that listens on every page. Loaded after the page itself, because it brings the live connection with it. */
export default function LiveApp({ notes, chats }: { notes: number; chats: number }) {
  const { hub, version } = useHub()
  return <><PresenceLink hub={hub} version={version} /><Alerts hub={hub} notes={notes} chats={chats} /></>
}
