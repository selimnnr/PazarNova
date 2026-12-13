import { cloudConfig as config } from './cloud-config.js'
export const demo =
  location.hostname.endsWith('.github.io') || document.documentElement.hasAttribute('data-demo')
export const connected = !demo && Boolean(config.url || config.publishableKey)
const origin = location.origin + location.pathname
const fields =
  'id,name,description,volume,color,category,price,stock,active,images,source,rating,reviews,zoom'
let db
let methods
export function signInMethods() {
  if (!connected) return {}
  // Discover providers on demand without delaying the public catalog.
  methods ??= fetch(config.url + '/auth/v1/settings', {
    headers: { apikey: config.publishableKey },
    cache: 'no-store',
    signal: AbortSignal.timeout(4500),
  })
    .then(async (response) => {
      if (!response.ok) throw Error('Auth settings')
      const settings = await response.json()
      return {
        google: settings.external?.google === true,
        sms:
          settings.external?.phone === true &&
          settings.phone_autoconfirm === false &&
          Boolean(settings.sms_provider),
      }
    })
    .catch(() => {
      methods = undefined
      return {}
    })
  return methods
}
const check = ({ data, error }) => {
  if (error) {
    const messages = {
      email_address_not_authorized:
        'Şu anda yalnızca mağaza ekibinin e-posta adreslerine doğrulama gönderilebiliyor.',
      invalid_credentials: 'Giriş bilgilerini kontrol edin.',
      email_not_confirmed: 'Giriş için e-postanızı doğrulayın.',
      otp_expired: 'Kod geçersiz veya süresi dolmuş.',
      user_already_exists: 'Bu e-posta zaten kayıtlı.',
      over_sms_send_rate_limit: 'Yeni bir kod istemeden önce bekleyin.',
      over_email_send_rate_limit: 'Yeni bir e-posta istemeden önce bekleyin.',
      weak_password: 'Daha güçlü bir parola seçin.',
      provider_disabled: 'Giriş sağlayıcısı etkin değil.',
    }
    throw Error(
      messages[error.code] ||
        (error.code === 'P0001'
          ? error.message
          : 'Bulut işlemi tamamlanamadı. Bilgilerinizi ve bağlantınızı kontrol edin.'),
    )
  }
  return data
}
export async function initCloud() {
  if (!connected) return
  if (
    !/^https:\/\/[a-z0-9]+\.supabase\.co$/.test(config.url) ||
    !config.publishableKey?.startsWith('sb_publishable_')
  )
    throw Error('Bulut yapılandırması geçersiz.')
  const { supabase } = await import('./vendor/supabase-2.120.0.js')
  db = supabase.createClient(config.url, config.publishableKey, {
    auth: { flowType: 'pkce', storageKey: 'pn.cloud.session' },
  })
  let recovery = false
  db.auth.onAuthStateChange((event) => {
    if (event === 'PASSWORD_RECOVERY') recovery = true
    if (event === 'SIGNED_OUT' && document.body.dataset.cloudUser) location.replace(origin)
  })
  const session = check(await db.auth.getSession()).session
  if (session) document.body.dataset.cloudUser = 'yes'
  if (session && (recovery || new URLSearchParams(location.search).has('recovery')))
    history.replaceState(null, '', origin + '#yeni-sifre')
}
export async function cloudApi(path, data) {
  const auth = db.auth
  const session = check(await auth.getSession()).session
  const u = session?.user
  const rpc = async (name, params) => check(await db.rpc('pn_' + name, params))
  const pictures = (p) => ({
    ...p,
    images: p.images.map((src) =>
      src.startsWith('https://cdn.dsmcdn.com/')
        ? src
        : db.storage.from('pn-products').getPublicUrl(src).data.publicUrl,
    ),
  })
  if (path === 'products') return check(await db.from('pn_products').select(fields).order('id')).map(pictures)
  if (path === 'me') {
    if (!u) return { email: null }
    const p = check(await db.from('pn_profiles').select('*').eq('id', u.id).maybeSingle())
    return {
      id: u.id,
      email: u.email || u.phone,
      name: u.user_metadata?.full_name || '',
      role: 'customer',
      ...p,
      phone: u.phone_confirmed_at ? u.phone : null,
    }
  }
  if (path === 'register') {
    const result = check(
      await auth.signUp({
        email: data.email,
        password: data.password,
        options: { emailRedirectTo: origin, data: { full_name: data.name } },
      }),
    )
    return { confirm: !result.session }
  }
  if (path === 'login') return check(await auth.signInWithPassword(data))
  if (path === 'logout') return check(await auth.signOut({ scope: 'local' }))
  if (path === 'google' && (await signInMethods()).google)
    return check(
      await auth.signInWithOAuth({
        provider: 'google',
        options: { redirectTo: origin, queryParams: { prompt: 'select_account' } },
      }),
    )
  if (path === 'forgot')
    return check(await auth.resetPasswordForEmail(data.email, { redirectTo: origin + '?recovery=1' }))
  if (path === 'password') return check(await auth.updateUser({ password: data.password }))
  if (path === 'sms' && (await signInMethods()).sms) {
    if (u) return check(await auth.updateUser({ phone: data.phone }))
    return check(await auth.signInWithOtp({ phone: data.phone, options: { shouldCreateUser: true } }))
  }
  if (path === 'verify' && (await signInMethods()).sms)
    return check(
      await auth.verifyOtp({ phone: data.phone, token: data.token, type: u ? 'phone_change' : 'sms' }),
    )
  if (!u) throw Error('Lütfen yeniden giriş yapın.')
  if (['users', 'manage', 'operations', 'operate'].includes(path)) return rpc(path, data || {})
  if (path === 'profile') return rpc('profile', { display_name: data.name, shop_name: data.shop ?? null })
  if (path === 'applications')
    return check(
      await db.from('pn_profiles').select('id,name,shop').eq('role', 'pending').eq('suspended', false),
    )
  if (path.startsWith('applications/'))
    return rpc('decide', { applicant: path.split('/')[1], approve: data.approve })
  if (path === 'inventory') {
    if (!data) return (await rpc('inventory')).map(pictures)
    let image = null
    if (data.image) {
      const blob = new Blob([Uint8Array.from(atob(data.image.split(',')[1]), (c) => c.charCodeAt(0))], {
        type: 'image/jpeg',
      })
      image = u.id + '/' + crypto.randomUUID() + '.jpg'
      check(await db.storage.from('pn-products').upload(image, blob, { contentType: 'image/jpeg' }))
    }
    return rpc('save', { item: { ...data, image } })
  }
  if (path === 'orders/') {
    if (data) return rpc('checkout', { request_id: data.id, items: data.items })
    return check(await db.from('pn_orders').select('*').order('created', { ascending: false })).map((o) => ({
      ...o,
      lines: JSON.stringify(o.lines),
    }))
  }
  if (path.startsWith('orders/')) return rpc('cancel', { request_id: path.split('/')[1] })
  throw Error('Bu özellik etkinleştirilmedi.')
}
