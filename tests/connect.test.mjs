import { test } from 'node:test'
import assert from 'node:assert/strict'
import { connect, setupSql } from '../supabase/connect.mjs'

const project = {
  name: 'PazarNova',
  ref: 'a'.repeat(20),
  organization_slug: 'shop',
  status: 'ACTIVE_HEALTHY',
}
const complete = { tables: 3, secured: 3, functions: 7, bucket: true, uploads: true }
const auth = {
  external_email_enabled: true,
  external: { email: true },
  mailer_autoconfirm: false,
  site_url: 'https://shop.example/',
  uri_allow_list: 'https://shop.example/return',
}
const run = () => connect('sbp_fixture', project.ref, 'https://shop.example/', () => {})
function fixture(t, plan, state) {
  const writes = []
  t.mock.method(globalThis, 'fetch', async (url, init) => {
    const { hostname, pathname } = new URL(url)
    const data = init.body && JSON.parse(init.body)
    if (hostname === 'api.supabase.com') {
      assert.equal(init.headers.Authorization, 'Bearer sbp_fixture')
      if (pathname.endsWith('/projects')) return Response.json([project])
      if (pathname.endsWith('/organizations/shop')) return Response.json({ plan })
      if (pathname.endsWith('/api-keys'))
        return Response.json([
          { type: 'secret', api_key: 'excluded' },
          { type: 'publishable', api_key: 'sb_publishable_fixture' },
        ])
      if (pathname.endsWith('/database/query')) {
        if (data.read_only) return Response.json([state])
        writes.push(data)
        state = complete
        return Response.json([])
      }
      if (pathname.endsWith('/config/auth')) {
        if (data) writes.push(data)
        return Response.json(auth)
      }
    } else {
      assert.equal(hostname, project.ref + '.supabase.co')
      assert.equal(init.headers.apikey, 'sb_publishable_fixture')
      assert.equal(init.headers.Authorization, undefined)
      if (pathname.endsWith('/settings')) return Response.json(auth)
      if (pathname.endsWith('/pn_products')) return Response.json([])
      if (/pn_profiles|pn_orders/.test(pathname)) return new Response(null, { status: 401 })
    }
    throw Error('unexpected path ' + pathname)
  })
  return writes
}

test('paid organizations remain untouched', async (t) => {
  const writes = fixture(t, 'pro', complete)
  await assert.rejects(run(), /Free planda/)
  assert.deepEqual(writes, [])
})
test('partial installation requires inspection', async (t) => {
  const writes = fixture(t, 'free', { ...complete, secured: 2 })
  await assert.rejects(run(), /RLS/)
  assert.deepEqual(writes, [])
})
test('empty project installs catalog and schema together', async (t) => {
  const writes = fixture(t, 'free', { tables: 0, functions: 0, bucket: false, uploads: false })
  const result = await run()
  assert.equal(writes[0].query, setupSql())
  assert.match(writes[0].query, /begin;[\s\S]+insert into public.pn_products [\s\S]+commit;\s*$/)
  assert.equal(result.publishableKey, 'sb_publishable_fixture')
  assert.ok(!JSON.stringify(result).includes('excluded'))
})
test('existing store keeps stock and custom redirects', async (t) => {
  const writes = fixture(t, 'free', complete)
  await run()
  assert.equal(writes.length, 1)
  assert.deepEqual(Object.keys(writes[0]), ['uri_allow_list'])
  assert.ok(writes[0].uri_allow_list.includes(auth.uri_allow_list))
})
