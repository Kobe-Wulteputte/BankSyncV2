import { auth0 } from '@/auth'
import { toSearchParams, type Query } from '@/utils/query'

export class ApiError extends Error {
  status: number
  title: string
  detail: string | undefined
  errors: Record<string, string[]> | undefined

  constructor(status: number, title: string, detail?: string, errors?: Record<string, string[]>) {
    super(detail ?? title)
    this.status = status
    this.title = title
    this.detail = detail
    this.errors = errors
  }
}

interface RequestOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE'
  body?: unknown
  form?: FormData
  query?: Query
}

const base = import.meta.env.VITE_API_BASE ?? '/api'
let onError: (e: ApiError) => void = () => {}
/** App.vue wires this to the PrimeVue toast; the client itself has no component context. */
export function setApiErrorHandler(handler: (e: ApiError) => void): void {
  onError = handler
}

let login: Promise<never> | undefined
/**
 * The access token. When the session has expired (Auth0 refuses the refresh token) this goes to the login page,
 * which returns to the current page, and never resolves. Other errors, such as being offline, are thrown.
 */
export async function getToken(): Promise<string | undefined> {
  try {
    return await auth0.getAccessTokenSilently()
  } catch (e) {
    const code = (e as { error?: string } | null)?.error ?? ''
    if (!['invalid_grant', 'missing_refresh_token', 'login_required'].includes(code)) throw e
    // One redirect, however many requests find out at the same time.
    login ??= auth0
      .loginWithRedirect({ appState: { target: window.location.pathname + window.location.search } })
      .then(() => new Promise<never>(() => {}))
    return login
  }
}

export async function api<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const token = await getToken()
  const qs = options.query ? toSearchParams(options.query).toString() : ''
  const url = `${base}${path}${qs ? `?${qs}` : ''}`
  const headers: Record<string, string> = { Authorization: `Bearer ${token}` }
  if (options.body !== undefined) headers['Content-Type'] = 'application/json'

  const res = await fetch(url, {
    method: options.method ?? 'GET',
    headers,
    body: options.form ?? (options.body !== undefined ? JSON.stringify(options.body) : undefined),
  })
  if (res.ok) {
    return (res.status === 204 ? undefined : await res.json()) as T
  }

  let problem: Partial<{ title: string; detail: string; errors: Record<string, string[]> }> = {}
  try {
    problem = await res.json()
  } catch {
    // not problem+json; fall back to status text
  }
  const err = new ApiError(res.status, problem.title ?? (res.statusText || `HTTP ${res.status}`), problem.detail, problem.errors)
  onError(err)
  throw err
}
