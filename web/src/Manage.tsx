import { useState } from 'react'
import {
  ArrowRight,
  Check,
  ChevronRight,
  GitCommitHorizontal,
  Pause,
  Play,
  Plus,
  Trash2,
} from 'lucide-react'
import { Badge, Empty, useData, usePulse } from './api'
import type { Action } from './api'
import type { Incident } from './model'
import { ago, mean, number, when } from './model'
import { Mark } from './Overview'

export function Editor({ op, incident }: { op: string; incident?: Incident }) {
  const { run, state, service, data } = usePulse(),
    p = state.project
  const [busy, set] = useState(false)
  const [burn, setBurn] = useState(false)
  const has = (...ops: string[]) => ops.includes(op)
  const titles: Record<string, string> = {
    org: 'Organization name',
    project: 'Project name',
    renameOrg: 'Organization name',
    renameProject: 'Project name',
    incident: 'Incident title',
    deploy: 'Version',
    rule: 'Policy name',
  }
  return (
    <form
      className="stack"
      onSubmit={async (e) => {
        e.preventDefault()
        const input: Action = { op, id: incident?.id ?? p.org }
        for (const [k, v] of new FormData(e.currentTarget))
          input[k] = ['window', 'value'].includes(k) ? Number(v) : String(v).trim()
        set(true)
        await run(input, has('org', 'project'))
        set(false)
      }}
    >
      {titles[op] && (
        <label>
          {titles[op]}
          <input
            autoFocus
            required
            name="name"
            maxLength={128}
            defaultValue={
              op === 'renameOrg'
                ? state.orgs.find((o) => o.id === p.org)?.name
                : op === 'renameProject'
                  ? p.name
                  : ''
            }
          />
        </label>
      )}
      {has('rule') && (
        <label>
          Evaluation
          <select value={burn ? 'burn' : 'threshold'} onChange={(e) => setBurn(e.target.value === 'burn')}>
            <option value="threshold">Metric or span threshold</option>
            <option value="burn" disabled={!p.objectives.length}>
              {p.objectives.length
                ? 'SLO burn rate · two windows'
                : 'SLO burn rate · create an objective first'}
            </option>
          </select>
        </label>
      )}
      {!burn && has('incident', 'rule', 'deploy', 'slo') && (
        <label>
          Service
          <input required={op !== 'incident'} name="service" list="service-list" defaultValue={service} />
          <datalist id="service-list">
            {data.services.map((s) => (
              <option key={s.name}>{s.name}</option>
            ))}
          </datalist>
        </label>
      )}
      {has('rule') && (
        <>
          {burn ? (
            <>
              <input name="metric" type="hidden" value="slo.burn" />
              <label>
                Availability objective
                <select name="id" required>
                  {p.objectives.map((o) => (
                    <option key={o.id} value={o.id}>
                      {o.service} · {o.target}% over {o.days}d
                    </option>
                  ))}
                </select>
              </label>
              <small>
                Both windows must exceed the budget multiplier. The short window is one sixth of the
                lookback, rounded down to whole minutes with a minimum of one.
              </small>
            </>
          ) : (
            <>
              <label>
                Signal
                <input name="metric" list="signal-list" defaultValue="span.error_pct" required />
                <datalist id="signal-list">
                  {['span.error_pct', 'span.p95', ...data.names].map((n) => (
                    <option key={n}>{n}</option>
                  ))}
                </datalist>
              </label>
              <small>
                Use span.error_pct for percentage, span.p95 for the slowest operation p95, or a metric name
                for a sample mean.
              </small>
            </>
          )}
          <div className="row" key={String(burn)}>
            <label>
              {burn ? 'Burn above · ×' : 'Above'}
              <input required type="number" step="any" defaultValue={burn ? 6 : 1} name="value" />
            </label>
            <label>
              Lookback · min
              <input
                required
                type="number"
                name="window"
                min={burn ? 5 : 1}
                max={60}
                defaultValue={burn ? 30 : 5}
              />
            </label>
          </div>
          <label>
            Route
            <select name="route">
              {state.routes.map((r) => (
                <option value={r.name} key={r.name}>
                  {r.name} · {r.external ? 'HTTPS webhook' : 'in app'}
                </option>
              ))}
            </select>
          </label>
        </>
      )}
      {has('slo') && (
        <>
          <label>
            Availability target · %
            <input
              required
              type="number"
              step=".001"
              min=".001"
              max="99.999"
              defaultValue="99.9"
              name="value"
            />
          </label>
          <label>
            Rolling window · days
            <input
              required
              type="number"
              name="window"
              min={1}
              max={p.retention}
              defaultValue={Math.min(7, p.retention)}
            />
          </label>
        </>
      )}
      {has('retention') && (
        <>
          <label>
            Retention · days
            <input type="number" required name="window" min={1} max={90} defaultValue={p.retention} />
          </label>
          <p>
            Shorter windows permanently expire older data during the next cleanup. Existing SLO windows must
            fit.
          </p>
        </>
      )}
      {has('incident', 'rule') && (
        <label>
          Priority
          <select defaultValue="P2" name="severity">
            {['P1', 'P2', 'P3', 'P4'].map((x) => (
              <option key={x}>{x}</option>
            ))}
          </select>
        </label>
      )}
      {incident && (
        <label>
          Status
          <select defaultValue={incident.status} name="status">
            {['Open', 'Investigating', 'Monitoring', 'Resolved'].map((x) => (
              <option key={x}>{x}</option>
            ))}
          </select>
        </label>
      )}
      {has('incident', 'update') && (
        <label>
          Owner
          <input name="owner" defaultValue={incident?.owner} />
        </label>
      )}
      {has('incident', 'deploy', 'update') && (
        <label>
          Notes
          <textarea maxLength={1000} name="note" placeholder="Impact, observations, next action…" />
        </label>
      )}
      <button disabled={busy} className="btn primary">
        <Check size={15} />
        Save
      </button>
    </form>
  )
}
function Add({ op, label }: { op: string; label: string }) {
  const { modal } = usePulse()
  return (
    <button className="btn primary" onClick={() => modal(label, <Editor op={op} />)}>
      <Plus size={15} />
      {label}
    </button>
  )
}
function Remove({ op, id }: { op: string; id: string }) {
  const { run } = usePulse()
  return (
    <button
      className="icon"
      aria-label="Delete"
      onClick={() => {
        if (confirm('Delete this item?')) void run({ op, id })
      }}
    >
      <Trash2 size={15} />
    </button>
  )
}
export function Settings() {
  const { state, modal, go } = usePulse(),
    p = state.project
  const org = state.orgs.find((o) => o.id === p.org)!
  return (
    <>
      <section className="card">
        <h2>Workspace</h2>
        {[
          ['Organization', org.name, 'renameOrg'],
          ['Project', p.name, 'renameProject'],
          ['Data retention', p.retention + ' days', 'retention'],
        ].map(([k, v, op]) => (
          <div className="item" key={op}>
            <div>
              <small>{k}</small>
              <b>{v}</b>
            </div>
            <button className="btn" onClick={() => modal(k, <Editor op={op} />)}>
              Edit
            </button>
          </div>
        ))}
        <div className="row wrap">
          <Add op="org" label="New organization" />
          <Add op="project" label="New project" />
          <button className="btn" onClick={() => go('Usage')}>
            View usage
          </button>
        </div>
      </section>
      <section className="card">
        <h2>Connect OpenTelemetry</h2>
        <p>
          Send synthetic events through OTLP/HTTP using JSON or protobuf. Set the project header in your
          exporter.
        </p>
        <pre>
          OTEL_EXPORTER_OTLP_ENDPOINT={location.origin}
          {'\n'}OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf{'\n'}OTEL_EXPORTER_OTLP_HEADERS=x-pulse-project=
          {p.id}
        </pre>
        <p>
          For a protected endpoint, include the bearer token through your secret manager. This workspace
          uses {state.cluster ? 'ClickHouse and Kafka' : 'local SQLite storage'}.{' '}
          {state.seed && p.id === 'prod' ? 'Synthetic traffic is enabled.' : ''}
        </p>
      </section>
    </>
  )
}
export function Usage() {
  const { state } = usePulse()
  const { value: v, error } = useData<{
    storage: { bytes: number; events: number; series: number }
    workingSet: number
    cpuSeconds: number
    managed: number
    started: string
    intake: {
      accepted: number
      cardinalityRejected: number
      duplicates: number
      sampled: number
      overloadedBatches: number
      failedBatches: number
      queueDepth: number
      queueCapacity: number
      queuedBytes: number
      queueByteCapacity: number
    }
  }>('usage', {}, false)
  if (!v) return <Empty>{error ?? 'Loading…'}</Empty>
  const mib = (n: number) => number(n / 1048576, 2) + ' MiB'
  const intake = v.intake
  return (
    <>
      <div className="usage-grid">
        {[
          ['Project events', number(v.storage.events)],
          ['Metric series', number(v.storage.series)],
          [state.cluster ? 'Logical JSON size' : 'Compressed payloads', mib(v.storage.bytes)],
        ].map(([k, val]) => (
          <section key={k} className="card">
            <h2>{k}</h2>
            <h1>{val}</h1>
          </section>
        ))}
      </div>
      {intake && (
        <section className="card intake">
          <div className="section-heading">
            <h2>Ingestion pipeline</h2>
            <small>All projects · since {when(Date.parse(v.started))}</small>
          </div>
          <div className="grid2 queue">
            <label>
              Pending batches · {intake.queueDepth} / {intake.queueCapacity}
              <progress value={intake.queueDepth} max={intake.queueCapacity} />
            </label>
            <label>
              Estimated queue memory · {mib(intake.queuedBytes)} / {mib(intake.queueByteCapacity)}
              <progress value={intake.queuedBytes} max={intake.queueByteCapacity} />
            </label>
          </div>
          <div className="usage-grid">
            {[
              ['Committed rows', intake.accepted],
              ['Duplicates suppressed', intake.duplicates],
              ['Spans sampled out', intake.sampled],
              ['Series limit drops', intake.cardinalityRejected],
              ['Batches backpressured', intake.overloadedBatches],
              ['Failed batches', intake.failedBatches],
            ].map(([title, value], i) => (
              <div className="stat" key={title}>
                <small>{title}</small>
                <b className={i >= 3 && value ? 'bad' : ''}>{number(Number(value))}</b>
              </div>
            ))}
          </div>
          <p>
            These counters track normalized events. One histogram can expand into several rows. A client can
            retry a backpressured batch.
          </p>
        </section>
      )}
      <div className="usage-grid">
        {[
          ['Process memory', mib(v.workingSet)],
          ['Managed heap', mib(v.managed)],
          ['Process CPU time', number(v.cpuSeconds, 2) + ' s'],
        ].map(([k, val]) => (
          <section key={k} className="card">
            <h2>{k}</h2>
            <h1>{val}</h1>
          </section>
        ))}
      </div>
      <p>
        Process totals include all projects since {when(Date.parse(v.started))}. Storage excludes indexes
        and replicas.
      </p>
    </>
  )
}

