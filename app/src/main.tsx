import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import '@fontsource-variable/inter'
import '@fontsource-variable/inter-tight'
import './styles.css'
import './css/calendar.css'
import './css/work.css'
import './css/time.css'
import './css/chat.css'
import './css/settings.css'
import './css/presence.css'
import App from './App'

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>)
