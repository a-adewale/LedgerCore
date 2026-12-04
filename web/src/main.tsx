import { useCallback, useEffect, useRef, useState } from 'react'
import type { FormEvent, ReactNode } from 'react'
import { UserManager } from 'oidc-client-ts'
import { createRoot } from 'react-dom/client'
import './styles.css'

type Config = { demo: boolean; authority?: string; clientId?: string; scope?: string; paystackEnabled?: boolean }
type Member = { id: string; name: string; role: string }
type ManagedMember = Member & { subject: string; active: boolean }
type Currency = 'USD' | 'NGN'
type Account = { id: string; name: string; balance: number; currency: Currency }
type Payment = { id: string; fromId: string; toId: string; amount: number; memo: string; state: string; createdAt: string; dueAt?: string; settlementReference?: string; currency: Currency }
type Checkout = { id: string; checkoutUrl?: string; credited: boolean }
type Day = { day: string; incoming: string; outgoing: string }
type Notice = { id: number; message: string; paymentId: string; at: string }
type Audit = { id: number; action: string; targetId: string; actorId?: string; traceId?: string; at: string }
type ReconciliationReport = { start: string; end: string; matched: number; missingFromStatement: string[]; missingFromLedger: string[]; mismatches: { paymentId: string; statement: number; ledger: number }[] }
type ReconciliationRun = { id: string; at: string; report: string }
type Page = 'Overview' | 'Accounts' | 'Transactions' | 'Approvals' | 'Notifications' | 'Administration'
type Api = <T>(path: string, init?: RequestInit) => Promise<T>

const personas = [
  ['demo-customer', 'Alex Morgan · Customer'], ['demo-beneficiary', 'Jordan Ellis · Customer'],
  ['demo-reviewer', 'Sam Rivera · Reviewer'], ['demo-approver', 'Taylor Brooks · Approver'], ['demo-admin', 'Casey Chen · Admin']
]
const states = ['Posted', 'Scheduled', 'Awaiting review', 'Awaiting approval', 'Rejected', 'Failed']
function money(value: number | bigint | string, currency: Currency = 'USD') {
  const units = BigInt(value)
  const whole = new Intl.NumberFormat('en-US').format(units / 100n)
  return (currency === 'NGN' ? '₦' : '$') + whole + '.' + (units % 100n).toString().padStart(2, '0')
}

function parseAmount(value: string, currency: Currency = 'USD') {
  if (!/^\d+(\.\d{0,2})?$/.test(value)) throw new Error('Enter an amount in ' + currency + ' with up to two decimal places.')
  const [whole, fraction = ''] = value.split('.')
  const amount = BigInt(whole) * 100n + BigInt(fraction.padEnd(2, '0'))
  if (amount < 1n || amount > 9000000000000000n) throw new Error('Enter a valid transfer amount.')
  return Number(amount)
}
const date = (value: string) => new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', year: 'numeric', timeZone: 'UTC' }).format(new Date(value))
const errorText = (error: unknown) => error instanceof Error ? error.message : 'Something went wrong.'
const beneficiary = '10000000-0000-0000-0000-000000000003'

class RequestError extends Error {
  constructor(readonly status: number, message: string) { super(message) }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch('/api' + path, init)
  if (!response.ok) {
    const body = await response.json().catch(() => ({}))
    throw new RequestError(response.status, body.detail || body.title || (response.status === 401 ? 'Sign in to continue.' : 'Request failed (' + response.status + ').'))
  }
  return response.json()
}

