import { useEffect, useMemo, useState } from 'react'
import { ArrowRight, ChartNoAxesCombined, Plus, Search, Trash2 } from 'lucide-react'
import { Badge, Empty, useData, usePulse } from './api'
import { edges, number, sum, time, timeBins, when } from './model'
import type { Board, Bucket, Sample, Stat } from './model'
import { Chart, colors } from './charts'
import { Mark } from './Overview'

function Detail({ sample: s }: { sample: Sample }) {
  const { go } = usePulse()
  return (
    <div className="stack">
      <div className="row">
        <Badge text={s.severity} />
        <b>{s.service}</b>
        {when(s.ts)}
      </div>
      <pre>{s.message || s.name + ' · ' + number(s.value, 4)}</pre>
      <dl>
        {Object.entries({
          operation: s.name,
          trace: s.traceId,
          span: s.spanId,
          parent: s.parentId,
          ...s.tags,
        })
          .filter(([, v]) => v)
          .map(([k, v]) => (
            <div key={k}>
              <dt>{k}</dt>
              <dd>{v}</dd>
            </div>
          ))}
      </dl>
      <div className="row">
        {s.traceId &&
          ['Traces', 'Logs', 'Metrics'].map((p) => (
            <button key={p} className="btn" onClick={() => go(p, '', s.traceId)}>
              {p} <ArrowRight size={14} />
            </button>
          ))}
        <button className="btn" onClick={() => go('Services', s.service)}>
          Service
        </button>
      </div>
    </div>
  )
}
function Waterfall({ rows }: { rows: Sample[] }) {
  const { modal } = usePulse()
  const sorted = rows.slice().sort((a, b) => a.ts - b.ts || b.value - a.value)
  const start = sorted[0].ts,
    duration = Math.max(1, ...rows.map((r) => r.ts + r.value - start))
  const depth = (s: Sample, i = 0): number => {
    const parent = rows.find((r) => r.spanId === s.parentId && s.parentId)
    return parent && i < 6 ? depth(parent, i + 1) : i
  }
  return (
    <section className="card">
      <h2>
        Span waterfall <span className="count">{rows.length}</span>
      </h2>
      <div className="scroll">
        {sorted.map((r, i) => (
          <button className="water" key={i} onClick={() => modal('Span details', <Detail sample={r} />)}>
            <div style={{ paddingLeft: depth(r) * 16 }}>
              <b>{r.service}</b>
              <small>{r.name}</small>
            </div>
            <div className="track">
              <i
                style={{
                  background: r.severity === 'ERROR' ? '#ef615d' : colors[i % colors.length],
                  left: ((r.ts - start) * 100) / duration + '%',
                  width: (r.value * 100) / duration + '%',
                }}
              />
            </div>
            {number(r.value, 2)} ms
          </button>
        ))}
      </div>
    </section>
  )
}

