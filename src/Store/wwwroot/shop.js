import { connected, demo, initCloud, cloudApi } from './cloud.js'
import { demoApi } from './demo.js'
import { makeWorkspace } from './workspace.js?v=7'
const $ = (s) => document.querySelector(s)
const icon = (name) => '<svg class="icon" aria-hidden="true"><use href="icons.svg#' + name + '"/></svg>'
document.querySelectorAll('[data-i]').forEach((el) => (el.outerHTML = icon(el.dataset.i)))
const esc = (s) =>
  String(s).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;')
const money = (n) =>
  (n / 100).toLocaleString('tr-TR', { minimumFractionDigits: 2, maximumFractionDigits: 2 }) + ' TL'
const read = (key, def) => {
  try {
    return JSON.parse(localStorage.getItem('pn.' + key)) ?? def
  } catch {
    return def
  }
}
const save = (key, x) => localStorage.setItem('pn.' + key, JSON.stringify(x))
const norm = (s) =>
  s
    .toLocaleLowerCase('tr')
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replaceAll('ı', 'i')
const byId = (id) => products.find((p) => p.id === Number(id))
const label = (p) => (!p ? 'Yayından kaldırılmış ürün' : p.name + ' ' + p.volume + ' · ' + p.color)
const pic = (p, k = 0) => (!demo && p.local ? 'photos/' + p.id + '-' + k + '.jpg' : p.images[k])
function photo(p, k = 0, lazy = false) {
  return (
    '<img ' +
    (lazy ? 'loading="lazy" ' : '') +
    'src="' +
    pic(p, k) +
    '" alt="' +
    label(p) +
    '" style="--zoom:' +
    (k ? 1 : p.zoom) +
    '">'
  )
}
const nav = [
  ['LayoutGrid', 'Tüm Ürünler'],
  ['GlassWater', 'Suluk & Matara'],
  ['Layers', 'Saklama Kapları'],
  ['ChefHat', 'Hazırlık'],
  ['Sandwich', 'Beslenme Kutuları'],
  ['Flame', 'Çok Satanlar'],
]
const panel = $('#panel')
let products = [],
  cart = {},
  likes = read('likes', []),
  email = null,
  slide = 0,
  sort = '',
  filter = -1,
  term = '',
  toastTimer,
  returnCheckout = false
let shown = [],
  searchRun = 0
const button = (action, text, cls = '', attrs = '') =>
  '<button class="' + cls + '" data-action="' + action + '" ' + attrs + '>' + text + '</button>'
function notice(message) {
  $('#toast').textContent = message
  $('#toast').classList.add('show')
  clearTimeout(toastTimer)
  toastTimer = setTimeout(() => $('#toast').classList.remove('show'), 2800)
}
async function api(path, data) {
  if (connected) return cloudApi(path, data)
  if (demo) return demoApi(path, data)
  const r = await fetch(
    'api/' + path,
    data
      ? {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'X-PazarNova': '1' },
          body: JSON.stringify(data),
        }
      : {},
  )
  const json = await r.json().catch(() => null)
  if (!r.ok) {
    if (r.status === 401) email = null
    throw Error(
      json?.error ||
        (r.status === 401
          ? 'E-posta veya parola hatalı ya da oturum sona erdi.'
          : r.status === 429
            ? 'Çok fazla deneme. Bir dakika sonra tekrar deneyin.'
            : 'İşlem tamamlanamadı. Tekrar deneyin.'),
    )
  }
  return json
}
const cartSize = () => Object.values(cart).reduce((sum, qty) => sum + qty, 0)
function updateBadge() {
  const total = cartSize()
  const badge = $('#count')
  badge.textContent = String(total)
  badge.hidden = false
  badge.classList.toggle('has-items', total > 0)
  $('[data-action="cart"]').setAttribute('aria-label', 'Sepetim, ' + total + ' ürün')
}