function App() {
  const [config, setConfig] = useState<Config>()
  const [manager, setManager] = useState<UserManager>()
  const [token, setToken] = useState('')
  const [persona, setPersona] = useState(() => {
    const stored = sessionStorage.getItem('ledger-demo')
    return personas.some(([id]) => id === stored) ? stored! : personas[0][0]
  })
  const [error, setError] = useState('')
  const [ready, setReady] = useState(false)
  useEffect(() => {
    let active = true
    let unsubscribe: (() => void) | undefined
    async function initialize() {
      const cfg = await request<Config>('/config')
      if (!active) return
      setConfig(cfg)
      if (!cfg.demo && cfg.authority && cfg.clientId) {
        const oidc = new UserManager({
          authority: cfg.authority, client_id: cfg.clientId,
          redirect_uri: location.origin + '/callback',
          post_logout_redirect_uri: location.origin,
          scope: cfg.scope || 'openid profile', automaticSilentRenew: false
        })
        const user = location.pathname === '/callback'
          ? await oidc.signinRedirectCallback()
          : await oidc.getUser()
        if (!active) return
        if (location.pathname === '/callback') history.replaceState({}, '', '/')
        unsubscribe = oidc.events.addAccessTokenExpired(() => setToken(''))
        setManager(oidc)
        setToken(user && !user.expired ? user.access_token : '')
      }
      setReady(true)
    }
    void initialize().catch(e => { if (active) { setError(errorText(e)); setReady(true) } })
    return () => { active = false; unsubscribe?.() }
  }, [])
  const api: Api = (path, init) => {
    const headers = new Headers(init?.headers)
    if (init?.body) headers.set('Content-Type', 'application/json')
    if (config?.demo) headers.set('X-Demo-User', persona)
    else headers.set('Authorization', 'Bearer ' + token)
    return request(path, { ...init, headers })
  }
  if (!ready || (!config?.demo && !token)) return <main className="signin">
    <div className="signin-card">
      <Brand />
      <h1>{ready ? 'Sign in to LedgerCore' : 'Loading LedgerCore'}</h1>
      {error && <p role="alert" className="error">{error}</p>}
      {manager && <button className="primary" onClick={() => void manager.signinRedirect().catch(e => setError(errorText(e)))}>Continue with your organization</button>}
      {ready && !manager && !error && <p>Configure your organization’s identity provider to continue</p>}
    </div>
  </main>
  return <Workspace key={config?.demo ? persona : token} api={api} demo={!!config?.demo} paystackEnabled={!!config?.paystackEnabled}
    sessionControl={config?.demo
      ? <select aria-label="Demo identity" value={persona} onChange={e => { sessionStorage.setItem('ledger-demo', e.target.value); setPersona(e.target.value) }}>
          {personas.map(([id, name]) => <option key={id} value={id}>{name}</option>)}
        </select>
      : <button className="quiet" onClick={() => void manager?.signoutRedirect().catch(e => setError(errorText(e)))}>Sign out</button>}
    sessionError={error} />
}

function Brand() {
  return <div className="brand"><span className="brand-mark" aria-hidden="true"><i /><i /><i /></span><span>LedgerCore</span></div>
}

const icons = {
  Overview: 'M3 3h18v18H3z M3 9h18 M10 9v12',
  Accounts: 'M3 6h18v14H3z M3 10h18 M7 15h4',
  Transactions: 'M4 8h16 M16 4l4 4-4 4 M20 16H4 M8 12l-4 4 4 4',
  Approvals: 'M9 12l2 2 4-4 M5 3h14v18H5z',
  Notifications: 'M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9 M10 21h4',
  Administration: 'M12 22s7-3 7-9V5l-7-3-7 3v8c0 6 7 9 7 9z M9 12l2 2 4-4',
  add: 'M12 5v14 M5 12h14',
  close: 'm6 6 12 12 M18 6 6 18',
  incoming: 'M18 6 6 18 M6 9v9h9',
  outgoing: 'M6 18 18 6 M9 6h9v9',
} satisfies Record<Page | 'add' | 'close' | 'incoming' | 'outgoing', string>

function Icon({ name }: { name: keyof typeof icons }) {
  return <svg className="icon" aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round">
    <path d={icons[name]} />
  </svg>
}

const pageDescriptions: Record<Page, string> = {
  Overview: 'Balances, cash flow, and recent payments',
  Accounts: 'Available balances and account IDs',
  Transactions: 'Find payments by account, status, or date',
  Approvals: 'Review payments awaiting a decision',
  Notifications: 'Updates on your payments',
  Administration: 'Manage access, funding, and reconciliation',
}

