# Kutuva VPS Dağıtım Planı (Tek VPS · Dev + Production)

Bu dosya tek bir VPS üzerinde **Dev** ve **Production** ortamlarını birbirinden tamamen izole, güvenli ve geri alınabilir (rollback) biçimde çalıştırmak için tek referans kılavuzdur.

## 1. Mimari Özeti

```
İnternet (80 / 443)
   │
   ▼
[vps-caddy-proxy]  (deploy/compose.proxy.yaml + deploy/Caddyfile.vps)
   ├── kutuva.com         ──► kutuva-prod-store:8080     (ayrı PostgreSQL + günlük pg_dump)
   ├── pay.kutuva.com     ──► kutuva-prod-payments:8080  (/internal/* dışa 404 kapalı)
   ├── dev.kutuva.com     ──► kutuva-dev-store:8080      (ayrı PostgreSQL + noindex + simulator)
   └── dev-pay.kutuva.com ──► kutuva-dev-payments:8080   (/internal/* dışa 404 kapalı)
```

- **İmaj Disiplini (Bir kere derle, aynısını promote et):**
  1. `main` dalına push → `.github/workflows/deploy-dev.yml` testleri (`.NET` + Postgres + Playwright) koşar → geçerse `ghcr.io/<owner>/kutuva-store:sha-<7>` ve `kutuva-payments:sha-<7>` imajlarını üretir → otomatik **Dev**'e çıkar.
  2. `dev.kutuva.com` elle test edilip onaylandıktan sonra GitHub Actions → **Promote to Production** (`promote-prod.yml`) çalıştırılır.
  3. Önce `dry_run=true` ile imaj ve Dev sağlığı doğrulanır, ardından `dry_run=false` ile **aynı imaj SHA'sı yeniden derlenmeden** canlıya alınır (öncesinde otomatik `pg_dump` yedeği alır).
- **Geri Alma (Rollback):** Herhangi bir önceki `sha-...` etiketiyle `Promote to Production` workflow'unu tekrar çalıştırmanız yeterlidir.

## 2. DNS Kayıtları (VPS IP'sine A Kaydı)

| Kayıt | Ortam | Not |
|---|---|---|
| `kutuva.com` | Production Store | Canlı mağaza |
| `pay.kutuva.com` | Production Payments | Yalnızca `/checkout/*`, `/webhooks/*`, `/health` açık |
| `dev.kutuva.com` | Dev Store | `X-Robots-Tag: noindex, nofollow` |
| `dev-pay.kutuva.com` | Dev Payments | 3DS simülatör veya PSP sandbox |

## 3. VPS İlk Kurulumu (Tek Seferlik, ~5 Dakika)

Ubuntu/Debian VPS'e SSH ile bağlandıktan sonra:

```bash
# 1. Docker + Compose kurulu olduğundan emin olun ve ortak proxy ağını açın
docker network create kutuva_proxy

# 2. Klasör yapısını oluşturun
sudo mkdir -p /srv/proxy /srv/kutuva-dev /srv/kutuva-prod
sudo chown -R "$USER:$USER" /srv/proxy /srv/kutuva-dev /srv/kutuva-prod

# 3. Repodan yalnızca compose/deploy dosyalarını çekin
git clone https://github.com/selimnnr/PazarNova.git /srv/kutuva-dev
git clone https://github.com/selimnnr/PazarNova.git /srv/kutuva-prod
cp /srv/kutuva-prod/deploy/compose.proxy.yaml /srv/proxy/compose.yaml
cp /srv/kutuva-prod/deploy/Caddyfile.vps /srv/proxy/Caddyfile.vps
```

### 3a. Paylaşılan Reverse Proxy (`/srv/proxy/.env`)
```env
PROD_STORE_DOMAIN=kutuva.com
PROD_PAYMENT_DOMAIN=pay.kutuva.com
DEV_STORE_DOMAIN=dev.kutuva.com
DEV_PAYMENT_DOMAIN=dev-pay.kutuva.com
```
```bash
cd /srv/proxy && docker compose up -d
```

### 3b. Dev Ortamı (`/srv/kutuva-dev/.env`)
`.env.example` dosyasını kopyalayıp şu değerleri ayarlayın:
```env
DEPLOY_ENV=dev
IMAGE_OWNER=selimnnr
IMAGE_TAG=dev-latest
STORE_PASSWORD=<guclu-dev-parola>
PAYMENT_SHARED_SECRET=<guclu-dev-hmac-sirri>
PUBLIC_URL=https://dev.kutuva.com
PAYMENT_PUBLIC_URL=https://dev-pay.kutuva.com
PAYMENT_PROVIDER=simulator
CATALOG_SEED_DEMO=true
REQUIRE_EMAIL_VERIFICATION=false
SEO_ALLOW_INDEXING=false
```

### 3c. Production Ortamı (`/srv/kutuva-prod/.env`)
```env
DEPLOY_ENV=prod
IMAGE_OWNER=selimnnr
IMAGE_TAG=<ilk-dogrulanmis-sha>
STORE_PASSWORD=<guclu-prod-parola>
PAYMENT_SHARED_SECRET=<guclu-prod-hmac-sirri>
PUBLIC_URL=https://kutuva.com
PAYMENT_PUBLIC_URL=https://pay.kutuva.com
PAYMENT_PROVIDER=iyzico
CATALOG_SEED_DEMO=false
REQUIRE_EMAIL_VERIFICATION=true
SEO_ALLOW_INDEXING=true
# + SMTP_*, MEDIA_* (Cloudflare R2), IYZICO_* / PAYTR_*, LEGAL_* değerleri
```

## 4. GitHub Repository Secrets

GitHub → **Settings → Secrets and variables → Actions** altına şunları ekleyin:

| Secret | Açıklama |
|---|---|
| `VPS_HOST` | VPS IP adresi veya hostname |
| `VPS_USER` | Deploy SSH kullanıcısı (Docker grubunda) |
| `VPS_PORT` | SSH portu (varsayılan `22`) |
| `VPS_SSH_KEY` | Yalnızca deploy için oluşturulmuş ED25519 private key |
| `DEV_STORE_URL` | `https://dev.kutuva.com` (deploy sonrası `/health` sürüm doğrulaması için) |
| `PROD_STORE_URL` | `https://kutuva.com` (promote sonrası `/health` sürüm doğrulaması için) |
| `GHCR_READ_TOKEN` | *(Yalnızca repo private ise)* `read:packages` yetkili PAT |

## 5. Aynı VPS'e Yeni Bir Proje Eklerken

1. Yeni projenin Docker servisini harici `kutuva_proxy` ağına bağlayın (kendi DB'si kendi özel ağında kalsın).
2. `/srv/proxy/Caddyfile.vps` sonuna yeni alan adı bloğunu ekleyin ve `docker exec vps-caddy-proxy caddy reload --config /etc/caddy/Caddyfile` çalıştırın.
3. Kutuva konteynerleri ve veritabanları bu işlemden hiç etkilenmez.
