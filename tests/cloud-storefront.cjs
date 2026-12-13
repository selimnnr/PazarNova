// Read-only smoke test. No emails, accounts, product edits or checkout requests.
const assert = require('node:assert/strict')
const { chromium } = require('playwright-core')
const url = process.argv[2] || 'http://127.0.0.1:5080/'

async function check(browser, width) {
  const page = await browser.newPage({ viewport: { width, height: 880 } })
  page.setDefaultTimeout(15000)
  const errors = []
  page.on('pageerror', (err) => errors.push(err.message))
  await page.addInitScript(() => localStorage.setItem('pn.demo.user', '"admin"'))
  const response = page.waitForResponse((r) => r.url().includes('.supabase.co/rest/v1/pn_products?'))
  await page.goto(url, { waitUntil: 'domcontentloaded' })
  const catalog = await response
  assert.equal(catalog.status(), 200)
  const products = await catalog.json()
  assert.ok(products.length > 0 && products.every((p) => p.active))
  await page.locator('article').first().waitFor()
  assert.match(await page.locator('#store-mode').innerText(), /Supabase/)
  await page.locator('article [data-action^="add:"]').first().click()
  await page.locator('#count').filter({ hasText: '1' }).waitFor()
  await page.keyboard.press('Escape')
  await page.locator('.new-product').click()
  await page.locator('[data-form=login]').waitFor()
  assert.equal(await page.locator('.edit, [data-do^="demo:"]').count(), 0)
  await page.locator('#workspace a[href="#kayit"]').first().click()
  await page.locator('[data-form=register]').waitFor()
  assert.equal(await page.locator('[data-form=register] input[type=tel]').count(), 0)
  assert.deepEqual(errors, [])
  console.log(
    'PASS',
    width,
    'px · Supabase catalog',
    products.length,
    '· cart · seller access · registration form',
  )
  await page.close()
}

async function verifyMethods(browser) {
  const page = await browser.newPage()
  page.setDefaultTimeout(10000)
  let settings
  await page.route('**/auth/v1/settings', (route) =>
    route.fulfill({ json: settings, headers: { 'Access-Control-Allow-Origin': '*' } }),
  )
  for (const [google, phone] of [
    [false, false],
    [true, false],
    [false, true],
    [true, true],
  ]) {
    settings = { external: { google, phone }, phone_autoconfirm: false, sms_provider: phone ? 'test' : null }
    await page.goto(url + '?methods=' + google + phone + '#kayit', { waitUntil: 'domcontentloaded' })
    await page.locator('[data-form=register]').waitFor()
    assert.equal(await page.locator('[data-do=google]:enabled').count(), Number(google))
    assert.equal(await page.locator('[data-do=phone]:enabled').count(), Number(phone))
    assert.equal(await page.locator('.signin .divider').count(), Number(google || phone))
    assert.equal(await page.locator('input[type=tel]').count(), 0)
  }
  await page.route('**/auth/v1/authorize**', (route) =>
    route.fulfill({ body: 'ok', contentType: 'text/html' }),
  )
  await page.click('[data-do=google]')
  await page.waitForURL('**/auth/v1/authorize**')
  const params = new URL(page.url()).searchParams
  assert.equal(params.get('provider'), 'google')
  assert.ok(params.get('code_challenge'))
  await page.close()
  console.log('PASS mock providers · optional SMS · Google PKCE')
}

;(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true })
  try {
    await verifyMethods(browser)
    await Promise.all([390, 1366].map((width) => check(browser, width)))
  } finally {
    await browser.close()
  }
})().catch((err) => {
  console.error(err.message)
  process.exitCode = 1
})