function Workspace({ api, demo, paystackEnabled, sessionControl, sessionError }: { api: Api; demo: boolean; paystackEnabled: boolean; sessionControl: ReactNode; sessionError: string }) {
  const apiRef = useRef(api)
  const [member, setMember] = useState<Member>()
  const [accounts, setAccounts] = useState<Account[]>([])
  const [page, setPage] = useState<Page>('Overview')
  const [transfer, setTransfer] = useState(false)
  const [funding, setFunding] = useState(false)
  const [revision, setRevision] = useState(0)
  const [confirmation, setConfirmation] = useState('')
  const [error, setError] = useState('')
  useEffect(() => {
    let active = true
    Promise.all([apiRef.current<Member>('/me'), apiRef.current<Account[]>('/accounts')])
      .then(([profile, list]) => { if (active) { setMember(profile); setAccounts(list); setError('') } })
      .catch(e => { if (active) setError(errorText(e)) })
    return () => { active = false }
  }, [revision])
  const pages: Page[] = ['Overview', 'Accounts', 'Transactions', 'Notifications']
  if (member?.role === 'Reviewer' || member?.role === 'Approver') pages.splice(3, 0, 'Approvals')
  if (member?.role === 'Admin') pages.push('Administration')
  const refresh = useCallback(() => setRevision(value => value + 1), [])
  const usdAccounts = accounts.filter(account => account.currency !== 'NGN')
  return <div className="layout">
    <aside className="sidebar">
      <Brand />
      <nav aria-label="Main navigation">
        {pages.map(name => <button key={name} aria-current={page === name ? 'page' : undefined}
          onClick={() => { setPage(name); setConfirmation('') }}><Icon name={name} />{name}</button>)}
      </nav>
      <div className="sidebar-footer"><span className="avatar" aria-hidden="true">{member?.name.split(' ').slice(0, 2).map(name => name[0]).join('') || 'LC'}</span>
        <div><strong>{member?.name || 'LedgerCore'}</strong>{member && <small>{member.role}</small>}</div>
      </div>
    </aside>
    <div className="main">
      <header className="topbar"><span>{demo ? 'Demo workspace' : 'Banking workspace'}</span>{sessionControl}</header>
      <main className="content">
        <div className="page-heading"><div><h1>{page}</h1><p>{pageDescriptions[page]}</p></div>
          <div className="row-actions">
            {paystackEnabled && member?.role === 'Customer' && <button onClick={() => setFunding(true)}>Fund in naira</button>}
            {!!usdAccounts.length && <button className="primary" onClick={() => setTransfer(true)}><Icon name="add" />New transfer</button>}
          </div>
        </div>
        {(error || sessionError) && <p role="alert" className="error">{error || sessionError}</p>}
        {confirmation && <p className="success" role="status">{confirmation}</p>}
        {member?.role === 'Customer' && <FundingReturn api={apiRef.current} credited={refresh} />}
        {!member && !error && <p role="status">Loading workspace…</p>}
        {member && page === 'Overview' && <Overview api={apiRef.current} accounts={accounts} revision={revision} go={setPage} />}
        {member && page === 'Accounts' && <AccountGrid accounts={accounts} />}
        {member && page === 'Transactions' && <Transactions api={apiRef.current} accounts={accounts} revision={revision} />}
        {member && page === 'Approvals' && <Approvals api={apiRef.current} accounts={accounts} />}
        {member && page === 'Notifications' && <Notifications api={apiRef.current} revision={revision} />}
        {member && page === 'Administration' && <Admin api={apiRef.current} />}
      </main>
    </div>
    {funding && <NairaFunding api={apiRef.current} close={() => setFunding(false)} />}
    {transfer && <Transfer api={apiRef.current} accounts={usdAccounts} demo={demo} close={() => setTransfer(false)}
      complete={payment => { setTransfer(false); refresh(); setConfirmation(payment.state + ' · Reference ' + payment.id) }} />}
  </div>
}

function useData<T>(api: Api, path: string, revision = 0) {
  const [result, setResult] = useState<{ data?: T; error?: string }>({})
  useEffect(() => {
    let active = true
    setResult({})
    api<T>(path).then(data => { if (active) setResult({ data }) })
      .catch(e => { if (active) setResult({ error: errorText(e) }) })
    return () => { active = false }
  }, [api, path, revision])
  return result
}

function DataState({ error }: { error?: string }) {
  return <p role={error ? 'alert' : 'status'} className={error ? 'error' : 'muted'}>{error || 'Loading…'}</p>
}

