# Kutuva

Saklama kapları, mataralar, beslenme kutuları ve mutfak yardımcılarına odaklanan bağımsız, taşınabilir e-ticaret uygulaması. Başlangıç kataloğunda 12 örnek ürün bulunur. Marka, renk ve hacim seçimi, Türkçe arama, kategori ve fiyat sıralaması, favoriler, sepet, sipariş geçmişi, iptal akışı, satıcı paneli ve rol bazlı ekip ekranları içerir.

**Bu bir deneme mağazasıdır.** Ödeme almaz ve kargo oluşturmaz. Fiyat, stok ve ücretsiz kargo eşiği örnektir.

## Mimari (ASP.NET Core 10 + PostgreSQL / SQLite)

Tüm iş mantığı, kimlik doğrulama ve rol yönetimi tek bir **ASP.NET Core 10** uygulamasında çalışır. Veritabanı standart **PostgreSQL** (yerelde sıfır kurulum için **SQLite**) kullanır; bağlantı dizesi değiştirilerek herhangi bir sunucu veya yönetilen PostgreSQL sağlayıcısına taşınabilir.

| Proje | Sorumluluk |
| --- | --- |
| `src/Domain` | Ürün, sipariş, adres, kargo hesabı, rol sabitleri, destek notu ve yetki geçmişi modeli |
| `src/Application` | CQRS komut/sorguları, `IOrderRepository`, `ICatalog`, `IMediaStore`, `IEmailSender` ve `IPaymentGateway` arayüzleri |
| `src/Infrastructure` | EF Core, ASP.NET Core Identity, SQLite veya PostgreSQL, SMTP, S3/R2 medya ve Payments istemcisi |
| `src/Store` | ASP.NET Core Minimal API, mobil uyumlu vitrin, satıcı/ekip panelleri ve Serilog |
| `src/Payments` | Tam izole ödeme mikroservisi (kendi DB'si, HMAC-SHA256 auth, 3DS simülatörü, iyzico & PayTR adaptörleri, komisyon/hakediş defteri, tam/kısmi iade) |
| `tests` | Sipariş tutarlılığı, satıcı yetkilendirmesi, ekip rolleri, ödeme mikroservisi E2E ve Playwright arayüz testleri |

Para değerleri tam sayı kuruştur. API her kalemin fiyatını veritabanıyla karşılaştırır. Sipariş ve koşullu stok güncellemesi tek işlemde (transaction) tamamlanır. Aynı sipariş kimliğiyle tekrarlanan istek stoktan ikinci kez düşmez. Paketlenmemiş sipariş iptal edildiğinde stok iade edilir; paketlenmiş siparişler müşteri tarafından iptal edilemez.

## Bilgisayarda çalıştırma (SQLite)

.NET 10 SDK ile proje kökünde aşağıdaki komutu çalıştırın (Windows'ta `Baslat.cmd` dosyasını da kullanabilirsiniz):

```powershell
dotnet run --project src/Store --urls http://127.0.0.1:5080
```

[Mağazayı açın](http://127.0.0.1:5080). İlk çalıştırmada yerel SQLite veritabanı (`src/Store/data/store.db`) ve veri koruma anahtarları (`src/Store/data/keys`) otomatik oluşturulur.

## Docker Compose ile çalıştırma (PostgreSQL 17)

```powershell
Copy-Item .env.example .env
# .env içindeki STORE_PASSWORD değerini güçlü bir parola ile değiştirin
docker compose up --build -d
docker compose ps
```

`compose.yaml` üç izole servis başlatır: `store` (`127.0.0.1:5080`), `payments` (`127.0.0.1:5082`, kendi `kutuva_payments` veritabanıyla) ve `db` (PostgreSQL 17). Kalıcı veriler `storedata`, `paymentsdata` ve `postgres` birimlerinde saklanır.

Yerelde ödeme mikroservisini SQLite ile birlikte çalıştırmak için iki terminalde başlatabilirsiniz:

```powershell
# Terminal 1 — Payments mikroservisi (3DS simülatörü + ledger)
$env:Payment__SharedSecret="yerel-gizli-anahtar"
$env:Store__CallbackUrl="http://127.0.0.1:5080/api/payments/callback"
dotnet run --project src/Payments --urls http://127.0.0.1:5082

# Terminal 2 — Store
$env:Payment__ServiceUrl="http://127.0.0.1:5082"
$env:Payment__SharedSecret="yerel-gizli-anahtar"
dotnet run --project src/Store --urls http://127.0.0.1:5080
```

## Hesaplar, Super Admin ve Ekip Rolleri

Yetkilendirme, ilk Super Admin ataması (`--grant-super-admin`), satıcı onayı ve ekip ekranları (Depo, Muhasebe, Destek, Kullanıcı yönetimi) [docs/accounts.md](docs/accounts.md) dosyasında anlatılmıştır.

## Test ve Kontrol

```powershell
dotnet test Kutuva.slnx -c Release
npm install
npm run test:storefront
npm run test:management
```

GitHub Actions (`push` ve `pull_request`), Linux üzerinde `.NET` testlerini, Docker Compose PostgreSQL duman testini (`tests/smoke.sh`) ve Playwright vitrin/yönetim testlerini çalıştırır.

- API uçları: `/api/products?q=siyah`, `/api/orders/`, `/api/inventory`, `/api/users`, `/api/operations`, `/health`, `/feed.xml`, `/sitemap.xml`.
- Oturum gerektiren yazma (POST) isteklerinde `X-Kutuva: 1` başlığı zorunludur.
- `PublicUrl` ayarı `/sitemap.xml` ve `/feed.xml` bağlantılarının kök adresidir.
- [GitHub Pages](https://docs.github.com/en/pages/getting-started-with-github-pages/github-pages-limits) üzerinde yayınlanan kopya yalnızca tarayıcı demosudur (`demo.js`, sunucusuz çalışır).

## Ticari Açılış Öncesi

1. Alan adını ve marka tescilini tamamlayın; görsel izinlerini, gerçek stok ve fiyatları doğrulayın.
2. Ödeme sağlayıcısı (iyzico/PayTR), teslimat/fatura adresi, kargo entegrasyonu, e-fatura, özel SMTP ve iade akışlarını ekleyin.
3. Üretimde HTTPS (ters vekil), düzenli PostgreSQL yedeği ve S3-uyumlu medya deposu (ör. Cloudflare R2) yapılandırın; `index.html` içindeki `noindex` etiketini kaldırın.

Inter ve Lucide lisansları mağazanın statik dosya dizininde yer alır.
