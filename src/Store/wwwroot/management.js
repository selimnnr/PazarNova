export const roles = {
  super_admin: 'Super Admin',
  admin: 'Yönetici',
  seller: 'Satıcı',
  warehouse: 'Depo personeli',
  finance: 'Muhasebe',
  support: 'Müşteri temsilcisi',
  customer: 'Müşteri',
  pending: 'Onay bekliyor',
}
const sections = [
  ['kullanicilar', 'ShieldCheck', 'Kullanıcılar', 'super_admin'],
  ['sistem', 'PackageCheck', 'Sistem', 'super_admin'],
  ['depo', 'Boxes', 'Depo', 'warehouse'],
  ['muhasebe', 'Package', 'Muhasebe', 'finance'],
  ['destek', 'CircleHelp', 'Destek', 'support'],
]
export const staffLinks = (role) =>
  sections.filter(
    ([, , , allowed]) =>
      role === 'super_admin' || role === allowed || (role === 'admin' && allowed !== 'super_admin'),
  )
const date = (t) =>
  t
    ? new Date(t).toLocaleString('tr-TR', {
        timeZone: 'Europe/Istanbul',
        dateStyle: 'short',
        timeStyle: 'short',
      })
    : 'Henüz yok'
const stats = (items) =>
  '<div class="metrics">' +
  items
    .map(([label, value]) => `<section><small>${label}</small><strong>${value}</strong></section>`)
    .join('') +
  '</div>'
const selectRoles = (selected, all = false) =>
  Object.entries(roles)
    .filter(([id]) => all || id === selected || !['pending', 'super_admin'].includes(id))
    .map(([id, label]) => `<option value="${id}" ${selected === id ? 'selected' : ''}>${label}</option>`)
    .join('')
const empty = (message) => `<p class="no-results">${message}</p>`
const norm = (s) =>
  String(s ?? '')
    .toLocaleLowerCase('tr')
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replaceAll('ı', 'i')