function NairaFunding({ api, close }: { api: Api; close: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const attempt = useRef<{ id: string; amount: number; email: string } | undefined>(undefined)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  useEffect(() => { dialog.current?.showModal() }, [])

  async function start(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    setPending(true)
    setError('')
    try {
      const amount = parseAmount(String(form.get('amount')).trim(), 'NGN')
      const email = String(form.get('email')).trim()
      if (!attempt.current || attempt.current.amount !== amount || attempt.current.email !== email)
        attempt.current = { id: crypto.randomUUID(), amount, email }
      const checkout = await api<Checkout>('/paystack/checkouts', { method: 'POST', body: JSON.stringify(attempt.current) })
      if (!checkout.checkoutUrl) throw new Error('Paystack did not provide a checkout link.')
      sessionStorage.setItem('ledger-funding-reference', checkout.id.replaceAll('-', ''))
      location.assign(checkout.checkoutUrl)
    } catch (e) {
      setError(errorText(e))
      setPending(false)
    }
  }

  return <dialog className="transfer-dialog" aria-labelledby="funding-title" ref={dialog} onCancel={event => {
    event.preventDefault()
    if (!pending) close()
  }}>
    <form onSubmit={start}>
      <div className="section-heading">
        <h2 id="funding-title">Fund in naira</h2>
        <button type="button" className="quiet icon-button" aria-label="Close funding" onClick={close} disabled={pending}><Icon name="close" /></button>
      </div>
      <div className="form-stack">
        <p className="muted">Pay with Paystack to add funds to your naira balance</p>
        <label>Receipt email<input name="email" type="email" autoComplete="email" maxLength={254} required disabled={pending} /></label>
        <label>Amount (NGN)<input name="amount" inputMode="decimal" placeholder="0.00" required disabled={pending} /></label>
      </div>
      {error && <p className="error" role="alert">{error}</p>}
      <div className="dialog-actions"><button className="primary" disabled={pending}>{pending ? 'Opening Paystack…' : 'Continue to Paystack'}</button></div>
    </form>
  </dialog>
}

function FundingReturn({ api, credited }: { api: Api; credited: () => void }) {
  const [reference, setReference] = useState(() => {
    const value = new URLSearchParams(location.search).get('reference') || sessionStorage.getItem('ledger-funding-reference')
    return value && /^[a-f0-9]{32}$/i.test(value) ? value : ''
  })
  const [attempt, setAttempt] = useState(0)
  const [result, setResult] = useState<'checking' | 'pending' | 'credited' | 'error'>('checking')
  const [error, setError] = useState('')
  useEffect(() => {
    if (!reference) return
    let active = true
    const id = reference.replace(/^(........)(....)(....)(....)(............)$/, '$1-$2-$3-$4-$5')
    api<Checkout>('/paystack/checkouts/' + id + '/verify', { method: 'POST' })
      .then(checkout => {
        if (!active) return
        if (checkout.credited) {
          clearFundingReference()
          setReference('')
          setResult('credited')
          credited()
        } else setResult('pending')
      })
      .catch(e => { if (active) { setError(errorText(e)); setResult('error') } })
    return () => { active = false }
  }, [api, attempt, credited, reference])

  if (result === 'credited') return <p className="success" role="status">Paystack payment credited to your naira balance</p>
  if (!reference) return null
  if (result === 'checking') return <p className="muted" role="status">Checking your Paystack payment…</p>
  return <div className={result === 'error' ? 'error' : 'panel'}>
    <p role={result === 'error' ? 'alert' : 'status'}>{result === 'error' ? error : 'Paystack has not confirmed this payment yet'}</p>
    <div className="row-actions">
      <button onClick={() => { setResult('checking'); setAttempt(value => value + 1) }}>Check payment</button>
      <button className="quiet" onClick={() => { clearFundingReference(); setReference('') }}>Dismiss</button>
    </div>
  </div>
}

function clearFundingReference() {
  sessionStorage.removeItem('ledger-funding-reference')
  const url = new URL(location.href)
  url.searchParams.delete('reference')
  url.searchParams.delete('trxref')
  history.replaceState(history.state, '', url)
}

function AccountGrid({ accounts }: { accounts: Account[] }) {
  return accounts.length ? <div className="account-grid">{accounts.map(account => <article className="panel account" key={account.id}>
    <h3>{account.name}</h3><strong>{money(account.balance, account.currency)}</strong><small>Available balance · {account.currency || 'USD'}</small>
    {account.currency !== 'NGN' && <button className="quiet account-id" title={account.id} onClick={async e => {
      const button = e.currentTarget
      try { await navigator.clipboard.writeText(account.id); button.textContent = 'Copied' }
      catch { button.textContent = account.id }
    }}>Copy account ID · {account.id.slice(-4)}</button>}
  </article>)}</div> : <div className="panel"><p className="empty">No accounts assigned</p></div>
}

function Overview({ api, accounts, revision, go }: { api: Api; accounts: Account[]; revision: number; go: (page: Page) => void }) {
  const activity = useData<Payment[]>(api, '/payments', revision)
  const report = useData<Day[]>(api, '/report', revision)
  const dollars = accounts.filter(account => account.currency !== 'NGN')
  const naira = accounts.find(account => account.currency === 'NGN')
  const total = dollars.reduce((sum, account) => sum + BigInt(account.balance), 0n)
  return <>
    <div className="overview-grid">
      <section className="panel balance">
        <div className="balance-inner"><span>Total available balance</span><strong>{money(total)}</strong>
          <small>USD · Across {dollars.length} {dollars.length === 1 ? 'account' : 'accounts'}</small>
          {naira && <div className="section"><span>Naira balance</span><strong>{money(naira.balance, 'NGN')}</strong><small>NGN</small></div>}
        </div>
        <button onClick={() => go('Accounts')}>View accounts</button>
      </section>
      <section className="panel chart-panel"><div className="section-heading"><div><h2>Cash flow</h2><p>Last 30 days · USD · UTC</p></div></div>
        {report.data ? <Chart rows={report.data} /> : <DataState error={report.error} />}
      </section>
    </div>
    <section className="section"><div className="section-heading"><h2>Your accounts</h2><button className="quiet" onClick={() => go('Accounts')}>View all accounts</button></div><AccountGrid accounts={accounts} /></section>
    <section className="panel section"><div className="section-heading"><h2>Recent transactions</h2>
      <button className="quiet" onClick={() => go('Transactions')}>View all transactions</button></div>
      {activity.data ? <PaymentTable rows={activity.data.slice(0, 5)} accounts={accounts} /> : <DataState error={activity.error} />}
    </section>
  </>
}

function Chart({ rows }: { rows: Day[] }) {
  const end = new Date()
  const days = Array.from({ length: 30 }, (_, index) => {
    const current = new Date(Date.UTC(end.getUTCFullYear(), end.getUTCMonth(), end.getUTCDate() - 29 + index))
    const iso = current.toISOString().slice(0, 10)
    return rows.find(row => row.day.slice(0, 10) === iso) || { day: iso, incoming: '0', outgoing: '0' }
  })
  const peak = Math.max(100, ...days.flatMap(row => [Number(row.incoming), Number(row.outgoing)]))
  const magnitude = 10 ** Math.floor(Math.log10(peak))
  const max = Math.ceil(peak / magnitude) * magnitude
  const chartMoney = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', notation: 'compact', maximumFractionDigits: 1 })
  const chartDate = new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', timeZone: 'UTC' })
  return <>
    <div className="chart-legend"><span>Incoming</span><span>Outgoing</span></div>
    <div className="chart-frame" aria-hidden="true">
      <div className="chart-scale"><span>{chartMoney.format(max / 100)}</span><span>$0</span><span>−{chartMoney.format(max / 100)}</span></div>
      <div className="chart">{days.map(row => <div className="bar-group" key={row.day} title={date(row.day) + ' · In ' + money(row.incoming) + ' · Out ' + money(row.outgoing)}>
        <div className="bar-half"><i className="incoming" style={{ height: Number(row.incoming) / max * 100 + '%' }} /></div>
        <div className="bar-half"><i className="outgoing" style={{ height: Number(row.outgoing) / max * 100 + '%' }} /></div>
      </div>)}</div>
      <div className="axis"><span>{chartDate.format(new Date(days[0].day))}</span><span>{chartDate.format(new Date(days[14].day))}</span><span>{chartDate.format(new Date(days[29].day))}</span></div>
    </div>
    <details className="chart-data"><summary>View chart data</summary><div className="table-scroll"><table><thead><tr><th>Day</th><th className="amount">Incoming</th><th className="amount">Outgoing</th></tr></thead>
      <tbody>{days.map(row => <tr key={row.day}><td>{date(row.day)}</td><td className="amount">{money(row.incoming)}</td><td className="amount">{money(row.outgoing)}</td></tr>)}</tbody></table></div>
    </details>
  </>
}

function PaymentTable({ rows, accounts, actions }: { rows: Payment[]; accounts: Account[]; actions?: (payment: Payment) => ReactNode }) {
  if (!rows.length) return <p className="empty">No transactions to display</p>
  const owned = new Set(accounts.map(a => a.id))
  return <div className="table-scroll"><table className="payment-table" role="table"><thead role="rowgroup"><tr role="row">
    <th role="columnheader" scope="col">Transaction</th><th role="columnheader" scope="col">Date</th>
    <th role="columnheader" scope="col">Status</th><th role="columnheader" scope="col" className="amount">Amount</th>
    {actions && <th role="columnheader" scope="col">Decision</th>}
    </tr></thead>
    <tbody role="rowgroup">{rows.map(payment => {
      const outgoing = owned.has(payment.fromId) && !owned.has(payment.toId)
      const incoming = owned.has(payment.toId) && !owned.has(payment.fromId)
      return <tr key={payment.id} role="row">
        <td role="cell"><div className="transaction"><span className="transaction-icon"><Icon name={incoming ? 'incoming' : outgoing ? 'outgoing' : 'Transactions'} /></span>
          <div><strong>{payment.memo || 'Transfer'}</strong><small title={payment.id}>{payment.id.slice(0, 8)} · {accounts.find(a => a.id === (outgoing ? payment.fromId : payment.toId))?.name || 'Payment'}</small>
            {actions && <small>From {payment.fromId}<br />To {payment.toId}{payment.settlementReference && <><br />Settlement {payment.settlementReference}</>}</small>}</div></div></td>
        <td role="cell">{date(payment.createdAt)}{payment.dueAt && <small>Due {date(payment.dueAt)}</small>}</td>
        <td role="cell"><span className={'status ' + payment.state.toLowerCase().replaceAll(' ', '-')}>{payment.state}</span></td>
        <td role="cell" className={'amount ' + (incoming ? 'positive' : '')}>{incoming ? '+' : outgoing ? '−' : ''}{money(payment.amount, payment.currency)}</td>
        {actions && <td role="cell">{actions(payment)}</td>}
      </tr>
    })}</tbody></table></div>
}

function Transactions({ api, accounts, revision }: { api: Api; accounts: Account[]; revision: number }) {
  const [state, setState] = useState('')
  const [account, setAccount] = useState('')
  const [start, setStart] = useState('')
  const [end, setEnd] = useState('')
  const [page, setPage] = useState(0)
  const params = new URLSearchParams({ page: String(page) })
  if (state) params.set('state', state)
  if (account) params.set('account', account)
  if (start) params.set('start', start + 'T00:00:00Z')
  if (end) params.set('end', new Date(new Date(end).getTime() + 86400000).toISOString())
  const result = useData<Payment[]>(api, '/payments?' + params, revision)
  return <section className="panel">
    <div className="filters">
      <label>Status<select value={state} onChange={e => { setState(e.target.value); setPage(0) }}><option value="">All statuses</option>{states.map(s => <option key={s}>{s}</option>)}</select></label>
      <label>Account<select value={account} onChange={e => { setAccount(e.target.value); setPage(0) }}><option value="">All accounts</option>{accounts.map(a => <option key={a.id} value={a.id}>{a.name}</option>)}</select></label>
      <label>From date (UTC)<input type="date" value={start} onChange={e => { setStart(e.target.value); setPage(0) }} /></label>
      <label>Through date (UTC)<input type="date" value={end} onChange={e => { setEnd(e.target.value); setPage(0) }} /></label>
    </div>
    {result.data ? <PaymentTable rows={result.data} accounts={accounts} /> : <DataState error={result.error} />}
    <div className="pagination"><button disabled={!page} onClick={() => setPage(page - 1)}>Previous</button><span>Page {page + 1}</span>
      <button disabled={result.data?.length !== 25} onClick={() => setPage(page + 1)}>Next</button></div>
  </section>
}

function Transfer({ api, accounts, demo, close, complete }: { api: Api; accounts: Account[]; demo: boolean; close: () => void; complete: (payment: Payment) => void }) {
  type Draft = { fromId: string; toId: string; amount: number; memo: string; dueAt: string | null }
  const [draft, setDraft] = useState<Draft>()
  const [error, setError] = useState('')
  const [pending, setPending] = useState(false)
  const [uncertain, setUncertain] = useState(false)
  const [key, setKey] = useState(() => crypto.randomUUID())
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(() => { dialog.current?.showModal() }, [])
  const [fields, setFields] = useState({ fromId: accounts[0].id, toId: '', amount: '', memo: '', dueAt: '' })
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError('')
    if (!draft) {
      if (fields.fromId === fields.toId.trim().toLowerCase()) return setError('Choose a different destination account.')
      try {
        setDraft({ fromId: fields.fromId, toId: fields.toId.trim(), amount: parseAmount(fields.amount.trim()), memo: fields.memo,
          dueAt: fields.dueAt ? new Date(fields.dueAt).toISOString() : null })
      } catch (e) { setError(errorText(e)) }
      return
    }
    setPending(true)
    try { complete(await api<Payment>('/payments', { method: 'POST', headers: { 'Idempotency-Key': key }, body: JSON.stringify(draft) })) }
    catch (e) {
      setUncertain(e instanceof TypeError || e instanceof RequestError && e.status >= 500)
      setError(errorText(e))
    }
    finally { setPending(false) }
  }
  return <dialog className="transfer-dialog" ref={dialog} onCancel={e => { e.preventDefault(); if (!pending && !uncertain) close() }}>
    <form onSubmit={submit}><div className="section-heading"><h2>{draft ? 'Review transfer' : 'New transfer'}</h2>
      <button type="button" className="quiet icon-button" onClick={close} disabled={pending || uncertain} aria-label="Close transfer"><Icon name="close" /></button></div>
      {!draft ? <div className="form-stack">
        <label>From account<select value={fields.fromId} onChange={e => setFields({ ...fields, fromId: e.target.value })}>{accounts.map(a => <option key={a.id} value={a.id}>{a.name} · {money(a.balance)}</option>)}</select></label>
        <label>Destination account ID<input required value={fields.toId} placeholder="Enter account ID" onChange={e => setFields({ ...fields, toId: e.target.value })} /></label>
        {demo && <button type="button" className="quiet inline" onClick={() => setFields({ ...fields, toId: beneficiary })}>Use demo beneficiary</button>}
        <label>Amount (USD)<input required inputMode="decimal" placeholder="0.00" value={fields.amount} onChange={e => setFields({ ...fields, amount: e.target.value })} /></label>
        <label>Memo<input maxLength={200} value={fields.memo} onChange={e => setFields({ ...fields, memo: e.target.value })} /></label>
        <label>Schedule for (optional, local time)<input type="datetime-local" value={fields.dueAt} onChange={e => setFields({ ...fields, dueAt: e.target.value })} /></label>
      </div> : <dl className="review">
        <dt>Amount</dt><dd>{money(draft.amount)}</dd><dt>From</dt><dd>{accounts.find(a => a.id === draft.fromId)?.name}</dd>
        <dt>Destination</dt><dd>{draft.toId}</dd><dt>Send</dt><dd>{draft.dueAt ? new Date(draft.dueAt).toLocaleString() : 'When approved or immediately'}</dd>
        <dt>Approval</dt><dd>{draft.amount >= 1000000 ? 'Review and approval required' : 'Standard transfer'}</dd>
      </dl>}
      {error && <p className="error" role="alert">{error}{uncertain && ' Retry with the same request to confirm its outcome.'}</p>}
      <div className="dialog-actions">{draft && <button type="button" disabled={pending || uncertain} onClick={() => { setDraft(undefined); setKey(crypto.randomUUID()); setError('') }}>Edit details</button>}
        <button className="primary" disabled={pending}>{pending ? 'Submitting…' : draft ? 'Confirm transfer' : 'Review transfer'}</button></div>
    </form>
  </dialog>
}

