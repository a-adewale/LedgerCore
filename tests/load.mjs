import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { performance } from 'node:perf_hooks'
import { setTimeout as delay } from 'node:timers/promises'

const base = process.env.LEDGER_URL ?? 'http://127.0.0.1:5080'
const count = Number(process.env.LEDGER_REQUESTS ?? 160)
const concurrency = Number(process.env.LEDGER_CONCURRENCY ?? 8)
assert.ok(Number.isInteger(count) && count >= 1 && count <= 10_000)
assert.ok(Number.isInteger(concurrency) && concurrency >= 1 && concurrency <= 100)
const config = await fetch(base + '/api/config').then(response => response.json())
assert.equal(config.demo, true, 'Use a disposable LedgerCore demo database.')

const timings = []
const results = new Map()
let retries = 0
const key = randomUUID()
const headers = { 'X-Demo-User': 'demo-customer', 'Content-Type': 'application/json' }
const body = JSON.stringify({
  fromId: '10000000-0000-0000-0000-000000000001', toId: '10000000-0000-0000-0000-000000000003', amount: 1
})
let position = 0
let id
const started = performance.now()
await Promise.all(Array.from({ length: concurrency }, async () => {
  while (position < count) {
    const requestNumber = position++
    const start = performance.now()
    const idempotencyKey = requestNumber % 2 === 0 ? key : randomUUID()
    let response
    for (let attempt = 0; ; attempt++) {
      response = await fetch(base + '/api/payments', { method: 'POST', headers: {
        ...headers, 'Idempotency-Key': idempotencyKey
      }, body })
      if (response.status !== 503 || attempt === 2) break
      const wait = Number(response.headers.get('Retry-After')) || 1
      await response.body?.cancel()
      retries++
      await delay(wait * 1000)
    }
    results.set(response.status, (results.get(response.status) ?? 0) + 1)
    const payload = await response.json()
    if (response.ok && requestNumber % 2 === 0) {
      id ??= payload.id
      assert.equal(payload.id, id)
    }
    timings.push(performance.now() - start)
  }
}))
const seconds = (performance.now() - started) / 1000
timings.sort((a, b) => a - b)
const percentile = fraction => Math.round(timings[Math.ceil(timings.length * fraction) - 1])
console.log(JSON.stringify({
  requests: count, concurrency, retries, statuses: Object.fromEntries(results), requestsPerSecond: Math.round(count / seconds),
  p50Ms: percentile(.5), p95Ms: percentile(.95), p99Ms: percentile(.99)
}, null, 2))
assert.equal(results.get(200), count, 'Every load request should post or replay successfully.')
