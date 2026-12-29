import { lazy, Suspense, useEffect, useState, type ReactNode } from 'react'
import { BrowserRouter, Navigate, Route, Routes, useLocation, useNavigate, useSearchParams } from 'react-router-dom'
import { afterSignIn, AuthProvider, DirectoryProvider, ThemeProvider, ToastProvider, useAuth } from './lib'
import { AiProvider } from './ai'
import { Boundary } from './Boundary'
import { ConfirmProvider } from './controls'
import { CreateProvider, useCreate } from './popups'
import { Layout } from './Shell'
import { Loading } from './ui'

const SignIn = lazy(() => import('./pages/SignIn'))
const Home = lazy(() => import('./pages/Home'))
const Welcome = lazy(() => import('./pages/Welcome'))
const MyWork = lazy(() => import('./pages/MyWork'))
const Tasks = lazy(() => import('./pages/Tasks'))
const Late = lazy(() => import('./pages/Late'))
const Plan = lazy(() => import('./pages/Plan'))
const Board = lazy(() => import('./pages/Board'))
const TaskDetail = lazy(() => import('./pages/TaskDetail'))
const Projects = lazy(() => import('./pages/Projects'))
const Calendar = lazy(() => import('./pages/Calendar'))
const Time = lazy(() => import('./pages/Time'))
const TimesheetReview = lazy(() => import('./pages/Time').then(m => ({ default: m.TimesheetReview })))
const Messages = lazy(() => import('./pages/Messages'))
const MeetConnected = lazy(() => import('./pages/Messages').then(m => ({ default: m.MeetConnected })))
const OldChatLink = lazy(() => import('./pages/Messages').then(m => ({ default: m.OldChatLink })))
const Report = lazy(() => import('./pages/Report'))
const Notifications = lazy(() => import('./pages/Notifications'))
const Assistant = lazy(() => import('./pages/Assistant'))
const Files = lazy(() => import('./pages/Files'))
const Leave = lazy(() => import('./pages/Leave'))
const Unsubscribe = lazy(() => import('./pages/Emails').then(m => ({ default: m.Unsubscribe })))
const Settings = lazy(() => import('./pages/Settings'))
const Owner = lazy(() => import('./pages/Owner'))
const Invitations = lazy(() => import('./pages/Invitations'))
const SecondStepNeeded = lazy(() => import('./pages/SecondStep').then(m => ({ default: m.SecondStepNeeded })))
const Paused = lazy(() => import('./pages/Static').then(m => ({ default: m.Paused })))
const OrgChart = lazy(() => import('./pages/Org').then(m => ({ default: m.OrgChart })))
const Holidays = lazy(() => import('./pages/Holidays'))
const Help = lazy(() => import('./pages/Static').then(m => ({ default: m.Help })))
const Legal = lazy(() => import('./pages/Static').then(m => ({ default: m.Legal })))
const NotFound = lazy(() => import('./pages/Static').then(m => ({ default: m.NotFound })))

function SignedIn({ children }: { children: ReactNode }) {
  const { me, ready } = useAuth()
  const loc = useLocation()
  const [paused, setPaused] = useState(false)
  useEffect(() => { const on = () => setPaused(true); addEventListener('pt:paused', on); return () => removeEventListener('pt:paused', on) }, [])
  const [asked, setAsked] = useState(false)
  useEffect(() => { const on = () => setAsked(true); addEventListener('pt:second-step', on); return () => removeEventListener('pt:second-step', on) }, [])
  if (!ready) return <div className="main"><Loading rows={2} /></div>
  if (!me) return <Navigate to={`/sign-in?next=${encodeURIComponent(loc.pathname + loc.search)}`} replace />
  if (paused) return <Paused />
  if (me.secondStepBy && (asked || new Date(me.secondStepBy) <= new Date())) return <SecondStepNeeded />
  return <DirectoryProvider><ThemeProvider><AiProvider><CreateProvider>{children}</CreateProvider></AiProvider></ThemeProvider></DirectoryProvider>
}