export function Explorer({
  kind,
  initialService,
  name = '',
}: {
  kind: string
  initialService?: string
  name?: string
}) {
  const { go, trace, service, data, query, modal } = usePulse()
  const initialQuery = initialService === undefined ? query : ''
  const [text, setText] = useState(initialQuery),
    [q, setQ] = useState(initialQuery),
    [svc, setService] = useState(initialService ?? service),
    [severity, setSeverity] = useState('')
  const { value: rows, error } = useData<Sample[]>('search', {
    kind,
    service: svc,
    name,
    traceId: trace,
    text: q,
    severity,
    limit: 500,
  })
  const [offset, move] = useState(0)
  useEffect(() => move(0), [svc, trace, q, severity, kind])
  const start = rows && rows.length > offset ? offset : 0
  const page = kind === 'span' ? 'Traces' : kind === 'log' ? 'Logs' : 'Metrics'
  return (
    <>
      <form
        className="card controls"
        onSubmit={(e) => {
          e.preventDefault()
          setQ(text)
        }}
      >
        <div className="searchfield">
          <Search size={16} />
          <input
            type="search"
            value={text}
            onChange={(e) => setText(e.target.value)}
            placeholder="Search text or attributes…"
          />
        </div>
        <select aria-label="Service" value={svc} onChange={(e) => setService(e.target.value)}>
          <option value="">All services</option>
          {data.services.map((s) => (
            <option key={s.name}>{s.name}</option>
          ))}
        </select>
        <select aria-label="Severity" value={severity} onChange={(e) => setSeverity(e.target.value)}>
          <option value="">All levels</option>
          {['ERROR', 'WARN', 'INFO', 'DEBUG'].map((l) => (
            <option key={l}>{l}</option>
          ))}
        </select>
        <button className="btn primary">Search</button>
      </form>
      {trace && (
        <div className="row wrap">
          <button className="btn" onClick={() => go(page)}>
            Trace {trace} ×
          </button>
          {['Logs', 'Metrics', 'Traces']
            .filter((p) => p !== page)
            .map((p) => (
              <button key={p} className="link" onClick={() => go(p, '', trace)}>
                {p}
                <ArrowRight size={14} />
              </button>
            ))}
        </div>
      )}
      {kind === 'span' && trace && !!rows?.length && <Waterfall rows={rows} />}
      <section className="card">
        <div className="section-heading">
          <h2>
            {kind === 'span' ? 'Spans' : kind === 'metric' ? 'Metric samples' : 'Log stream'}{' '}
            <span className="count">{rows?.length ?? 0}</span>
          </h2>
          {rows && rows.length > 50 ? (
            <div className="row">
              <small>
                {start + 1}–{Math.min(start + 50, rows.length)} of {rows.length} · local time
              </small>
              <button className="btn" disabled={!start} onClick={() => move(start - 50)}>
                Previous
              </button>
              <button className="btn" disabled={start + 50 >= rows.length} onClick={() => move(start + 50)}>
                Next
              </button>
            </div>
          ) : (
            <small>Latest 500 · local time</small>
          )}
        </div>
        {!rows?.length ? (
          <Empty>{error ?? (!rows ? 'Loading…' : undefined)}</Empty>
        ) : (
          <div className="scroll">
            <table>
              <thead>
                <tr>
                  <th>Timestamp</th>
                  <th>Level</th>
                  <th>Service</th>
                  <th>{kind === 'log' ? 'Message' : 'Name'}</th>
                  {kind !== 'log' && <th>Value</th>}
                  <th>Trace</th>
                </tr>
              </thead>
              <tbody>
                {rows.slice(start, start + 50).map((r, i) => (
                  <tr
                    key={i}
                    onClick={() =>
                      kind === 'span' && !trace && r.traceId
                        ? go('Traces', '', r.traceId)
                        : modal('Event details', <Detail sample={r} />)
                    }
                  >
                    <td className="mono" title={when(r.ts)}>
                      {time(r.ts, true)}.{String(r.ts % 1000).padStart(3, '0')}
                    </td>
                    <td>
                      <Badge text={r.severity} />
                    </td>
                    <td>{r.service}</td>
                    <td className="message">{kind === 'log' ? r.message : r.name}</td>
                    {kind !== 'log' && (
                      <td>
                        {number(r.value, 3)}
                        {kind === 'span' ? ' ms' : ''}
                      </td>
                    )}
                    <td>
                      {r.traceId && (
                        <button
                          className="link mono"
                          onClick={(e) => {
                            e.stopPropagation()
                            go('Traces', '', r.traceId)
                          }}
                        >
                          {r.traceId.slice(0, 9)}…
                        </button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </>
  )
}

function QueryPlot({ board: b }: { board: Board }) {
  const { data, state, until, window } = usePulse()
  const { value: rows, error } = useData<Bucket[]>('aggregate', {
    kind: b.kind,
    name: b.metric,
    service: b.service,
    step: data.step,
    limit: 5000,
  })
  if (!rows?.length) return <Empty>{error ?? (!rows ? 'Loading…' : undefined)}</Empty>
  const times = timeBins(rows, data.step, until - window * 60000, until)
  const names = [...new Set(rows.map((r) => r.service))].sort()
  const lines = names.slice(0, 8).map((name) => {
    const map = new Map<number, Bucket[]>()
    for (const r of rows.filter((r) => r.service === name)) map.set(r.ts, [...(map.get(r.ts) ?? []), r])
    return {
      name,
      values: times.map((t) => {
        const values = map.get(t) ?? []
        if (!values.length) return NaN
        if (b.stat === 'p95' || b.stat === 'max')
          return values.length ? Math.max(...values.map((v) => v[b.stat])) : 0
        if (b.stat === 'mean') return sum(values.map((v) => v.sum)) / (sum(values.map((v) => v.count)) || 1)
        return sum(values.map((v) => v[b.stat]))
      }),
    }
  })
  return (
    <>
      <Chart
        lines={lines}
        times={times}
        markers={state.project.deploys.filter((d) => !b.service || d.service === b.service)}
      />
      {(rows.length === 5000 || names.length > 8) && (
        <p>Showing up to 8 services and 5,000 buckets. Narrow your query.</p>
      )}
    </>
  )
}

function SavePanel({ panel }: { panel: Board }) {
  const { run, state } = usePulse()
  return (
    <form
      className="stack"
      onSubmit={(e) => {
        e.preventDefault()
        const f = new FormData(e.currentTarget)
        void run({ ...panel, op: 'board', name: String(f.get('name')), group: String(f.get('group')) })
      }}
    >
      <label>
        Dashboard
        <input required name="group" list="groups" defaultValue={panel.group || 'My dashboard'} />
      </label>
      <datalist id="groups">
        {[...new Set(state.project.boards.map((b) => b.group))].map((g) => (
          <option key={g}>{g}</option>
        ))}
      </datalist>
      <label>
        Panel title
        <input required name="name" defaultValue={panel.metric || panel.kind + ' ' + panel.stat} />
      </label>
      <button className="btn primary">Save panel</button>
    </form>
  )
}
export function Metrics() {
  const { data, service, query, modal, go } = usePulse()
  const [kind, setKind] = useState('metric'),
    [svc, setService] = useState(service),
    [metric, setMetric] = useState(query || data.names[0] || ''),
    [stat, setStat] = useState<Stat>('mean')
  const panel = { kind, service: svc, metric, stat, id: '', name: '', group: '' }
  return (
    <>
      <section className="card">
        <div className="section-heading">
          <h2>
            <ChartNoAxesCombined size={18} />
            Query builder
          </h2>
          <button
            className="btn primary"
            onClick={() => modal('Save to dashboard', <SavePanel panel={panel} />)}
          >
            <Plus size={15} />
            Save panel
          </button>
        </div>
        <div className="controls">
          <label>
            Signal
            <select
              value={kind}
              onChange={(e) => {
                const k = e.target.value
                setKind(k)
                setMetric(k === 'metric' ? data.names[0] || '' : '')
                setStat(k === 'metric' ? 'mean' : 'count')
              }}
            >
              <option value="metric">Metrics</option>
              <option value="span">Spans</option>
              <option value="log">Logs</option>
            </select>
          </label>
          <label>
            Name
            <input
              placeholder="All names"
              list="metrics"
              value={metric}
              onChange={(e) => setMetric(e.target.value)}
            />
          </label>
          <datalist id="metrics">
            {data.names.map((n) => (
              <option key={n}>{n}</option>
            ))}
          </datalist>
          <label>
            Aggregation
            <select value={stat} onChange={(e) => setStat(e.target.value as Stat)}>
              {['count', 'errors', 'mean', 'max', 'sum', 'p95'].map((o) => (
                <option key={o}>{o}</option>
              ))}
            </select>
          </label>
          <label>
            Service
            <select value={svc} onChange={(e) => setService(e.target.value)}>
              <option value="">All services</option>
              {data.services.map((s) => (
                <option key={s.name}>{s.name}</option>
              ))}
            </select>
          </label>
        </div>
        <QueryPlot board={panel} />
      </section>
      <div className="row">
        <small>
          {data.step / 60000} min buckets · D marks a deployment · P95 uses the largest operation percentile
        </small>
        <button className="link" onClick={() => go('Dashboards')}>
          Dashboards <ArrowRight size={14} />
        </button>
      </div>
      <Explorer key={svc + kind + metric} kind={kind} initialService={svc} name={metric} />
    </>
  )
}
export function Dashboards() {
  const { state, run, go } = usePulse()
  const groups = [...new Set(state.project.boards.map((b) => b.group))]
  const [group, set] = useState(groups[0])
  const current = groups.includes(group) ? group : groups[0]
  return (
    <>
      <div className="section-heading">
        <div className="row wrap">
          {groups.map((g) => (
            <button className={'btn ' + (g === current ? 'selected' : '')} key={g} onClick={() => set(g)}>
              {g}
            </button>
          ))}
        </div>
        <button className="btn primary" onClick={() => go('Metrics')}>
          <Plus size={16} />
          Add panel
        </button>
      </div>
      {!groups.length && <Empty>Use the query builder to create a dashboard.</Empty>}
      <div className="grid2">
        {state.project.boards
          .filter((b) => b.group === current)
          .map((b) => (
            <section className="card" key={b.id}>
              <div className="section-heading">
                <h2>{b.name}</h2>
                <button
                  className="icon"
                  aria-label="Delete panel"
                  onClick={() => {
                    if (confirm('Remove this dashboard panel?')) void run({ op: 'removeBoard', id: b.id })
                  }}
                >
                  <Trash2 size={15} />
                </button>
              </div>
              <small>
                {b.stat} · {b.metric || b.kind} · {b.service || 'all services'}
              </small>
              <QueryPlot board={b} />
            </section>
          ))}
      </div>
    </>
  )
}

export function ServiceMap() {
  const { go } = usePulse()
  const { value, error } = useData<Sample[]>('search', { kind: 'span', limit: 2000 })
  const links = useMemo(() => edges(value ?? []), [value])
  const names = [...new Set(links.flatMap((l) => [l.source, l.target]))].slice(0, 48)
  const cols = new Map<string, number>()
  function column(name: string, seen = new Set<string>()): number {
    if (seen.has(name) || seen.size > 6) return 0
    if (cols.has(name)) return cols.get(name)!
    seen.add(name)
    const level = Math.max(
      0,
      ...links
        .filter((l) => l.target === name && names.includes(l.source))
        .map((l) => column(l.source, new Set(seen)) + 1),
    )
    cols.set(name, level)
    return level
  }
  const counts: number[] = []
  const nodes = names.map((name) => {
    const c = column(name)
    counts[c] = (counts[c] ?? 0) + 1
    return { name, c, i: counts[c] - 1 }
  })
  const max = Math.max(1, ...counts.filter(Boolean))
  const loc = (name: string) => {
    const n = nodes.find((n) => n.name === name)!
    return { x: n.c * 250 + 12, y: ((max - counts[n.c]) / 2 + n.i) * 85 + 15 }
  }
  return (
    <section className="card">
      <div className="section-heading">
        <h2>Service dependencies</h2>
        <small>Latest 2,000 spans · up to 48 services</small>
      </div>
      {!nodes.length ? (
        <Empty>{error || (!value ? 'Loading…' : 'No cross-service parent spans found.')}</Empty>
      ) : (
        <>
          <div className="scroll">
            <div className="map" style={{ width: counts.length * 250 - 30, height: max * 85 + 20 }}>
              <svg width="100%" height="100%">
                {links
                  .filter((l) => names.includes(l.source) && names.includes(l.target))
                  .map((l, i) => {
                    const a = loc(l.source),
                      b = loc(l.target)
                    return (
                      <path
                        key={i}
                        d={`M${a.x + 180} ${a.y + 22} C${a.x + 218} ${a.y + 22} ${b.x - 38} ${b.y + 22} ${b.x} ${b.y + 22}`}
                        fill="none"
                        stroke={l.errors ? '#ef836f' : '#98a8d9'}
                        strokeWidth="2"
                      >
                        <title>
                          {l.source} → {l.target} · {l.count} calls
                        </title>
                      </path>
                    )
                  })}
              </svg>
              {nodes.map((n) => {
                const p = loc(n.name)
                return (
                  <button
                    key={n.name}
                    className="btn"
                    style={{ left: p.x, top: p.y }}
                    onClick={() => go('Services', n.name)}
                  >
                    <Mark name={n.name} />
                    {n.name}
                  </button>
                )
              })}
            </div>
          </div>
          <div className="scroll">
            <table>
              <thead>
                <tr>
                  <th>Caller</th>
                  <th>Dependency</th>
                  <th>Calls</th>
                  <th>Errors</th>
                </tr>
              </thead>
              <tbody>
                {links.map((l, i) => (
                  <tr key={i} onClick={() => go('Traces', l.target)}>
                    <td>{l.source}</td>
                    <td>{l.target}</td>
                    <td>{l.count}</td>
                    <td>{l.errors}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  )
}
