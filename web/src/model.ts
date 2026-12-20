export type Sample = {
  ts: number
  kind: string
  service: string
  name: string
  value: number
  severity: string
  message: string
  traceId: string
  spanId: string
  parentId: string
  tags: Record<string, string> | null
}
export type Bucket = {
  ts: number
  service: string
  name: string
  count: number
  errors: number
  mean: number
  p95: number
  max: number
  sum: number
}
export type Incident = {
  id: string
  name: string
  service: string
  severity: string
  status: string
  ts: number
  owner: string
  timeline: { ts: number; note: string }[]
}
export type Board = {
  id: string
  name: string
  service: string
  kind: string
  metric: string
  stat: Stat
  group: string
}
export type Stat = 'mean' | 'sum' | 'max' | 'count' | 'errors' | 'p95'
export type State = {
  now: number
  seed: boolean
  cluster: boolean
  orgs: { id: string; name: string }[]
  projects: { id: string; org: string; name: string }[]
  routes: { name: string; external: boolean }[]
  project: {
    id: string
    org: string
    name: string
    retention: number
    incidents: Incident[]
    boards: Board[]
    deploys: { id: string; service: string; version: string; ts: number; note: string }[]
    rules: {
      id: string
      name: string
      service: string
      metric: string
      threshold: number
      minutes: number
      route: string
      severity: string
      enabled: boolean
      firing: boolean
      last: number | null
      checked: number
      shortValue: number | null
      longValue: number | null
      objectiveId: string
    }[]
    notices: {
      id: string
      route: string
      message: string
      status: string
      ts: number
      incidentId: string
      attempts: number
    }[]
    objectives: { id: string; service: string; target: number; days: number }[]
    reports: { id: number }[]
    practice: string[]
  }
}
export type Raw = {
  metrics: Bucket[]
  spans: Bucket[]
  from: number
  to: number
  step: number
  truncated?: boolean
}
export type Point = { rate: number; latency: number; errors: number; cpu: number }
export type Service = Point & { name: string; health: string; series: Point[] }
export type Overview = {
  truncated: boolean
  partial: boolean
  services: Service[]
  times: number[]
  series: Point[]
  names: string[]
  step: number
}
export const number = (n: number, d = 0) =>
  Number.isFinite(n) ? n.toLocaleString('en-US', { maximumFractionDigits: d }) : '—'
export const time = (ts: number, seconds = false) =>
  new Date(ts).toLocaleTimeString('en-GB', {
    hour: '2-digit',
    minute: '2-digit',
    ...(seconds ? { second: '2-digit' } : {}),
  })
export const when = (ts: number) =>
  new Date(ts).toLocaleString('en-US', {
    month: 'short',
    day: 'numeric',
    hour: 'numeric',
    minute: '2-digit',
  })
