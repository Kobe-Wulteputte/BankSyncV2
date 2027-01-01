const MESSAGE = 'banksync-degiro'
export const ACK = 'banksync-degiro-ack'

export const isDegiroMessage = (e: MessageEvent): e is MessageEvent<{ type: string; payload: string }> =>
  /^https:\/\/trader\.degiro\.[a-z]{2,3}$/.test(e.origin) && e.data?.type === MESSAGE && typeof e.data.payload === 'string'

/** `javascript:` link that runs {@link bookmarklet} on trader.degiro.nl and sends the result to `origin`. */
export const bookmarkletHref = (origin: string) =>
  'javascript:' + encodeURIComponent(`(${bookmarklet.toString()})(${JSON.stringify(origin)},${JSON.stringify(MESSAGE)},${JSON.stringify(ACK)})`)

/**
 * Runs in the user's logged-in Degiro tab, stringified, so it must stay self-contained. Fetches the same
 * Transactions.csv as Degiro's export button and posts it to BankSync's /degiro page. It only reads, and the
 * session never leaves the tab.
 */
async function bookmarklet(origin: string, message: string, ack: string) {
  if (!/^trader\.degiro\./.test(location.hostname)) {
    alert('Open trader.degiro.nl, log in, then click this bookmark there.')
    return
  }
  document.getElementById(message)?.remove()
  const bar = document.createElement('div')
  bar.id = message
  bar.style.cssText =
    'position:fixed;z-index:2147483647;left:50%;top:12px;transform:translateX(-50%);max-width:90vw;display:flex;gap:8px;' +
    'align-items:center;padding:12px 16px;border-radius:8px;background:#1e293b;color:#fff;font:14px system-ui;box-shadow:0 4px 16px #0006'
  const button = (label: string, onClick: () => void) => {
    const b = document.createElement('button')
    b.textContent = label
    b.style.cssText = 'padding:4px 10px;border:0;border-radius:6px;background:#38bdf8;color:#000;font:inherit;cursor:pointer'
    b.onclick = onClick
    return b
  }
  const show = (text: string, ...buttons: HTMLButtonElement[]) =>
    bar.replaceChildren('BankSync: ' + text, ...buttons, button('×', () => bar.remove()))
  const get = async (path: string, query: Record<string, string>) => {
    const res = await fetch(path + '?' + new URLSearchParams(query), { credentials: 'include' })
    if (!res.ok) throw new Error(res.status === 401 ? 'log in to Degiro first' : 'HTTP ' + res.status)
    return res
  }

  document.body.appendChild(bar)
  show('fetching your transactions…')
  let payload = ''
  try {
    const { sessionId } = (await (await get('/login/secure/config', {})).json()).data
    const { intAccount } = (await (await get('/pa/secure/client', { sessionId })).json()).data
    const now = new Date()
    const today = [now.getDate(), now.getMonth() + 1].map((n) => String(n).padStart(2, '0')).join('/') + '/' + now.getFullYear()
    const res = await get('/portfolio-reports/secure/v3/transactionReport/csv', {
      intAccount, sessionId, country: 'BE', lang: 'nl', fromDate: '01/01/2010', toDate: today, groupTransactionsByOrder: 'false',
    })
    payload = await res.text()
    if (!payload.includes('ISIN')) throw new Error('unexpected answer')
  } catch (e: any) {
    show(`fetching failed (${e.message}). Export Transactions.csv in Degiro and upload it in BankSync instead.`)
    return
  }

  const send = button('Send to BankSync', () => {
    const target = window.open(origin + '/degiro', 'banksync-degiro')
    if (!target) return show('the popup was blocked. Allow popups and try again.', send)
    show('sending… finish logging in to BankSync in the new tab if it asks.')
    let tries = 0
    // Repeats until acknowledged: the tab may first pass through the BankSync login.
    const timer = setInterval(() => {
      if (++tries > 180) {
        clearInterval(timer)
        return show('BankSync did not answer. Upload Transactions.csv there instead.', send)
      }
      target.postMessage({ type: message, payload }, origin)
    }, 1000)
    window.addEventListener('message', function onAck(e) {
      if (e.origin !== origin || e.data?.type !== ack) return
      clearInterval(timer)
      window.removeEventListener('message', onAck)
      show('sent. The BankSync tab shows the result.')
    })
  })
  show(`${payload.trim().split('\n').length - 1} transactions ready.`, send)
}