function Approvals({ api, accounts }: { api: Api; accounts: Account[] }) {
  const [revision, setRevision] = useState(0)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  const queue = useData<Payment[]>(api, '/approvals', revision)
  async function decide(id: string, approve: boolean) {
    setError(''); setPending(true)
    try { await api('/approvals/' + id, { method: 'POST', body: JSON.stringify({ approve }) }); setRevision(revision + 1) }
    catch (e) { setError(errorText(e)) }
    finally { setPending(false) }
  }
  return <section className="panel"><div className="section-heading"><h2>Payment queue</h2><button className="quiet" onClick={() => setRevision(revision + 1)}>Refresh</button></div>
    {error && <p className="error" role="alert">{error}</p>}
    {queue.data ? <PaymentTable rows={queue.data} accounts={accounts} actions={p => <div className="row-actions">
      <button disabled={pending} onClick={() => void decide(p.id, false)}>Reject</button>
      <button className="primary" disabled={pending} onClick={() => void decide(p.id, true)}>Approve stage</button>
    </div>} /> : <DataState error={queue.error} />}
  </section>
}

function Notifications({ api, revision }: { api: Api; revision: number }) {
  const [refresh, setRefresh] = useState(0)
  const result = useData<Notice[]>(api, '/notifications', revision + refresh)
  return <section className="panel"><div className="section-heading"><h2>Payment updates</h2><button className="quiet" onClick={() => setRefresh(refresh + 1)}>Refresh</button></div>
    {result.data ? result.data.length ? <ul className="notices">{result.data.map(n => <li key={n.id}><strong>{n.message}</strong><small>{date(n.at)} · {n.paymentId}</small></li>)}</ul>
      : <p className="empty">No notifications yet</p> : <DataState error={result.error} />}
  </section>
}

