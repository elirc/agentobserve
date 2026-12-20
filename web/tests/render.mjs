import { createServer } from 'vite'
import { createElement as h } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import assert from 'node:assert/strict'
import { fileURLToPath } from 'node:url'
const root = fileURLToPath(new URL('../', import.meta.url))
const vite = await createServer({
  root,
  server: { middlewareMode: true, watch: null, hmr: false },
  appType: 'custom',
  optimizeDeps: { noDiscovery: true },
})
const base = 'http://127.0.0.1:5080'
const get = async (path) => {
  const response = await fetch(base + '/api/' + path + '?project=prod')
  assert.equal(response.status, 200)
  return response.json()
}
try {
  const { summarize } = await vite.ssrLoadModule('/src/model.ts')
  const { AppContext } = await vite.ssrLoadModule('/src/api.tsx')
  const { OverviewPage, Services } = await vite.ssrLoadModule('/src/Overview.tsx')
  const { Dashboards, Metrics, ServiceMap, Explorer } = await vite.ssrLoadModule('/src/Explore.tsx')
  const { Incidents, Slos, Deployments, Alerts, Usage } = await vite.ssrLoadModule('/src/Manage.tsx')
  const { Labs } = await vite.ssrLoadModule('/src/Labs.tsx')
  const state = await get('state'),
    raw = await get('overview'),
    data = summarize(raw)
  assert.ok(data.services.length >= 12)
  assert.ok(data.times.length > 45)
  const props = { state, data, service: '', query: '', trace: '', until: state.now, window: 60, stamp: 0 }
  for (const component of [
    OverviewPage,
    Services,
    Dashboards,
    Metrics,
    ServiceMap,
    Explorer,
    Incidents,
    Slos,
    Deployments,
    Alerts,
    Usage,
    Labs,
  ]) {
    const html = renderToStaticMarkup(
      h(AppContext.Provider, { value: props }, h(component, { kind: 'log' })),
    )
    assert.ok(html.length > 25)
    assert.doesNotMatch(html, /NaN|Infinity/)
    if (component === OverviewPage) {
      assert.match(html, /api-gateway/)
      assert.match(html, /Service health/)
      assert.match(html, /Request throughput/)
      assert.match(html, /Healthy/)
    }
    console.log('PASS', component.name, html.length)
  }
  console.log(
    'Series',
    data.series.length,
    'services',
    data.services.map((s) => s.name + ' ' + s.health).join(', '),
  )
  const page = await (await fetch(base)).text()
  const scripts = page.match(/(?:src|href)="\/assets\/[^"]+"/g)
  assert.ok(scripts.length >= 2)
  for (const match of scripts) assert.equal((await fetch(base + match.split('"')[1])).status, 200)
  console.log('PASS static asset delivery')
} finally {
  await vite.close()
}
