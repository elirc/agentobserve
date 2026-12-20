import { useState } from 'react'
import {
  Activity,
  AlertTriangle,
  ArrowDownRight,
  ArrowRight,
  ArrowUpRight,
  Box,
  Boxes,
  ChevronRight,
  Cpu,
  CreditCard,
  Globe,
  Info,
  Mail,
  Package,
  Search,
  ShoppingBag,
  ShoppingCart,
  Timer,
  User,
  Waypoints,
} from 'lucide-react'
import { Badge, Empty, usePulse } from './api'
import { Chart, Spark } from './charts'
import { ago, mean, number, total } from './model'
import type { Point, Service } from './model'

export function Mark({ name }: { name: string }) {
  const match = [
    ['api', Globe, '#4865df'],
    ['checkout', ShoppingCart, '#8a54d4'],
    ['payment', CreditCard, '#039b79'],
    ['user', User, '#ed813a'],
    ['inventory', Boxes, '#3279ba'],
    ['order', ShoppingBag, '#dd5a82'],
    ['notification', Mail, '#7552de'],
    ['search', Search, '#247dd9'],
    ['cart', ShoppingCart, '#8a54d4'],
    ['shipping', Package, '#c88600'],
    ['auth', Waypoints, '#ca625c'],
  ] as const
  const [, Icon, color] = match.find(([id]) => name.includes(id)) ?? ['', Box, '#5063ee']
  return (
    <span className="mark" style={{ color, background: color + '13' }}>
      <Icon size={16} />
    </span>
  )
}
function Cards() {
  const { data, go } = usePulse()
  const cards = [
    ['rate', 'Throughput', Activity, 'req/s', '#5269f0', 'Total requests per second across services'],
    ['latency', 'P95 latency', Timer, 'ms', '#a16be9', 'Mean of the slowest service p95 in each interval'],
    [
      'errors',
      'Error rate',
      AlertTriangle,
      '%',
      '#ef6955',
      'Average percentage of failed requests per interval',
    ],
    ['cpu', 'CPU usage', Cpu, '%', '#0cad91', 'Average reported process CPU usage'],
  ] as const
  if (!data.series.length) return <Empty />
  return (
    <div className="kpis">
      {cards.map(([key, label, Icon, unit, color, title]) => {
        const values = data.series.map((p) => p[key]),
          half = Math.floor(values.length / 2)
        const a = mean(values.slice(0, half)),
          b = mean(values.slice(half)),
          diff = a ? ((b - a) / a) * 100 : NaN,
          up = diff >= 0
        const Direction = up ? ArrowUpRight : ArrowDownRight
        return (
          <button
            className="card kpi"
            key={key}
            title={title + ' · change compares the two halves of this window'}
            onClick={() =>
              go(
                'Metrics',
                '',
                '',
                {
                  rate: 'http.requests',
                  latency: 'http.duration.p95',
                  errors: 'http.errors',
                  cpu: 'process.cpu',
                }[key],
              )
            }
          >
            <div className="klabel">
              <Icon size={16} style={{ color }} />
              {label}
            </div>
            <strong>
              {key === 'errors' && Number.isFinite(mean(values))
                ? mean(values).toFixed(2)
                : number(mean(values), key === 'cpu' ? 1 : 0)}
              <small>{values.some(Number.isFinite) ? unit : 'No data'}</small>
            </strong>
            <div className="delta">
              {!Number.isFinite(diff) ? (
                'No comparison'
              ) : diff === 0 ? (
                'Unchanged'
              ) : (
                <>
                  <span className={up === (key === 'rate') ? 'good' : 'bad'}>
                    <Direction size={14} />
                    {number(Math.abs(diff), 1)}%
                  </span>{' '}
                  vs prior
                </>
              )}
            </div>
            <Spark
              color={color}
              values={values.filter((_, i) => i % Math.max(1, Math.floor(values.length / 32)) === 0)}
            />
          </button>
        )
      })}
    </div>
  )
}

