import { readFileSync } from 'node:fs'
import { createHash } from 'node:crypto'

const ref = process.argv[2]
if (!/^[a-z]{20}$/.test(ref)) throw Error('Mağazanın Supabase proje kodunu girin.')
const token = (process.env.SUPABASE_ACCESS_TOKEN || readFileSync(0, 'utf8')).trim()
delete process.env.SUPABASE_ACCESS_TOKEN
if (!/^sbp_[a-zA-Z0-9_-]+$/.test(token)) throw Error('Geçici yönetim anahtarı gerekli.')

async function api(path, body) {
  const result = await fetch('https://api.supabase.com/v1' + path, {
    method: body ? 'POST' : 'GET',
    headers: { Authorization: 'Bearer ' + token, 'Content-Type': 'application/json' },
    body: body && JSON.stringify(body),
    redirect: 'error',
    signal: AbortSignal.timeout(30000),
  })
  if (!result.ok) throw Error('Supabase ' + path + ' HTTP ' + result.status)
  return result.json()
}

async function install() {
  const path = '/projects/' + ref
  const project = (await api('/projects')).find((p) => p.ref === ref)
  if (project?.status !== 'ACTIVE_HEALTHY') throw Error('Proje erişilebilir değil.')
  const org = encodeURIComponent(project.organization_slug)
  const members = await api('/organizations/' + org + '/members')
  const owners = members.filter((m) => m.role_name === 'Owner')
  if (owners.length !== 1 || !owners[0].email?.includes('@'))
    throw Error('Tek bir kuruluş sahibi belirlenemedi.')
  const email = owners[0].email.trim().toLowerCase()
  const hash = createHash('sha256').update(email).digest('hex')
  const auth = await api(path + '/config/auth')
  if (auth.mailer_autoconfirm !== false || !auth.external_email_enabled)
    throw Error('E-posta doğrulaması açık olmalı.')
  const sql = (query, read_only = true) => api(path + '/database/query', { query, read_only })
  const [state] = await sql(`select to_regnamespace('pn_owner') is not null as installed,
    exists(select from public.pn_profiles where role='admin') as has_admin`)
  if (!state.installed) {
    if (state.has_admin) throw Error('Mevcut yönetici var. Otomatik kurulum durduruldu.')
    const migration = readFileSync(new URL('002_owner.sql', import.meta.url), 'utf8')
    await sql(`begin; set local pn.owner_sha256 = '${hash}';\n${migration}\ncommit;`, false)
  }
  const [result] = await sql(`select
    exists(select from public.pn_profiles p join auth.users u on u.id=p.id
      where p.role='admin' and u.email_confirmed_at is not null and u.deleted_at is null
      and sha256(convert_to(lower(trim(u.email)), 'UTF8')) = decode('${hash}','hex')) as granted,
    exists(select from pn_owner.pending where email_hash=decode('${hash}','hex')) as waiting,
    exists(select from pg_trigger where tgrelid='auth.users'::regclass
      and tgname='pn_owner_verified' and tgenabled='O') as enabled`)
  if (result.granted && !result.waiting) console.log('Doğrulanmış kuruluş sahibi yönetici.')
  else if (result.waiting && result.enabled && !result.granted)
    console.log('Kuruluş sahibinin mağaza e-postasını doğrulaması bekleniyor.')
  else throw Error('Yönetici durumu doğrulanamadı. Yeniden yetki verilmedi.')
}

install().catch((e) => {
  console.error(e.message)
  process.exitCode = 1
})
