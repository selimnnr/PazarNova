# PazarNova

[Türkçe mağaza demosu](https://selimnnr.github.io/PazarNova/) · [Ürün kaynakları](docs/catalog.md) · [Test sonuçları](https://github.com/selimnnr/PazarNova/actions/workflows/test.yml)

Tupperware ürünlerine odaklanan bağımsız bir e-ticaret uygulaması. İlk katalogda 12 ürün bulunur. Renk ve hacim seçimi, Türkçe arama, kategori ve fiyat sıralaması, favoriler, sepet, örnek teslimat, sipariş geçmişi ve iptal akışı vardır.

**Bu bir deneme mağazasıdır.** Ödeme almaz ve kargo oluşturmaz. Mağaza adı, fiyat, stok ve ücretsiz kargo eşiği örnektir. Tupperware ile yetkili satıcılık ilişkisi iddia edilmez.

## Hesap ve satıcı işlemleri

[Mağazaya üye olun](http://127.0.0.1:5080/#kayit) ve e-postanızı aynı tarayıcıda doğrulayın. [Satıcı panelinden](http://127.0.0.1:5080/#satici) mağaza adıyla başvuru yapın. Onaylanan satıcılar ve yöneticiler üst çubuktaki [Ürün ekle](http://127.0.0.1:5080/#urun) düğmesiyle ürünlerini yönetebilir.

[Hesaplar ve bulut kurulumu](docs/accounts.md) sayfasında yerel yönetici yetkisi, satıcı onayı, Supabase, Google ve telefon doğrulama ayarları açıklanmıştır. Vitrin yalnızca Supabase üzerinde etkin giriş yöntemlerini gösterir. E-posta veya Google ile üyelikte telefon gerekmez.

## Bilgisayarda çalıştırma

.NET 10 SDK ile proje kökünde aşağıdaki komutu çalıştırın. Windows'ta `Baslat.cmd` dosyasını da kullanabilirsiniz.

```powershell
dotnet run --project src/Store --urls http://127.0.0.1:5080
```

[Mağazayı açın](http://127.0.0.1:5080). Vitrin Supabase Free üzerinden kalıcı hesap, katalog, satıcı görselleri ve deneme siparişleri kullanır. Doğrulama e-postaları özel SMTP kurulana kadar proje ekibiyle sınırlıdır. Bağımsız bir kopya için çalıştırmadan önce [kendi projenizi bağlayın](docs/accounts.md#supabase-free-bağlantısı). Bulut adresi ve genel anahtar boşken yerel ASP.NET Core API ve SQLite kullanılır.

[GitHub Pages kullanım sınırları](https://docs.github.com/en/pages/getting-started-with-github-pages/github-pages-limits) nedeniyle GitHub Pages sürümü yalnızca tarayıcı demosudur. Ürünleri JSON dosyasından okur. Oturum açmadan çalışan bu sürüm siparişleri yalnızca tarayıcıya kaydeder. GitHub Pages sunucusunda ASP.NET Core çalışmaz. GitHub kopyasında görseller dış kaynaktan yüklenir. Yerel fotoğraf arşivi Git ve Docker kapsamı dışındadır.

## Mimari

| Proje | Sorumluluk |
| --- | --- |
| Domain | Ürün, sipariş, kargo hesabı ve olay modeli |
| Application | CQRS sorguları, sipariş komutları ve depo arayüzleri |
| Infrastructure | EF Core, Identity, SQLite veya PostgreSQL, önbellek, OpenSearch ve RabbitMQ |
| Store | ASP.NET Core API, mobil uyumlu mağaza, Hangfire ve Serilog |
| Reports | RabbitMQ tüketicisi, ClickHouse kayıtları ve gRPC satış özeti |
| tests | Sipariş kuralları, yetkilendirme, veri tutarlılığı ve servis testi |

Para değerleri tam sayı kuruştur. API her kalemin fiyatını veritabanıyla karşılaştırır. Sipariş, koşullu stok güncellemesi ve çıkış kuyruğu kaydı tek işlemde tamamlanır. Aynı sipariş kimliğiyle aynı isteğin tekrarı stoktan tekrar düşmez. Sipariş iptalinde stok iade edilir ve negatif tutarlı bir olay kaydedilir.

## Docker ile servisleri çalıştırma

Yerel süreç çalışıyorsa önce kapatın. İki sürüm de 5080 portunu kullanır. Docker Desktop üzerinde Linux kapsayıcılarını etkinleştirin. İlk kurulumda proje kökünde bir kez yerel deneme parolası oluşturun. Mevcut bir `.env` dosyasını koruyun.

```powershell
if (-not (Test-Path .env)) {
    "STORE_PASSWORD=$([guid]::NewGuid().ToString('N'))" | Set-Content .env -Encoding ascii
}
docker compose up --build -d
docker compose ps
```

Docker ağına bağlı geliştirme servisleri dışarıya açılmaz. Mağaza yalnızca 127.0.0.1 üzerinde dinler. PostgreSQL siparişleri ve Hangfire görevlerini saklar. Redis katalog verilerini beş dakika önbelleğe alır. Stok ve fiyat her istekte yeniden okunur. OpenSearch başlatılırken ve saatte bir indekslenir. Erişim kesilirse yerel arama çalışır.

Hangfire her dakika bekleyen sipariş olaylarını kalıcı RabbitMQ kuyruğuna gönderir. Reports, ClickHouse yazımı tamamlandığında iletiyi onaylar. Aynı olayın tekrar gelmesi durumunda özet sorgusu olay kimliğiyle tekilleştirir. `src/Reports/sales.proto` içindeki `pazarnova.Sales/Summary` çağrısı Docker ağı içinde `reports:8081` adresindedir. Toplam sipariş, iptal ve kargo dahil net deneme tutarını döndürür.

Seq isteğe bağlıdır. Lisans koşullarını kabul ediyorsanız yerel `.env` dosyasında `SEQ_ACCEPT_EULA=Y` ve `SEQ_URL=http://seq` tanımlayıp `docker compose --profile logs up -d` çalıştırın. Yönetim arayüzü 127.0.0.1:5341 üzerinde açılır.

`docker compose down` servisleri durdurur ve kalıcı birimleri korur. Geliştirme ağı güvenlik eklentisi kapalı bir OpenSearch örneği ve ortak deneme parolası kullanır. Bu ayarları üretime taşımayın.

## Kontrol ve yayın

```powershell
dotnet build -c Release
dotnet test -c Release
```

GitHub Actions, Linux üzerinde .NET testlerini çalıştırır. Ardından Docker Compose ortamında kayıt, sipariş, iptal ve iki olayın ClickHouse'a ulaşmasını denetler. Redis anahtarı ve OpenSearch belge sayısı da kontrol edilir.

- API uçları arasında `/api/products?q=siyah`, `/api/orders/`, `/health`, `/feed.xml` ve `/sitemap.xml` bulunur.
- Siparişler oturum gerektirir. POST istekleri için `X-PazarNova` başlığının değeri `1` olmalıdır.
- `PublicUrl` ayarı ürün bağlantılarının kök adresidir. Deneme ortamı arama motorlarına kapalıdır.
- Yalnızca GitHub demosunu güncellemek için doğrulanmış `main` dalında `git subtree push --prefix=src/Store/wwwroot origin gh-pages` çalıştırılır. Yalnızca izlenen statik dosyalar aktarılır.

## Ticari açılış öncesi

1. Marka adı ve alan adını kesinleştirin. Tedarikçi ürün kodlarını, fotoğraf izinlerini, satış fiyatlarını ve gerçek stokları doğrulayın.
2. Ödeme sağlayıcısı, teslimat adresleri, kargo, iade, e-fatura ve müşteri hizmetleri akışlarını bağlayın. Ticari bilgilendirme metinlerini tamamlayın.
3. Üretim için ayrı kimlik bilgileri, TLS, kalıcı veri koruma anahtarları, sürümlü veritabanı geçişleri, yedekleme ve geri yükleme testleri sağlayın. Seçtiğiniz çalışma biçiminde hesap kurtarma ve e-posta doğrulamasını etkinleştirip sınayın. Yetki, yük ve güvenlik testlerini tamamlayın.
4. Bu sürümde ERP, Entegra, eConnect, Debezium CDC, Meta CAPI, SMS ve İYS bağlantıları yoktur. Raporlama kendi sipariş olaylarını kullanır. Feed adresleri herhangi bir reklam hesabına veri göndermemektedir.

Inter ve Lucide lisansları mağazanın statik dosya dizininde yer alır.
