import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { setTimeout as delay } from 'node:timers/promises'

const base = process.env.LEDGER_URL ?? 'http://127.0.0.1:5080'
const operating = '10000000-0000-0000-0000-000000000001'
const reserve = '10000000-0000-0000-0000-000000000002'
const beneficiary = '10000000-0000-0000-0000-000000000003'

async function call(path, { user = 'customer', method, key, body } = {}) {
  const headers = new Headers()
  if (user) headers.set('X-Demo-User', 'demo-' + user)
  if (key) headers.set('Idempotency-Key', key)
  if (body) headers.set('Content-Type', 'application/json')
  const response = await fetch(base + '/api' + path, { method, headers, body: body && JSON.stringify(body) })
  return { status: response.status, body: await response.json().catch(() => null) }
}

function expect(result, status) {
  assert.equal(result.status, status, JSON.stringify(result))
  return result.body
}

function payment(amount, { fromId = operating, dueAt, key = randomUUID(), user = 'customer', memo } = {}) {
  return call('/payments', { user, key, method: 'POST', body: { fromId, toId: beneficiary, amount, dueAt, memo } })
}

function decide(id, user, approve = true) {
  return call('/approvals/' + id, { user, method: 'POST', body: { approve } })
}

const initial = expect(await call('/accounts'), 200)
assert.equal(initial.length, 2)
expect(await call('/accounts', { user: '' }), 401)
expect(await call('/admin/users'), 403)
expect(await payment(1, { user: 'beneficiary' }), 404)
assert.equal(expect(await call('/payments', { user: 'reviewer' }), 200).length, 0)
console.log('PASS authentication, account ownership, and role isolation')

const key = randomUUID()
const same = await Promise.all(Array.from({ length: 12 }, () => payment(101, { key })))
assert.equal(new Set(same.map(result => expect(result, 200).id)).size, 1)
const posted = same[0].body
assert.equal(posted.state, 'Posted')
expect(await payment(102, { key }), 409)
const afterReplay = expect(await call('/accounts'), 200).find(a => a.id === operating)
assert.equal(afterReplay.balance, initial.find(a => a.id === operating).balance - 101)
console.log('PASS concurrent idempotent replay and payload mismatch')

const attempts = await Promise.all(Array.from({ length: 8 }, () => payment(900_000, { fromId: reserve })))
assert.equal(attempts.filter(r => r.status === 200).length, 3, JSON.stringify(attempts))
assert.equal(attempts.filter(r => r.status === 409).length, 5)
assert.equal(expect(await call('/accounts'), 200).find(a => a.id === reserve).balance, 750_000)
console.log('PASS concurrent spending preserves the available balance')

const awaitingReview = expect(await payment(1_000_000), 200)
assert.equal(awaitingReview.state, 'Awaiting review')
expect(await decide(awaitingReview.id, 'approver'), 409)
expect(await decide(awaitingReview.id, 'customer'), 403)
assert.equal(expect(await decide(awaitingReview.id, 'reviewer'), 200).state, 'Awaiting approval')
expect(await decide(awaitingReview.id, 'reviewer'), 403)
assert.equal(expect(await decide(awaitingReview.id, 'approver'), 200).state, 'Posted')
const rejected = expect(await payment(1_000_000), 200)
assert.equal(expect(await decide(rejected.id, 'reviewer', false), 200).state, 'Rejected')
console.log('PASS two-stage approval, rejection, and role separation')

const dueAt = new Date(Date.now() + 6000).toISOString()
const scheduledKey = randomUUID()
const scheduled = expect(await payment(220, { dueAt, key: scheduledKey }), 200)
assert.equal(scheduled.state, 'Scheduled')
for (let attempt = 0; attempt < 20; attempt++) {
  await delay(1000)
  const replay = expect(await payment(220, { dueAt, key: scheduledKey }), 200)
  if (replay.state === 'Posted') break
  if (attempt === 19) assert.fail('Scheduler did not post the payment.')
}
const notices = expect(await call('/notifications'), 200)
assert.ok(notices.some(n => n.paymentId === scheduled.id && n.message === 'Posted'))
assert.ok(expect(await call('/notifications', { user: 'beneficiary' }), 200)
  .some(n => n.paymentId === scheduled.id && n.message === 'Incoming transfer posted'))
assert.ok(expect(await call('/report'), 200).some(day => BigInt(day.outgoing) > 0n))
assert.ok(expect(await call('/payments?state=Scheduled'), 200).every(p => p.state === 'Scheduled'))
console.log('PASS scheduled posting, notifications, report, and transaction filtering')

const unknown = randomUUID()
const reconciliation = expect(await call('/admin/reconciliation', {
  user: 'admin', method: 'POST', body: {
    start: new Date(Date.now() - 300_000).toISOString(),
    end: new Date(Date.now() + 300_000).toISOString(),
    rows: [{ paymentId: posted.id, amount: 101 }, { paymentId: scheduled.id, amount: 221 }, { paymentId: unknown, amount: 1 }]
  }
}), 200)
assert.equal(reconciliation.report.matched, 1)
assert.deepEqual(reconciliation.report.missingFromLedger, [unknown])
assert.ok(reconciliation.report.mismatches.some(row => row.paymentId === scheduled.id))
assert.ok(reconciliation.report.missingFromStatement.includes(awaitingReview.id))
const provisioned = expect(await call('/admin/users', {
  user: 'admin', method: 'PUT', body: { subject: 'integration-' + randomUUID(), name: 'Integration User', role: 'Customer', active: true }
}), 200)
expect(await call('/admin/accounts', {
  user: 'admin', method: 'POST', body: { ownerId: provisioned.id, name: 'Integration account' }
}), 200)
assert.ok(expect(await call('/admin/audit', { user: 'admin' }), 200).some(event => event.targetId === reconciliation.id && event.traceId))
console.log('PASS reconciliation, provisioning, account creation, and traceable audit')

const reference = 'statement-' + randomUUID()
const fundingKey = randomUUID()
const fund = (user, key) => call('/admin/funding', {
  user, key, method: 'POST', body: { accountId: operating, amount: 5_000, reference }
})
expect(await fund('customer', fundingKey), 403)
const funding = expect(await fund('admin', fundingKey), 200)
assert.equal(funding.state, 'Awaiting review')
assert.equal(expect(await fund('admin', fundingKey), 200).id, funding.id)
expect(await fund('admin', randomUUID()), 409)
const reviewerQueue = expect(await call('/approvals', { user: 'reviewer' }), 200)
assert.equal(reviewerQueue.find(p => p.id === funding.id)?.settlementReference, reference)
const beforeFunding = expect(await call('/accounts'), 200).find(a => a.id === operating).balance
assert.equal(expect(await decide(funding.id, 'reviewer'), 200).state, 'Awaiting approval')
assert.equal(expect(await decide(funding.id, 'approver'), 200).state, 'Posted')
assert.equal(expect(await call('/accounts'), 200).find(a => a.id === operating).balance, beforeFunding + 5_000)
console.log('PASS approval-gated external funding and duplicate settlement protection')
