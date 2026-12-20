import { useEffect, useState } from 'react'
import {
  ArrowLeft,
  BookOpen,
  CheckCircle2,
  ChevronRight,
  Circle,
  FlaskConical,
  LockKeyhole,
  NotebookPen,
} from 'lucide-react'
import { Badge, Empty, request, useData, usePulse } from './api'
import type { Sample } from './model'
import { number } from './model'

type Lab = { id: number; title: string; brief: string; service: string }
type Evidence = { key: string; sample: Sample }
type Case = Lab & {
  solution?: string
  events: Evidence[]
  report?: { observations: string[]; evidence: string[]; hypothesis: string }
}
const kinds = ['log', 'metric', 'span']
function CaseFile({ id, back }: { id: number; back: () => void }) {
  const { state, reload } = usePulse()
  const { value: v, error } = useData<Case>('labs/' + id, {}, false)
  const draftKey = 'pulse.draft.' + state.project.id + '.' + id
  const [draft] = useState(() => {
    try {
      return JSON.parse(sessionStorage.getItem(draftKey) || '{}')
    } catch {
      return {}
    }
  })
  const [tab, select] = useState(0),
    [selected, cite] = useState<string[]>(draft.selected ?? ['', '', '']),
    [notes, describe] = useState<string[]>(draft.notes ?? ['', '', ''])
  const [hypothesis, write] = useState<string>(draft.hypothesis ?? ''),
    [warning, warn] = useState(''),
    [busy, wait] = useState(false)
  const [match, filter] = useState(false)
  useEffect(() => {
    if (v?.report) sessionStorage.removeItem(draftKey)
    else if (selected.some(Boolean) || notes.some(Boolean) || hypothesis)
      sessionStorage.setItem(draftKey, JSON.stringify({ selected, notes, hypothesis }))
  }, [draftKey, v?.report, selected, notes, hypothesis])
  if (!v) return <Empty>{error || 'Loading…'}</Empty>
  const done = v.report,
    keys = done?.evidence ?? selected
  const item = v.events.find((e) => e.key === keys[tab])?.sample
  const trace = v.events.find((e) => e.key === keys[0])?.sample.traceId
  const exhibits = v.events.filter(
    (e) => e.sample.kind === kinds[tab] && (!match || !trace || !tab || e.sample.traceId === trace),
  )
  return (
    <>
      <div className="row">
        <button className="btn" onClick={back}>
          <ArrowLeft size={14} />
          Back to labs
        </button>{' '}
        <small>
          Case {String(id).padStart(2, '0')} · {v.service}
        </small>
      </div>
      <section className="card">
        <h2>{v.title}</h2>
        <p>{v.brief}</p>
        <small>
          Recorded synthetic incident · relative times · select a record in each tab and document what it
          shows.
        </small>
      </section>
      <div className="lab">
        <section className="card">
          <div className="row">
            {['Logs', 'Metrics', 'Traces'].map((name, i) => (
              <button
                key={name}
                className={'btn ' + (tab === i ? 'selected' : '')}
                onClick={() => select(i)}
              >
                {name}
                {keys[i] && <CheckCircle2 size={13} />}
              </button>
            ))}
          </div>
          {trace && tab > 0 && (
            <label className="traceMatch">
              <input type="checkbox" checked={match} onChange={(e) => filter(e.target.checked)} />
              Only show the selected log’s trace
            </label>
          )}
          <div className="evidence">
            {!exhibits.length && (
              <Empty>No linked records. Clear the trace filter to compare by time.</Empty>
            )}
            {exhibits.map(({ sample: s, key }, i) => (
              <button
                key={i}
                className={'exhibit ' + (keys[tab] === key ? 'chosen' : '')}
                onClick={() => {
                  if (!done) cite(selected.map((k, i) => (i === tab ? key : k)))
                }}
              >
                <div className="row">
                  <Badge text={s.severity} />
                  <b>{s.service}</b>
                  <small>{number((s.ts - 900000) / 1000, 3)}s</small>
                </div>
                <div>
                  {s.name}{' '}
                  {tab !== 0 && (
                    <b>
                      {number(s.value, 3)}
                      {tab === 2 ? ' ms' : ''}
                    </b>
                  )}{' '}
                  {s.message}
                </div>
                <small className="mono">
                  {s.traceId && 'trace ' + s.traceId} {s.spanId && 'span ' + s.spanId}{' '}
                  {s.parentId && 'parent ' + s.parentId}
                </small>
                {s.tags && (
                  <small>
                    {Object.entries(s.tags)
                      .map(([k, v]) => k + '=' + v)
                      .join(' · ')}
                  </small>
                )}
              </button>
            ))}
          </div>
        </section>
        <form
          className="card stack"
          onSubmit={async (e) => {
            e.preventDefault()
            wait(true)
            warn('')
            try {
              await request('diagnose', {
                project: state.project.id,
                id,
                hypothesis,
                observations: notes,
                evidence: selected,
              })
              reload()
            } catch (err) {
              warn((err as Error).message)
            } finally {
              wait(false)
            }
          }}
        >
          <h2>
            <NotebookPen size={17} />
            Investigation report
          </h2>
          {['Log', 'Metric', 'Trace'].map((kind, i) => (
            <label key={kind}>
              {kind} evidence · {keys[i] ? 'attached' : 'select a record'}
              <textarea
                minLength={12}
                maxLength={500}
                required
                disabled={!!done}
                onFocus={() => select(i)}
                value={done?.observations[i] ?? notes[i]}
                placeholder={
                  [
                    'Cite a field=value pair and explain its significance',
                    'Use the metric name or value and compare samples',
                    'Cite the operation or span ID and explain the wait',
                  ][i]
                }
                onChange={(e) => describe(notes.map((x, k) => (k === i ? e.target.value : x)))}
              />
              {i > 0 &&
                trace &&
                keys[i] &&
                v.events.find((e) => e.key === keys[i])?.sample.traceId !== trace && (
                  <small className="compare-note">
                    Different trace from your log. Explain the comparison.
                  </small>
                )}
            </label>
          ))}
          {item && (
            <small>
              Selected {kinds[tab]} · {item.name}
            </small>
          )}
          <label>
            Root cause hypothesis
            <textarea
              minLength={30}
              maxLength={1200}
              required
              disabled={!!done}
              value={done?.hypothesis ?? hypothesis}
              placeholder="Explain the mechanism and user impact"
              onChange={(e) => write(e.target.value)}
            />
          </label>
          {warning && (
            <p className="bad" role="alert">
              {warning}
            </p>
          )}
          {done ? (
            <div className="solution">
              <b>Debrief</b>
              <p>{v.solution}</p>
            </div>
          ) : (
            <>
              <small>
                Draft saved in this tab. Cite three records, write distinct findings and explain the cause
                in at least 30 characters.
              </small>
              <button className="btn primary" disabled={busy || !selected.every(Boolean)}>
                <LockKeyhole size={15} />
                {busy ? 'Checking evidence…' : 'Submit diagnosis'}
              </button>
            </>
          )}
        </form>
      </div>
    </>
  )
}
type Week = {
  number: number
  focus: string
  milestone: string
  goal: string
  cases: number[]
  tasks: { key: string; kind: string; number: number; text: string }[]
}
const sections: Record<string, string> = {
  code: 'Coding exercises',
  interview: 'Interview practice',
  design: 'System design',
  review: 'Capstone review',
}
function Course({ week, cases, open }: { week: number; cases: Lab[]; open: (id: number) => void }) {
  const { state, run, go } = usePulse()
  const { value: weeks, error } = useData<Week[]>('course', {}, false)
  const [pending, setPending] = useState('')
  if (!weeks) return <Empty>{error ?? 'Loading the learning plan…'}</Empty>
  const w = weeks[week - 1]
  if (!w) return <Empty>Week unavailable.</Empty>
  const complete = new Set(state.project.practice)
  const solved = new Set(state.project.reports.map((r) => r.id))
  const count = (week: Week) =>
    week.tasks.filter((t) => complete.has(t.key)).length + week.cases.filter((n) => solved.has(n)).length
  const total = (week: Week) => week.tasks.length + week.cases.length
  return (
    <div className="course">
      <section className="card syllabus">
        <h2>Weekly milestones</h2>
        <div className="weeks">
          {weeks.map((x) => (
            <button
              key={x.number}
              aria-current={x.number === week ? 'step' : undefined}
              onClick={() => go('Incident labs', '', '', 'week-' + x.number)}
            >
              <span>Week {x.number}</span>
              <span>
                {count(x) === total(x) ? <CheckCircle2 size={15} /> : count(x) + ' / ' + total(x)}
              </span>
            </button>
          ))}
        </div>
        <p>Progress is shared within {state.project.name}. Create a separate project for a new attempt.</p>
      </section>
      <div className="stack">
        <section className="card lesson">
          <div className="section-heading">
            <b>Week {week} of 12</b>
            <small>
              {count(w)} / {total(w)} completed
            </small>
          </div>
          <progress value={count(w)} max={total(w)} aria-label="Week progress" />
          <h2>{w.focus}</h2>
          <p>{w.goal}</p>
          <div className="deliverable">
            <NotebookPen size={16} />
            {w.milestone}
          </div>
        </section>
        {!!w.cases.length && (
          <section className="card">
            <h2>Investigate first</h2>
            {w.cases.map((n) => (
              <button className="item" key={n} onClick={() => open(n)}>
                {solved.has(n) ? <CheckCircle2 size={16} className="good" /> : <FlaskConical size={16} />}
                <span className="grow">
                  Case {String(n).padStart(2, '0')} · {cases.find((c) => c.id === n)?.title}
                </span>
                <ChevronRight size={15} />
              </button>
            ))}
          </section>
        )}
        {Object.entries(sections).map(([kind, label]) => {
          const tasks = w.tasks.filter((t) => t.kind === kind)
          if (!tasks.length) return null
          return (
            <section className="card" key={kind}>
              <h2>
                {label}
                <span className="count">
                  {tasks.filter((t) => complete.has(t.key)).length} / {tasks.length}
                </span>
              </h2>
              {tasks.map((t) => (
                <button
                  key={t.key}
                  className="item assignment"
                  aria-pressed={complete.has(t.key)}
                  disabled={!!pending}
                  onClick={async () => {
                    setPending(t.key)
                    await run({ op: 'practice', id: t.key, status: complete.has(t.key) ? 'open' : 'done' })
                    setPending('')
                  }}
                >
                  {complete.has(t.key) ? <CheckCircle2 className="good" size={17} /> : <Circle size={17} />}
                  <span className="grow">
                    {t.number}.{' '}
                    {t.text
                      .split('**')
                      .map((part, i) =>
                        i % 2 ? <b key={i}>{part}</b> : part.replaceAll(String.fromCharCode(96), ''),
                      )}
                  </span>
                </button>
              ))}
            </section>
          )
        })}
        <div className="section-heading">
          <button
            className="btn"
            disabled={week === 1}
            onClick={() => go('Incident labs', '', '', 'week-' + (week - 1))}
          >
            Previous week
          </button>
          {week < 12 && (
            <button
              className="btn primary"
              onClick={() => go('Incident labs', '', '', 'week-' + (week + 1))}
            >
              Next week <ChevronRight size={15} />
            </button>
          )}
        </div>
      </div>
    </div>
  )
}

