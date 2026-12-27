import { roles, staffLinks, management } from './management.js?v=18'
const operator = (role) => ['admin', 'super_admin'].includes(role)
const staffOnly = (role) => ['warehouse', 'finance', 'support'].includes(role)
const categories = ['Suluk & Matara', 'Saklama Kapları', 'Hazırlık', 'Beslenme Kutuları']
const legalKeys = ['kvkk', 'mesafeli-satis', 'iade-kosullari', 'on-bilgilendirme']
function buildLegalPage(key, legal = {}) {
  const f = (v, fallback) => esc(v || fallback)
  const company = f(legal.companyName, '[Şirket Ünvanı]')
  const mersis = f(legal.mersis, '[MERSİS No]')
  const tax = f([legal.taxOffice, legal.taxId].filter(Boolean).join(' / '), '[Vergi Dairesi / VKN]')
  const address = f(legal.address, '[Ticari Adres]')
  const emailAddr = f(legal.email, '[destek@kutuva.com]')
  const phone = f(legal.phone, '[Telefon]')
  const kep = legal.kep ? ' · KEP: ' + esc(legal.kep) : ''
  const pages = {
    kvkk: {
      title: 'KVKK Aydınlatma Metni',
      body: `<p><strong>Veri Sorumlusu:</strong> ${company} (Kutuva) · ${address} · ${emailAddr}${kep}</p><h3>İşlenen Kişisel Veriler</h3><p>Üyelik, sipariş, fatura ve teslimat süreçlerinin yürütülmesi amacıyla ad-soyad, e-posta, telefon, teslimat/fatura adresi ve işlem güvenliği kayıtları 6698 sayılı KVKK kapsamında işlenir.</p><h3>Aktarım ve Saklama</h3><p>Veriler yalnızca yasal yükümlülükler ile ödeme, kargo ve e-fatura hizmetlerinin yerine getirilmesi amacıyla ilgili iş ortaklarıyla paylaşılır ve mevzuattaki süreler boyunca saklanır.</p><h3>Haklarınız</h3><p>KVKK madde 11 kapsamındaki bilgi talep etme, düzeltme, silme ve itiraz haklarınız için ${emailAddr} adresinden başvurabilirsiniz.</p>`,
    },
    'mesafeli-satis': {
      title: 'Mesafeli Satış Sözleşmesi',
      body: `<p><strong>Satıcı:</strong> ${company} · MERSİS: ${mersis} · Vergi: ${tax} · Adres: ${address}</p><h3>Konu ve Kapsam</h3><p>Bu sözleşme, Alıcı’nın Kutuva üzerinden elektronik ortamda sipariş verdiği ürünlerin satışı ve teslimine ilişkin 6502 sayılı Tüketicinin Korunması Hakkında Kanun ve Mesafeli Sözleşmeler Yönetmeliği hükümlerini düzenler.</p><h3>Teslimat ve Ödeme</h3><p>Ürünler yasal en geç 30 günlük süre içinde, alıcının siparişte belirttiği teslimat adresine anlaşmalı kargo firması aracılığıyla ulaştırılır. 1.000 TL ve üzeri siparişlerde kargo ücretsizdir.</p><h3>Cayma Hakkı</h3><p>Alıcı, ürünü teslim aldığı tarihten itibaren 14 gün içinde herhangi bir gerekçe göstermeksizin cayma hakkını kullanabilir. Hijyen ve kişiye özel ürünlerde mevzuat istisnaları geçerlidir.</p>`,
    },
    'iade-kosullari': {
      title: 'İptal ve İade Koşulları',
      body: `<h3>Sipariş İptali</h3><p>Siparişiniz henüz <strong>Hazırlanıyor</strong> aşamasındayken (paketlenmeden önce) Siparişlerim ekranından tek tıkla iptal edebilirsiniz.</p><h3>İade Süreci</h3><ul><li>Teslimattan itibaren 14 gün içinde kullanılmamış, ambalajı ve aksesuarları eksiksiz ürünlerde iade hakkı bulunur.</li><li>İade talebiniz onaylandığında kargo iade kodu iletilir; ürün depoya ulaştıktan sonra en geç 14 gün içinde ödeme yöntemine iade yapılır.</li><li>Hasarlı veya eksik teslimatlarda kargo görevlisiyle tutanak tutularak ${emailAddr} / ${phone} üzerinden destek ekibimize ulaşılması önerilir.</li></ul>`,
    },
    'on-bilgilendirme': {
      title: 'Ön Bilgilendirme Formu',
      body: `<p><strong>Satıcı Bilgileri:</strong> ${company} · ${tax} · ${phone} · ${emailAddr}</p><h3>Ürün, Fiyat ve Kargo</h3><p>Sipariş edilen ürünlerin cinsi, miktarı, vergiler dahil toplam satış bedeli ve kargo ücreti sipariş onay ekranında açıkça gösterilir.</p><h3>Ödeme ve İfa</h3><p>Ödeme onayı ardından sipariş hazırlanır ve takip numarası Siparişlerim ekranında paylaşılır. Uyuşmazlıklarda Tüketici Hakem Heyetleri ve Tüketici Mahkemeleri yetkilidir.</p>`,
    },
  }
  return pages[key]
}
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
const pwd = (label = 'Parola', name = 'password') =>
  input(
    label,
    name,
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

export function makeWorkspace({ api, demo, icon, money, notice, pic = (p) => p.images[0], changed, finishAuth, orders }) {
  let me = {},
    siteConfig = null,
    inventory = [],
    addresses = [],
    next = '',
    page = '',
    version = 0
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
  function auth(kind, query = '') {
    const register = kind === 'kayit'
    let body = ''
    if (kind === 'yeni-sifre') {
      body =
        '<h2>Parola değiştir</h2><form data-form="password">' +
        input('Mevcut parola', 'currentPassword', '', 'type="password" autocomplete="current-password" maxlength="128"') +
        pwd('Yeni parola', 'newPassword') +
        submit('Parolayı güncelle') +
        '</form>'
    } else if (kind === 'sifremi-unuttum') {
      body =
        '<h2>Parolamı unuttum</h2><p>Kayıtlı e-posta adresinizi girin. SMTP yapılandırıldıysa sıfırlama bağlantısı gönderilir.</p><form data-form="forgot">' +
        email() +
        submit('Sıfırlama bağlantısı gönder') +
        '</form>'
    } else if (kind === 'eposta-dogrula') {
      const params = new URLSearchParams(query)
      body =
        '<h2>E-posta doğrulama</h2><p>E-postanıza gelen doğrulama kodunu onaylayın veya yeni bağlantı isteyin.</p><form data-form="verify-email">' +
        input('E-posta adresi', 'email', params.get('email') || '', 'type="email" maxlength="254"') +
        input('Doğrulama kodu', 'token', params.get('token') || '', 'maxlength="512"') +
        submit('E-postayı doğrula') +
        '</form><form data-form="resend-verification">' +
        input('Bağlantıyı tekrar gönder (E-posta)', 'email', params.get('email') || '', 'type="email" maxlength="254"') +
        '<button class="outline full">Doğrulama bağlantısını tekrar gönder</button></form>'
    } else if (kind === 'sifre-sifirla') {
      const params = new URLSearchParams(query)
      body =
        '<h2>Yeni parola belirle</h2><form data-form="reset-password">' +
        input('E-posta adresi', 'email', params.get('email') || '', 'type="email" maxlength="254"') +
        input('Sıfırlama kodu', 'token', params.get('token') || '', 'maxlength="512"') +
        pwd('Yeni parola', 'newPassword') +
        submit('Parolayı sıfırla') +
        '</form>'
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
        (demo ? '<p class="demo-note">Tarayıcı demosu. Deneme adresi ve örnek parola kullanın.</p>' : '') +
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
        (!register && !demo ? link('sifremi-unuttum', 'Parolamı unuttum') : '') +
        submit(register ? 'Üye ol' : 'Giriş yap') +
        '</form>'
    }
    root.innerHTML =
      '<div class="access"><section class="intro"><span>' +
      icon('ShoppingBag') +
      ' Kutuva</span><h2>Mağazanız ve<br>alışverişleriniz<br><em>tek yerde.</em></h2><p>Siparişlerinizi takip edin, favorilerinize dönün veya saklama ve mutfak ürünlerinizi satışa sunun.</p>' +
      link('', 'Mağazaya dön ' + icon('ArrowRight')) +
      '</section><section class="signin">' +
      body +
      error +
      (kind !== 'giris' && !register ? link(me.email ? 'hesabim' : 'giris', 'Geri dön', 'link full') : '') +
      '</section></div>'
  }
  function frame(content) {
    const links = [
      ['hesabim', 'UserRound', 'Profilim'],
      ['siparisler', 'Package', 'Siparişlerim'],
      ['favoriler', 'Heart', 'Favorilerim'],
    ]
    if (!demo) links.push(['adresler', 'Truck', 'Adreslerim'])
    if (!staffOnly(me.role)) links.push(['satici', 'Boxes', operator(me.role) ? 'Katalog yönetimi' : 'Satıcı paneli'])
    if (me.role === 'seller') links.push(['urun', 'Plus', 'Ürün ekle'])
    if (operator(me.role)) links.push(['yonetim', 'ShieldCheck', 'Başvurular'])
    if (!demo) links.push(...staffLinks(me.role))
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
        (me.role === 'seller' ? input('Mağaza adı', 'shop', me.shop, 'maxlength="80"') : '') +
        (me.role === 'seller'
          ? '<label>Hakediş IBAN (isteğe bağlı)<input name="iban" value="' +
            esc(me.iban || '') +
            '" maxlength="34" placeholder="TR00 0000 0000 0000 0000 0000 00"></label>' +
            (me.subMerchantKey ? '<small>Alt üye işyeri anahtarı: <code>' + esc(me.subMerchantKey) + '</code></small>' : '')
          : '') +
        submit('Değişiklikleri kaydet') +
        '</form></div>' +
        '<div class="paper"><h3>Giriş ve güvenlik</h3><p>' +
        (demo
          ? 'Tarayıcı demosunda gerçek kimlik doğrulama yapılmaz.'
          : 'E-posta ve parola ile giriş etkin.') +
        '</p>' +
        (!demo ? link('yeni-sifre', 'Parolayı değiştir', 'link full') : '') +
        (!demo ? '<small>Hesap kimliği · ' + esc(me.id) + '</small>' : '') +
        '</div>' +
        (me.role === 'customer'
          ? '<div class="paper promo"><h3>Kutuva’da satış yapın</h3>' +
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
        '<div class="paper"><h3>Ürünlerinizi Kutuva’da listeleyin</h3><p>Yönetici başvuruyu onayladıktan sonra ürün ekleyebilir, fiyat ve stoklarınızı yönetebilirsiniz.</p><form data-form="apply">' +
        input('Ad soyad', 'name', me.name, 'maxlength="60"') +
        input('Mağaza adı', 'shop', me.shop, 'maxlength="80"') +
        '<label>Hakediş IBAN (isteğe bağlı)<input name="iban" value="' +
        esc(me.iban || '') +
        '" maxlength="34" placeholder="TR00 0000 0000 0000 0000 0000 00"></label>' +
        submit('Başvuruyu gönder') +
        '</form></div>',
    )
  }
  function inventoryPage(sellerLedger = null) {
    const total = inventory.reduce((n, p) => n + p.stock, 0)
    const payoutHtml =
      sellerLedger && typeof sellerLedger.payableKurus === 'number'
        ? '<div class="paper"><h3>Hakediş özeti</h3><div class="metrics">' +
          [
            ['Brüt satış', money(sellerLedger.grossSalesKurus || 0)],
            ['Platform komisyonu', money(sellerLedger.commissionKurus || 0)],
            ['Net hakediş', money(sellerLedger.payableKurus || 0)],
          ]
            .map(([label, n]) => '<section><small>' + label + '</small><strong>' + n + '</strong></section>')
            .join('') +
          '</div></div>'
        : ''
    const isOp = operator(me.role)
    frame(
      title(isOp ? 'Katalog yönetimi' : 'Satıcı paneli', link('urun', '' + icon('Plus') + 'Ürün ekle', 'primary')) +
        '<div class="metrics">' +
        [
          ['Toplam ürün', inventory.length],
          ['Yayında', inventory.filter((p) => p.active).length],
          ['Stok adedi', total],
        ]
          .map(([label, n]) => '<section><small>' + label + '</small><strong>' + n + '</strong></section>')
          .join('') +
        '</div>' +
        payoutHtml +
        '<div class="paper stock"><div class="worktitle"><h3>' +
        (isOp ? 'Tüm katalog (Platform + Satıcılar)' : 'Ürünlerim') +
        '</h3><input type="search" id="find-item" placeholder="' +
        (isOp ? 'Ürün, marka veya satıcı ara' : 'Ürün ara') +
        '" aria-label="Ürünlerde ara"></div><div id="rows"></div></div>',
    )
    $('#find-item').oninput = (e) => rows(e.target.value)
    rows('')
  }
  function rows(q) {
    const isOp = operator(me.role)
    const visible = inventory.filter((x) =>
      ((x.brand || '') + ' ' + x.name + ' ' + x.color + ' ' + x.volume + ' ' + (x.sellerName || ''))
        .toLocaleLowerCase('tr')
        .includes(q.toLocaleLowerCase('tr')),
    )
    $('#rows').innerHTML =
      visible
        .map(
          (p) =>
            '<div class="stockrow"><img src="' +
            esc(pic(p)) +
            '" alt=""><div><b>' +
            esc(p.name) +
            '</b><small>' +
            esc((p.brand || 'Kutuva') + ' · ' + p.volume + ' · ' + p.color) +
            (isOp && p.sellerName ? ' · Satıcı: ' + esc(p.sellerName) : '') +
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
        (p ? '<img alt="Ürün" src="' + esc(pic(p)) + '">' : icon('Plus') + 'Fotoğraf seç') +
        '</div><input name="image" type="file" accept="image/jpeg,image/png,image/webp" ' +
        (p ? '' : 'required') +
        '><small>JPG, PNG veya WebP · En fazla 8 MB</small></label>' +
        '<section>' +
        input('Marka', 'brand', p?.brand || 'Tupperware', 'maxlength="40" placeholder="Örn. Tupperware"') +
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
  function addressPage(editItem = null) {
    const id = editItem?.id || 0
    frame(
      title('Adreslerim') +
        '<div class="paper"><h3>Kayıtlı adresler</h3>' +
        (addresses
          .map(
            (a) =>
              '<div class="addr-row"><div><b>' +
              esc(a.title) +
              (a.isDefault ? ' <span class="pill">Varsayılan</span>' : '') +
              '</b><small>' +
              esc(a.recipient + ' · ' + a.phone) +
              '</small><small>' +
              esc(a.line + ' — ' + a.district + ' / ' + a.city) +
              '</small>' +
              (a.billingInfo ? '<small>Fatura: ' + esc(a.billingInfo) + '</small>' : '') +
              '</div><div class="addr-actions">' +
              btn('edit-addr:' + a.id, 'Düzenle', 'mini') +
              btn('del-addr:' + a.id, 'Sil', 'mini') +
              '</div></div>',
          )
          .join('') || '<p>Henüz kayıtlı adresiniz yok.</p>') +
        '</div>' +
        '<div class="paper"><h3>' +
        (id ? 'Adresi düzenle' : 'Yeni adres ekle') +
        '</h3><form data-form="address" data-id="' +
        id +
        '">' +
        '<div class="pair">' +
        input('Adres başlığı', 'title', editItem?.title || '', 'maxlength="40" placeholder="Ev / İş"') +
        input('Alıcı ad soyad', 'recipient', editItem?.recipient || me.name || '', 'maxlength="80"') +
        '</div><div class="pair">' +
        input('Telefon', 'phone', editItem?.phone || '', 'type="tel" maxlength="24" placeholder="05xx xxx xx xx"') +
        input('İl', 'city', editItem?.city || '', 'maxlength="40" placeholder="İstanbul"') +
        '</div><div class="pair">' +
        input('İlçe', 'district', editItem?.district || '', 'maxlength="50" placeholder="Kadıköy"') +
        '<label>Fatura / VKN-TCKN (isteğe bağlı)<input name="billingInfo" value="' +
        esc(editItem?.billingInfo || '') +
        '" maxlength="160" placeholder="Kurumsal ünvan veya VKN"></label>' +
        '</div>' +
        '<label>Açık adres<textarea name="line" rows="3" required maxlength="300">' +
        esc(editItem?.line || '') +
        '</textarea></label>' +
        '<label class="check"><input name="isDefault" type="checkbox" ' +
        (!addresses.length || editItem?.isDefault ? 'checked' : '') +
        '> Varsayılan teslimat adresi</label>' +
        submit(id ? 'Adresi güncelle' : 'Adresi kaydet') +
        '</form></div>',
    )
  }
  async function route() {
    const current = ++version
    const [rawPath, query = ''] = location.hash.slice(1).split('?')
    const [hash, id] = rawPath.split('/')
    page = hash
    root.replaceChildren()
    if (!hash) {
      next = ''
      root.hidden = true
      $('main').hidden = false
      return
    }
    if (legalKeys.includes(hash)) {
      root.hidden = false
      $('main').hidden = true
      window.scrollTo(0, 0)
      if (!demo && !siteConfig) siteConfig = await api('site-config').catch(() => ({}))
      if (current !== version) return
      const doc = buildLegalPage(hash, siteConfig?.legal)
      root.innerHTML =
        '<div class="paper legal">' +
        title(doc.title, link('', 'Mağazaya dön')) +
        doc.body +
        '</div>'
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
      const account = await api('me')
      if (current !== version) return
      me = account
      update(me)
      if (!demo && (hash === 'sifremi-unuttum' || hash === 'sifre-sifirla' || hash === 'eposta-dogrula'))
        return auth(hash, query)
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
      if (hash === 'yeni-sifre' && me.email && !demo) return auth(hash)
      if (!me.email) {
        if (['adresler', 'satici', 'urun', 'yonetim', 'kullanicilar', 'sistem', 'depo', 'muhasebe', 'destek'].includes(hash))
          next = hash
        else if (hash === 'hesabim')
          next = ''
        return auth(hash === 'kayit' ? 'kayit' : 'giris')
      }
      if (!demo && hash === 'adresler') {
        addresses = await api('addresses')
        if (current !== version) return
        return addressPage()
      }
      if (!demo && ['kullanicilar', 'sistem', 'depo', 'muhasebe', 'destek'].includes(hash)) {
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
                  esc(a.name + (a.email ? ' · ' + a.email : '')) +
                  '</small></div>' +
                  btn('reject:' + a.id, 'Reddet', 'mini') +
                  btn('approve:' + a.id, 'Onayla', 'primary') +
                  '</div>',
              )
              .join('') || '<p>Bekleyen başvuru yok.</p>') +
            '</div>',
        )
      } else if (hash === 'satici' || hash === 'urun') {
        if (staffOnly(me.role)) {
          return frame('<div class="paper">Bu bölüm satıcı ve yöneticiler içindir.</div>')
        }
        if (!['seller', 'admin', 'super_admin'].includes(me.role)) {
          sellerStart()
          if (demo && (hash === 'urun' || hash === 'satici')) {
            $('.workarea').insertAdjacentHTML(
              'afterbegin',
              '<div class="paper promo"><h3>Ürün eklemek için satıcı profiline geçin</h3><p>Deneme ürünleri yalnızca bu tarayıcıya kaydedilir.</p>' +
                btn('demo:add', icon('Plus') + 'Satıcı demosunda ürün ekle', 'primary') +
                '</div>',
            )
          }
          return
        }
        const [items, sellerLedger] = await Promise.all([
          api('inventory'),
          !demo && me.paymentsMicroservice ? api('seller/ledger').catch(() => null) : Promise.resolve(null),
        ])
        inventory = items
        if (current !== version) return
        if (hash === 'urun' && (!id || inventory.some((p) => p.id === +id)))
          editor(inventory.find((p) => p.id === +id))
        else {
          if (hash === 'urun' && id) notice('Ürün bulunamadı veya erişim yetkiniz yok.')
          inventoryPage(sellerLedger)
        }
      } else profile()
    } catch (err) {
      if (current !== version) return
      root.innerHTML = '<div class="paper">' + esc(err.message) + ' ' + link('', 'Ana sayfa') + '</div>'
    }
  }
  function update(account) {
    me = account
    $('#account-label').textContent = me.email ? 'Hesabım' : 'Giriş yap'
    const hideSeller = staffOnly(me.role)
    const sellEl = $('.bar .sell')
    if (sellEl) {
      sellEl.hidden = hideSeller
      sellEl.innerHTML = icon('Boxes') + (operator(me.role) ? 'Katalog yönetimi' : 'Satıcı paneli')
    }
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
    if (button) button.disabled = true
    try {
      await fn()
    } catch (err) {
      if (box?.isConnected) box.textContent = err.message
      else notice(err.message)
    } finally {
      if (button) button.disabled = false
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
      if (cmd === 'reload') return route()
      if (cmd === 'approve' || cmd === 'reject') {
        await api('applications/' + arg, { approve: cmd === 'approve' })
        notice('Başvuru güncellendi.')
        return route()
      }
      if (cmd === 'edit-addr') {
        const target = addresses.find((a) => a.id === +arg)
        if (target) return addressPage(target)
      }
      if (cmd === 'del-addr') {
        await api('addresses/' + arg + '/delete', {})
        notice('Adres silindi.')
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
        const res = await api(cmd, data)
        if (cmd === 'register' && res?.requiresVerification) {
          form.innerHTML =
            '<p class="hint">' +
            (res.smtp
              ? 'Hesabınız oluşturuldu. Giriş yapmadan önce e-postanıza gönderilen doğrulama bağlantısını açın.'
              : 'Hesabınız oluşturuldu. E-posta doğrulaması etkinleştirildi; doğrulama kodunuzla hesabınızı onaylayın.') +
            '</p>' +
            link('eposta-dogrula?email=' + encodeURIComponent(data.email), 'E-posta doğrulama ekranına git', 'link full')
          return
        }
        return signedIn(cmd === 'register' ? 'hesabim' : undefined)
      }
      if (cmd === 'verify-email') {
        await api('verify-email', data)
        notice('E-posta adresiniz doğrulandı. Giriş yapabilirsiniz.')
        return go('giris')
      }
      if (cmd === 'resend-verification') {
        const res = await api('resend-verification', { email: data.email })
        notice(res?.smtp ? 'Doğrulama bağlantısı tekrar gönderildi.' : 'İstek alındı (SMTP yapılandırılmadı).')
        return
      }
      if (cmd === 'password') {
        await api('password', data)
        notice('Parola güncellendi.')
        return go('hesabim')
      }
      if (cmd === 'forgot') {
        const res = await api('forgot', { email: data.email })
        form.innerHTML =
          '<p class="hint">' +
          (res?.smtp
            ? 'Hesabınız varsa parola sıfırlama bağlantısı e-postanıza gönderildi.'
            : 'SMTP henüz yapılandırılmadı. Canlı ortamda SMTP ayarlandığında sıfırlama bağlantısı e-postanıza gönderilir.') +
          '</p>'
        return
      }
      if (cmd === 'reset-password') {
        await api('reset-password', data)
        notice('Parolanız sıfırlandı. Yeni parolanızla giriş yapabilirsiniz.')
        return go('giris')
      }
      if (cmd === 'address') {
        for (const k of ['title', 'recipient', 'phone', 'city', 'district', 'line']) {
          data[k] = data[k].trim()
          if (!data[k] || /[<>]/.test(data[k])) throw Error('Adres alanlarını kontrol edin.')
        }
        await api('addresses', {
          id: Number(form.dataset.id) || 0,
          title: data.title,
          recipient: data.recipient,
          phone: data.phone,
          city: data.city,
          district: data.district,
          line: data.line,
          billingInfo: (data.billingInfo || '').trim(),
          isDefault: data.isDefault === 'on',
        })
        notice('Adres kaydedildi.')
        return route()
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
        for (const k of ['brand', 'name', 'volume', 'color', 'description']) {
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
