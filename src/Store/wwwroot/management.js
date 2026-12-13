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

export async function management(ctx) {
  const { hash, api, frame, title, active, esc, notice, money, changed } = ctx
  const [, , label, area] = sections.find(([key]) => key === hash)
  const users = hash === 'kullanicilar'
  const rows = users ? await api('users') : await api('operations', { area })
  const stock = area === 'warehouse' ? await api('products') : []
  if (!active()) return
  frame(
    title(users ? 'Kullanıcı yönetimi' : label, '<button class="mini" data-do="reload">Yenile</button>') +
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
      const term = search.value.trim().toLowerCase()
      list.innerHTML =
        rows
          .filter(
            (u) =>
              (!role.value || role.value === u.role) &&
              (!status.value ||
                { test: u.test_account, real: !u.test_account, pending: !u.confirmed, frozen: u.suspended }[
                  status.value
                ]) &&
              [u.name, u.email, u.phone, u.shop].join(' ').toLowerCase().includes(term),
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
       <div><dt>Kayıt</dt><dd>${date(u.registered)}</dd></div>
       <div><dt>Son giriş</dt><dd>${date(u.last_login)}</dd></div>
      </dl>
      ${
        owner
          ? '<p>Tek Super Admin hesabı. Rol ve erişim koruma altında.</p>'
          : `<div class="member-actions"><label>Hesap rolü<select ${!u.confirmed || u.suspended ? 'disabled' : ''}>${selectRoles(u.role)}</select></label>
       <button class="primary" data-task="role" disabled>Rolü kaydet</button>
       <button class="outline ${u.suspended ? '' : 'danger'}" data-task="freeze">${u.suspended ? 'Yeniden etkinleştir' : 'Askıya al'}</button></div>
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
          expected_role: u.role,
          expected_suspended: u.suspended,
          new_role: target,
          new_suspended: freeze ? !u.suspended : u.suspended,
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
  if (area === 'finance') {
    const sum = (k) => rows.reduce((s, r) => s + Number(r[k]), 0)
    root.innerHTML =
      stats([
        ['Sipariş', sum('orders')],
        ['İptal', sum('cancelled')],
        ['İptal hariç toplam', money(sum('total'))],
      ]) +
      '<div class="paper"><h3>Günlük sipariş raporu</h3><p>Deneme siparişleri • Türkiye saati • Tahsilat yapılmaz.</p>' +
      (rows
        .map(
          (r) =>
            `<div class="ops-row"><div><b>${esc(r.day)}</b><small>${r.orders} sipariş · ${r.cancelled} iptal</small></div><div>${money(r.total)}<small>Kargo dahil · ${money(r.shipping)}</small></div></div>`,
        )
        .join('') || empty('Henüz sipariş yok.')) +
      '</div>'
    return
  }
  const warehouse = area === 'warehouse'
  root.innerHTML =
    '<div class="paper"><h3>' +
    (warehouse ? 'Paketleme kuyruğu' : 'Sipariş desteği') +
    '</h3>' +
    (rows
      .map(
        (
          o,
        ) => `<div class="ops-row"><div><b>${date(o.created)} · ${o.cancelled ? 'İptal' : o.packed ? 'Paketlendi' : 'Hazırlanıyor'}</b><small>${o.id}</small>
 <small>${o.lines.map((l) => esc(l.name) + ' × ' + l.quantity).join(', ')}</small></div>
 ${
   warehouse
     ? `<button class="mini" data-op="pack" data-id="${o.id}">${o.packed ? 'Geri al' : 'Paketle'}</button>`
     : `<label>Destek notu<textarea maxlength="500">${esc(o.note || '')}</textarea></label><button class="mini" data-op="support" data-id="${o.id}">Notu kaydet</button>`
 }</div>`,
      )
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
    const b = e.target.closest('[data-op]')
    if (!b) return
    const { op, id } = b.dataset
    const item = (op === 'stock' ? stock : rows).find((x) => String(x.id) === id)
    const field = b.parentElement.querySelector('textarea,input')
    if (field && !field.reportValidity()) return
    const previous = op === 'stock' ? item.stock : op === 'pack' ? item.packed : item.note || ''
    const val = op === 'pack' ? !item.packed : field.value.trim()
    run(b, async () => {
      await api('operate', { area: op, item: id, val: String(val), previous: String(previous) })
      notice('Kaydedildi.')
      if (op === 'stock') await changed()
      if (active()) await management(ctx)
    })
  }
}
