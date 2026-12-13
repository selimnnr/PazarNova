// Requires Edge, playwright-core and the local storefront. All identities and RPCs are fixtures.
const { chromium } = require('playwright-core'),
  assert = require('node:assert/strict')
const origin = 'http://127.0.0.1:5080/'
async function test(browser, width) {
  const p = await browser.newPage({ viewport: { width, height: 890 } })
  p.setDefaultTimeout(13000)
  const admin = { id: '30000000-0000-0000-0000-000000000001', email: 'owner@example.test' }
  const rows = [
    { ...admin, name: 'Owner', role: 'super_admin', confirmed: true, suspended: false },
    {
      id: '30000000-0000-0000-0000-000000000002',
      name: 'Test Customer',
      email: 'customer@example.test',
      role: 'customer',
      confirmed: true,
      suspended: false,
      test_account: true,
    },
  ]
  const changes = []
  await p.route('**/cloud-config.js', (r) =>
    r.fulfill({
      contentType: 'application/javascript',
      body: "export const cloudConfig={url:'https://fixture.supabase.co',publishableKey:'sb_publishable_fixture'}",
    }),
  )
  await p.route('https://fixture.supabase.co/**', async (r) => {
    const req = r.request(),
      path = new URL(req.url()).pathname
    let json = {}
    if (path.endsWith('pn_products')) json = require('../src/Store/wwwroot/catalog.json')
    else if (path.endsWith('pn_profiles')) json = rows[0]
    else if (path.endsWith('token'))
      json = {
        access_token: 'session',
        refresh_token: 'refresh',
        expires_in: 3600,
        token_type: 'bearer',
        user: admin,
      }
    else if (path.endsWith('pn_users')) json = rows
    else if (path.endsWith('pn_manage')) {
      changes.push(req.postDataJSON())
      json = null
    }
    await r.fulfill({ json, headers: { 'access-control-allow-origin': '*' } })
  })
  p.on('dialog', (d) => d.accept())
  await p.goto(origin + '#kullanicilar', { waitUntil: 'domcontentloaded' })
  await p.fill('form[data-form=login] [name=email]', admin.email)
  await p.fill('form[data-form=login] [name=password]', 'Test-Only-2026')
  await p.click('form[data-form=login] button.primary')
  await p.waitForSelector('.member')
  assert.equal(await p.locator('.member').count(), 2)
  assert.equal(await p.locator('.member').first().locator('button').count(), 0)
  await p.fill('.criteria input', 'Customer')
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
    changes.map((c) => [c.new_role, c.new_suspended]),
    [
      ['seller', false],
      ['seller', true],
      ['seller', false],
    ],
  )
  console.log('PASS Super Admin', width, 'px')
  await p.close()
}
;(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true })
  try {
    await Promise.all([390, 1366].map((width) => test(browser, width)))
  } finally {
    await browser.close()
  }
})().catch((e) => {
  console.error(e.message)
  process.exitCode = 1
})
