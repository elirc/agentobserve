import { createContext, useContext, useEffect, useState } from 'react'
import type { ReactNode } from 'react'
import type { State, Overview } from './model'

// Leave a read slot for concurrent user actions. Large dashboard grids otherwise
// submit every panel in one frame and overload the four-reader API.
let activeReads = 0
const waiting: (() => void)[] = []
export async function request<T>(url: string, body?: unknown): Promise<T> {
  if (body) return send<T>(url, body)
  if (activeReads >= 3) await new Promise<void>((resume) => waiting.push(resume))
  else activeReads++
  try {
    return await send<T>(url)
  } finally {
    const next = waiting.shift()
    if (next) next()
    else activeReads--
  }
}
async function send<T>(url: string, body?: unknown): Promise<T> {
  const res = await fetch('/api/' + url, {
    method: body ? 'POST' : 'GET',
    headers: {
      ...(sessionStorage.pulseToken ? { Authorization: 'Bearer ' + sessionStorage.pulseToken } : {}),
      ...(body ? { 'Content-Type': 'application/json' } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
  })
  if (!res.ok) {
    const err = await res.json().catch(() => null)
    throw new Error(
      res.status === 401
        ? 'Sign in'
        : (err?.error ??
          (res.status === 429 ? 'Busy. Retry in a few seconds.' : 'Request failed (' + res.status + ')')),
    )
  }
  return res.json()
}
export const params = (obj: Record<string, string | number>) =>
  new URLSearchParams(Object.entries(obj).map(([k, v]) => [k, String(v)])).toString()
export type Action = Record<string, string | number>
export type Context = {
  state: State
  data: Overview
  window: number
  until: number
  stamp: number
  service: string
  trace: string
  query: string
  go: (page: string, service?: string, trace?: string, q?: string) => void
  run: (form: Action, switchTo?: boolean) => Promise<boolean>
  reload: () => void
  modal: (title: string, body: ReactNode) => void
  close: () => void
  notify: (msg: string) => void
}
export const AppContext = createContext<Context>(null!)
export const usePulse = () => useContext(AppContext)
export function useData<T>(path: string, args: Record<string, string | number> = {}, timed = true) {
  const { state, stamp, until, window } = usePulse()
  const url =
    path +
    '?' +
    params({
      project: state.project.id,
      ...(timed ? { from: until - window * 60000, to: until } : {}),
      ...args,
    })
  const [data, set] = useState<{ value?: T; error?: string; key: string }>({ key: '' })
  useEffect(() => {
    let active = true
    request<T>(url)
      .then((value) => {
        if (active) set({ value, key: url })
      })
      .catch((e) => {
        if (active) set({ error: e.message, key: url })
      })
    return () => {
      active = false
    }
  }, [url, stamp])
  return data
}
export function Empty({ children }: { children?: ReactNode }) {
  return <div className="empty">{children ?? 'No data for this selection. Try a wider time range.'}</div>
}
export function Badge({ text }: { text: string }) {
  const color = /P1|Critical|ERROR|Failed|Firing|Open|Exhausted/.test(text)
    ? 'red'
    : /P2|Degraded|WARN|Investigating|Monitoring|Pending/.test(text)
      ? 'amber'
      : /Resolved|Healthy|Delivered|OK|On track/.test(text)
        ? 'green'
        : 'neutral'
  return (
    <span className={'badge ' + color}>
      <i />
      {text}
    </span>
  )
}