function IncidentDetail({ incident: i }: { incident: Incident }) {
  const { go } = usePulse()
  return (
    <div className="stack">
      <div className="row">
        <Badge text={i.severity} />
        <Badge text={i.status} />
        {i.service}
      </div>
      <div className="row wrap">
        {['Logs', 'Traces', 'Metrics', 'Deployments'].map((n) => (
          <button className="btn" key={n} onClick={() => go(n, i.service)}>
            {n} <ArrowRight size={14} />
          </button>
        ))}
      </div>
      {i.timeline.map((t, k) => (
        <div key={k} className="note">
          <small>{when(t.ts)}</small>
          {t.note}
        </div>
      ))}
      <Editor op="update" incident={i} />
    </div>
  )
}
export function Notices() {
  const { state, modal, run } = usePulse(),
    p = state.project
  return (
    <div className="stack">
      {!p.notices.length && <Empty>No notifications yet.</Empty>}
      {p.notices.map((n) => (
        <div key={n.id} className="row delivery">
          <button
            className="item"
            key={n.id}
            onClick={() => {
              const i = p.incidents.find((i) => i.id === n.incidentId)
              if (i) modal(i.name, <IncidentDetail incident={i} />)
            }}
          >
            <div>
              <small>
                {n.route} · {ago(n.ts)} {n.attempts > 0 ? ' · Attempts ' + n.attempts : ''}
              </small>
              <b>{n.message}</b>
            </div>
            <Badge text={n.status} />
          </button>
          {n.status === 'Failed' && (
            <button
              className="btn"
              onClick={() => {
                if (confirm('Retry this notification at the configured ' + n.route + ' webhook?'))
                  void run({ op: 'retryNotice', id: n.id })
              }}
            >
              Retry
            </button>
          )}
        </div>
      ))}
    </div>
  )
}
export function Incidents() {
  const { state, modal } = usePulse(),
    [filter, set] = useState('All')
  const incidents = state.project.incidents.filter(
    (i) => filter === 'All' || (filter === 'Resolved' ? i.status === filter : i.status !== 'Resolved'),
  )
  return (
    <section className="card">
      <div className="section-heading">
        <div className="row">
          {['All', 'Active', 'Resolved'].map((s) => (
            <button key={s} className={'btn ' + (filter === s ? 'selected' : '')} onClick={() => set(s)}>
              {s}
            </button>
          ))}
        </div>
        <Add op="incident" label="New incident" />
      </div>
      {!incidents.length ? (
        <Empty />
      ) : (
        incidents.map((i) => (
          <button
            key={i.id}
            className="item"
            onClick={() => modal(i.name, <IncidentDetail incident={i} />)}
          >
            <Badge text={i.severity} />
            <div className="grow">
              <b>{i.name}</b>
              <small>
                {i.service} · {i.owner || 'Unassigned'} · {ago(i.ts)}
              </small>
            </div>
            <Badge text={i.status} />
            <ChevronRight size={16} />
          </button>
        ))
      )}
    </section>
  )
}
export function Alerts() {
  const { state, run } = usePulse()
  return (
    <>
      <section className="card">
        <div className="section-heading">
          <h2>Alert policies</h2>
          <Add op="rule" label="New policy" />
        </div>
        {!state.project.rules.length && <Empty>No policies configured.</Empty>}
        {state.project.rules.map((r) => (
          <div key={r.id} className="item wrap">
            <div className="grow">
              <b>{r.name}</b>
              <small>
                {r.service} · {r.metric === 'slo.burn' ? 'Budget burn' : r.metric} &gt; {r.threshold}
                {r.metric === 'slo.burn' ? '×' : ''} over {r.minutes}m → {r.route}
              </small>
              <small>
                {r.checked ? 'Checked ' + ago(r.checked) : 'Awaiting evaluation'} ·{' '}
                {r.metric === 'slo.burn'
                  ? [Math.max(1, Math.floor(r.minutes / 6)), r.minutes]
                      .map(
                        (m, i) =>
                          m +
                          'm ' +
                          ([r.shortValue, r.longValue][i] == null
                            ? 'no data'
                            : number([r.shortValue, r.longValue][i]!, 2) + '×'),
                      )
                      .join(' · ')
                  : r.last === null
                    ? 'No data'
                    : number(r.last, 3)}
              </small>
            </div>
            <Badge
              text={!r.enabled ? 'Paused' : r.firing ? 'Firing' : r.last === null ? 'No data' : 'OK'}
            />
            <button
              className="icon"
              title={r.enabled ? 'Pause' : 'Enable'}
              onClick={() => run({ op: 'toggleRule', id: r.id })}
            >
              {r.enabled ? <Pause size={16} /> : <Play size={16} />}
            </button>
            <Remove op="removeRule" id={r.id} />
          </div>
        ))}
      </section>
      <section className="card">
        <h2>Notification history</h2>
        <Notices />
      </section>
    </>
  )
}
export function Slos() {
  const { state } = usePulse()
  const { value, error } = useData<
    { id: string; total: number; bad: number; allowed: number; truncated: boolean }[]
  >('objectives', {}, false)
  return (
    <section className="card">
      <div className="section-heading">
        <h2>Request availability</h2>
        <Add op="slo" label="New objective" />
      </div>
      <p>
        Successful spans divided by all observed spans over each rolling window. Sampling and missing data
        can bias the result.
      </p>
      {error && <p>{error}</p>}
      {!state.project.objectives.length && <Empty>No objectives configured.</Empty>}
      {state.project.objectives.map((o) => {
        const r = value?.find((v) => v.id === o.id),
          remaining = r?.total ? 100 * (1 - r.bad / r.allowed) : null
        return (
          <div key={o.id} className="item wrap">
            <Mark name={o.service} />
            <div className="grow">
              <b>{o.service}</b>
              <small>
                {o.target}% target · {o.days}d
              </small>
            </div>
            {remaining !== null && r && !r.truncated ? (
              <>
                <div>
                  <b>{(100 - (100 * r.bad) / r.total).toFixed(3)}%</b>
                  <small>
                    {number(r.bad)} failures / {number(r.total)} spans
                  </small>
                </div>
                <div>
                  <b>{number(remaining, 1)}%</b>
                  <small>Error budget left</small>
                </div>
                <Badge text={remaining >= 0 ? 'On track' : 'Exhausted'} />
              </>
            ) : (
              <small>{r?.truncated ? 'Too many series' : 'No data'}</small>
            )}
            <Remove op="removeSlo" id={o.id} />
          </div>
        )
      })}
    </section>
  )
}
export function Deployments() {
  const { state, go, service, data } = usePulse()
  const items = state.project.deploys.filter((d) => !service || d.service === service)
  return (
    <section className="card">
      <div className="section-heading">
        <h2>Release history</h2>
        <Add op="deploy" label="Record deployment" />
      </div>
      <p>Compare the 10 minutes before and after a release within the selected window.</p>
      {!items.length && <Empty />}
      {items.map((d) => {
        const svc = data.services.find((s) => s.name === d.service)
        function stats(from: number) {
          const points =
            svc?.series.filter((_, i) => data.times[i] >= from && data.times[i] < from + 600000) ?? []
          if (!points.length) return '—'
          return (
            number(mean(points.map((p) => p.latency))) +
            ' ms · ' +
            number(mean(points.map((p) => p.errors)), 2) +
            '%'
          )
        }
        return (
          <button key={d.id} className="item wrap" onClick={() => go('Services', d.service)}>
            <GitCommitHorizontal size={20} />
            <div className="grow">
              <b>
                {d.service} · {d.version}
              </b>
              <small>
                {when(d.ts)} · {d.note}
              </small>
            </div>
            <div>
              <small>P95 latency · errors</small>
              {stats(d.ts - 600000)} → {stats(d.ts)}
            </div>
            <ChevronRight size={15} />
          </button>
        )
      })}
    </section>
  )
}
