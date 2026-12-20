// Requires playwright-core and the local Kutuva storefront. API responses are fixture-mocked.
const { chromium } = require('playwright-core'),
  assert = require('node:assert/strict')
const origin = process.argv[2] || 'http://127.0.0.1:5080/'

async function test(browser, width) {
  const p = await browser.newPage({ viewport: { width, height: 890 } })
  p.setDefaultTimeout(13000)
  const admin = { id: '30000000-0000-0000-0000-000000000001', email: 'owner@example.test', name: 'Kurucu', role: 'super_admin', suspended: false }
  let signedIn = false
  const rows = [
    { ...admin, confirmed: true, test_account: false },
    {
      id: '30000000-0000-0000-0000-000000000002',
      name: 'İstanbul Müşteri',
      email: 'customer@example.test',
      shop: '',
      role: 'customer',
      confirmed: true,
      suspended: false,
      test_account: true,
    },
  ]
  const changes = []
  await p.route(origin + 'api/**', async (r) => {
    const req = r.request()
    const path = new URL(req.url()).pathname
    if (path === '/api/products') return r.fulfill({ json: require('../src/Store/wwwroot/catalog.json') })
    if (path === '/api/me') return r.fulfill({ json: signedIn ? admin : { email: null } })
    if (path === '/api/login') {
      signedIn = true
      return r.fulfill({ json: {} })
    }
    if (path === '/api/users') return r.fulfill({ json: rows })
    if (path === '/api/manage') {
      changes.push(req.postDataJSON())
      return r.fulfill({ json: {} })
    }
    if (path === '/api/operations') {
      const body = req.postDataJSON()
      if (body.area === 'finance')
        return r.fulfill({ json: [{ day: '2026-12-16', orders: 2, cancelled: 0, total: 150000, shipping: 0 }] })
      return r.fulfill({ json: [] })
    }
    if (path === '/api/finance/ledger') return r.fulfill({ json: { connected: false } })
    if (path === '/api/finance/refundable-orders') return r.fulfill({ json: [] })
    if (path === '/api/admin/system') {
      return r.fulfill({
        json: {
          correlationId: 'trace-demo-1234',
          services: [
            { name: 'Store API + DB', status: 'AKTİF', ok: true, latencyMs: 3, detail: 'SQLite' },
            { name: 'Payments Mikroservisi', status: 'AKTİF', ok: true, latencyMs: 7, detail: 'simulator' },
          ],
          metrics: { pendingPayments: 0, paidOrders: 2, totalUsers: 2 },
          audit: [
            {
              id: 1,
              changed: '2026-12-20T20:00:00Z',
              actor: 'owner@example.test',
              account: 'customer@example.test',
              previousRole: 'customer',
              newRole: 'seller',
              suspended: false,
            },
          ],
        },
      })
    }
    return r.fulfill({ status: 404, json: {} })
  })
  p.on('dialog', (d) => d.accept())
  await p.goto(origin + '#kullanicilar', { waitUntil: 'domcontentloaded' })
  await p.fill('form[data-form=login] [name=email]', admin.email)
  await p.fill('form[data-form=login] [name=password]', 'Test-Only-2026!')
  await p.click('form[data-form=login] button.primary')
  await p.waitForSelector('.member')
  assert.equal(await p.locator('.member').count(), 2)
  assert.equal(await p.locator('.member').first().locator('button').count(), 0)
  // Turkish-aware search: 'istanbul' matches 'İstanbul Müşteri'
  await p.fill('.criteria input', 'istanbul')
  assert.equal(await p.locator('.member').count(), 1)
  await p.click('.member summary')
  assert.equal(await p.locator('.member select option[value=super_admin]').count(), 0)
  assert.ok(await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
  await p.selectOption('.member select', 'seller')
  await p.click('[data-task=role]')
  await p.waitForSelector('details:not([open])')
  await p.click('.member summary')
  await p.click('[data-task=freeze]')
  await p.waitForSelector('.frozen')
  await p.click('.member summary')
  await p.click('[data-task=freeze]')
  await p.waitForSelector('.frozen', { state: 'detached' })
  assert.deepEqual(
    changes.map((c) => [c.newRole, c.newSuspended]),
    [
      ['seller', false],
      ['seller', true],
      ['seller', false],
    ],
  )
  // Navigate to Finance panel via ASP.NET Core operations endpoint
  await p.click('a[href="#muhasebe"]')
  await p.getByText('Günlük sipariş raporu').waitFor()
  // Navigate to Super Admin Sistem panel (Health + Audit Log)
  await p.click('a[href="#sistem"]')
  await p.getByText('Canlı servis sağlığı').waitFor()
  await p.getByText('trace-demo-1234').waitFor()
  // Check public legal page renders cleanly
  await p.click('footer a[href="#kvkk"]')
  await p.getByText('KVKK Aydınlatma Metni').waitFor()
  console.log('PASS Super Admin, Sistem, Finance & Legal', width, 'px')
  await p.close()
}

const launchOptions =
  process.env.PW_CHANNEL || process.platform === 'win32'
    ? { channel: process.env.PW_CHANNEL || 'msedge', headless: true }
    : { headless: true }
;(async () => {
  const browser = await chromium.launch(launchOptions)
  try {
    await Promise.all([390, 1366].map((width) => test(browser, width)))
  } finally {
    await browser.close()
  }
})().catch((e) => {
  console.error(e.message)
  process.exitCode = 1
})
