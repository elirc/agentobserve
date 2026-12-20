import { useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { createRoot } from 'react-dom/client'
import {
  Activity,
  AlarmClock,
  Bell,
  Boxes,
  ChartNoAxesCombined,
  ChevronDown,
  ChevronsUpDown,
  Clock3,
  Database,
  FileText,
  FlaskConical,
  GitBranch,
  Layers,
  LayoutDashboard,
  LayoutGrid,
  Menu,
  Network,
  PanelLeft,
  Pause,
  Play,
  Plus,
  RefreshCw,
  Search,
  Settings2,
  Siren,
  SquareStack,
  Target,
  Waypoints,
  X,
} from 'lucide-react'
import '@fontsource-variable/inter'
import './style.css'
import { AppContext, params, request, usePulse } from './api'
import type { Action } from './api'
import type { Raw, State, Overview } from './model'
import { summarize } from './model'
import { OverviewPage, Services, Mark } from './Overview'
import { Explorer, Metrics, Dashboards, ServiceMap } from './Explore'
import { Settings, Slos, Alerts, Incidents, Deployments, Usage, Editor, Notices } from './Manage'
import { Labs } from './Labs'

const groups = [
  [
    'Workspace',
    [
      ['Overview', LayoutGrid],
      ['Dashboards', LayoutDashboard],
      ['Services', Boxes],
      ['Service map', Network],
    ],
  ],
  [
    'Explore',
    [
      ['Logs', FileText],
      ['Metrics', ChartNoAxesCombined],
      ['Traces', Waypoints],
    ],
  ],
  [
    'Operations',
    [
      ['Alerts', AlarmClock],
      ['Incidents', Siren],
      ['SLOs', Target],
      ['Deployments', GitBranch],
    ],
  ],
  ['Learn', [['Incident labs', FlaskConical]]],
  [
    'Admin',
    [
      ['Usage', Database],
      ['Settings', Settings2],
    ],
  ],
] as const
const pages = groups.flatMap(([, items]) => items.map(([name]) => name))
const defaultRoute = { page: 'Overview', service: '', trace: '', query: '' }
function parseRoute() {
  const p = new URLSearchParams(location.hash.slice(1)),
    page = p.get('page') || ''
  return {
    ...defaultRoute,
    ...Object.fromEntries(p),
    page: pages.some((n) => n === page) ? page : 'Overview',
  }
}
function Command() {
  const { data, go } = usePulse(),
    [q, update] = useState('')
  const found = (v: string) => v.toLowerCase().includes(q.toLowerCase())
  return (
    <div className="stack">
      <input
        autoFocus
        placeholder="Search pages, services, trace IDs or log text…"
        value={q}
        onChange={(e) => update(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === 'Enter' && q)
            q.match(/^[0-9a-f]{32}$/i) ? go('Traces', '', q) : go('Logs', '', '', q)
        }}
      />
      {q && (
        <button className="item" onClick={() => go('Logs', '', '', q)}>
          <Search size={15} />
          Search logs for “{q}”
        </button>
      )}
      {pages.filter(found).map((name) => (
        <button key={name} className="item" onClick={() => go(name)}>
          {name}
        </button>
      ))}
      {data.services
        .filter((s) => found(s.name))
        .map((s) => (
          <button className="item" key={s.name} onClick={() => go('Services', s.name)}>
            <Mark name={s.name} />
            {s.name}
          </button>
        ))}
    </div>
  )
}
function Switcher({ change }: { change: (id: string) => void }) {
  const { state, modal } = usePulse()
  return (
    <div className="stack">
      {state.orgs.map((o) => (
        <div key={o.id}>
          <h2>{o.name}</h2>
          {state.projects
            .filter((p) => p.org === o.id)
            .map((p) => (
              <button key={p.id} className="item" onClick={() => change(p.id)}>
                <SquareStack size={16} />
                <b className="grow">{p.name}</b>
                <small>{p.id}</small>
              </button>
            ))}
        </div>
      ))}
      <div className="row wrap">
        <button className="btn" onClick={() => modal('New project', <Editor op="project" />)}>
          <Plus size={15} />
          Project
        </button>
        <button className="btn" onClick={() => modal('New organization', <Editor op="org" />)}>
          <Plus size={15} />
          Organization
        </button>
      </div>
    </div>
  )
}
function Page({ page }: { page: string }) {
  const { trace } = usePulse()
  switch (page) {
    case 'Services':
      return <Services />
    case 'Service map':
      return <ServiceMap />
    case 'Metrics':
      return trace ? <Explorer kind="metric" /> : <Metrics />
    case 'Logs':
      return <Explorer kind="log" />
    case 'Traces':
      return <Explorer kind="span" />
    case 'Dashboards':
      return <Dashboards />
    case 'Alerts':
      return <Alerts />
    case 'Incidents':
      return <Incidents />
    case 'SLOs':
      return <Slos />
    case 'Deployments':
      return <Deployments />
    case 'Incident labs':
      return <Labs />
    case 'Settings':
      return <Settings />
    case 'Usage':
      return <Usage />
    default:
      return <OverviewPage />
  }
}
type View = { state: State; data: Overview; until: number; stamp: number }
function App() {
  const [project, setProject] = useState(localStorage.pulseProject || 'prod')
  const [route, navigate] = useState(parseRoute)
  const { page, service, trace, query } = route
  const [range, setRange] = useState(60),
    [live, play] = useState(true),
    [tick, setTick] = useState(0)
  const [view, render] = useState<View>(),
    [busy, spin] = useState(false),
    [failed, fail] = useState('')
  const [dialog, show] = useState<{ title: string; body: ReactNode }>()
  const [message, toast] = useState(''),
    [sidebar, panel] = useState(false)
  const timer = useRef<number>(0),
    end = useRef(0)
  function notify(msg: string) {
    toast(msg)
    clearTimeout(timer.current)
    timer.current = window.setTimeout(() => toast(''), 4200)
  }
  function reload() {
    setTick((v) => v + 1)
  }
  function modal(title: string, body: ReactNode) {
    show({ title, body })
  }
  function close() {
    show(undefined)
  }
  function go(page: string, service = '', trace = '', query = '') {
    const next = { page, service, trace, query }
    location.hash = params(Object.fromEntries(Object.entries(next).filter(([, v]) => !!v)))
    navigate(next)
    close()
    panel(false)
    window.scrollTo(0, 0)
  }
  function change(id: string) {
    localStorage.pulseProject = id
    setProject(id)
    render(undefined)
    fail('')
    reload()
    go('Overview')
  }
  async function run(input: Action, switchTo = false) {
    try {
      const result = await request<{ id: string }>('action', { ...input, project })
      close()
      notify('Changes saved')
      if (switchTo) change(result.id)
      else reload()
      return true
    } catch (e) {
      notify((e as Error).message)
      return false
    }
  }
  useEffect(() => {
    const keys = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        close()
        panel(false)
      }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault()
        modal('Quick search', <Command />)
      }
    }
    const history = () => {
      navigate(parseRoute())
      close()
      window.scrollTo(0, 0)
    }
    window.addEventListener('keydown', keys)
    window.addEventListener('hashchange', history)
    return () => {
      window.removeEventListener('keydown', keys)
      window.removeEventListener('hashchange', history)
    }
  }, [])
  useEffect(() => {
    if (!live) return
    const timer = setInterval(() => {
      if (!document.hidden) reload()
    }, 30000)
    return () => clearInterval(timer)
  }, [live])
  useEffect(() => {
    let active = true
    spin(true)
    async function load() {
      const state = await request<State>('state?' + params({ project }))
      if (!active) return
      if (live || !end.current) end.current = state.now
      const until = end.current
      const raw = await request<Raw>(
        'overview?' + params({ project, from: until - range * 60000, to: until }),
      )
      if (!active) return
      render({ state, data: summarize(raw), until, stamp: tick })
      fail('')
    }
    load()
      .catch((e) => {
        if (active) fail(e.message)
      })
      .finally(() => {
        if (active) spin(false)
      })
    return () => {
      active = false
    }
  }, [project, tick, range, live])
  if (!view || failed === 'Sign in')
    return (
      <div className="loading">
        <img src="/pulse.svg" width="40" />
        <h2>{failed || 'Loading Pulse…'}</h2>
        {failed === 'Sign in' ? (
          <form
            className="stack"
            onSubmit={(e) => {
              e.preventDefault()
              sessionStorage.pulseToken = String(new FormData(e.currentTarget).get('token'))
              reload()
            }}
          >
            <label>
              Workspace token
              <input required name="token" type="password" />
            </label>
            <button className="btn primary">Continue</button>
          </form>
        ) : (
          failed && (
            <button className="btn" onClick={() => change('prod')}>
              Retry with default project
            </button>
          )
        )}
      </div>
    )
  const { state, data, until, stamp } = view,
    p = state.project,
    org = state.orgs.find((o) => o.id === p.org)
  const active = p.incidents.filter((i) => i.status !== 'Resolved').length
  const switcher = () => modal('Switch project', <Switcher change={change} />)
  const nowTitle =
    page === 'Overview' ? 'System overview' : page === 'SLOs' ? 'Service-level objectives' : page
  const hasRange = [
    'Overview',
    'Services',
    'Service map',
    'Logs',
    'Metrics',
    'Traces',
    'Dashboards',
    'Deployments',
  ].includes(page)
  return (
    <AppContext.Provider
      value={{
        state,
        data,
        window: range,
        until,
        stamp,
        service,
        trace,
        query,
        go,
        run,
        reload,
        modal,
        close,
        notify,
      }}
    >
      <div className={'app ' + (sidebar ? 'toggle' : '')}>
        {sidebar && <button aria-label="Close navigation" className="veil" onClick={() => panel(false)} />}
        <aside>
          <button className="brand" onClick={() => go('Overview')}>
            <img src="/pulse.svg" alt="" width="31" />
            Pulse
          </button>
          <button className="workspace" onClick={switcher}>
            <span>
              <Layers size={16} />
            </span>
            <b>{org?.name}</b>
            <ChevronsUpDown size={14} />
          </button>
          <nav>
            {groups.map(([group, items]) => (
              <div className={'navgroup ' + group} key={group}>
                {group !== 'Admin' && <div className="caption">{group}</div>}
                {items.map(([name, Icon]) => (
                  <button
                    key={name}
                    aria-current={page === name ? 'page' : undefined}
                    className={page === name ? 'active' : ''}
                    onClick={() => go(name)}
                  >
                    <Icon size={17} />
                    {name}
                    {name === 'Incidents' && !!active && <span className="counter">{active}</span>}
                  </button>
                ))}
              </div>
            ))}
          </nav>
          <button className="profile" onClick={() => go('Settings')}>
            <span className="avatar">AM</span>
            <span>
              <b>Alex Morgan</b>
              <small>Workspace admin</small>
            </span>
            <ChevronsUpDown size={14} />
          </button>
        </aside>
        <div className="main">
          <header>
            <button className="icon" aria-label="Toggle navigation" onClick={() => panel(!sidebar)}>
              <PanelLeft size={17} />
            </button>
            <span className="separator" />
            <button className="crumb" onClick={switcher}>
              <SquareStack size={16} />
              {p.name}
              <ChevronDown size={13} />
            </button>
            <span className="slash">/</span>
            <span className="current">{page}</span>
            <div className="grow" />
            <button className="quick" onClick={() => modal('Quick search', <Command />)}>
              <Search size={15} />
              <span>Search…</span>
              <kbd>Ctrl K</kbd>
            </button>
            <span className="separator" />
            <button
              aria-label="Notifications"
              className="icon bell"
              onClick={() => modal('Notifications', <Notices />)}
            >
              <Bell size={18} />
              {!!p.notices.length && <i />}
            </button>
          </header>
          <main>
            <div className="heading">
              <div className="row">
                <h1>{nowTitle}</h1>
                {hasRange && (
                  <button
                    className={'live ' + (!live ? 'paused' : '')}
                    title={live ? 'Pause automatic refresh' : 'Resume automatic refresh'}
                    onClick={() => play(!live)}
                  >
                    <i />
                    {live ? 'Live' : 'Paused'}
                  </button>
                )}
              </div>
              {hasRange && (
                <div className="row toolbar">
                  <div className="range">
                    <Clock3 size={15} />
                    <select
                      aria-label="Time range"
                      value={range}
                      onChange={(e) => setRange(Number(e.target.value))}
                    >
                      {[
                        [15, '15 minutes'],
                        [30, '30 minutes'],
                        [60, '1 hour'],
                        [120, '2 hours'],
                        [360, '6 hours'],
                        [1440, '24 hours'],
                      ].map(([n, title]) => (
                        <option key={n} value={n}>
                          Last {title}
                        </option>
                      ))}
                    </select>
                    <ChevronDown size={14} />
                  </div>
                  <button
                    className="btn"
                    aria-label="Refresh"
                    title="Refresh now"
                    onClick={() => {
                      end.current = 0
                      reload()
                    }}
                  >
                    <RefreshCw className={busy ? 'spin' : ''} size={15} />
                  </button>
                </div>
              )}
            </div>
            {service && (
              <button className="btn" onClick={() => go(page)}>
                {service} ×
              </button>
            )}
            {failed && (
              <p className="bad" role="alert">
                Update failed · {failed}
              </p>
            )}
            {data.truncated && hasRange && (
              <p className="warning" role="status">
                The overview reached its result limit. Narrow the window to include all series.
              </p>
            )}
            <div key={project + JSON.stringify(route)} className="content">
              <Page page={page} />
            </div>
            <footer>
              <Activity size={13} />
              {state.seed && p.id === 'prod' ? 'Synthetic telemetry enabled' : 'OTLP/HTTP'} ·{' '}
              {state.cluster ? 'Cluster' : 'Local workspace'} · Updated{' '}
              {new Date(state.now).toLocaleTimeString()}
              {hasRange && data.partial && ' · Partial intervals at window edges · Gaps mean no samples'}
            </footer>
          </main>
        </div>
        {dialog && (
          <div
            className="overlay"
            onMouseDown={(e) => {
              if (e.target === e.currentTarget) close()
            }}
          >
            <section className="dialog" role="dialog" aria-modal aria-label={dialog.title}>
              <div className="section-heading">
                <h2>{dialog.title}</h2>
                <button className="icon" aria-label="Close" onClick={close}>
                  <X size={18} />
                </button>
              </div>
              {dialog.body}
            </section>
          </div>
        )}
        {message && (
          <div className="toast" role="status">
            {message}
          </div>
        )}
      </div>
    </AppContext.Provider>
  )
}
createRoot(document.getElementById('root')!).render(<App />)