// Rendering a catalog must never overwrite another tab's newer cart.
function sync() {
  updateBadge()
  $('#likes').textContent = likes.length
  $('#likes').hidden = !likes.length
  document.querySelectorAll('[data-action^="like:"]').forEach((b) => {
    const active = likes.includes(+b.dataset.action.split(':')[1])
    b.classList.toggle('liked', active)
    b.setAttribute('aria-pressed', active)
    b.setAttribute('aria-label', active ? 'Favorilerden çıkar' : 'Favorilere ekle')
  })
}
function hero() {
  let [kicker, line, accent, desc, cta, go, ids] = [
    [
      'Tupperware Eco Şişe',
      'Suyun hep',
      'yanında.',
      '500 ml’den 2 litreye, her anına uygun bir renk.',
      'Şişeleri keşfet',
      'list:1',
      [7, 2, 1, 3],
    ],
    [
      'Tupperware Şeker Kaplar',
      'Dört kap,',
      'tek set.',
      'Dört farklı turkuaz tonunda 300 ml saklama kapları.',
      'Seti incele',
      'detail:5',
      [5],
    ],
    [
      'Tupperware SuperSonic',
      'Hazırlık artık',
      'daha kolay.',
      '300 ml manuel rondoyla küçük porsiyonları hazırla.',
      'Ürünü incele',
      'detail:4',
      [4],
    ],
  ][slide]
  $('#hero').className = 'slide' + slide
  $('#hero').innerHTML =
    '<div class="copy"><div class="kicker">' +
    icon(slide === 0 ? 'Droplets' : slide === 1 ? 'Layers' : 'ChefHat') +
    kicker +
    '</div><h1>' +
    line +
    '<br><em>' +
    accent +
    '</em></h1><p>' +
    desc +
    '</p>' +
    button(go, cta + icon('ArrowRight'), 'primary') +
    '</div>' +
    '<div class="stage"><div class="orb"></div><div class="ring"></div><div class="ring outer"></div>' +
    ids
      .filter(byId)
      .map((id, i) =>
        button('detail:' + id, photo(byId(id)), 'bottle b' + i, 'aria-label="' + label(byId(id)) + '"'),
      )
      .join('') +
    '</div>' +
    '<div class="dots">' +
    [0, 1, 2]
      .map((i) =>
        button('slide:' + i, '', i === slide ? 'active' : '', 'aria-label="Kampanya ' + (i + 1) + '"'),
      )
      .join('') +
    '</div>' +
    '<div class="arrows">' +
    button('slide:' + ((slide + 2) % 3), icon('ChevronLeft'), 'circle', 'aria-label="Önceki"') +
    button('slide:' + ((slide + 1) % 3), icon('ChevronRight'), 'circle', 'aria-label="Sonraki"') +
    '</div>'
}
function rating(p) {
  if (!p.reviews) return '<small>Yeni</small>'
  return (
    '<span class="rating" title="Trendyol puanı">' +
    icon('Star') +
    p.rating.toFixed(1).replace('.', ',') +
    ' <small>(' +
    p.reviews +
    ')</small></span>'
  )
}
function card(p) {
  return (
    '<article>' +
    button('like:' + p.id, icon('Heart'), 'circle like') +
    '<button class="open" data-action="detail:' +
    p.id +
    '"><div class="picture">' +
    photo(p, 0, true) +
    '</div><div class="info"><div class="meta"><span>Tupperware</span>' +
    rating(p) +
    '</div><h3>' +
    p.name +
    ' ' +
    p.volume +
    '</h3><span class="muted">' +
    p.color +
    '</span></div></button>' +
    '<div class="buy"><strong>' +
    money(p.price) +
    '</strong>' +
    button(
      'add:' + p.id,
      icon('Plus'),
      'circle add',
      'aria-label="Sepete ekle" ' + (p.stock ? '' : 'disabled'),
    ) +
    '</div></article>'
  )
}
function render() {
  const home = filter === -1
  $('#nav').innerHTML = nav
    .map(([i, title], j) => button('list:' + j, icon(i) + title, j === filter ? 'selected' : ''))
    .join('')
  $('#hero').hidden = !home || ![1, 2, 3, 4, 5, 7].every(byId)
  if (!$('#hero').hidden) hero()
  $('#heading').textContent = home
    ? 'Öne Çıkanlar'
    : filter === 6
      ? 'Favorilerim'
      : filter === 7
        ? '“' + term + '”'
        : nav[filter][1]
  $('#filters').innerHTML = home
    ? button('list:0', 'Tümünü gör' + icon('ArrowRight'), 'link')
    : '<select aria-label="Sıralama" id="sort">' +
      [
        ['', 'Önerilen'],
        ['up', 'Artan fiyat'],
        ['down', 'Azalan fiyat'],
        ['rating', 'En yüksek puan'],
      ]
        .map(
          ([k, v]) => '<option value="' + k + '" ' + (sort === k ? 'selected' : '') + '>' + v + '</option>',
        )
        .join('') +
      '</select>' +
      button('home', icon('X'), 'circle', 'aria-label="Ana sayfa"')
  let list = home
    ? [
        ...products
          .filter((p) => p.id > 12)
          .slice(-4)
          .reverse(),
        ...[1, 4, 5, 2, 11, 7, 3, 10].map(byId).filter(Boolean),
      ].slice(0, 8)
    : filter === 6
      ? likes.map(byId).filter(Boolean)
      : filter === 7
        ? shown
        : filter === 0
          ? products.slice()
          : filter === 5
            ? products.filter((p) => p.id <= 5)
            : products.filter((p) => p.category === nav[filter][1])
  if (sort)
    list.sort((a, b) =>
      sort === 'rating' ? b.rating - a.rating : (a.price - b.price) * (sort === 'up' ? 1 : -1),
    )
  $('#grid').innerHTML =
    list.map(card).join('') ||
    '<div class="empty">' +
      icon(filter === 6 ? 'Heart' : 'Search') +
      '<h3>' +
      (filter === 6 ? 'Henüz favoriniz yok.' : 'Ürün bulunamadı.') +
      '</h3>' +
      button('list:0', 'Tüm ürünleri gör', 'primary') +
      '</div>'
  $('#more').innerHTML = home ? button('list:0', 'Tüm ürünleri keşfet ' + icon('ArrowRight'), 'outline') : ''
  sync()
}
function openPanel(title, body, wide = false) {
  panel.className = wide ? 'wide' : ''
  panel.innerHTML =
    '<div class="panelhead"><h2 id="paneltitle">' +
    title +
    '</h2>' +
    button('close', icon('X'), 'circle', 'aria-label="Kapat"') +
    '</div>' +
    body +
    '<p class="error" role="alert"></p>'
  if (!panel.open) panel.showModal()
  panel.scrollTop = 0
}
function details(p) {
  let other = products.filter((x) => x.name === p.name)
  openPanel(
    'Ürün detayları',
    '<div class="detail"><div><div class="picture" id="mainpic">' +
      photo(p) +
      '</div><div class="thumbs">' +
      p.images.map((_, i) => button('photo:' + p.id + ':' + i, photo(p, i), !i ? 'picked' : '')).join('') +
      '</div></div><div><div class="meta"><span>Tupperware</span>' +
      rating(p) +
      '</div><h2>' +
      p.name +
      ' ' +
      p.volume +
      '</h2><b>' +
      p.color +
      '</b><p>' +
      p.description +
      '</p>' +
      (other.length > 1
        ? '<label>Renk ve hacim<select id="variant">' +
          other
            .map(
              (x) =>
                '<option value="' +
                x.id +
                '" ' +
                (x.id === p.id ? 'selected' : '') +
                '>' +
                x.color +
                ' · ' +
                x.volume +
                '</option>',
            )
            .join('') +
          '</select></label>'
        : '') +
      '<h2>' +
      money(p.price) +
      '</h2><div class="actions">' +
      button(
        'add:' + p.id,
        icon('ShoppingBag') + (p.stock ? 'Sepete ekle' : 'Tükendi'),
        'primary',
        p.stock ? '' : 'disabled',
      ) +
      button('like:' + p.id, icon('Heart'), 'circle') +
      '</div><p class="fine">Örnek fiyat' +
      (p.source
        ? ' · Puan ve fotoğraflar <a href="' +
          esc(p.source) +
          '" target="_blank" rel="noreferrer">Trendyol</a> ilanından.'
        : ' · Satıcı tarafından eklendi.') +
      '</p></div></div>',
    true,
  )
  sync()
  const url = new URL(location.href)
  url.searchParams.set('urun', p.id)
  history.replaceState(null, '', url)
}
function items() {
  return Object.entries(cart).map(([id, quantity]) => ({ id: +id, quantity, price: byId(id).price }))
}
function totals() {
  const subtotal = items().reduce((s, i) => s + i.price * i.quantity, 0)
  const shipping = subtotal >= 100000 ? 0 : 4990
  return {
    subtotal,
    shipping,
    total: subtotal + shipping,
    html:
      '<div class="summary"><div>Ara toplam <b>' +
      money(subtotal) +
      '</b></div><div>Kargo <b>' +
      (shipping ? money(shipping) : 'Ücretsiz') +
      '</b></div><div>Toplam <strong>' +
      money(subtotal + shipping) +
      '</strong></div></div>',
  }
}
function basket() {
  if (location.search.includes('urun=')) history.replaceState(null, '', location.pathname + location.hash)
  const t = totals()
  openPanel(
    'Sepetim (' + cartSize() + ')',
    !items().length
      ? '<div class="empty">' +
          icon('ShoppingBag') +
          '<h3>Sepetiniz boş</h3>' +
          button('list:0', 'Ürünleri keşfet', 'primary') +
          '</div>'
      : '<p class="hint">' +
          icon('Truck') +
          (t.shipping ? 'Ücretsiz kargo için ' + money(100000 - t.subtotal) + ' kaldı.' : 'Kargo ücretsiz!') +
          '</p>' +
          items()
            .map(({ id, quantity, price }) => {
              const p = byId(id)
              return (
                '<div class="row"><div class="picture">' +
                photo(p) +
                '</div><div><b>' +
                p.name +
                ' ' +
                p.volume +
                '</b><small>' +
                p.color +
                '</small><div class="qty">' +
                button('minus:' + id, icon('Minus'), '', 'aria-label="Azalt"') +
                quantity +
                button('add:' + id, icon('Plus'), '', 'aria-label="Artır"') +
                '</div></div><div>' +
                button('remove:' + id, icon('Trash2'), '', 'aria-label="Kaldır"') +
                '<b>' +
                money(price * quantity) +
                '</b></div></div>'
              )
            })
            .join('') +
          t.html +
          button('checkout', 'Siparişe geç' + icon('ArrowRight'), 'primary full') +
          button('close', 'Alışverişe devam et', 'link full'),
  )
}
function loadCart(key) {
  const raw = read(key, {})
  const result = {}
  for (const [id, value] of Object.entries(raw)) {
    const qty = Number(value)
    if (!/^[1-9]\d*$/.test(id) || !Number.isSafeInteger(qty) || qty <= 0) continue
    if (!products.length || byId(id)) result[id] = Math.min(qty, 10)
  }
  return result
}
let cartInMemory = false
function persistCart() {
  updateBadge()
  try {
    save(scoped('cart'), cart)
    cartInMemory = false
    save(scoped('request'), null)
  } catch {
    cartInMemory = true
    notice('Sepet bu sekmede güncellendi. Tarayıcıya kaydedilemedi.')
  }
}
function restoreCart() {
  if (cartInMemory) return
  const saved = loadCart(scoped('cart'))
  if (JSON.stringify(saved) === JSON.stringify(cart)) return
  cart = saved
  updateBadge()
  if (
    panel.open &&
    panel.querySelector('[data-action="checkout"],[data-action="place"],.empty [data-action="list:0"]')
  ) {
    basket()
  }
}
function change(id, n) {
  restoreCart()
  const qty = (cart[id] || 0) + n
  if (qty > Math.min(10, byId(id).stock))
    return panel.open
      ? ($('.error').textContent = 'Bu ürün için adet sınırına ulaştınız.')
      : notice('Adet sınırına ulaştınız.')
  if (qty <= 0) delete cart[id]
  else cart[id] = qty
  persistCart()
  basket()
}
let userId = ''
const scoped = (k) => (userId ? k + '.' + userId : k)
function setIdentity(account) {
  const before = userId
  userId = account.id || ''
  email = account.email
  if (before === userId) return
  const guestCart = !before ? cart : {},
    guestLikes = !before ? likes : []
  cart = loadCart(scoped('cart'))
  cartInMemory = false
  for (const [id, qty] of Object.entries(guestCart)) {
    cart[id] = Math.min(10, (cart[id] || 0) + qty)
  }
  likes = [...new Set([...read(scoped('likes'), []), ...guestLikes])]
  if (!before && (Object.keys(guestCart).length || guestLikes.length)) {
    persistCart()
    if (!cartInMemory) save('cart', {})
    save(scoped('likes'), likes)
    save('likes', [])
  }
  sync()
  if (products.length) render()
}
const orderKey = () => (userId ? 'orders.' + userId : 'orders')
const workspace = makeWorkspace({
  api,
  demo,
  icon,
  money,
  notice,
  changed: refresh,
  orders,
  finishAuth: (account) => {
    setIdentity(account)
    if (!returnCheckout) return false
    returnCheckout = false
    list(-1)
    checkout()
    return true
  },
})
function account(register = false) {
  panel.close()
  workspace.go(register ? 'kayit' : 'hesabim')
}
function checkout() {
  if (!items().length) return basket()
  if (!demo && !email) {
    returnCheckout = true
    return account()
  }
  openPanel(
    'Siparişi onayla',
    '<p class="hint">Deneme siparişi · Gerçek ödeme ve teslimat yapılmaz.</p><h3>Teslimat</h3><p>Örnek teslimat adresi · Kadıköy, İstanbul</p><h3>Ödeme</h3><p>Simülasyon · Kart bilgisi gerekmez.</p>' +
      items()
        .map((i) => '<p>' + i.quantity + ' × ' + label(byId(i.id)) + '</p>')
        .join('') +
      totals().html +
      button('place', 'Deneme siparişini tamamla', 'primary full') +
      button('cart', 'Sepete dön', 'link full'),
  )
}
async function place() {
  if (!items().length) return
  const id = read(scoped('request'), null) || crypto.randomUUID()
  save(scoped('request'), id)
  const lines = items()
  if (demo) {
    const orders = read(orderKey(), [])
    if (!orders.some((o) => o.id === id))
      save(orderKey(), [
        { id, lines: JSON.stringify(lines), created: new Date(), total: totals().total },
        ...orders,
      ])
  } else await api('orders/', { id, items: lines })
  cart = {}
  persistCart()
  openPanel(
    'Sipariş alındı',
    '<div class="empty">' +
      icon('CircleCheck') +
      '<h3>Deneme siparişiniz oluşturuldu.</h3><p>Sipariş no. ' +
      id.slice(0, 8).toUpperCase() +
      '</p>' +
      button('orders', 'Siparişlerim', 'primary') +
      '</div>',
  )
  if (!demo) await refresh()
}
async function orders() {
  if (!demo && !email) return account()
  const list = demo ? read(orderKey(), []) : await api('orders/')
  openPanel(
    'Siparişlerim',
    list
      .map(
        (o) =>
          '<section class="order"><b>#' +
          esc(o.id.slice(0, 8).toUpperCase()) +
          ' · ' +
          new Date(o.created).toLocaleDateString('tr-TR') +
          '</b><p>' +
          (o.cancelled ? 'İptal edildi' : 'Deneme siparişi') +
          '</p>' +
          JSON.parse(o.lines)
            .map((i) => '<p>' + Number(i.quantity) + ' × ' + label(byId(i.id)) + '</p>')
            .join('') +
          '<b>' +
          money(o.total) +
          '</b>' +
          (o.cancelled ? '' : button('cancel:' + esc(o.id), 'Siparişi iptal et', 'link full')) +
          '</section>',
      )
      .join('') || '<p>Henüz bir siparişiniz yok.</p>',
  )
}
async function guard(btn, fn) {
  if (btn) btn.disabled = true
  try {
    await fn()
  } catch (err) {
    if (panel.open) $('.error').textContent = err.message
    else notice(err.message)
  } finally {
    if (btn) btn.disabled = false
  }
}
function list(i) {
  panel.close()
  history.replaceState(null, '', location.pathname)
  workspace.route()
  filter = i
  sort = ''
  $('#q').value = i === 7 ? term : ''
  render()
  window.scrollTo(0, 0)
}
const hits = $('#hits'),
  q = $('#q')