function Health({ setFilter }: { setFilter: (s: string) => void }) {
  const { data } = usePulse(),
    n = data.services.length
  let offset = 0
  const groups = [
    ['Healthy', '#1abc8b'],
    ['Degraded', '#f7ae36'],
    ['Critical', '#f16462'],
    ['No data', '#a5acba'],
  ].map(([name, color]) => {
    const count = data.services.filter((s) => s.health === name).length,
      start = offset
    offset += (count / (n || 1)) * 100
    return { name, color, count, start }
  })
  return (
    <section className="card health">
      <div className="section-heading">
        <h2>Service health</h2>
        <span title="Critical at ≥2% errors or ≥350 ms p95. Degraded at ≥0.5% errors or ≥200 ms p95.">
          <Info size={15} />
        </span>
      </div>
      <div className="ringArea">
        <div className="ring">
          <svg viewBox="0 0 120 120">
            <circle cx="60" cy="60" r="51" stroke="#f1f2f5" strokeWidth="13" fill="none" />
            {groups.map(
              (g) =>
                g.count > 0 && (
                  <circle
                    key={g.name}
                    pathLength="100"
                    cx="60"
                    cy="60"
                    r="51"
                    strokeWidth="13"
                    fill="none"
                    stroke={g.color}
                    strokeDasharray={
                      Math.max(0.4, (g.count / n) * 100 - (n === g.count ? 0 : 0.8)) + ' 100'
                    }
                    strokeDashoffset={-g.start}
                    transform="rotate(-90 60 60)"
                  />
                ),
            )}
          </svg>
          <strong>
            {n}
            <small>Services</small>
          </strong>
        </div>
      </div>
      <div className="statuses">
        {groups
          .filter((g) => g.count || g.name !== 'No data')
          .map((g) => (
            <button key={g.name} onClick={() => setFilter(g.name)}>
              <i style={{ background: g.color }} />
              {g.name}
              <b>{g.count}</b>
            </button>
          ))}
      </div>
    </section>
  )
}

function Traffic() {
  const { data, state } = usePulse()
  const [key, set] = useState<keyof Point>('rate'),
    [mode, modeSet] = useState('By service')
  const list = data.services.slice(0, 4),
    others = data.services.slice(4)
  const lines =
    mode === 'Total'
      ? [{ name: 'All services', values: data.series.map((s) => s[key]) }]
      : list.map((s) => ({ name: s.name, values: s.series.map((p) => p[key]) }))
  if (others.length && mode !== 'Total')
    lines.push({
      name: 'Other',
      values: data.times.map((_, i) =>
        key === 'rate'
          ? total(others.map((s) => s.series[i][key]))
          : mean(others.map((s) => s.series[i][key])),
      ),
    })
  return (
    <section className="card traffic">
      <div className="section-heading">
        <select
          aria-label="Chart metric"
          className="plainselect"
          value={key}
          onChange={(e) => set(e.target.value as keyof Point)}
        >
          <option value="rate">Request throughput</option>
          <option value="latency">P95 latency</option>
          <option value="errors">Error rate</option>
          <option value="cpu">CPU usage</option>
        </select>
        <select aria-label="Chart grouping" value={mode} onChange={(e) => modeSet(e.target.value)}>
          <option>By service</option>
          <option>Total</option>
        </select>
      </div>
      <Chart
        times={data.times}
        lines={lines}
        unit={key === 'rate' ? 'req/s' : key === 'latency' ? 'ms' : '%'}
        stack={key === 'rate' && mode === 'By service'}
        markers={mode === 'Total' ? state.project.deploys : []}
      />
    </section>
  )
}

