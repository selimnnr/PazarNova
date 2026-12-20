# Hesaplar, Satıcılar ve Ekip Rolleri

[Satıcı paneli](http://127.0.0.1:5080/#satici) · [Giriş](http://127.0.0.1:5080/#giris) · [Üyelik](http://127.0.0.1:5080/#kayit) · [Başvurular](http://127.0.0.1:5080/#yonetim)

## Veriler Nerede Tutulur?

| Çalışma biçimi | Kimlik ve kayıtlar | Görseller |
| --- | --- | --- |
| ASP.NET Core (yerel / Docker / sunucu) | ASP.NET Core Identity + SQLite veya PostgreSQL | `data/media` (`IMediaStore`, ileride S3/R2 ile değiştirilebilir) |
| GitHub Pages demosu | Yalnızca aynı tarayıcıda (`localStorage`) örnek hesaplar, ürünler ve siparişler | Tarayıcı depolaması (sınırlı) |

Demo profil seçicisi yalnızca statik tarayıcı demosunda bulunur; gerçek ASP.NET Core sunucusu istemciden gelen rol bilgisini asla kabul etmez.

## İlk Super Admin (veya Yönetici) Yetkilendirme

1. Uygulamada kendi hesabınızı oluşturun ([Üye ol](http://127.0.0.1:5080/#kayit)).
2. Sunucuda proje kökünden aşağıdaki komutu e-posta adresiniz veya **Hesabım → Giriş ve güvenlik** altındaki hesap kimliğinizle çalıştırın:

```powershell
dotnet run --project src/Store -- --grant-super-admin "ornek@kutuva.com"
```

Çalışan sunucunun ikili dosyası kilitliyse `--no-build` ekleyin:

```powershell
dotnet run --no-build --project src/Store -- --grant-super-admin "ornek@kutuva.com"
```

- Sistemde **yalnızca tek bir Super Admin** bulunabilir (veritabanı düzeyinde tekil kısmi indeks ile korunur).
- İsteğe bağlı olarak yönetici atamak için `--grant-admin "HESAP-KIMLIGI-VEYA-EPOSTA"` kullanılabilir.
- Tüm yetki değişiklikleri veritabanındaki `RoleHistory` tablosuna kaydedilir.

## Roller ve Yetkiler

| Rol | Erişim |
| --- | --- |
| **Super Admin** | **Hesabım → Kullanıcılar** üzerinden tüm hesapları arama, rol atama, askıya alma/yeniden etkinleştirme; tüm ekip ekranları ve tüm ürünler. Kendini düşüremez veya askıya alamaz. |
| **Yönetici (`admin`)** | Tüm ürünler, satıcı başvuruları (`#yonetim`), depo, muhasebe ve destek ekranları. Kullanıcı yönetimi yoktur. |
| **Satıcı (`seller`)** | Yalnızca kendi ürünleri, fiyatları, stokları ve mağaza adı. |
| **Depo personeli (`warehouse`)** | Yayındaki ürün stoklarını güncelleme ve paketleme kuyruğu (`#depo`). Paketlenen sipariş müşteri tarafından iptal edilemez. |
| **Muhasebe (`finance`)** | Türkiye saatine göre günlük sipariş, iptal, kargo ve toplam tutar raporu (`#muhasebe`). |
| **Müşteri temsilcisi (`support`)** | Tüm sipariş durumları ve sipariş başına iç destek notu (`#destek`). |
| **Müşteri (`customer`)** | Profil, parola değiştirme (`#yeni-sifre`), siparişler, iptal (paketlenmeden önce) ve satıcı başvurusu. |

## Satıcı Başvurusu ve Ürün Yönetimi

1. Müşteri hesabı [Satıcı panelinden](http://127.0.0.1:5080/#satici) mağaza adıyla başvuru yapar (`pending` durumuna geçer).
2. Yönetici veya Super Admin **Başvurular** (`#yonetim`) ekranından başvuruyu onaylar veya reddeder.
3. Onaylanan satıcılar üst çubuktaki **Ürün ekle** (`#urun`) ekranından marka, kategori, hacim, renk, fiyat, stok ve fotoğraf yükleyerek ürünlerini yönetebilir. Fotoğraflar tarayıcıda JPEG biçimine dönüştürülür; fotoğraf güncellendiğinde eski görsel sunucudan otomatik temizlenir.