/** Old links to the create pages open the list with the popup over it. */
function CreateLink({ kind }: { kind: 'task' | 'project' }) {
  const create = useCreate(), nav = useNavigate(), [params] = useSearchParams()
  useEffect(() => {
    const project = params.get('project') ?? undefined
    if (kind === 'task') { create.task({ projectId: project }); nav(`/tasks${project ? `?project=${project}` : ''}`, { replace: true }) } else { create.project(); nav('/projects', { replace: true }) }
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])
  return null
}

function SignedOut({ children }: { children: ReactNode }) {
  const { me, ready } = useAuth()
  if (!ready) return null
  return me ? <Navigate to={afterSignIn.path} replace /> : <>{children}</>
}

/** Fetches the main pages while nothing else is happening, so a click on the menu shows them at once. */
const warm = () => { for (const load of [() => import('./pages/Tasks'), () => import('./pages/Projects'), () => import('./pages/Calendar'), () => import('./pages/MyWork'), () => import('./pages/Time'), () => import('./pages/Board'), () => import('./pages/Plan'), () => import('./pages/Late'), () => import('./pages/TaskDetail'), () => import('./pages/Messages'), () => import('./pages/Leave'), () => import('./pages/Report'), () => import('./pages/Settings')]) load().catch(() => {}) }

export default function App() {
  useEffect(() => { const t = setTimeout(warm, 1500); return () => clearTimeout(t) }, [])
  return (
    <Boundary><BrowserRouter>
      <ToastProvider><ConfirmProvider>
        <AuthProvider>
          <Suspense fallback={<div className="main"><Loading rows={2} /></div>}>
            <Routes>
              <Route path="/sign-in" element={<SignedOut><SignIn /></SignedOut>} />
              <Route path="/sign-up" element={<SignedOut><SignIn initial="signup" /></SignedOut>} />
              {/* The people who run the product: nothing here is part of a workspace. */}
              <Route path="/owner" element={<SignIn />} />
              <Route path="/admin" element={<Owner />} />
              <Route path="/admin/:tab" element={<Owner />} />
              <Route path="/admin/workspaces/:id" element={<Owner />} />
              {new URLSearchParams(location.search).get('state')?.startsWith('host-') && <Route path="/meet/connected" element={<Owner meet />} />}
              <Route path="/invitations" element={<Invitations />} />
              <Route path="/invitation/:id" element={<Invitations />} />
              <Route path="/unsubscribe" element={<Unsubscribe />} />
              <Route path="/legal/:doc" element={<Legal />} />
              <Route path="/*" element={<SignedIn><Routes><Route element={<Layout />}>
                <Route index element={<Home />} />
                <Route path="welcome" element={<Welcome />} />
                <Route path="my-work" element={<MyWork />} />
                <Route path="tasks" element={<Tasks />} />
                <Route path="tasks/new" element={<CreateLink kind="task" />} />
                <Route path="tasks/:id" element={<TaskDetail />} />
                <Route path="board" element={<Board />} />
                <Route path="plan" element={<Plan />} />
                <Route path="late" element={<Late />} />
                <Route path="projects" element={<Projects />} />
                <Route path="projects/new" element={<CreateLink kind="project" />} />
                <Route path="calendar" element={<Calendar />} />
                <Route path="time" element={<Time />} />
                <Route path="time/review" element={<TimesheetReview />} />
                <Route path="time/review/:id" element={<TimesheetReview />} />
                <Route path="messages" element={<Messages />} />
                <Route path="messages/:id" element={<OldChatLink />} />
                <Route path="meet/connected" element={<MeetConnected />} />
                <Route path="report" element={<Report />} />
                <Route path="assistant" element={<Assistant />} />
                <Route path="notifications" element={<Notifications />} />
                <Route path="files" element={<Files />} />
                <Route path="leave" element={<Leave />} />
                <Route path="settings" element={<Settings />} />
                <Route path="settings/:section" element={<Settings />} />
                <Route path="org" element={<OrgChart />} />
                <Route path="holidays" element={<Holidays />} />
                <Route path="help" element={<Help />} />
                <Route path="*" element={<NotFound />} />
              </Route></Routes></SignedIn>} />
            </Routes>
          </Suspense>
        </AuthProvider>
      </ConfirmProvider></ToastProvider>
    </BrowserRouter></Boundary>
  )
}