export function ServiceList({
  short = false,
  filter = '',
  setFilter = () => {},
}: {
  short?: boolean
  filter?: string
  setFilter?: (s: string) => void
}) {
  const { data, state, go } = usePulse()
  const [q, set] = useState(''),
    [sort, sortBy] = useState<keyof Service>('rate'),
    [reverse, flip] = useState(false)
  const rows = data.services
    .filter((s) => (!filter || s.health === filter) && s.name.toLowerCase().includes(q.toLowerCase()))
    .sort(
      (a, b) =>
        (reverse ? -1 : 1) *
        (typeof a[sort] === 'number'
          ? (Number(b[sort]) || 0) - (Number(a[sort]) || 0)
          : String(a[sort]).localeCompare(String(b[sort]))),
    )
  const cols = [
    ['name', 'Service'],
    ['health', 'Status'],
    ['rate', 'Throughput'],
    ['latency', 'P95 latency'],
    ['errors', 'Error rate'],
    ['cpu', 'CPU usage'],
  ] as const
  return (
    <section id="inventory" className="card inventory">
      <div className="section-heading">
        <h2>
          {short ? 'Top services' : 'Service inventory'} <span className="count">{rows.length}</span>
        </h2>
        <div className="row">
          {filter && (
            <button className="btn" onClick={() => setFilter('')}>
              {filter} ×
            </button>
          )}
          {short ? (
            <button className="link" onClick={() => go('Services')}>
              View all services <ArrowRight size={14} />
            </button>
          ) : (
            <input
              type="search"
              placeholder="Filter services"
              value={q}
              onChange={(e) => set(e.target.value)}
            />
          )}
        </div>
      </div>
      <div className="scroll">
        <table>
          <thead>
            <tr>
              {cols.map(([field, label]) => (
                <th key={field}>
                  <button
                    onClick={() => {
                      flip(field === sort ? !reverse : false)
                      sortBy(field)
                    }}
                  >
                    {label} {sort === field ? (reverse ? '↑' : '↓') : ''}
                  </button>
                </th>
              ))}
              <th>Last deploy</th>
              <th />
            </tr>
          </thead>
          <tbody>
            {rows.slice(0, short ? 6 : undefined).map((s) => {
              const deployment = state.project.deploys.find((d) => d.service === s.name)
              return (
                <tr
                  tabIndex={0}
                  key={s.name}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') go('Services', s.name)
                  }}
                  onClick={() => go('Services', s.name)}
                >
                  <td>
                    <b className="row">
                      <Mark name={s.name} />
                      {s.name}
                    </b>
                  </td>
                  <td>
                    <Badge text={s.health} />
                  </td>
                  <td>
                    {number(s.rate, 1)} {Number.isFinite(s.rate) && <small>req/s</small>}
                  </td>
                  <td>
                    {number(s.latency)} {Number.isFinite(s.latency) && <small>ms</small>}
                  </td>
                  <td className={s.errors >= 2 ? 'bad' : ''}>
                    {Number.isFinite(s.errors) ? s.errors.toFixed(2) + '%' : '—'}
                  </td>
                  <td>
                    <div className="row">
                      {Number.isFinite(s.cpu) ? (
                        <>
                          <progress max="100" value={s.cpu} />
                          {number(s.cpu)}%
                        </>
                      ) : (
                        '—'
                      )}
                    </div>
                  </td>
                  <td>{deployment ? ago(deployment.ts) : '—'}</td>
                  <td>
                    <ChevronRight size={15} />
                  </td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>
      {!rows.length && <Empty />}
    </section>
  )
}
export function Services() {
  const { service, go, data, state } = usePulse(),
    s = data.services.find((s) => s.name === service)
  if (!s) return <ServiceList />
  return (
    <>
      <section className="card pad">
        <div className="section-heading">
          <h2>
            <Mark name={s.name} />
            {s.name} <Badge text={s.health} />
          </h2>
          <div className="row">
            {['Logs', 'Metrics', 'Traces', 'Deployments'].map((n) => (
              <button key={n} className="btn" onClick={() => go(n, s.name)}>
                {n}
              </button>
            ))}
          </div>
        </div>
      </section>
      <div className="grid2">
        {(
          [
            ['Throughput · req/s', 'rate'],
            ['P95 latency · ms', 'latency'],
            ['Error rate · %', 'errors'],
            ['CPU usage · %', 'cpu'],
          ] as const
        ).map(([label, key], i) => (
          <section key={key} className="card">
            <h2>{label}</h2>
            <Chart
              times={data.times}
              lines={[
                {
                  name: s.name,
                  values: s.series.map((p) => p[key]),
                  color: ['#5269f0', '#a16be9', '#ef6955', '#0cad91'][i],
                },
              ]}
              markers={state.project.deploys.filter((d) => d.service === service)}
            />
          </section>
        ))}
      </div>
    </>
  )
}
export function OverviewPage() {
  const { data, go } = usePulse()
  const [filter, set] = useState('')
  if (!data.services.length)
    return (
      <section className="card welcome">
        <span className="setup-mark">
          <Activity size={24} />
        </span>
        <h2>No metrics or spans in this window</h2>
        <p>
          Choose a wider range, connect an OTLP exporter or use the recorded incident labs to start
          investigating.
        </p>
        <div className="row wrap">
          <button className="btn primary" onClick={() => go('Settings')}>
            Connect telemetry
          </button>
          <button className="btn" onClick={() => go('Logs')}>
            Search logs
          </button>
          <button className="btn" onClick={() => go('Incident labs')}>
            Explore labs
          </button>
        </div>
      </section>
    )
  return (
    <>
      <Cards />
      <div className="overview-grid">
        <Traffic />
        <Health
          setFilter={(s) => {
            set(s)
            document.querySelector('#inventory')?.scrollIntoView({ behavior: 'smooth' })
          }}
        />
      </div>
      <ServiceList short filter={filter} setFilter={set} />
    </>
  )
}
