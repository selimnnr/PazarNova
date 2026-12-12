# Hesaplar, satıcılar ve bulut kurulumu

[Satıcı paneli](https://selimnnr.github.io/PazarNova/#satici) · [Giriş](https://selimnnr.github.io/PazarNova/#giris) · [Üyelik](https://selimnnr.github.io/PazarNova/#kayit) · [Başvurular](https://selimnnr.github.io/PazarNova/#yonetim)

## Hangi veriler nerede tutulur?

| Çalışma biçimi | Kimlik ve kayıtlar | Görseller |
| --- | --- | --- |
| GitHub Pages demosu | Yalnızca aynı tarayıcıda çalışan örnek hesaplar, ürünler ve siparişler | Demo ürünleri tarayıcıda saklanır. Alan sınırlıdır. |
| ASP.NET Core | Identity, SQLite veya PostgreSQL, sunucuda rol ve stok kontrolü | Yeni görseller uygulamanın data/media dizinindedir. |
| Supabase yapılandırılmış vitrin | Supabase Auth, PostgreSQL, RLS ve RPC işlemleri | pn-products adlı genel okuma erişimli Storage kovası |

Vitrin, Supabase tanımlandığında kimlik, profil, katalog ve sipariş işlemlerinde Supabase'i kullanır. ASP.NET Core veri tabanıyla otomatik aktarım yapılmaz. RabbitMQ ve ClickHouse hattı ASP.NET Core siparişlerini işler. Sepet ve favoriler tarayıcıda profil kimliğine göre ayrılır. Ödeme, kargo ve ticari satışlar tüm ortamlarda deneme aşamasındadır.

## Satıcı paneli

1. [Ürün ekle](https://selimnnr.github.io/PazarNova/#urun) bağlantısı GitHub demosunda ziyaretçiyseniz satıcı profilini açar. Müşteri profilindeyseniz **Satıcı demosunda ürün ekle** düğmesini kullanın. Formda görsel, ürün adı, kategori, renk, hacim, fiyat ve adet girin.
2. **Mağazada yayınla** seçiliyse kayıttan sonra ürün vitrinde görünür. Düzenle ekranında seçimi kaldırarak ürünü satıştan çekebilirsiniz. Yeni fotoğraflar tarayıcıda JPEG biçimine dönüştürülür. Yalnızca kullanım izniniz bulunan ürün fotoğrafları yükleyin.
3. Başvuru akışını görmek için deneme bilgileriyle üye olun. Satıcı panelinden mağaza adıyla başvurun. Aynı tarayıcıda Yönetici demo profilinden başvuruyu onaylayın. Çıkış yapıp açtığınız hesaba tekrar girin. Satıcı yalnızca kendi ürünlerini düzenleyebilir.
4. Demo profil seçicisi yalnızca bağımsız tarayıcı demosunda bulunur. Bir istemcinin kendisini yönetici olarak işaretlemesi gerçek ortamlarda yetki vermez.

## Yerel ilk yönetici

Yerel uygulamada kendi hesabınızı oluşturun. **Hesabım → Giriş ve güvenlik** bölümünden hesap kimliğinizi alın. Yalnızca sunucuyu yöneten kişi, doğruladığı kullanıcı kimliğini aşağıdaki komuta vermelidir. Bilinmeyen bir hesap kimliğini onaylamayın.

```powershell
dotnet run --project src/Store -- --grant-admin "HESAP-KIMLIGI"
```

Çalışan sunucunun yürütülebilir dosyası kilitliyse aynı yapılandırmada `dotnet run --no-build --project src/Store -- --grant-admin "HESAP-KIMLIGI"` kullanılır. Hesap sayfasını yenileyin. Yönetici başvuruları değerlendirir ve başlangıçtaki 12 ürün dahil tüm kataloğu yönetebilir. Normal kayıtlara müşteri rolü verilir.

## Supabase bağlantısı

1. Projeye özel bir Supabase veritabanında [001_store.sql](../supabase/001_store.sql) dosyasını bir defa SQL Editor ile çalıştırın. Komutlar uygulama tablolarını, izinleri, satır düzeyinde güvenliği, sipariş işlevlerini ve JPEG fotoğraf kovasını oluşturur. `tests/postgres` altındaki dosyalar izole test içindir. Bunları Supabase üzerinde çalıştırmayın.
2. Depo kökünde `node supabase/seed.mjs | Set-Clipboard` çalıştırıp üretilen sorguyu SQL Editor'a yapıştırın. UTF-8 destekli bir terminal kullanın. Aynı ürün kimliği varsa sorgu mevcut satırı korur.
3. Authentication → URL Configuration bölümünde site adresini `https://selimnnr.github.io/PazarNova/` olarak ayarlayın. Bu tam adres ile sonuna `?recovery=1` eklenmiş dönüş adresini izin listesine alın. Yerel denemeler için kendi 127.0.0.1 adresinizi iki biçimde de ekleyin. E-posta onayını ve ticari gönderimler için SMTP'yi ayarlayın. E-posta ve parola yenileme bağlantıları PKCE işleminin başlatıldığı tarayıcıda açılır.
4. [Google giriş ayarları](https://supabase.com/docs/guides/auth/social-login/auth-google) için Google Cloud'da web türünde bir OAuth istemcisi oluşturun. JavaScript kaynağı `https://selimnnr.github.io` ve yönlendirme adresi Supabase'in gösterdiği `https://PROJE-KIMLIGI.supabase.co/auth/v1/callback` adresidir. Google istemci kimliği ve sırrını Supabase'in Google sağlayıcısına girin.
5. [Telefonla giriş](https://supabase.com/docs/guides/auth/phone-login) için Phone sağlayıcısında SMS hesabını ve göndericiyi yapılandırın. Altı haneli kod, gönderim sınırları ve kullanım bütçesi belirleyin. SMS ücretlerini ve gerçek numaraya teslimatı doğrulayın. Telefon ile oturum açma ve mevcut profile telefon ekleme ayrı işlemlerdir. SMS doğrulaması zorunlu ikinci faktör olarak kullanılmaz.
6. [cloud-config.js](../src/Store/wwwroot/cloud-config.js) içine yalnızca proje URL'sini ve `sb_publishable_` ile başlayan genel anahtarı yazın. URL'nin sonuna eğik çizgi eklemeyin. Google ve telefon ayarlarını yalnızca ilgili sağlayıcıları kurduktan sonra `true` yapın. Servis rolü, yönetim tokenı, veritabanı parolası, Google sırrı ve SMS anahtarları tarayıcıya veya Git'e konmamalıdır.
7. Supabase hesabınızla kaydolun. Authentication → Users altında doğruladığınız kendi kullanıcı UUID'nizle ilk yönetici kaydını SQL Editor üzerinden oluşturun.

```sql
insert into public.pn_profiles(id,role)
values ('DOGRULANMIS-KULLANICI-UUID'::uuid,'admin')
on conflict(id) do update set role='admin';
```

8. Aynı tarayıcıdan profil, yeni ürün, sipariş ve iptal akışlarını doğrulayın. Oturum açmamış başka bir tarayıcıdan yayınlanmış ürünü kontrol edin. GitHub Pages yayını için README'deki vitrin komutunu kullanın.

Depodaki Supabase istemcisi, @supabase/supabase-js 2.120.0 UMD dağıtımının sonuna ES modülü dışa aktarımı eklenerek hazırlanmıştır. Lisansı istemci dosyasının yanındadır. Test veritabanı Supabase'in kimlik ve depolama şemalarını taklit eder. Bu testler gerçek e-posta, Google veya SMS sağlayıcısının başarılı teslimatını doğrulamaz.