function matches(term) {
  return products.filter((p) =>
    norm(term)
      .trim()
      .split(/\s+/)
      .every((w) => norm('Tupperware ' + label(p) + ' ' + p.category).includes(w)),
  )
}
q.oninput = () => {
  const s = q.value.trim()
  hits.hidden = !s
  hits.innerHTML =
    matches(s)
      .slice(0, 5)
      .map((p) => button('detail:' + p.id, '<div class="picture">' + photo(p) + '</div>' + label(p)))
      .join('') || '<p>Eşleşen ürün bulunamadı.</p>'
}
q.onkeydown = (e) => {
  if (e.key === 'Escape') hits.hidden = true
}
$('#search').onsubmit = async (e) => {
  e.preventDefault()
  hits.hidden = true
  term = q.value.trim()
  if (!term) return list(0)
  const run = ++searchRun
  shown = matches(term)
  list(7)
  if (!demo && !connected) {
    const rows = await api('products?q=' + encodeURIComponent(term)).catch(() => [])
    if (run === searchRun && filter === 7 && rows.length) {
      shown = rows.map((x) => byId(x.id)).filter(Boolean)
      render()
    }
  }
}
document.addEventListener('change', (e) => {
  if (e.target.id === 'sort') {
    sort = e.target.value
    render()
  }
  if (e.target.id === 'variant') details(byId(e.target.value))
})
panel.addEventListener('close', () => {
  if (!location.hash) returnCheckout = false
  history.replaceState(null, '', location.pathname + location.hash)
})
panel.addEventListener('click', (e) => {
  const r = panel.getBoundingClientRect()
  if (
    e.target === panel &&
    (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom)
  )
    panel.close()
})
document.addEventListener('click', (e) => {
  const b = e.target.closest('[data-action]')
  if (!e.target.closest('#search') || b) hits.hidden = true
  if (!b) return
  const [cmd, arg, k] = b.dataset.action.split(':'),
    id = +arg
  guard(b, async () => {
    switch (cmd) {
      case 'home':
        list(-1)
        break
      case 'list':
        list(id)
        break
      case 'slide':
        slide = id
        hero()
        break
      case 'close':
        panel.close()
        break
      case 'detail':
        details(byId(id))
        break
      case 'photo':
        $('#mainpic').innerHTML = photo(byId(id), +k)
        $('.picked')?.classList.remove('picked')
        b.classList.add('picked')
        break
      case 'fav':
        list(6)
        break
      case 'like':
        likes = likes.includes(id) ? likes.filter((x) => x !== id) : [...likes, id]
        save(scoped('likes'), likes)
        sync()
        if (filter === 6) render()
        break
      case 'cart':
        restoreCart()
        basket()
        break
      case 'add':
        change(id, 1)
        break
      case 'minus':
        change(id, -1)
        break
      case 'remove':
        change(id, -100)
        break
      case 'account':
      case 'login':
      case 'register':
        account(cmd === 'register')
        break

      case 'checkout':
        checkout()
        break
      case 'place':
        await place()
        break
      case 'orders':
        await orders()
        break
      case 'cancel':
        openPanel(
          'İptal onayı',
          '<p>Bu sipariş iptal edilsin mi?</p>' +
            button('confirm:' + arg, 'Evet, iptal et', 'primary full') +
            button('orders', 'Vazgeç', 'link full'),
        )
        break
      case 'confirm':
        if (demo)
          save(
            orderKey(),
            read(orderKey(), []).map((o) => (o.id === arg ? { ...o, cancelled: true } : o)),
          )
        else {
          await api('orders/' + arg + '/cancel', {})
          await refresh()
        }
        await orders()
        break
      case 'help':
        openPanel(
          'Yardım ve kaynaklar',
          '<h3>Mağaza nasıl çalışıyor?</h3><p>PazarNova bağımsız bir Tupperware mağazasıdır. Gerçek ödeme, teslimat veya iade yapılmaz. Deneme siparişinizi Siparişlerim bölümünden iptal edebilirsiniz.</p><h3>Kargo ne kadar?</h3><p>1.000 TL altındaki deneme siparişlerinde 49,90 TL kargo hesaplanır.</p><h3>Ürün bilgileri</h3><p>Çok satanlar listesi 12 Aralık 2026 tarihinde <a href="https://satisanaliz.com/araclar/marka/tupperware" target="_blank" rel="noreferrer">SatışAnaliz</a> üzerinden alınan üç günlük Trendyol tahminlerine dayanır. Fiyat, görsel ve puanlar için ürün detayındaki kaynak bağlantısına bakabilirsiniz.</p><p>Sepet ve favoriler bu tarayıcıya kaydedilir.</p>',
        )
        break
    }
  })
})
async function refresh() {
  products = (await api('products')).map((p) => ({
    ...p,
    name: esc(p.name),
    description: esc(p.description),
    color: esc(p.color),
    volume: esc(p.volume),
    local: localPhotos && !!p.source && p.id <= 12,
    images: p.images.map((url) => esc(url)),
  }))
  shown = matches(term)
  likes = likes.filter((id) => byId(id))
  const missing = Object.keys(cart).filter((id) => !byId(id))
  if (missing.length) {
    for (const id of missing) delete cart[id]
    persistCart()
  }
  render()
}
let localPhotos = false
try {
  if (demo) $('#store-mode').textContent = 'Tarayıcı demosu'
  await initCloud()
  if (connected) $('#store-mode').textContent = 'Supabase bağlantılı mağaza'
  const current = await api('me')
  cart = loadCart('cart')
  setIdentity(current)
  workspace.update(current)
  updateBadge()
  if (!demo && !connected) localPhotos = (await fetch('photos/1-0.jpg', { method: 'HEAD' })).ok
  await refresh()
  window.addEventListener('storage', (event) => {
    if (demo && event.key === 'pn.demo.user') {
      // Don't keep the previous profile's cart or permissions visible after a switch.
      if (event.newValue === null || event.newValue === 'null') location.replace(location.pathname)
      else location.reload()
    } else if (event.key === 'pn.' + scoped('cart') || event.key === null) {
      restoreCart()
    }
  })
  window.addEventListener('pageshow', restoreCart)
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden) restoreCart()
  })
  let product = byId(new URLSearchParams(location.search).get('urun'))
  restoreCart()
  if (current.suspended) history.replaceState(null, '', location.pathname + '#hesabim')
  if (location.hash) await workspace.route()
  else if (product) details(product)
} catch (err) {
  $('#grid').innerHTML = '<p>Katalog yüklenemedi. <a href="./">Yeniden deneyin</a></p>'
  console.error(err)
}