export function ago(ts: number) {
  const m = Math.max(0, Math.floor((Date.now() - ts) / 60000))
  return m < 1
    ? 'Just now'
    : m < 60
      ? m + 'm ago'
      : m < 1440
        ? Math.floor(m / 60) + 'h ago'
        : Math.floor(m / 1440) + 'd ago'
}
export const sum = (a: number[]) => a.reduce((x, y) => x + y, 0)
// NaN is the display model's missing sample. Keep it out of the wire contract.
export function mean(a: number[]) {
  const known = a.filter(Number.isFinite)
  return known.length ? sum(known) / known.length : NaN
}
export function total(a: number[]) {
  const known = a.filter(Number.isFinite)
  return known.length ? sum(known) : NaN
}
export function timeBins(rows: Bucket[], step: number, from: number, to: number) {
  if (!rows.length) return []
  const start = Math.min(Math.ceil(from / step) * step, ...rows.map((r) => r.ts))
  const end = Math.floor((to - 1) / step) * step
  const size = Math.floor((end - start) / step) + 1
  if (size > 5000 || size < 1) return [...new Set(rows.map((r) => r.ts))].sort((a, b) => a - b)
  return Array.from({ length: size }, (_, i) => start + i * step)
}
function weightedErrors(rows: Point[]) {
  const known = rows.filter((p) => Number.isFinite(p.errors) && p.rate > 0)
  return sum(known.map((p) => p.errors * p.rate)) / sum(known.map((p) => p.rate))
}
export function summarize(raw: Raw): Overview {
  const { metrics, spans, step } = raw
  const times = timeBins([...metrics, ...spans], step, raw.from, raw.to)
  const groups = new Map<string, Map<number, { m: Map<string, Bucket>; s: Bucket[] }>>()
  for (const [kind, rows] of [
    ['m', metrics],
    ['s', spans],
  ] as const)
    for (const row of rows) {
      if (!groups.has(row.service)) groups.set(row.service, new Map())
      const service = groups.get(row.service)!
      if (!service.has(row.ts)) service.set(row.ts, { m: new Map(), s: [] })
      const point = service.get(row.ts)!
      if (kind === 'm') point.m.set(row.name, row)
      else point.s.push(row)
    }
  const services: Service[] = Array.from(groups)
    .slice(0, 500)
    .map(([name, group]) => {
      const series = times.map((t) => {
        const row = group.get(t),
          m = row?.m,
          s = row?.s ?? []
        const requests = m?.get('http.requests')?.sum
        const count = requests ?? total(s.map((r) => r.count))
        // Never divide errors from sampled spans by an unrelated request counter.
        const errors =
          requests !== undefined ? (m?.get('http.errors')?.sum ?? NaN) : total(s.map((r) => r.errors))
        const latency =
          m?.get('http.duration.p95')?.mean ?? (s.length ? Math.max(...s.map((r) => r.p95)) : NaN)
        return {
          rate: (count * 1000) / step,
          errors: count > 0 ? (100 * errors) / count : NaN,
          latency,
          cpu: m?.get('process.cpu')?.mean ?? NaN,
        }
      })
      const rate = mean(series.map((p) => p.rate)),
        errors = weightedErrors(series)
      const latency = mean(series.map((p) => p.latency)),
        cpu = mean(series.map((p) => p.cpu))
      const health =
        !Number.isFinite(errors) && !Number.isFinite(latency)
          ? 'No data'
          : errors >= 2 || latency >= 350
            ? 'Critical'
            : errors >= 0.5 || latency >= 200
              ? 'Degraded'
              : 'Healthy'
      return { name, rate, errors, latency, cpu, health, series }
    })
    .sort((a, b) => (b.rate || 0) - (a.rate || 0))
  const series = times.map((_, i) => {
    const rows = services.map((s) => s.series[i]),
      rate = total(rows.map((r) => r.rate)),
      latencies = rows.map((r) => r.latency).filter(Number.isFinite)
    return {
      rate,
      latency: latencies.length ? Math.max(...latencies) : NaN,
      errors: weightedErrors(rows),
      cpu: mean(rows.map((r) => r.cpu)),
    }
  })
  return {
    times,
    series,
    services,
    names: [...new Set(metrics.map((m) => m.name))].sort(),
    step,
    truncated: !!raw.truncated || groups.size > 500,
    partial: !!(raw.from % step || raw.to % step),
  }
}
export function edges(spans: Sample[]) {
  const parents = new Map(spans.map((s) => [s.traceId + s.spanId, s.service]))
  const counts = new Map<string, { source: string; target: string; count: number; errors: number }>()
  for (const s of spans) {
    const source = parents.get(s.traceId + s.parentId)
    if (!source || source === s.service || !s.parentId) continue
    const key = JSON.stringify([source, s.service]),
      e = counts.get(key) ?? { source, target: s.service, count: 0, errors: 0 }
    e.count++
    if (s.severity === 'ERROR') e.errors++
    counts.set(key, e)
  }
  return [...counts.values()].sort((a, b) => b.count - a.count)
}
