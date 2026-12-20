import { test } from 'node:test'
import assert from 'node:assert/strict'
import { summarize, edges } from '../src/model.ts'
import type { Bucket, Sample } from '../src/model.ts'
function row(name: string, sum: number, service = 'api'): Bucket {
  return { name, sum, service, ts: 60000, count: 1, mean: sum, p95: sum, max: sum, errors: 0 }
}
test('converts delta counters to rates and weights fleet errors by requests', () => {
  const overview = summarize({
    from: 0,
    to: 120000,
    step: 60000,
    metrics: [
      row('http.requests', 600),
      row('http.errors', 6),
      row('http.requests', 60, 'db'),
      row('http.errors', 6, 'db'),
    ],
    spans: [],
  })
  assert.equal(overview.series[1].rate, 11)
  assert.equal(overview.series[1].errors, 20 / 11)
  assert.equal(overview.services[0].health, 'Degraded')
  assert.equal(overview.services[1].health, 'Critical')
})
test('span-only services have throughput and failures', () => {
  const overview = summarize({
    from: 0,
    to: 120000,
    step: 60000,
    metrics: [],
    spans: [{ ...row('op', 20), count: 120, errors: 12 }],
  })
  assert.equal(overview.series[1].rate, 2)
  assert.equal(overview.series[1].errors, 10)
})
test('zero, absence, and gaps occupy distinct points without false health', () => {
  const overview = summarize({
    from: 0,
    to: 240000,
    step: 60000,
    spans: [],
    metrics: [row('process.cpu', 0), { ...row('process.cpu', 80), ts: 180000 }],
  })
  assert.equal(overview.services[0].health, 'No data')
  assert.equal(overview.services[0].cpu, 40)
  assert.equal(overview.series[1].cpu, 0)
  assert.equal(overview.series[3].cpu, 80)
  assert.ok(Number.isNaN(overview.series[2].cpu))
  assert.ok(Number.isNaN(overview.services[0].errors))
})
test('never divide sampled span errors by a request counter', () => {
  const overview = summarize({
    from: 0,
    to: 120000,
    step: 60000,
    metrics: [row('http.requests', 600)],
    spans: [{ ...row('op', 0), count: 1, errors: 1 }],
  })
  assert.ok(Number.isNaN(overview.series[1].errors))
  assert.equal(overview.services[0].rate, 10)
  assert.equal(overview.services[0].latency, 0)
})
test('parent lookup includes trace context and ignores self calls and orphan spans', () => {
  const spans = [
    ['1', 'a', '', 'api'],
    ['1', 'b', 'a', 'db'],
    ['2', 'a', '', 'auth'],
    ['2', 'b', 'a', 'auth'],
    ['2', 'c', 'z', 'api'],
  ].map(([traceId, spanId, parentId, service]) => ({ traceId, spanId, parentId, service }) as Sample)
  assert.deepEqual(edges(spans), [{ source: 'api', target: 'db', count: 1, errors: 0 }])
})
