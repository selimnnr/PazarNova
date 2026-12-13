# Hesaplar, satıcılar ve bulut kurulumu

[Satıcı paneli](http://127.0.0.1:5080/#satici) · [Giriş](http://127.0.0.1:5080/#giris) · [Üyelik](http://127.0.0.1:5080/#kayit) · [Başvurular](http://127.0.0.1:5080/#yonetim)

## Hangi veriler nerede tutulur?

| Çalışma biçimi | Kimlik ve kayıtlar | Görseller |
| --- | --- | --- |
| GitHub Pages demosu | Yalnızca aynı tarayıcıda çalışan örnek hesaplar, ürünler ve siparişler | Demo ürünleri tarayıcıda saklanır. Alan sınırlıdır. |
| ASP.NET Core | Identity, SQLite veya PostgreSQL, sunucuda rol ve stok kontrolü | Yeni görseller uygulamanın data/media dizinindedir. |
| Supabase yapılandırılmış vitrin | Supabase Auth, PostgreSQL, RLS ve RPC işlemleri | pn-products adlı genel okuma erişimli Storage kovası |

Vitrin, Supabase tanımlandığında kimlik, profil, katalog ve sipariş işlemlerinde Supabase'i kullanır. ASP.NET Core veri tabanıyla otomatik aktarım yapılmaz. RabbitMQ ve ClickHouse hattı ASP.NET Core siparişlerini işler. Sepet ve favoriler tarayıcıda profil kimliğine göre ayrılır. Ödeme, kargo ve ticari satışlar tüm ortamlarda deneme aşamasındadır.

## Satıcı paneli

1. [Ürün ekle](http://127.0.0.1:5080/#urun) sayfasında hesabınızla oturum açın. Satıcı veya yönetici yetkisi olan hesaplar doğrudan ürün formuna ulaşır. Diğer hesaplar mağaza adıyla başvuru yapabilir.
2. **Mağazada yayınla** seçiliyse kayıttan sonra ürün vitrinde görünür. Düzenle ekranında seçimi kaldırarak ürünü satıştan çekebilirsiniz. Yeni fotoğraflar tarayıcıda JPEG biçimine dönüştürülür. Yalnızca kullanım izniniz bulunan ürün fotoğrafları yükleyin.
3. Yönetici **Satıcı başvuruları** bölümünden başvuruyu onaylar. Satıcı panelinden durumu yenileyin. Satıcı yalnızca kendi ürünlerini düzenleyebilir.
4. Demo profil seçicisi yalnızca bağımsız tarayıcı demosunda bulunur. Bir istemcinin kendisini yönetici olarak işaretlemesi gerçek ortamlarda yetki vermez.

## ASP.NET Core için ilk yönetici (bulut ayarları boşken)

Yerel uygulamada kendi hesabınızı oluşturun. **Hesabım → Giriş ve güvenlik** bölümünden hesap kimliğinizi alın. Yalnızca sunucuyu yöneten kişi, doğruladığı kullanıcı kimliğini aşağıdaki komuta vermelidir. Bilinmeyen bir hesap kimliğini onaylamayın.

```powershell
dotnet run --project src/Store -- --grant-admin "HESAP-KIMLIGI"
```

Çalışan sunucunun yürütülebilir dosyası kilitliyse aynı yapılandırmada `dotnet run --no-build --project src/Store -- --grant-admin "HESAP-KIMLIGI"` kullanılır. Hesap sayfasını yenileyin. Yönetici başvuruları değerlendirir ve başlangıçtaki 12 ürün dahil tüm kataloğu yönetebilir. Normal kayıtlara müşteri rolü verilir.

## Supabase Free bağlantısı

Bu kopyada Supabase yapılandırılmıştır. Daha önce tarayıcıda kullanılan demo hesapları buluta aktarılmaz. Kendi kopyanızı çalıştırmadan önce [genel yapılandırmayı](../src/Store/wwwroot/cloud-config.js) kendi projenize göre değiştirin. Yerel ASP.NET Core kimliğini kullanmak için `url` ve `publishableKey` değerlerini boşaltın.

### Otomatik kurulum

Node.js 22 ve mağazaya ayrılmış, aktif bir Supabase Free projesi gerekir. Supabase yönetim anahtarını bir parola yöneticisinden `SUPABASE_ACCESS_TOKEN` ortam değişkenine yalnızca işlem süresince aktarın. Komut satırına anahtar yazmayın. Alternatif olarak `--token-file` ile depo dışındaki geçici, korumalı bir dosyanın yolunu verin.

```powershell
node supabase/connect.mjs --ref PROJE_KODU --site https://magaza.example/
```

`--site` belirtilmezse yerel mağaza adresi kullanılır. Komut Free planını ve e-posta onayını denetler. İlk kurulumda şemayı ve 12 ürünü aynı işlemde ekler. Tekrar çalıştırıldığında mevcut fiyatları, stokları ve hesapları korur. Katalog ve özel tablo erişimlerini kontrol ettikten sonra izinli dönüş adreslerini günceller. Genel yapılandırmaya sadece proje URL'si, yayımlanabilir anahtar ve e-posta kısıtlaması yazılır. Mevcut özel site adresi korunur.

[Supabase'in varsayılan posta hizmeti](https://supabase.com/docs/guides/auth/auth-smtp) yalnızca ekip üyelerine gönderim yapar. Herkese açık üyelik için özel SMTP kurun. Özel SMTP kurduktan sonra e-posta uyarısını güncellemek için komutu tekrar çalıştırın ve yeni yapılandırmayı yayınlayın. Google ve telefon ayarları sayfa yenilendiğinde otomatik olarak okunur. Geçici erişim anahtarını işiniz bittiğinde iptal edin.

### Kuruluş sahibine tek seferlik yönetici yetkisi

Yalnızca mağazanın yönetimini Supabase kuruluşunun tek sahibine vermek istiyorsanız bağlantı kurulduktan sonra aşağıdaki komutu çalıştırın. Geçici yönetim anahtarı `SUPABASE_ACCESS_TOKEN` değişkeninden veya standart girdiden okunur.

```powershell
node supabase/owner.mjs PROJE_KODU
```

Komut kuruluş sahibinin adresini Supabase yönetim servisinden alır. [Yetki kuralı](../supabase/002_owner.sql) yalnızca bu adresle doğrulanmış mağaza hesabına uygulanır. Kayıt henüz tamamlanmadıysa e-posta doğrulanana kadar adresin SHA-256 özeti özel şemada bekler. Atama gerçekleştiğinde özet silinir. Rol kullanıcı kimliğine bağlanır ve kaldırılması halinde yeniden verilmez. Kullanıcı adı, mağaza adı ve diğer profil bilgileri korunur. Mevcut yönetici varsa yeni kurulum durur.

Mağazada kuruluş sahibinin adresiyle **Üye ol** seçeneğini kullanın, doğrulama bağlantısını aynı tarayıcıda açın ve oturum açın. **Ürün ekle** ile kataloğu, **Hesabım → Başvurular** ile satıcı taleplerini yönetebilirsiniz. Sites erişimi ve mağaza oturumu ayrıdır.

### Elle kurulum

1. Projeye özel bir Supabase veritabanında [001_store.sql](../supabase/001_store.sql) dosyasını bir defa SQL Editor ile çalıştırın. Komutlar uygulama tablolarını, izinleri, satır düzeyinde güvenliği, sipariş işlevlerini ve JPEG fotoğraf kovasını oluşturur. `tests/postgres` altındaki dosyalar izole test içindir. Bunları Supabase üzerinde çalıştırmayın.
2. Depo kökünde `node supabase/seed.mjs | Set-Clipboard` çalıştırıp üretilen sorguyu SQL Editor'a yapıştırın. UTF-8 destekli bir terminal kullanın. Aynı ürün kimliği varsa sorgu mevcut satırı korur.
3. Authentication → URL Configuration bölümünde site adresini mağazaya ait HTTPS adresi olarak ayarlayın. Bu tam adres ile sonuna `?recovery=1` eklenmiş dönüş adresini izin listesine alın. Yerel denemeler için kendi 127.0.0.1 adresinizi iki biçimde de ekleyin. E-posta onayını ve ticari gönderimler için SMTP'yi ayarlayın. E-posta ve parola yenileme bağlantıları PKCE işleminin başlatıldığı tarayıcıda açılır.
4. [Google giriş ayarları](https://supabase.com/docs/guides/auth/social-login/auth-google) için Google Cloud'da web türünde bir OAuth istemcisi oluşturun. JavaScript kaynağı mağazanızın HTTPS kök adresi ve yönlendirme adresi Supabase'in gösterdiği `https://PROJE-KIMLIGI.supabase.co/auth/v1/callback` adresidir. Google istemci kimliği ve sırrını Supabase'in Google sağlayıcısına girin.
5. [Telefonla giriş](https://supabase.com/docs/guides/auth/phone-login) için Phone sağlayıcısında SMS hesabını ve göndericiyi yapılandırın. Altı haneli kod, gönderim sınırları ve kullanım bütçesi belirleyin. SMS ücretlerini ve gerçek numaraya teslimatı doğrulayın. Telefon ile oturum açma ve mevcut profile telefon ekleme ayrı işlemlerdir. SMS doğrulaması zorunlu ikinci faktör olarak kullanılmaz.
6. [cloud-config.js](../src/Store/wwwroot/cloud-config.js) içine yalnızca proje URL'sini ve `sb_publishable_` ile başlayan genel anahtarı yazın. URL'nin sonuna eğik çizgi eklemeyin. Giriş ekranı kullanılabilir yöntemleri Supabase Auth üzerinden alır. E-posta ve Google ile girişte telefon numarası istenmez. Servis rolü, yönetim tokenı, veritabanı parolası, Google sırrı ve SMS anahtarları tarayıcıya veya Git'e konmamalıdır.
7. Otomatik yönetici atamasını kullanmadıysanız mağazada üye olun ve e-postanızı doğrulayın. Supabase yönetim panelindeki oturum mağaza hesabından ayrıdır. Authentication → Users altında doğruladığınız kendi kullanıcı UUID'nizle ilk yönetici kaydını SQL Editor üzerinden oluşturun.

```sql
insert into public.pn_profiles(id,role)
select id, 'admin' from auth.users
where id='DOGRULANMIS-KULLANICI-UUID'::uuid and email_confirmed_at is not null
on conflict(id) do update set role='admin';
```

8. Aynı tarayıcıdan profil, yeni ürün, sipariş ve iptal akışlarını doğrulayın. Oturum açmamış başka bir tarayıcıdan yayınlanmış ürünü kontrol edin. `node tests/cloud-storefront.cjs` komutu Edge ve playwright-core ile yerel vitrinde iki ekran boyutunda katalog, sepet, giriş koruması ve üyelik sayfasını denetler.

Depodaki Supabase istemcisi, @supabase/supabase-js 2.120.0 UMD dağıtımının sonuna ES modülü dışa aktarımı eklenerek hazırlanmıştır. Lisansı istemci dosyasının yanındadır. Test veritabanı Supabase'in kimlik ve depolama şemalarını taklit eder. Bu testler gerçek e-posta, Google veya SMS sağlayıcısının başarılı teslimatını doğrulamaz.

## Super Admin ve ekip rolleri

Supabase mağazasında [003_access.sql](../supabase/003_access.sql) geçişini yalnızca bir kez uygulayın. Önce mağazanın sahibine ait doğrulanmış yönetici UUID'sini kontrol edin. SQL Editor'da tek işlem içinde `begin;`, `set local pn.owner_id='DOĞRULANMIŞ-YÖNETİCİ-UUID';`, dosya içeriği ve `commit;` satırlarını sırayla çalıştırın. Bu geçişten sonra ilk yönetici kurulumuna dönmeyin. Test veritabanındaki senaryolar için [access.sql](../tests/postgres/access.sql) sadece izole ortamda çalışır.

| Rol | Erişim |
| --- | --- |
| Super Admin | Hesabım → Kullanıcılar üzerinden tüm mağaza hesapları, rol değişikliği, askıya alma ve yeniden etkinleştirme. Tüm ekip ekranları. |
| Yönetici | Ürünler, satıcı başvuruları, depo, muhasebe ve destek. Kullanıcı yönetimi yoktur. |
| Satıcı | Kendi ürünleri ve stokları |
| Depo personeli | Yayındaki ürünlerin stok sayıları, paketleme durumu |
| Muhasebe | Günlük sipariş sayısı, iptaller, kargo ve toplam tutarlar |
| Müşteri temsilcisi | Sipariş durumları ve sipariş başına bir iç destek notu |
| Müşteri | Kendi profili, siparişleri ve satıcı başvurusu |

Onay bekleyen başvuru ayrı bir durumdur. **Başvurular** ekranından onaylayın veya reddedin. Askıya alma, mağaza işlemlerini veritabanı düzeyinde kısıtlar. Kullanıcı Supabase kimliğini korur ve herkese açık kataloğu görmeye devam eder. Sites görüntüleme izni mağaza rolünden ayrıdır. Test hesapları aynı veritabanını kullanır. **Kullanıcılar → Test hesapları** filtresinden bulunabilir. Yetki işlemleri özel şemada kaydedilir.

`node tests/management.cjs` komutu Edge ve playwright-core ile yerel mağazanın yönetim ekranını örnek verilerle sınar. Kullanıcı bilgilerini ve test parolalarını depoya eklemeyin.