export async function management(ctx) {
  const { hash, api, frame, title, active, esc, notice, money, changed } = ctx
  const [, , label, area] = sections.find(([key]) => key === hash)
  const users = hash === 'kullanicilar'
  const system = hash === 'sistem'
  const rows = users ? await api('users') : system ? await api('admin/system') : await api('operations', { area })
  const stock = area === 'warehouse' ? await api('products') : []
  if (!active()) return
  frame(
    title(users ? 'Kullanıcı yönetimi' : system ? 'Sistem sağlığı ve denetim izi' : label, '<button class="mini" data-do="reload">Yenile</button>') +
      '<div class="manage"></div>',
  )
  const root = document.querySelector('.manage')
  const run = async (button, fn) => {
    const error = root.parentElement.querySelector('.workerror')
    error.textContent = ''
    button.disabled = true
    try {
      await fn()
    } catch (e) {
      error.textContent = e.message
      notice(e.message)
    } finally {
      button.disabled = false
    }
  }
  if (users) {
    root.innerHTML =
      stats([
        ['Toplam hesap', rows.length],
        ['Satıcı başvurusu', rows.filter((u) => !u.suspended && u.role === 'pending').length],
        ['Askıda', rows.filter((u) => u.suspended).length],
      ]) +
      `
   <div class="paper roster"><div class="criteria">
    <input type="search" aria-label="Kullanıcı ara" placeholder="Ad, e-posta veya mağaza ara">
    <select aria-label="Rol filtresi"><option value="">Tüm roller</option>${selectRoles('', true)}</select>
    <select aria-label="Durum filtresi"><option value="">Tüm hesaplar</option><option value="real">Gerçek hesaplar</option><option value="test">Test hesapları</option><option value="pending">Doğrulanmamış</option><option value="frozen">Askıda</option></select>
   </div><div id="member-list"></div></div>`
    const [search, role, status] = root.querySelectorAll('.criteria input,.criteria select')
    const list = root.querySelector('#member-list')
    function draw() {
      const term = norm(search.value.trim())
      list.innerHTML =
        rows
          .filter(
            (u) =>
              (!role.value || role.value === u.role) &&
              (!status.value ||
                { test: u.test_account, real: !u.test_account, pending: !u.confirmed, frozen: u.suspended }[
                  status.value
                ]) &&
              norm([u.name, u.email, u.phone, u.shop].join(' ')).includes(term),
          )
          .map((u) => {
            const owner = u.role === 'super_admin'
            const state = u.suspended ? 'Askıda' : u.confirmed ? 'Aktif' : 'Doğrulama bekliyor'
            return `<details class="member" data-id="${u.id}">
      <summary><div><b>${esc(u.name || u.email || u.phone)} ${u.test_account ? '<em>TEST</em>' : ''}</b>
      <small>${esc(u.email || u.phone)}</small></div><span>${roles[u.role]}</span>
      <span class="pill ${u.suspended ? 'frozen' : !u.confirmed ? 'waiting' : ''}">${state}</span></summary>
      <div class="member-detail"><dl>
       <div><dt>Mağaza</dt><dd>${esc(u.shop || '—')}</dd></div>
       <div><dt>Telefon</dt><dd>${esc(u.phone || '—')}</dd></div>
       <div><dt>IBAN</dt><dd>${esc(u.iban || '—')}</dd></div>
       <div><dt>Alt Üye İşyeri</dt><dd>${esc(u.sub_merchant_key || '—')}</dd></div>
       <div><dt>Kayıt</dt><dd>${date(u.registered)}</dd></div>
       <div><dt>Son giriş</dt><dd>${date(u.last_login)}</dd></div>
      </dl>
      ${
        owner
          ? '<p>Tek Super Admin hesabı. Rol ve erişim koruma altında.</p>'
          : `<div class="member-actions"><label>Hesap rolü<select ${!u.confirmed || u.suspended ? 'disabled' : ''}>${selectRoles(u.role)}</select></label>
       <button class="primary" data-task="role" disabled>Rolü kaydet</button>
       <button class="outline ${u.suspended ? '' : 'danger'}" data-task="freeze">${u.suspended ? 'Yeniden etkinleştir' : 'Askıya al'}</button></div>
       ${
         ['seller', 'pending'].includes(u.role)
           ? `<div class="member-actions"><label>iyzico Alt Üye İşyeri (SubMerchantKey)<input type="text" data-payout="subMerchantKey" maxlength="120" value="${esc(u.sub_merchant_key || '')}" placeholder="ör. sub-merchant-key"></label><button class="mini" data-task="payout">Ödeme bilgisini kaydet</button></div>`
           : ''
       }
       ${!u.confirmed ? '<p>Rol atamak için hesap doğrulanmalıdır.</p>' : ''}`
      }
      </div></details>`
          })
          .join('') || empty('Aramanıza uygun hesap bulunamadı.')
    }
    search.oninput = role.onchange = status.onchange = draw
    list.onchange = (e) => {
      const member = e.target.closest('.member')
      if (member)
        member.querySelector('[data-task=role]').disabled =
          rows.find((u) => u.id === member.dataset.id).role === e.target.value
    }
    list.onclick = (e) => {
      const button = e.target.closest('[data-task]')
      if (!button) return
      const member = button.closest('.member')
      const u = rows.find((x) => x.id === member.dataset.id)
      if (button.dataset.task === 'payout') {
        const keyEl = member.querySelector('[data-payout="subMerchantKey"]')
        const subMerchantKey = keyEl ? keyEl.value.trim() : ''
        return run(button, async () => {
          await api('sellers/' + u.id + '/payout', { subMerchantKey })
          u.sub_merchant_key = subMerchantKey
          notice('Satıcı ödeme bilgisi güncellendi.')
          if (active()) draw()
        })
      }
      const freeze = button.dataset.task === 'freeze'
      const target = freeze ? u.role : member.querySelector('select').value
      const action = freeze
        ? u.suspended
          ? 'yeniden etkinleştirilsin'
          : 'askıya alınsın'
        : roles[target] + ' rolüne geçirilsin'
      if (!confirm((u.email || u.phone) + ' ' + action + ' mı?')) return
      run(button, async () => {
        await api('manage', {
          account: u.id,
          expectedRole: u.role,
          expectedSuspended: u.suspended,
          newRole: target,
          newSuspended: freeze ? !u.suspended : u.suspended,
        })
        u.role = target
        if (freeze) u.suspended = !u.suspended
        notice('Kullanıcı güncellendi.')
        if (!active()) return
        draw()
        const counts = root.querySelectorAll('.metrics strong')
        counts[1].textContent = rows.filter((x) => !x.suspended && x.role === 'pending').length
        counts[2].textContent = rows.filter((x) => x.suspended).length
      })
    }
    draw()
    return
  }
  if (system) {
    const svcs = rows.services || []
    const m = rows.metrics || {}
    const audit = rows.audit || []
    root.innerHTML =
      stats([
        ['Bekleyen ödeme', m.pendingPayments ?? 0],
        ['Tahsil edilen sipariş', m.paidOrders ?? 0],
        ['Toplam hesap', m.totalUsers ?? 0],
        ['İade bekleyen geç ödeme', m.refundRequired ?? 0],
        ['Başarısız fatura', m.failedInvoices ?? 0],
      ]) +
      '<div class="paper"><h3>Canlı servis sağlığı</h3><p>Sürüm: <code>' +
      esc(rows.version || 'local') +
      '</code> · Korelasyon ID: <code>' +
      esc(rows.correlationId || '—') +
      '</code></p>' +
      svcs
        .map(
          (s) =>
            `<div class="ops-row"><div><b>${esc(s.name)}</b><small>${esc(s.detail || '')}</small></div><div><span class="pill ${s.ok ? '' : 'off'}">${esc(s.status)}</span><small>${s.latencyMs} ms</small></div></div>`,
        )
        .join('') +
      '</div><div class="paper"><h3>Örnek katalog durumu</h3><div class="ops-row"><div><b>Yayındaki örnek ürün sayısı: ' +
      (m.demoCatalogActive ?? 0) +
      '</b><small>Gerçek satıcı ürünleri eklendiğinde örnek ürünleri tek tıkla pasife alabilirsiniz.</small></div>' +
      ((m.demoCatalogActive ?? 0) > 0
        ? '<button class="mini" data-sys="deactivate-demo">Örnek kataloğu pasife al</button>'
        : '<span class="pill">Temiz</span>') +
      '</div></div><div class="paper"><h3>Canlı denetim izi (Audit Log)</h3>' +
      (audit
        .map(
          (a) =>
            `<div class="ops-row"><div><b>${esc(a.account)}</b><small>${date(a.changed)} · İşlem: ${esc(a.actor)}</small></div><div><span>${esc(roles[a.previousRole] || a.previousRole)} → <b>${esc(roles[a.newRole] || a.newRole)}</b></span>${a.suspended ? '<small>Hesap askıda</small>' : ''}</div></div>`,
        )
        .join('') || empty('Henüz denetim kaydı yok.')) +
      '</div>'
    root.onclick = (e) => {
      const btn = e.target.closest('[data-sys="deactivate-demo"]')
      if (!btn) return
      if (!confirm('Başlangıçtaki örnek ürünlerin tamamı pasife alınsın mı?')) return
      run(btn, async () => {
        const res = await api('admin/deactivate-demo-catalog', {})
        notice((res?.deactivated ?? 0) + ' örnek ürün pasife alındı.')
        await changed()
        if (active()) await management(ctx)
      })
    }
    return
  }
  if (area === 'finance') {
    const [ledger, refundable, invoices] = await Promise.all([
      api('finance/ledger').catch(() => null),
      api('finance/refundable-orders').catch(() => []),
      api('finance/invoices').catch(() => []),
    ])
    if (!active()) return
    const invStatusLabel = {
      queued: 'Kuyrukta',
      processing: 'İşleniyor',
      issued: 'Kesildi',
      failed: 'Hatalı',
      dead_letter: 'Müdahale Gerekli',
    }
    const invoicesHtml =
      '<div class="paper"><h3>Faturalar (e-Arşiv / e-Fatura)</h3>' +
      (invoices.length
        ? invoices
            .map(
              (i) =>
                `<div class="ops-row"><div><b>${esc(i.invoiceNumber || '#' + i.orderId.slice(0, 8).toUpperCase())} · ${i.kind === 'commission' ? 'Komisyon' : 'Satış'} · ${money(i.totalKurus)}</b><small>Sipariş: ${esc(i.orderId.slice(0, 8).toUpperCase())} · Düzenleyen: ${esc(i.issuerSellerId)} · ${date(i.createdUtc)}${i.lastError ? ' · Hata: ' + esc(i.lastError) : ''}</small></div>` +
                `<div><span class="pill ${i.status === 'issued' ? '' : 'off'}">${esc(invStatusLabel[i.status] || i.status)}</span>` +
                (i.status === 'issued'
                  ? ` <a class="mini" href="api/invoices/${esc(i.id)}/pdf" target="_blank" rel="noopener">PDF</a>`
                  : ['failed', 'dead_letter'].includes(i.status)
                    ? ` <button class="mini" data-inv-retry="${esc(i.id)}">Tekrar dene</button>`
                    : '') +
                '</div></div>',
            )
            .join('')
        : empty('Henüz fatura kaydı yok.')) +
      '</div>'
    const sum = (k) => rows.reduce((s, r) => s + Number(r[k]), 0)
    const ledgerHtml = ledger?.connected
      ? `<div class="paper"><h3>Ödeme mikroservisi · Komisyon ve hakediş</h3><p>Sağlayıcı: <strong>${esc(ledger.provider)}</strong> · Varsayılan komisyon: %${(ledger.defaultCommissionBps / 100).toFixed(2)}</p>` +
        stats([
          ['Brüt tahsilat', money(ledger.grossCapturedKurus)],
          ['Platform komisyonu', money(ledger.platformFeeNetKurus)],
          ['Toplam iade', money(ledger.totalRefundedKurus)],
        ]) +
        (ledger.sellers?.length
          ? '<h4>Satıcı hakediş bakiyeleri</h4>' +
            ledger.sellers
              .map(
                (s) =>
                  `<div class="ops-row"><div><b>${esc(s.sellerName)}</b><small>Net satış: ${money(s.salesNetKurus)} · İade: ${money(Math.abs(s.refundsKurus))}${s.iban ? ' · IBAN: ' + esc(s.iban) : ''}${s.subMerchantKey ? ' · Alt Üye: ' + esc(s.subMerchantKey) : ''}</small></div><div><b>${money(s.payableKurus)}</b><small>Ödenecek bakiye</small></div></div>`,
              )
              .join('')
          : empty('Henüz tahsil edilmiş satıcı hakedişi yok.')) +
        '</div>' +
        '<div class="paper"><h3>Tahsil edilen siparişler ve iade</h3>' +
        (refundable.length
          ? refundable
              .map(
                (o) =>
                  `<div class="ops-row"><div><b>#${esc(o.id.slice(0, 8).toUpperCase())} · ${date(o.created)}</b><small>Toplam: ${money(o.total)} · Kalan iade edilebilir: ${money(o.remainingKurus)}</small></div>` +
                  `<div class="ops-controls"><input type="number" aria-label="İade tutarı (TL)" data-field="amount" min="0.01" max="${(o.remainingKurus / 100).toFixed(2)}" step="0.01" value="${(o.remainingKurus / 100).toFixed(2)}"><input type="text" aria-label="İade nedeni" data-field="reason" maxlength="120" placeholder="İade nedeni"><button class="mini" data-refund="${esc(o.id)}">İade et</button></div></div>`,
              )
              .join('')
          : empty('İade edilebilir tahsil edilmiş sipariş yok.')) +
        '</div>'
      : ''
    root.innerHTML =
      stats([
        ['Sipariş', sum('orders')],
        ['İptal', sum('cancelled')],
        ['İptal hariç toplam', money(sum('total'))],
      ]) +
      ledgerHtml +
      invoicesHtml +
      '<div class="paper"><h3>Günlük sipariş raporu</h3><p>Türkiye saati • Kargo dahil sipariş özeti.</p>' +
      (rows
        .map(
          (r) =>
            `<div class="ops-row"><div><b>${esc(r.day)}</b><small>${r.orders} sipariş · ${r.cancelled} iptal</small></div><div>${money(r.total)}<small>Kargo dahil · ${money(r.shipping)}</small></div></div>`,
        )
        .join('') || empty('Henüz sipariş yok.')) +
      '</div>'
    root.onclick = (e) => {
      const retryBtn = e.target.closest('[data-inv-retry]')
      if (retryBtn) {
        const invId = retryBtn.dataset.invRetry
        return run(retryBtn, async () => {
          await api('finance/invoices/' + invId + '/retry', {})
          notice('Fatura yeniden işleme alındı.')
          if (active()) await management(ctx)
        })
      }
      const btn = e.target.closest('[data-refund]')
      if (!btn) return
      const id = btn.dataset.refund
      const box = btn.closest('.ops-controls')
      const amountEl = box.querySelector('[data-field="amount"]')
      if (!amountEl.reportValidity()) return
      const amountKurus = Math.round(Number(amountEl.value) * 100)
      const reason = box.querySelector('[data-field="reason"]').value.trim() || 'Muhasebe iadesi'
      if (!confirm('#' + id.slice(0, 8).toUpperCase() + ' siparişi için ' + money(amountKurus) + ' iade edilsin mi?'))
        return
      run(btn, async () => {
        await api('orders/' + id + '/refund', {
          amountKurus,
          reason,
          idempotencyKey: 'ui-ref-' + id.slice(0, 8) + '-' + Date.now(),
        })
        notice('İade işlemi tamamlandı.')
        if (active()) await management(ctx)
      })
    }
    return
  }
  const warehouse = area === 'warehouse'
  const returns = await api('returns').catch(() => [])
  if (!active()) return
  const rmaLabels = {
    requested: 'Talep edildi',
    approved: 'Onaylandı',
    rejected: 'Reddedildi',
    received: 'Teslim alındı',
    refunded: 'İade tamamlandı',
  }
  const relevantReturns = warehouse
    ? returns.filter((r) => r.status === 'approved' || r.status === 'received' || r.status === 'refunded')
    : returns
  const rmaHtml =
    '<div class="paper"><h3>' +
    (warehouse ? 'Onaylanan iadeler (Depo teslim alma)' : 'Müşteri iade talepleri (RMA)') +
    '</h3>' +
    (relevantReturns
      .map(
        (r) =>
          `<div class="ops-row"><div><b>#${esc(r.orderId.slice(0, 8).toUpperCase())} · ${esc(rmaLabels[r.status] || r.status)} · ${money(r.refundAmountKurus)}</b><small>${date(r.createdUtc)} · Sebep: ${esc(r.reason)}</small>${r.decisionNote ? `<small>Not: ${esc(r.decisionNote)}</small>` : ''}</div>` +
          (warehouse
            ? r.status === 'approved'
              ? `<button class="mini" data-rma-receive="${esc(r.id)}">Teslim alındı + Stoğa ekle</button>`
              : `<span class="pill">${esc(rmaLabels[r.status] || r.status)}</span>`
            : r.status === 'requested'
              ? `<div class="ops-controls"><input type="text" data-rma-note maxlength="200" placeholder="Karar notu"><button class="mini" data-rma-decide="approve:${esc(r.id)}">Onayla</button><button class="mini" data-rma-decide="reject:${esc(r.id)}">Reddet</button></div>`
              : `<span class="pill">${esc(rmaLabels[r.status] || r.status)}</span>`) +
          '</div>',
      )
      .join('') || empty(warehouse ? 'Teslim alınacak onaylı iade yok.' : 'Henüz iade talebi yok.')) +
    '</div>'
  const statuses = {
    preparing: 'Hazırlanıyor',
    packed: 'Paketlendi',
    shipped: 'Kargoda',
    delivered: 'Teslim edildi',
    cancelled: 'İptal edildi',
    returned: 'İade edildi',
  }
  const carriers = ['Yurtiçi Kargo', 'Aras Kargo', 'MNG Kargo', 'Sürat Kargo', 'PTT Kargo', 'HepsiJET']
  const parseAddr = (raw) => {
    if (!raw) return ''
    try {
      const a = typeof raw === 'string' ? JSON.parse(raw) : raw
      return [a.recipient, a.phone, a.district && a.city ? a.district + '/' + a.city : a.city, a.line]
        .filter(Boolean)
        .join(' · ')
    } catch {
      return ''
    }
  }
  root.innerHTML =
    rmaHtml +
    '<div class="paper"><h3>' +
    (warehouse ? 'Paketleme ve kargo kuyruğu' : 'Sipariş desteği') +
    '</h3>' +
    (rows
      .map((o) => {
        const st = o.cancelled ? 'cancelled' : o.status || (o.packed ? 'packed' : 'preparing')
        const addrText = parseAddr(o.shippingAddress)
        return `<div class="ops-row"><div><b>${date(o.created)} · ${statuses[st] || esc(st)}${o.total ? ' · ' + money(o.total) : ''}</b><small>${o.id}</small>
 <small>${(o.lines || []).map((l) => esc(l.name || 'Yayından kaldırılmış ürün') + ' × ' + l.quantity).join(', ')}</small>
 ${addrText ? `<small>Adres: ${esc(addrText)}</small>` : ''}
 ${o.carrier || o.trackingNo ? `<small>Kargo: ${esc([o.carrier, o.trackingNo].filter(Boolean).join(' · '))}</small>` : ''}</div>
 ${
   warehouse
     ? `<div class="ops-controls"><select aria-label="Sipariş durumu" data-field="status">${['preparing', 'packed', 'shipped', 'delivered', 'returned']
         .map((k) => `<option value="${k}" ${st === k ? 'selected' : ''}>${statuses[k]}</option>`)
         .join('')}</select><select aria-label="Kargo firması" data-field="carrier"><option value="">Kargo seçin</option>${carriers
         .map((c) => `<option value="${c}" ${o.carrier === c ? 'selected' : ''}>${c}</option>`)
         .join('')}</select><input type="text" aria-label="Takip numarası" data-field="tracking" maxlength="64" placeholder="Takip no" value="${esc(o.trackingNo || '')}"><button class="mini" data-op="status" data-id="${o.id}">Güncelle</button></div>`
     : `<label>Destek notu<textarea maxlength="500" required>${esc(o.note || '')}</textarea></label><button class="mini" data-op="support" data-id="${o.id}">Notu kaydet</button>`
 }</div>`
      })
      .join('') || empty('Henüz sipariş yok.')) +
    '</div>' +
    (warehouse
      ? '<div class="paper"><h3>Stok yönetimi</h3>' +
        stock
          .map(
            (
              p,
            ) => `<div class="ops-row"><div>${esc(p.name)}<small>${esc(p.volume)} · ${esc(p.color)}</small></div>
 <input type="number" aria-label="Stok adedi" min="0" max="99999" step="1" required value="${p.stock}"><button class="mini" data-op="stock" data-id="${p.id}">Güncelle</button></div>`,
          )
          .join('') +
        '</div>'
      : '')
  root.onclick = (e) => {
    const rmaDecide = e.target.closest('[data-rma-decide]')
    if (rmaDecide) {
      const [verb, rmaId] = rmaDecide.dataset.rmaDecide.split(':')
      const note = rmaDecide.closest('.ops-controls')?.querySelector('[data-rma-note]')?.value.trim() || ''
      return run(rmaDecide, async () => {
        await api('returns/' + rmaId + '/decision', { approve: verb === 'approve', note })
        notice(verb === 'approve' ? 'İade talebi onaylandı.' : 'İade talebi reddedildi.')
        if (active()) await management(ctx)
      })
    }
    const rmaReceive = e.target.closest('[data-rma-receive]')
    if (rmaReceive) {
      const rmaId = rmaReceive.dataset.rmaReceive
      if (!confirm('Ürün teslim alındı olarak işaretlenip stok geri yüklensin mi?')) return
      return run(rmaReceive, async () => {
        await api('returns/' + rmaId + '/receive', {})
        notice('İade teslim alındı, stok geri yüklendi.')
        if (active()) await management(ctx)
      })
    }
    const b = e.target.closest('[data-op]')
    if (!b) return
    const { op, id } = b.dataset
    const item = (op === 'stock' ? stock : rows).find((x) => String(x.id) === id)
    if (op === 'status') {
      const box = b.closest('.ops-controls')
      const val = box.querySelector('[data-field="status"]').value
      const carrier = box.querySelector('[data-field="carrier"]').value
      const trackingNo = box.querySelector('[data-field="tracking"]').value.trim()
      const previous = item.status || (item.packed ? 'packed' : 'preparing')
      return run(b, async () => {
        await api('operate', { area: 'status', item: id, val, previous, carrier, trackingNo })
        notice('Sipariş durumu güncellendi.')
        if (active()) await management(ctx)
      })
    }
    const field = b.parentElement.querySelector('textarea,input')
    if (field && !field.reportValidity()) return
    const previous = op === 'stock' ? item.stock : item.note || ''
    const val = field.value.trim()
    if (op === 'support' && !val) {
      const err = root.parentElement.querySelector('.workerror')
      if (err) err.textContent = 'Destek notu boş bırakılamaz.'
      return
    }
    run(b, async () => {
      await api('operate', { area: op, item: id, val: String(val), previous: String(previous) })
      notice('Kaydedildi.')
      if (op === 'stock') await changed()
      if (active()) await management(ctx)
    })
  }
}
