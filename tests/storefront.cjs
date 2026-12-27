// Run with playwright-core and Edge installed. The local run simulates the static demo only in this context.
// node tests/storefront.cjs http://127.0.0.1:5080/
const assert = require('node:assert/strict')
const { chromium } = require('playwright-core')
const url = process.argv[2] || 'http://127.0.0.1:5080/'

async function verify(browser, width) {
  const context = await browser.newContext({ viewport: { width, height: 880 } })
  const errors = []
  context.on('page', (page) => page.on('pageerror', (err) => errors.push(err.message)))
  if (new URL(url).hostname === '127.0.0.1') {
    await context.route(
      (u) => u.origin + u.pathname === url,
      async (route) => {
        const response = await route.fetch()
        await route.fulfill({
          response,
          body: (await response.text()).replace('<html lang=', '<html data-demo lang='),
        })
      },
    )
  }
  const [one, two] = await Promise.all([context.newPage(), context.newPage()])
  const click = (page, selector) => page.locator(selector).first().click()
  const count = async (n) =>
    Promise.all(
      [one, two].map((page) =>
        page.waitForFunction(
          (n) =>
            document.querySelector('#count')?.textContent === String(n) &&
            document.querySelector('[data-action="cart"]').getAttribute('aria-label') ===
              'Sepetim, ' + n + ' ürün',
          n,
          { timeout: 8000 },
        ),
      ),
    )
  const close = async (page) => {
    await page.keyboard.press('Escape')
    await page.waitForSelector('dialog[open]', { state: 'hidden' })
  }
  try {
    await Promise.all(
      [one, two].map(async (page) => {
        await page.goto(url, { waitUntil: 'domcontentloaded' })
        await page.waitForSelector('article .add')
        assert.equal(await page.locator('.sell').isVisible(), true)
        assert.equal(await page.locator('.new-product').count(), 0)
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
      }),
    )
    await count(0)
    await click(two, '[data-action="cart"]')
    await click(one, 'article .add')
    await count(1)
    await two.getByText('Sepetim (1)', { exact: true }).waitFor()
    await click(two, 'dialog [aria-label="Artır"]')
    await count(2)
    await click(one, 'dialog [aria-label="Azalt"]')
    await count(1)
    await close(one)
    await click(one, 'article [data-action="detail:4"]')
    await click(one, 'dialog [data-action="add:4"]')
    await count(2)
    await click(two, 'dialog [data-action="remove:4"]')
    await count(1)
    await one.reload({ waitUntil: 'domcontentloaded' })
    await count(1)
    await close(two)
    // Verify Codex discovery features: recently viewed, comparison, and price/stock filters
    await click(one, '[data-action="list:8"]')
    await one.waitForSelector('[data-action="forget"]')
    await click(one, '[data-action="list:0"]')
    await one.fill('#refine input[name="low"]', '100')
    await one.check('#refine input[name="available"]')
    await click(one, '#refine button[type="submit"]')
    assert.equal(await one.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    await click(one, '[data-action="resetFilters"]')
    await click(one, '[data-action="compare:1"]')
    await click(one, '[data-action="compare:4"]')
    await click(one, '[data-action="comparison"]')
    await one.waitForSelector('.comparison table')
    await close(one)
    await click(one, '[data-action="unselect"]')
    await click(one, '.sell')
    await click(one, '[data-do="demo:seller"]')
    await one.locator('a[href="#urun"]').first().click()
    await one.waitForSelector('.edit', { timeout: 15000 })
    await count(1)
    assert.equal(await one.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    await click(one, '[data-action="cart"]')
    await click(one, '[data-action="checkout"]')
    await click(one, '[data-action="place"]')
    await count(0)
    await close(one)
    await one.reload({ waitUntil: 'domcontentloaded' })
    await one.waitForSelector('.edit')
    await count(0)
    await click(one, '[data-do="demo:buyer"]')
    await one.waitForSelector('[data-form="profile"]')
    await click(one, '.sell')
    await click(one, '[data-do="demo:add"]')
    await one.waitForSelector('.edit')
    assert.deepEqual(errors, [])
    console.log('PASS', width, 'px: two tabs, cart dialog, item detail, reload, seller entry, checkout')
  } finally {
    await context.close()
  }
}

const launchOptions =
  process.env.PW_CHANNEL || process.platform === 'win32'
    ? { channel: process.env.PW_CHANNEL || 'msedge', headless: true }
    : { headless: true }

;(async () => {
  const browser = await chromium.launch(launchOptions)
  try {
    await Promise.all([1366, 390].map((width) => verify(browser, width)))
  } finally {
    await browser.close()
  }
})().catch((e) => {
  console.error(e)
  process.exitCode = 1
})
