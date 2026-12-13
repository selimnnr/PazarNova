import { cloudConfig } from './cloud-config.js'
import { connected, signInMethods } from './cloud.js'

import { roles, staffLinks, management } from './management.js'
const operator = (role) => ['admin', 'super_admin'].includes(role)
const categories = ['Suluk & Matara', 'Saklama Kapları', 'Hazırlık', 'Beslenme Kutuları']
const Google =
  '<svg width="19" height="19" viewBox="0 0 24 24" aria-hidden="true"><path fill="#4285F4" d="M22.56 12.25c0-.78-.07-1.53-.2-2.25H12v4.25h5.92a5.05 5.05 0 0 1-2.2 3.32v2.75h3.55c2.08-1.92 3.29-4.74 3.29-8.07z"/><path fill="#34A853" d="M12 23c2.97 0 5.46-.98 7.27-2.68l-3.55-2.75c-.99.66-2.25 1.06-3.72 1.06-2.86 0-5.29-1.93-6.16-4.53H2.18v2.84A11 11 0 0 0 12 23z"/><path fill="#FBBC05" d="M5.84 14.1a6.69 6.69 0 0 1 0-4.2V7.06H2.18a11 11 0 0 0 0 9.88z"/><path fill="#EA4335" d="M12 5.37c1.62 0 3.06.56 4.21 1.64l3.15-3.15A10.55 10.55 0 0 0 12 1a11 11 0 0 0-9.82 6.06L5.84 9.9A6.55 6.55 0 0 1 12 5.37z"/></svg>'
const $ = (s) => document.querySelector(s)
const root = $('#workspace')
const esc = (value) =>
  String(value ?? '')
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
const input = (label, name, value = '', props = '') =>
  '<label>' + label + '<input name="' + name + '" value="' + esc(value) + '" required ' + props + '></label>'
const link = (hash, label, cls = 'link') => '<a class="' + cls + '" href="#' + hash + '">' + label + '</a>'
const btn = (action, label, cls = 'outline', attrs = '') =>
  '<button type="button" class="' + cls + '" data-do="' + action + '" ' + attrs + '>' + label + '</button>'
const submit = (label) => '<button class="primary full">' + label + '</button>'
const pwd = () =>
  input(
    'Parola',
    'password',
    '',
    'type="password" minlength="10" maxlength="128" autocomplete="new-password"',
  ) + '<small>En az 10 karakter, büyük ve küçük harf, rakam ve özel karakter.</small>'
const title = (text, more = '') => '<div class="worktitle"><h2>' + text + '</h2>' + more + '</div>'
const error = '<p class="workerror" role="alert"></p>'

async function readImage(file) {
  if (!file?.size) return null
  if (file.size > 8000000 || !['image/png', 'image/jpeg', 'image/webp'].includes(file.type))
    throw Error('En fazla 8 MB boyutunda JPG, PNG veya WebP seçin.')
  const image = await createImageBitmap(file)
  const scale = Math.min(1, 950 / Math.max(image.width, image.height))
  const canvas = document.createElement('canvas')
  canvas.width = Math.max(1, Math.round(image.width * scale))
  canvas.height = Math.max(1, Math.round(image.height * scale))
  const ctx = canvas.getContext('2d')
  ctx.fillStyle = 'white'
  ctx.fillRect(0, 0, canvas.width, canvas.height)
  ctx.drawImage(image, 0, 0, canvas.width, canvas.height)
  image.close()
  const result = canvas.toDataURL('image/jpeg', 0.84)
  if (result.length > 800000) throw Error('Daha küçük bir fotoğraf seçin.')
  return result
}