function Admin({ api }: { api: Api }) {
  const [tab, setTab] = useState('Users')
  const [revision, setRevision] = useState(0)
  const [page, setPage] = useState(0)
  const [editing, setEditing] = useState<ManagedMember>()
  const [error, setError] = useState('')
  const [saved, setSaved] = useState('')
  const [pending, setPending] = useState(false)
  const [report, setReport] = useState<ReconciliationReport>()
  const users = useData<ManagedMember[]>(api, '/admin/users', revision)
  const audits = useData<Audit[]>(api, '/admin/audit?page=' + page, revision)
  const runs = useData<ReconciliationRun[]>(api, '/admin/reconciliation', revision)
  async function mutate<T>(event: FormEvent<HTMLFormElement>, action: (data: FormData) => Promise<T>, success: string) {
    event.preventDefault()
    const form = event.currentTarget
    setPending(true); setError(''); setSaved('')
    try { await action(new FormData(form)); if (success) setSaved(success); setRevision(revision + 1); form.reset(); setEditing(undefined) }
    catch (e) { setError(errorText(e)) }
    finally { setPending(false) }
  }
  return <section className="panel"><div className="tabs" aria-label="Administration views">
    {['Users', 'Funding', 'Audit trail', 'Reconciliation'].map(name => <button key={name} aria-pressed={tab === name}
      onClick={() => { setTab(name); setError(''); setSaved('') }}>{name}</button>)}</div>
    {error && <p role="alert" className="error">{error}</p>}{saved && <p role="status" className="success">{saved}</p>}
    {tab === 'Users' && (users.data ? <>
      <div className="table-scroll"><table><thead><tr><th>Name</th><th>OIDC subject</th><th>Role</th><th>Status</th><th>Action</th></tr></thead>
        <tbody>{users.data.map(user => <tr key={user.id}><td>{user.name}</td><td>{user.subject}</td><td>{user.role}</td><td>{user.active ? 'Active' : 'Disabled'}</td>
          <td><button onClick={() => setEditing(user)}>Edit</button></td></tr>)}</tbody></table></div>
      <div className="admin-forms">
        <form key={editing?.id || 'new'} className="form-stack" onSubmit={event => void mutate(event, data => api('/admin/users', {
          method: 'PUT', body: JSON.stringify({ subject: data.get('subject'), name: data.get('name'), role: data.get('role'), active: data.get('active') === 'on' })
        }), 'User saved.')}>
          <h3>{editing ? 'Edit user' : 'Provision user'}</h3><label>OIDC subject<input name="subject" readOnly={!!editing} required maxLength={256} defaultValue={editing?.subject} /></label>
          <label>Name<input name="name" required maxLength={120} defaultValue={editing?.name} /></label>
          <label>Role<select name="role" defaultValue={editing?.role || 'Customer'}>{['Customer', 'Reviewer', 'Approver', 'Admin'].map(r => <option key={r}>{r}</option>)}</select></label>
          <label className="check"><input type="checkbox" name="active" defaultChecked={editing?.active ?? true} /> Active</label>
          <div className="row-actions"><button className="primary" disabled={pending}>Save user</button>{editing && <button type="button" onClick={() => setEditing(undefined)}>Cancel edit</button>}</div>
        </form>
        <form className="form-stack" onSubmit={event => void mutate(event, data => api('/admin/accounts', {
          method: 'POST', body: JSON.stringify({ ownerId: data.get('owner'), name: data.get('name') })
        }), 'Account opened.')}>
          <h3>Open account</h3><label>Owner<select name="owner" required><option value="">Select user</option>{users.data.filter(u => u.active).map(u => <option key={u.id} value={u.id}>{u.name}</option>)}</select></label>
          <label>Account name<input name="name" maxLength={120} required /></label><button className="primary" disabled={pending}>Open account</button>
        </form>
      </div>
    </> : <DataState error={users.error} />)}
    {tab === 'Funding' && <form className="form-stack reconcile-form" onSubmit={event => void mutate(event, async data => {
      const result = await api<Payment>('/admin/funding', { method: 'POST', headers: { 'Idempotency-Key': crypto.randomUUID() },
        body: JSON.stringify({ accountId: String(data.get('accountId')).trim(), amount: parseAmount(String(data.get('amount')).trim()),
          reference: String(data.get('reference')).trim() }) })
      setSaved(result.state + ' · Reference ' + result.id)
    }, '')}>
      <h3>Record settled funds</h3>
      <p className="muted">Book funds already settled externally. A reviewer and an approver must authorize posting.</p>
      <label>Destination account ID<input name="accountId" required /></label>
      <label>Amount (USD)<input name="amount" required inputMode="decimal" /></label>
      <label>External settlement reference<input name="reference" required maxLength={128} /></label>
      <button className="primary" disabled={pending}>Submit for review</button>
    </form>}
    {tab === 'Audit trail' && (audits.data ? <>
      <div className="table-scroll"><table><thead><tr><th>Time (UTC)</th><th>Action</th><th>Actor</th><th>Reference</th><th>Trace ID</th></tr></thead>
        <tbody>{audits.data.map(a => <tr key={a.id}><td>{new Date(a.at).toISOString()}</td><td>{a.action}</td><td>{a.actorId || 'System'}</td><td>{a.targetId}</td><td>{a.traceId || '—'}</td></tr>)}</tbody></table></div>
      <div className="pagination"><button disabled={!page} onClick={() => setPage(page - 1)}>Previous</button><span>Page {page + 1}</span><button disabled={audits.data.length !== 50} onClick={() => setPage(page + 1)}>Next</button></div>
    </> : <DataState error={audits.error} />)}
    {tab === 'Reconciliation' && <>
      <form className="form-stack reconcile-form" onSubmit={event => void mutate(event, async data => {
        const rows = JSON.parse(String(data.get('rows')))
        const start = String(data.get('start')) + 'T00:00:00Z'
        const end = new Date(new Date(String(data.get('end'))).getTime() + 86400000).toISOString()
        const result = await api<{ report: ReconciliationReport }>('/admin/reconciliation', { method: 'POST', body: JSON.stringify({ start, end, rows }) })
        setReport(result.report)
      }, 'Reconciliation completed.')}>
        <div className="filters"><label>Start date (UTC)<input type="date" name="start" required /></label><label>Through date (UTC)<input type="date" name="end" required /></label></div>
        <label>Statement rows (JSON, amount in USD cents)<textarea name="rows" required rows={5} placeholder='[{"paymentId":"…","amount":1200}]' /></label>
        <button className="primary" disabled={pending}>Reconcile statement</button>
      </form>
      {report && <ReconciliationResult report={report} />}
      <h3>Previous runs</h3>
      {runs.data ? runs.data.length ? runs.data.map(run => <details key={run.id} className="history"><summary>{new Date(run.at).toLocaleString()} · {run.id.slice(0, 8)}</summary><ReconciliationResult report={JSON.parse(run.report)} /></details>)
        : <p className="empty">No reconciliation runs yet</p> : <DataState error={runs.error} />}
    </>}
  </section>
}

function ReconciliationResult({ report }: { report: ReconciliationReport }) {
  return <div className="reconcile-result"><strong>{report.matched} matched</strong>
    <ul><li>Missing from statement: {report.missingFromStatement.join(', ') || 'None'}</li>
      <li>Missing from ledger: {report.missingFromLedger.join(', ') || 'None'}</li>
      <li>Amount mismatches: {report.mismatches.length}</li>
      {report.mismatches.map(row => <li key={row.paymentId}>{row.paymentId} · Statement {money(row.statement)} · Ledger {money(row.ledger)}</li>)}</ul></div>
}

createRoot(document.getElementById('root')!).render(<App />)
