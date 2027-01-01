import { beforeEach, describe, expect, it, vi } from 'vitest'

const auth0 = vi.hoisted(() => ({ getAccessTokenSilently: vi.fn(), loginWithRedirect: vi.fn() }))
vi.mock('@/auth', () => ({ auth0 }))

describe('getToken', () => {
  beforeEach(() => {
    vi.resetModules()
    vi.resetAllMocks()
    auth0.loginWithRedirect.mockResolvedValue(undefined)
  })

  it('sends an expired session to the login page once and returns to the current page', async () => {
    window.history.replaceState(null, '', '/degiro?from=2026-01-01')
    auth0.getAccessTokenSilently.mockRejectedValue(Object.assign(new Error('Unknown or invalid refresh token.'), { error: 'invalid_grant' }))
    const { getToken } = await import('@/api/client')

    const settled = vi.fn()
    void getToken().then(settled, settled)
    void getToken().then(settled, settled)
    await new Promise((r) => setTimeout(r))

    expect(auth0.loginWithRedirect).toHaveBeenCalledExactlyOnceWith({ appState: { target: '/degiro?from=2026-01-01' } })
    expect(settled).not.toHaveBeenCalled()
  })

  it('passes other errors on', async () => {
    auth0.getAccessTokenSilently.mockRejectedValue(new TypeError('Failed to fetch'))
    const { getToken } = await import('@/api/client')

    await expect(getToken()).rejects.toThrow('Failed to fetch')
    expect(auth0.loginWithRedirect).not.toHaveBeenCalled()
  })
})
