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

;(async () => {
  const browser = await chromium.launch({ channel: 'msedge', headless: true })
  try {
    await Promise.all([390, 1366].map((width) => check(browser, width)))
  } finally {
    await browser.close()
  }
})().catch((err) => {
  console.error(err.message)
  process.exitCode = 1
})
