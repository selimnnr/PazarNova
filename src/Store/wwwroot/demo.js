// Public sandbox only. No demo identity or role is accepted by the real backend.
const read = (key, initial) => JSON.parse(localStorage.getItem('kt.demo.' + key) || 'null') ?? initial
const write = (key, value) => localStorage.setItem('kt.demo.' + key, JSON.stringify(value))
const accounts = () =>
  read('accounts', [
    { id: 'buyer', name: 'Deniz', role: 'customer', email: 'deniz@example.com' },
    { id: 'seller', name: 'Derya', role: 'seller', shop: 'Mutfak Seçkisi', email: 'derya@example.com' },
    { id: 'admin', name: 'Ege', role: 'admin', email: 'ege@example.com' },
  ])
const digest = async (password, salt) => {
  const bytes = new TextEncoder()
  const key = await crypto.subtle.importKey('raw', bytes.encode(password), 'PBKDF2', false, ['deriveBits'])
  return Array.from(
    new Uint8Array(
      await crypto.subtle.deriveBits(
        { name: 'PBKDF2', salt: bytes.encode(salt), iterations: 600000, hash: 'SHA-256' },
        key,
        256,
      ),
    ),
  ).join('-')
}
let catalog
export async function demoApi(path, data) {
  const users = accounts(),
    me = users.find((u) => u.id === read('user', null))
  if (path === 'me')
    return me ? { id: me.id, role: me.role, name: me.name, email: me.email, shop: me.shop } : { email: null }
  if (path === 'demo' && ['buyer', 'seller', 'admin'].includes(data.id)) return write('user', data.id)
  if (path === 'logout') return write('user', null)
  if (path === 'register') {
    if (users.some((u) => u.email === data.email)) throw Error('Bu deneme adresi zaten var.')
    const id = crypto.randomUUID()
    users.push({
      id,
      email: data.email,
      name: data.name,
      role: 'customer',
      hash: await digest(data.password, id),
    })
    write('accounts', users)
    return write('user', id)
  }
  if (path === 'login') {
    const u = users.find((x) => x.email === data.email)
    if (!u?.hash || u.hash !== (await digest(data.password, u.id)))
      throw Error('E-posta veya deneme parolası hatalı.')
    return write('user', u.id)
  }
  if (!catalog) catalog = await fetch('catalog.json').then((r) => r.json())
  const overrides = read('listings', [])
  let all = catalog.map((p) => ({ brand: 'Tupperware', ...p, active: true, seller: 'seller' }))
  for (let p of overrides) all = [...all.filter((x) => x.id !== p.id), p]
  all.sort((a, b) => a.id - b.id)
  if (path === 'products') return all.filter((p) => p.active)
  if (!me) throw Error('Önce giriş yapın.')
  if (path === 'profile') {
    me.name = data.name
    if (data.shop && me.role === 'customer') {
      me.role = 'pending'
      me.shop = data.shop
    }
    return write('accounts', users)
  }
  if (path === 'applications' && me.role === 'admin') return users.filter((x) => x.role === 'pending')
  if (path.startsWith('applications/') && me.role === 'admin') {
    const u = users.find((x) => x.id === path.split('/')[1] && x.role === 'pending')
    if (!u) throw Error('Başvuru bulunamadı.')
    u.role = data.approve ? 'seller' : 'customer'
    return write('accounts', users)
  }
  if (path === 'inventory' && ['seller', 'admin'].includes(me.role)) {
    const owned = all.filter((x) => me.role === 'admin' || x.seller === me.id)
    if (!data) return owned.reverse()
    const previous = owned.find((p) => p.id === data.id)
    if (data.id && !previous) throw Error('Yetkiniz bulunmuyor.')
    const id = previous?.id || Math.max(999, ...all.map((x) => x.id)) + 1
    const { image, ...values } = data
    const updated = { ...previous, ...values, id, seller: previous?.seller || me.id }
    if (image) Object.assign(updated, { images: [image], zoom: 1, source: '', reviews: 0, rating: 0 })
    try {
      write('listings', [...overrides.filter((x) => x.id !== id), updated])
    } catch {
      throw Error('Tarayıcı alanı doldu. Daha küçük bir görsel seçin.')
    }
    return updated
  }
  throw Error('Bu işlem için yetkiniz yok.')
}