export function makeWorkspace({ api, demo, icon, money, notice, changed, finishAuth, orders }) {
  let me = {},
    inventory = [],
    phone = '',
    again = 0,
    next = '',
    page = '',
    version = 0
  let sms = false,
    google = false
  const shortcut = () =>
    demo
      ? '<div class="examples"><b>Demo profilleri</b><div>' +
        [
          ['seller', 'Satıcı'],
          ['buyer', 'Müşteri'],
          ['admin', 'Yönetici'],
        ]
          .map(([k, v]) => btn('demo:' + k, v, 'mini'))
          .join('') +
        '</div><small>Yalnızca bu tarayıcıdaki örnek verileri değiştirir.</small></div>'
      : ''
  const email = () =>
    input(
      'E-posta adresi',
      'email',
      '',
      'type="email" autocomplete="email" maxlength="254" placeholder="ornek@example.com"',
    )
  function auth(kind) {
    const register = kind === 'kayit'
    let body = ''
    if (kind === 'telefon') {
      body =
        '<h2>Telefon doğrulama</h2><p>Telefonla giriş için numaranızı yazın. SMS ile tek kullanımlık kod göndereceğiz.</p><form data-form="sms">' +
        input('Telefon numarası', 'phone', phone || '+90', 'type="tel" autocomplete="tel" maxlength="18"') +
        submit('Kod gönder') +
        '</form>'
    } else if (kind === 'kod') {
      body =
        '<h2>Doğrulama kodu</h2><p>' +
        esc(phone) +
        ' numarasına gönderilen kodu girin.</p><form data-form="verify">' +
        input(
          'SMS kodu',
          'token',
          '',
          'autocomplete="one-time-code" inputmode="numeric" pattern="[0-9]{6}" maxlength="6"',
        ) +
        submit('Doğrula') +
        '</form>' +
        btn('resend', 'Tekrar gönder', 'link full') +
        link('telefon', 'Numarayı değiştir', 'link full')
    } else if (kind === 'sifremi-unuttum') {
      body =
        '<h2>Parolamı unuttum</h2><form data-form="forgot">' +
        email() +
        submit('Sıfırlama bağlantısı gönder') +
        '</form>'
    } else if (kind === 'yeni-sifre') {
      body =
        '<h2>Yeni parola</h2><form data-form="password">' + pwd() + submit('Parolayı güncelle') + '</form>'
    } else {
      body =
        '<div class="auth-tabs">' +
        link('giris', 'Giriş yap', register ? '' : 'selected') +
        link('kayit', 'Üye ol', register ? 'selected' : '') +
        '</div>' +
        '<h2>' +
        (register
          ? 'Hesap oluştur'
          : next === 'urun'
            ? 'Ürün eklemek için giriş yapın'
            : next === 'satici'
              ? 'Satıcı girişi'
              : 'Tekrar hoş geldiniz') +
        '</h2>' +
        shortcut() +
        (demo
          ? '<p class="demo-note">Tarayıcı demosu. Deneme adresi ve örnek parola kullanın.</p>'
          : connected && cloudConfig.teamEmailOnly
            ? '<p class="demo-note">Şu anda yalnızca mağaza ekibine doğrulama ve parola yenileme e-postası gönderilebiliyor.</p>'
            : '') +
        '<form data-form="' +
        (register ? 'register' : 'login') +
        '">' +
        (register ? input('Ad soyad', 'name', '', 'maxlength="60" autocomplete="name"') : '') +
        email() +
        (register
          ? pwd()
          : input(
              'Parola',
              'password',
              '',
              'type="password" autocomplete="current-password" maxlength="128"',
            )) +
        (!register && connected ? link('sifremi-unuttum', 'Parolamı unuttum') : '') +
        submit(register ? 'Üye ol' : 'Giriş yap') +
        '</form>' +
        (google || sms ? '<div class="divider">veya</div>' : '') +
        (google ? btn('google', Google + 'Google ile devam et', 'outline full') : '') +
        (sms ? btn('phone', icon('ShieldCheck') + 'Telefonla devam et', 'outline full') : '')
    }
    root.innerHTML =
      '<div class="access"><section class="intro"><span>' +
      icon('ShoppingBag') +
      ' PazarNova</span><h2>Mağazanız ve<br>alışverişleriniz<br><em>tek yerde.</em></h2><p>Siparişlerinizi takip edin, favorilerinize dönün veya Tupperware ürünlerinizi satışa sunun.</p>' +
      link('', 'Mağazaya dön ' + icon('ArrowRight')) +
      '</section><section class="signin">' +
      body +
      error +
      (kind !== 'giris' && !register ? link(me.email ? 'hesabim' : 'giris', 'Geri dön', 'link full') : '') +
      '</section></div>'
    if (kind === 'kod') tick()
  }
  function tick() {
    let b = $('[data-do="resend"]')
    if (!b) return
    let s = Math.ceil((again - Date.now()) / 1000)
    b.disabled = s > 0
    b.textContent = s > 0 ? 'Tekrar gönder (' + s + ' sn)' : 'Kodu tekrar gönder'
    if (s > 0) setTimeout(tick, 1000)
  }
  function frame(content) {
    const links = [
      ['hesabim', 'UserRound', 'Profilim'],
      ['siparisler', 'Package', 'Siparişlerim'],
      ['favoriler', 'Heart', 'Favorilerim'],
      ['satici', 'Boxes', 'Satıcı paneli'],
    ]
    if (['seller', 'admin', 'super_admin'].includes(me.role)) links.push(['urun', 'Plus', 'Ürün ekle'])
    if (operator(me.role)) links.push(['yonetim', 'ShieldCheck', 'Başvurular'])
    if (connected) links.push(...staffLinks(me.role))
    root.innerHTML =
      '<div class="dash"><aside><div class="identity"><b>' +
      esc((me.name || me.email).slice(0, 1).toLocaleUpperCase('tr')) +
      '</b><div><strong>' +
      esc(me.name || me.email) +
      '</strong><small>' +
      roles[me.role] +
      '</small></div></div>' +
      '<div class="sidenav">' +
      links.map(([k, i, t]) => link(k, icon(i) + t, page === k ? 'selected' : '')).join('') +
      btn('logout', icon('LogOut') + 'Çıkış yap', '') +
      '</div>' +
      shortcut() +
      '</aside><section class="workarea">' +
      content +
      error +
      '</section></div>'
  }
  function profile() {
    frame(
      title('Hesabım', '<span class="pill">' + roles[me.role] + '</span>') +
        '<div class="paper"><h3>Profil bilgileri</h3><p>' +
        esc(me.email) +
        '</p><form data-form="profile">' +
        input('Ad soyad', 'name', me.name, 'maxlength="60" autocomplete="name"') +
        submit('Değişiklikleri kaydet') +
        '</form></div>' +
        '<div class="paper"><h3>Giriş ve güvenlik</h3><p>' +
        (me.phone
          ? 'Doğrulanmış telefon · ' + esc(me.phone)
          : sms
            ? 'Hesabınıza bir telefon numarası ekleyebilirsiniz.'
            : demo
              ? 'Tarayıcı demosunda gerçek doğrulama yapılmaz.'
              : 'E-posta ve parola ile giriş etkin.') +
        '</p>' +
        (sms ? link('telefon', me.phone ? 'Telefonu değiştir' : 'Telefonu doğrula') : '') +
        (connected ? link('yeni-sifre', 'Parolayı değiştir', 'link full') : '') +
        (!demo ? '<small>Hesap kimliği · ' + esc(me.id) + '</small>' : '') +
        '</div>' +
        (me.role === 'customer'
          ? '<div class="paper promo"><h3>PazarNova’da satış yapın</h3>' +
            link('satici', 'Satıcı başvurusu ' + icon('ArrowRight')) +
            '</div>'
          : ''),
    )
  }
  function sellerStart() {
    if (me.role === 'pending')
      return frame(
        title('Satıcı paneli') +
          '<div class="paper"><h3>' +
          esc(me.shop) +
          '</h3><p>Başvurunuz yönetici onayı bekliyor. Onaylandığında ürünlerinizi buradan ekleyebilirsiniz.</p>' +
          btn('reload', 'Durumu kontrol et') +
          '</div>',
      )
    frame(
      title('Satıcı başvurusu') +
        '<div class="paper"><h3>Tupperware ürünlerinizi listeleyin</h3><p>Yönetici başvuruyu onayladıktan sonra ürün ekleyebilir, fiyat ve stoklarınızı yönetebilirsiniz.</p><form data-form="apply">' +
        input('Ad soyad', 'name', me.name, 'maxlength="60"') +
        input('Mağaza adı', 'shop', me.shop, 'maxlength="80"') +
        submit('Başvuruyu gönder') +
        '</form></div>',
    )
  }
  function inventoryPage() {
    const total = inventory.reduce((n, p) => n + p.stock, 0)
    frame(
      title('Satıcı paneli', link('urun', '' + icon('Plus') + 'Ürün ekle', 'primary')) +
        '<div class="metrics">' +
        [
          ['Toplam ürün', inventory.length],
          ['Yayında', inventory.filter((p) => p.active).length],
          ['Stok adedi', total],
        ]
          .map(([label, n]) => '<section><small>' + label + '</small><strong>' + n + '</strong></section>')
          .join('') +
        '</div>' +
        '<div class="paper stock"><div class="worktitle"><h3>Ürünlerim</h3><input type="search" id="find-item" placeholder="Ürün ara" aria-label="Ürünlerimde ara"></div><div id="rows"></div></div>',
    )
    $('#find-item').oninput = (e) => rows(e.target.value)
    rows('')
  }
  function rows(q) {
    const visible = inventory.filter((x) =>
      (x.name + ' ' + x.color + ' ' + x.volume).toLocaleLowerCase('tr').includes(q.toLocaleLowerCase('tr')),
    )
    $('#rows').innerHTML =
      visible
        .map(
          (p) =>
            '<div class="stockrow"><img src="' +
            esc(p.images[0]) +
            '" alt=""><div><b>' +
            esc(p.name) +
            '</b><small>' +
            esc(p.volume) +
            ' · ' +
            esc(p.color) +
            '</small></div><div><b>' +
            money(p.price) +
            '</b><small>' +
            p.stock +
            ' adet</small></div><span class="pill ' +
            (!p.active || !p.stock ? 'off' : '') +
            '">' +
            (!p.active ? 'Pasif' : p.stock ? 'Yayında' : 'Tükendi') +
            '</span>' +
            link('urun/' + p.id, 'Düzenle') +
            '</div>',
        )
        .join('') ||
      '<div class="empty">' +
        icon('Boxes') +
        '<h3>' +
        (q ? 'Eşleşme bulunamadı' : 'İlk ürününüzü ekleyin') +
        '</h3>' +
        (!q ? link('urun', 'Ürün ekle ' + icon('ArrowRight')) : '') +
        '</div>'
  }
  function editor(p) {
    const id = p?.id || 0
    frame(
      title(id ? 'Ürünü düzenle' : 'Ürün ekle', link('satici', 'Panele dön')) +
        (demo ? '<p class="demo-note">Satıcı demosu · Ürünler yalnızca bu tarayıcıya kaydedilir.</p>' : '') +
        '<form class="paper edit" data-form="product" data-id="' +
        id +
        '"><label class="upload"><span>Ürün fotoğrafı</span><div id="preview">' +
        (p ? '<img alt="Ürün" src="' + esc(p.images[0]) + '">' : icon('Plus') + 'Fotoğraf seç') +
        '</div><input name="image" type="file" accept="image/jpeg,image/png,image/webp" ' +
        (p ? '' : 'required') +
        '><small>JPG, PNG veya WebP · En fazla 8 MB</small></label>' +
        '<section><div class="pill">Tupperware</div>' +
        input('Ürün adı', 'name', p?.name, 'maxlength="80" placeholder="Örn. Eco Şişe"') +
        '<label>Kategori<select name="category">' +
        categories
          .map((c) => '<option ' + (p?.category === c ? 'selected' : '') + '>' + c + '</option>')
          .join('') +
        '</select></label>' +
        '<div class="pair">' +
        input('Hacim / ölçü', 'volume', p?.volume, 'maxlength="24" placeholder="750 ml"') +
        input('Renk', 'color', p?.color, 'maxlength="36" placeholder="Mavi"') +
        '</div>' +
        '<div class="pair">' +
        input(
          'Fiyat (TL)',
          'price',
          p ? p.price / 100 : '',
          'type="number" min="0.01" max="40000" step="0.01" inputmode="decimal"',
        ) +
        input('Stok adedi', 'stock', p?.stock, 'type="number" min="0" max="99999" step="1"') +
        '</div>' +
        '<label>Ürün açıklaması<textarea name="description" rows="4" required maxlength="800">' +
        esc(p?.description) +
        '</textarea></label><label class="check"><input name="active" type="checkbox" ' +
        (!p || p.active ? 'checked' : '') +
        '> Mağazada yayınla</label>' +
        submit(id ? 'Değişiklikleri kaydet' : 'Ürünü kaydet') +
        '</section></form>',
    )
    $('[name=image]').onchange = async (e) => {
      try {
        const src = await readImage(e.target.files[0])
        if (src) $('#preview').innerHTML = '<img alt="Seçilen görsel" src="' + src + '">'
      } catch (err) {
        e.target.value = ''
        $('.workerror').textContent = err.message
      }
    }
  }
  async function route() {
    const current = ++version
    const [hash, id] = location.hash.slice(1).split('/')
    page = hash
    root.replaceChildren()
    if (!hash) {
      root.hidden = true
      $('main').hidden = false
      return
    }
    if (hash === 'favoriler' || hash === 'siparisler') {
      history.replaceState(null, '', location.pathname)
      root.hidden = true
      $('main').hidden = false
      if (hash === 'favoriler') $('[data-action="fav"]').click()
      else await orders()
      return
    }
    root.hidden = false
    $('main').hidden = true
    window.scrollTo(0, 0)
    root.innerHTML = '<p>Hesap yükleniyor…</p>' + error
    try {
      const [account, methods] = await Promise.all([api('me'), signInMethods()])
      if (current !== version) return
      me = account
      google = methods.google
      sms = methods.sms
      update(me)
      if (
        (hash === 'telefon' && sms) ||
        (hash === 'kod' && phone && sms) ||
        (hash === 'sifremi-unuttum' && connected) ||
        (hash === 'yeni-sifre' && me.email && connected)
      )
        return auth(hash)
      if (demo && !me.email && hash === 'urun' && !id) {
        // The public sandbox has a built-in seller. Real accounts still require approval.
        await api('demo', { id: 'seller' })
        return signedIn('urun')
      }
      if (me.suspended) {
        root.innerHTML =
          '<div class="paper"><h2>Hesap askıya alındı</h2><p>Mağaza yöneticisiyle iletişime geçin.</p>' +
          btn('logout', 'Çıkış yap') +
          '</div>'
        return
      }
      if (!me.email) {
        if (['satici', 'urun', 'yonetim', 'kullanicilar', 'depo', 'muhasebe', 'destek'].includes(hash))
          next = hash
        return auth(hash === 'kayit' ? 'kayit' : 'giris')
      }
      if (connected && ['kullanicilar', 'depo', 'muhasebe', 'destek'].includes(hash)) {
        if (!staffLinks(me.role).some(([key]) => key === hash))
          return frame('<div class="paper">Bu bölüm için yetkiniz yok.</div>')
        return await management({
          hash,
          api,
          frame,
          esc,
          title,
          notice,
          money,
          changed,
          active: () => current === version,
        })
      }
      if (hash === 'yonetim' && operator(me.role)) {
        const applications = await api('applications')
        if (current !== version) return
        frame(
          title('Satıcı başvuruları') +
            '<div class="paper">' +
            (applications
              .map(
                (a) =>
                  '<div class="decision"><div><b>' +
                  esc(a.shop) +
                  '</b><small>' +
                  esc(a.name) +
                  '</small></div>' +
                  btn('reject:' + a.id, 'Reddet', 'mini') +
                  btn('approve:' + a.id, 'Onayla', 'primary') +
                  '</div>',
              )
              .join('') || '<p>Bekleyen başvuru yok.</p>') +
            '</div>',
        )
      } else if (hash === 'satici' || hash === 'urun') {
        if (!['seller', 'admin', 'super_admin'].includes(me.role)) {
          sellerStart()
          if (demo && hash === 'urun') {
            $('.workarea').insertAdjacentHTML(
              'afterbegin',
              '<div class="paper promo"><h3>Ürün eklemek için satıcı profiline geçin</h3><p>Deneme ürünleri yalnızca bu tarayıcıya kaydedilir.</p>' +
                btn('demo:add', icon('Plus') + 'Satıcı demosunda ürün ekle', 'primary') +
                '</div>',
            )
          }
          return
        }
        inventory = await api('inventory')
        if (current !== version) return
        if (hash === 'urun' && (!id || inventory.some((p) => p.id === +id)))
          editor(inventory.find((p) => p.id === +id))
        else inventoryPage()
      } else profile()
    } catch (err) {
      if (current !== version) return
      root.innerHTML = '<div class="paper">' + esc(err.message) + ' ' + link('', 'Ana sayfa') + '</div>'
    }
  }
  function update(account) {
    me = account
    $('#account-label').textContent = me.email ? 'Hesabım' : 'Giriş yap'
  }
  function go(dest) {
    if (location.hash === '#' + dest) return route()
    location.hash = dest
  }
  async function signedIn(dest) {
    const account = await api('me')
    update(account)
    if (!account.email) throw Error('Oturum açılamadı. E-postanızı kontrol edin.')
    if (account.suspended) return go('hesabim')
    const target = dest || next || 'hesabim'
    next = ''
    if (!finishAuth(account)) go(target)
  }
  async function run(button, fn) {
    const box = $('.workerror')
    if (box) box.textContent = ''
    button.disabled = true
    try {
      await fn()
    } catch (err) {
      if (box?.isConnected) box.textContent = err.message
      else notice(err.message)
    } finally {
      button.disabled = false
    }
  }
  root.addEventListener('click', (e) => {
    const b = e.target.closest('[data-do]')
    if (!b) return
    const [cmd, arg] = b.dataset.do.split(':')
    run(b, async () => {
      if (cmd === 'logout') {
        await api('logout', {})
        return location.replace(location.pathname)
      }
      if (cmd === 'demo') {
        if (arg === 'add') {
          await api('demo', { id: 'seller' })
          return signedIn('urun')
        }
        await api('demo', { id: arg })
        return signedIn({ seller: 'satici', buyer: 'hesabim', admin: 'yonetim' }[arg])
      }
      if (cmd === 'google') return api('google', {})
      if (cmd === 'phone') return go('telefon')
      if (cmd === 'reload') return route()
      if (cmd === 'resend' && Date.now() >= again) {
        await api('sms', { phone })
        again = Date.now() + 60000
        return setTimeout(tick, 0)
      }
      if (cmd === 'approve' || cmd === 'reject') {
        await api('applications/' + arg, { approve: cmd === 'approve' })
        notice('Başvuru güncellendi.')
        return route()
      }
    })
  })
  root.addEventListener('submit', (e) => {
    e.preventDefault()
    const form = e.target,
      cmd = form.dataset.form,
      data = Object.fromEntries(new FormData(form))
    run(e.submitter, async () => {
      if (data.email) data.email = data.email.trim().toLowerCase()
      if (data.name != null) {
        data.name = data.name.trim()
        if (!data.name) throw Error('Ad soyad girin.')
      }
      if (cmd === 'register' || cmd === 'login') {
        const result = await api(cmd, data)
        if (result?.confirm) {
          form.innerHTML =
            '<p class="hint">E-postanıza gelen bağlantıyı bu tarayıcıda açarak hesabınızı doğrulayın.</p>'
          return
        }
        if (cmd === 'register' && !demo && !connected) await api('profile', { name: data.name })
        return signedIn()
      }
      if (cmd === 'sms') {
        phone = data.phone.replace(/[ ()-]/g, '').replace(/^0/, '+90')
        if (!/^\+[1-9]\d{7,14}$/.test(phone)) throw Error('Ülke koduyla birlikte geçerli bir telefon girin.')
        if (Date.now() < again) throw Error('Yeni kod için bir dakika bekleyin.')
        await api('sms', { phone })
        again = Date.now() + 60000
        return go('kod')
      }
      if (cmd === 'verify') {
        await api('verify', { phone, token: data.token })
        phone = ''
        return signedIn()
      }
      if (cmd === 'forgot') {
        await api('forgot', data)
        form.innerHTML = '<p>Hesabınız varsa sıfırlama bağlantısı e-postanıza gönderilecek.</p>'
        return
      }
      if (cmd === 'password') {
        await api('password', data)
        notice('Parola güncellendi.')
        return go('hesabim')
      }
      if (cmd === 'profile' || cmd === 'apply') {
        if (cmd === 'apply' && !data.shop.trim()) throw Error('Mağaza adı girin.')
        await api('profile', data)
        notice(cmd === 'apply' ? 'Başvuru alındı.' : 'Profil kaydedildi.')
        return route()
      }
      if (cmd === 'product') {
        const id = Number(form.dataset.id),
          prev = inventory.find((x) => x.id === id)
        for (const k of ['name', 'volume', 'color', 'description']) {
          data[k] = data[k].trim()
          if (!data[k] || /[<>]/.test(data[k])) throw Error('Metin alanlarını kontrol edin.')
        }
        const image = await readImage(data.image)
        if (!image && !prev) throw Error('Fotoğraf ekleyin.')
        await api('inventory', {
          ...data,
          id,
          image,
          price: Math.round(Number(data.price) * 100),
          stock: Number(data.stock),
          previousStock: prev?.stock,
          active: data.active === 'on',
        })
        await changed()
        notice('Ürün kaydedildi.')
        go('satici')
      }
    })
  })
  window.addEventListener('hashchange', route)
  return { route, go, update }
}
