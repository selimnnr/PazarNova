import { execFileSync } from 'node:child_process'
import { readFileSync, renameSync, writeFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

const store = new URL('../src/Store/wwwroot/cloud-config.js', import.meta.url)
const local = 'http://127.0.0.1:5080/'
const api = 'https://api.supabase.com/v1'
const fields =
  'id,name,description,volume,color,category,price,stock,active,images,source,rating,reviews,zoom'
const stateSql = `select
 (select count(*)::int from pg_tables where schemaname='public'
   and tablename in ('pn_profiles','pn_products','pn_orders')) as tables,
 (select count(*)::int from pg_tables where schemaname='public' and rowsecurity
   and tablename in ('pn_profiles','pn_products','pn_orders')) as secured,
 (select count(distinct proname)::int from pg_proc where pronamespace='public'::regnamespace
   and proname in ('pn_role','pn_profile','pn_decide','pn_inventory','pn_save','pn_checkout','pn_cancel')) as functions,
 exists(select from storage.buckets where id='pn-products' and public and file_size_limit=600000
    and allowed_mime_types=array['image/jpeg']) as bucket,
 exists(select from pg_policies where schemaname='storage' and tablename='objects'
    and policyname='pn_image_insert') as uploads`

export function setupSql() {
  const schema = readFileSync(new URL('001_store.sql', import.meta.url), 'utf8')
  const seed = execFileSync(process.execPath, [fileURLToPath(new URL('seed.mjs', import.meta.url))], {
    encoding: 'utf8',
  })
  if (!/commit;\s*$/i.test(schema)) throw Error('Şema işlemi eksik.')
  return schema.replace(/commit;\s*$/i, () => seed + "\nnotify pgrst, 'reload schema';\ncommit;\n")
}

async function request(url, headers, method = 'GET', body) {
  const response = await fetch(url, {
    method,
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: body && JSON.stringify(body),
    redirect: 'error',
    signal: AbortSignal.timeout(45000),
  })
  // Never include a server response (it could contain credentials) in diagnostics.
  if (!response.ok) throw Error(`${method} ${new URL(url).pathname} · HTTP ${response.status}`)
  return response.status === 204 ? null : response.json()
}

export async function connect(token, ref, site = local, log = console.log) {
  if (!/^sbp_[a-zA-Z0-9_-]+$/.test(token)) throw Error('Supabase kişisel erişim anahtarı gerekli.')
  const target = new URL(site)
  if (
    target.href !== local &&
    (target.protocol !== 'https:' ||
      target.search ||
      target.hash ||
      target.username ||
      target.password ||
      target.hostname.endsWith('.github.io') ||
      !target.pathname.endsWith('/'))
  )
    throw Error('Mağazaya ait HTTPS adresini sonuna / ekleyerek girin.')
  const manage = (path, ...args) => request(api + path, { Authorization: 'Bearer ' + token }, ...args)
  const projects = await manage('/projects')
  const choices = projects.filter((p) => (ref ? p.ref === ref : /^pazar[ _-]?nova$/i.test(p.name)))
  if (choices.length !== 1) {
    for (const p of projects) log(p.name + ' · ' + p.ref)
    throw Error(
      'Tek bir PazarNova projesi bulunamadı. Free kuruluşunuzda PazarNova projesi oluşturun veya mağazaya özel proje kodunu seçin.',
    )
  }
  const project = choices[0]
  if (!/^[a-z]{20}$/.test(project.ref)) throw Error('Proje kodu geçersiz.')
  const org = await manage('/organizations/' + encodeURIComponent(project.organization_slug))
  if (org.plan !== 'free') throw Error('Kuruluş Free planda değil. Hiçbir ayar değiştirilmedi.')
  if (project.status !== 'ACTIVE_HEALTHY') throw Error('Proje hazır değil. Durum ' + project.status)
  log(project.name + ' · Supabase Free · ' + project.region)
  const path = '/projects/' + project.ref
  const url = 'https://' + project.ref + '.supabase.co'
  const keys = await manage(path + '/api-keys?reveal=true')
  const key = keys.find(
    (k) => k.type === 'publishable' && /^sb_publishable_[a-zA-Z0-9_-]+$/.test(k.api_key),
  )?.api_key
  if (!key) throw Error('Supabase API Keys bölümünde bir publishable key oluşturun.')
  const auth = await manage(path + '/config/auth')
  if (auth.disable_signup || !auth.external_email_enabled || auth.mailer_autoconfirm !== false)
    throw Error('E-posta ile kayıt ve e-posta onayı etkin olmalı. Authentication ayarlarını kontrol edin.')
  const sql = (query, read_only = true) => manage(path + '/database/query', 'POST', { query, read_only })
  let [state] = await sql(stateSql)
  if (!state.tables && !state.functions && !state.bucket && !state.uploads) {
    await sql(setupSql(), false)
    log('Şema ve başlangıç kataloğu kuruldu.')
    ;[state] = await sql(stateSql)
  }
  if (state.tables !== 3 || state.secured !== 3 || state.functions !== 7 || !state.bucket || !state.uploads)
    throw Error('Tablolar, RLS, işlevler veya Storage eksik. Mevcut kurulumun üzerine yazılmadı.')
  const headers = { apikey: key }
  const settings = await request(url + '/auth/v1/settings', headers)
  if (!settings.external?.email || settings.disable_signup || settings.mailer_autoconfirm !== false)
    throw Error('Auth doğrulanamadı.')
  for (let attempt = 0; ; attempt++) {
    try {
      const products = await request(url + '/rest/v1/pn_products?select=' + fields + '&limit=1', headers)
      if (!Array.isArray(products)) throw Error('Ürün listesi okunamadı.')
      break
    } catch (err) {
      if (attempt === 5) throw err
      await delay(1500)
    }
  }
  for (const table of ['pn_profiles', 'pn_orders']) {
    const res = await fetch(url + '/rest/v1/' + table + '?select=id&limit=0', {
      headers,
      redirect: 'error',
      signal: AbortSignal.timeout(15000),
    })
    if (![401, 403].includes(res.status)) throw Error('Anonim erişim kısıtlaması doğrulanamadı · ' + table)
  }
  const redirects = new Set(
    (auth.uri_allow_list || '')
      .split(',')
      .map((s) => s.trim())
      .filter(Boolean),
  )
  const patch = {}
  for (const base of new Set([local, target.href])) {
    redirects.add(base)
    redirects.add(base + '?recovery=1')
  }
  const allow = [...redirects].join(',')
  if (allow !== auth.uri_allow_list) patch.uri_allow_list = allow
  if (!auth.site_url || auth.site_url === 'http://localhost:3000' || auth.site_url === local)
    if (auth.site_url !== target.href) patch.site_url = target.href
  if (Object.keys(patch).length) await manage(path + '/config/auth', 'PATCH', patch)
  if (!auth.smtp_host)
    log('Özel SMTP görünmüyor. Varsayılan doğrulama e-postaları proje ekibiyle sınırlı olabilir.')
  log('Katalog, Auth ve anonim erişim kontrolleri geçti.')
  return {
    url,
    publishableKey: key,
    teamEmailOnly: !auth.smtp_host,
    google: settings.external.google === true,
    phone: settings.external.phone === true && !auth.sms_autoconfirm,
  }
}

async function main() {
  const args = process.argv.slice(2)
  const value = (name) => (args.includes(name) ? args[args.indexOf(name) + 1] : undefined)
  if (args.includes('--sql')) return process.stdout.write(setupSql())
  const token = value('--token-file')
    ? readFileSync(value('--token-file'), 'utf8')
    : process.env.SUPABASE_ACCESS_TOKEN || readFileSync(0, 'utf8')
  delete process.env.SUPABASE_ACCESS_TOKEN
  const config = await connect(token.trim(), value('--ref'), value('--site'))
  const temp = new URL(store.href + '.tmp')
  writeFileSync(
    temp,
    '// Public storefront settings only. Never insert a private key here.\nexport const cloudConfig = ' +
      JSON.stringify(config, null, 2) +
      '\n',
  )
  renameSync(temp, store)
  console.log('Supabase Free bağlantısı hazır. Mağazayı yenileyin · ' + (value('--site') || local))
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main().catch((err) => {
    console.error('Kurulum durdu · ' + err.message)
    process.exitCode = 1
  })
}
