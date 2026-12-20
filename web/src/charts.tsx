import { useId, useState } from 'react'
import { number, time, sum } from './model'
import { Empty } from './api'
export const colors = ['#5063ee', '#9a79f5', '#21b9ad', '#67b5f5', '#ffac57', '#eb6587']
type Line = { name: string; values: number[]; color?: string }
// Close each continuous area separately. A missing observation must leave a gap,
// including when an entire interval has no reporting services.
function paths(values: number[], y: (v: number) => number, width: number, floor: (i: number) => number) {
  const x = (i: number) => (width * i) / Math.max(1, values.length - 1)
  const xy = (i: number, h: number) => x(i).toFixed(2) + ' ' + h.toFixed(2)
  let line = '',
    area = ''
  const dots: { x: number; y: number }[] = []
  for (let i = 0; i < values.length; ) {
    if (!Number.isFinite(values[i])) {
      i++
      continue
    }
    const start = i
    let run = ''
    while (i < values.length && Number.isFinite(values[i])) {
      run += (start === i ? 'M' : 'L') + xy(i, y(values[i]))
      i++
    }
    if (i === start + 1) dots.push({ x: x(start), y: y(values[start]) })
    line += run
    area += run
    for (let j = i - 1; j >= start; j--) area += 'L' + xy(j, floor(j))
    area += 'Z'
  }
  return { line, area, dots }
}
export function Spark({ values, color }: { values: number[]; color: string }) {
  const id = useId(),
    valid = values.filter(Number.isFinite)
  if (valid.length < 2) return null
  const min = Math.min(...valid),
    max = Math.max(...valid)
  const { line, area } = paths(
    values,
    (v) => 34 - (29 * (v - min)) / (max - min || 1),
    105,
    () => 42,
  )
  return (
    <svg className="spark" viewBox="0 0 105 42" preserveAspectRatio="none" aria-hidden>
      <defs>
        <linearGradient id={id} x1="0" y1="0" x2="0" y2="1">
          <stop stopColor={color} stopOpacity=".22" />
          <stop offset="1" stopColor={color} stopOpacity=".005" />
        </linearGradient>
      </defs>
      <path d={area} fill={'url(#' + id + ')'} />
      <path d={line} strokeWidth="1.7" fill="none" stroke={color} strokeLinejoin="round" />
    </svg>
  )
}
export function Chart({
  lines,
  times,
  stack = false,
  unit = '',
  markers = [],
}: {
  lines: Line[]
  times: number[]
  stack?: boolean
  unit?: string
  markers?: { ts: number; version: string }[]
}) {
  const [hover, point] = useState(-1),
    [hidden, toggle] = useState<string[]>([])
  const shown = lines
    .map((l, i) => ({ ...l, color: l.color || colors[i % colors.length] }))
    .filter((l) => !hidden.includes(l.name))
  if (!times.length || !lines.some((l) => l.values.some(Number.isFinite))) return <Empty />
  const n = times.length
  const series = shown.map((l, i) =>
    stack
      ? l.values.map((value, j) =>
          Number.isFinite(value)
            ? sum(
                shown
                  .slice(0, i + 1)
                  .map((v) => v.values[j])
                  .filter(Number.isFinite),
              )
            : NaN,
        )
      : l.values,
  )
  const top = Math.max(0.01, ...series.map((v) => Math.max(...v.filter(Number.isFinite)))),
    bottom = Math.min(0, ...series.map((v) => Math.min(...v.filter(Number.isFinite))))
  const base = 10 ** Math.floor(Math.log10((top - bottom) / 4))
  const tick = (Math.ceil((top - bottom) / (base * 2)) * base) / 2
  const y = (v: number) => 190 - (190 * (v - bottom)) / (tick * 4),
    x = (i: number) => (i / Math.max(1, n - 1)) * 100 + '%'
  const fmt = (v: number) => (Math.abs(v) >= 1000 ? number(v / 1000, 1) + 'k' : number(v, 3))
  const pos = hover >= 0 && hover < n ? hover : -1
  return (
    <div className="graph">
      <div
        className="plot"
        tabIndex={0}
        role="slider"
        aria-label="Inspect chart by time"
        aria-valuemin={0}
        aria-valuemax={n - 1}
        aria-valuenow={Math.max(0, pos)}
        aria-valuetext={
          time(times[Math.max(pos, 0)]) +
          ' ' +
          shown.map((l) => l.name + ' ' + number(l.values[Math.max(pos, 0)], 2) + unit).join(', ')
        }
        onFocus={() => point(0)}
        onBlur={() => point(-1)}
        onKeyDown={(e) => {
          if (['ArrowRight', 'ArrowLeft', 'Home', 'End', 'Escape'].includes(e.key)) {
            e.preventDefault()
            point(
              e.key === 'Escape'
                ? -1
                : e.key === 'Home'
                  ? 0
                  : e.key === 'End'
                    ? n - 1
                    : Math.min(n - 1, Math.max(0, pos + (e.key === 'ArrowLeft' ? -1 : 1))),
            )
          }
        }}
        onMouseMove={(e) => {
          const r = e.currentTarget.getBoundingClientRect()
          point(Math.round(((e.clientX - r.left) / r.width) * (n - 1)))
        }}
        onMouseLeave={() => point(-1)}
      >
        {[0, 1, 2, 3, 4].map((i) => (
          <div key={i} className="gridline" style={{ bottom: i * 25 + '%' }}>
            <span>{fmt(bottom + tick * i)}</span>
          </div>
        ))}
        <svg
          viewBox="0 0 720 190"
          preserveAspectRatio="none"
          role="img"
          aria-label={shown.map((l) => l.name).join(', ')}
        >
          {series.map((v, i) => {
            const color = shown[i].color
            const { line, area, dots } = paths(v, y, 720, (j) =>
              y(stack ? v[j] - shown[i].values[j] : bottom),
            )
            return (
              <g key={i}>
                <path fill={color} opacity={stack ? 0.76 : 0.085} d={area} />
                <path
                  d={line}
                  fill="none"
                  stroke={color}
                  strokeWidth={stack ? 1.6 : 2}
                  strokeLinejoin="round"
                  vectorEffect="non-scaling-stroke"
                />
                {dots.map((d) => (
                  <circle key={d.x} cx={d.x} cy={d.y} r="3" fill={color} />
                ))}
              </g>
            )
          })}
        </svg>
        {markers.map(
          (m) =>
            m.ts > times[0] &&
            m.ts < times[n - 1] && (
              <span
                className="marker"
                title={m.version}
                key={m.ts + '-' + m.version}
                style={{ left: ((m.ts - times[0]) / (times[n - 1] - times[0])) * 100 + '%' }}
              >
                D
              </span>
            ),
        )}
        {Array.from(new Set(Array.from({ length: 7 }, (_, i) => Math.round((i * (n - 1)) / 6)))).map(
          (i) => (
            <span key={i} className="tick" style={{ left: x(i) }}>
              {time(times[i])}
            </span>
          ),
        )}
        {pos >= 0 && (
          <div className="cursor" style={{ left: x(pos) }}>
            <div className="tooltip" style={pos > n / 2 ? { right: 8 } : { left: 8 }}>
              {time(times[pos])}
              {markers
                .filter((m) => m.ts >= times[pos] && m.ts < (times[pos + 1] ?? times[pos] + 60000))
                .map((m) => (
                  <div key={m.ts + '-' + m.version}>Release {m.version}</div>
                ))}
              {shown.map((l) => (
                <div key={l.name}>
                  <i style={{ background: l.color }} />
                  {l.name}
                  <b>
                    {Number.isFinite(l.values[pos]) ? number(l.values[pos], 2) + ' ' + unit : 'No data'}
                  </b>
                </div>
              ))}
            </div>
          </div>
        )}
      </div>
      <div className="legend">
        {lines.map((l, i) => (
          <button
            key={l.name}
            aria-pressed={!hidden.includes(l.name)}
            disabled={shown.length === 1 && shown[0].name === l.name}
            className={hidden.includes(l.name) ? 'off' : ''}
            onClick={() =>
              toggle(hidden.includes(l.name) ? hidden.filter((h) => h !== l.name) : [...hidden, l.name])
            }
          >
            <i style={{ background: l.color || colors[i % colors.length] }} />
            {l.name}
          </button>
        ))}
      </div>
    </div>
  )
}