export function Labs() {
  const { state, query, go } = usePulse()
  const week = Math.min(12, Math.max(0, Number(query.match(/^week-(\d+)/)?.[1] || 0)))
  const id = Number(query.match(/case-(\d+)$/)?.[1] || 0)
  function open(caseId: number) {
    go(
      'Incident labs',
      '',
      '',
      [week ? 'week-' + week : '', caseId ? 'case-' + caseId : ''].filter(Boolean).join('/'),
    )
  }
  const { value: cases, error } = useData<Lab[]>('labs', {}, false)
  const done = state.project.reports.map((r) => r.id)
  if (id) return <CaseFile id={id} back={() => open(0)} />
  return (
    <>
      <div className="row wrap">
        <button className={'btn ' + (!week ? 'selected' : '')} onClick={() => go('Incident labs')}>
          <FlaskConical size={15} />
          Investigations
        </button>
        <button
          className={'btn ' + (week ? 'selected' : '')}
          onClick={() => go('Incident labs', '', '', 'week-' + (week || 1))}
        >
          <BookOpen size={15} />
          12-week plan
        </button>
      </div>
      {week ? (
        <Course week={week} cases={cases || []} open={open} />
      ) : (
        <section className="card">
          <div className="section-heading">
            <h2>Investigations</h2>
            <b>
              {done.length} / {cases?.length ?? 0} completed
            </b>
          </div>
          <p>
            Use recorded telemetry to diagnose a fault. Cite all three signals and explain the cause to
            unlock the debrief.
          </p>
          {!cases?.length && <Empty>{error || 'No case data loaded.'}</Empty>}
          {cases?.map((c) => (
            <button key={c.id} className="item" onClick={() => open(c.id)}>
              <span className="mono">{String(c.id).padStart(2, '0')}</span>
              <div className="grow">
                <b>{c.title}</b>
                <small>{c.service}</small>
              </div>
              {done.includes(c.id) ? <CheckCircle2 size={16} /> : <ChevronRight size={16} />}
            </button>
          ))}
        </section>
      )}
    </>
  )
}
