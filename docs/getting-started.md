# Keel — Başlangıç

Yerel geliştirme ortamını kurmak, örnek uygulamayı çalıştırmak ve ilk değişikliği yapmak için kısa kılavuz. Mimari ve
gerekçeler için [research/feasibility-report.md](research/feasibility-report.md), API ve yapılandırma anahtarları için
[../README.md](../README.md).

## 1. Önkoşullar

- **.NET SDK 10** (`global.json`: 10.0.100, `rollForward: latestFeature`). SDK 10.0.100'ün runtime'ı 10.0.0 bir güvenlik açığı
  taşıyor (GHSA-p3jp-9v83-76w9); mümkünse yamalı bir 10.0.x SDK kurun.
- **Node.js ≥ 22.12** ve npm (pnpm gerekmez).
- **Docker** (compose v2): yerel yığın ve Testcontainers testleri için.
- Boş olması gereken portlar: 55432 (PostgreSQL), 58123 (ClickHouse HTTP), 58080 (Keycloak), 5080 (API), 5173 (UI).

## 2. Yerel yığın

```bash
scripts/dev-stack.sh           # PostgreSQL 18, ClickHouse 26.8, Keycloak 26.8 + roller, migration, CH şeması, demo verisi
scripts/dev-stack.sh down      # durdur (veri kalır);  scripts/dev-stack.sh down -v  → veriyi de sil
```

Betik idempotenttir: `keel bootstrap-roles`, `keel migrate apply`, `keel ch apply` ve `keel seed` komutlarını sırayla
çalıştırır; tekrar çalıştırıldığında var olan veriyi atlar. Keycloak realm'i (`deploy/keycloak/keel-realm.json`) yalnızca
yoksa içe aktarılır; realm dosyasını değiştirdiyseniz:
`docker compose -f deploy/docker-compose.yml up -d --force-recreate keycloak`.

## 3. API ve arayüzü çalıştırmak

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet run --project samples/Sample.Host     # API: http://localhost:5080
curl http://localhost:5080/health/ready                                          # şema modelle uyumluysa {"status":"ok"}

cd web && npm install && npm run dev                                             # UI: http://localhost:5173
```

UI, Keycloak'a PKCE ile yönlendirir (`keel-web` istemcisi). Ayarlar `web/apps/sample/.env` dosyasındadır
(`VITE_KEEL_API`, `VITE_OIDC_AUTHORITY`, `VITE_OIDC_CLIENT_ID`); değiştirmek için `.env.local` kullanın.

## 4. Demo kullanıcıları

Hepsinin şifresi **`keel`**. Kiracı A = `11111111-…`, B = `22222222-…`.

| Kullanıcı | Rol | Kiracı | Ne görür |
|---|---|---|---|
| admin | Administrator | A | Her şey (Cost sütunu dahil) |
| alice | Sales | A | Tüm ürünleri okur, yalnız kendi ürünlerini düzenler; Cost okunamaz; Customer ve PurchaseOrder (satırlarıyla) CRUD |
| sam | SalesRep | A | Yalnız kendi 10 ürünü; yeni ürün kendisine ait olmalı; Cost yok |
| victor | Viewer | A | Salt okunur; Cost ve telemetri yok |
| tina | TelemetryOperator | A | Device ve SensorReading (grafik, istatistik, ingest) |
| bob | Manager | B | Kiracı B'de her şey |

Tarayıcı olmadan denemek için geliştirici token'ı (yalnız Development ayarlarıyla çalışır):

```bash
export ASPNETCORE_ENVIRONMENT=Development
TOKEN=$(dotnet samples/Sample.Host/bin/Debug/net10.0/Sample.Host.dll keel dev-token \
  --user a0000000-0000-4000-8000-000000000006 --tenant 11111111-1111-1111-1111-111111111111 --roles SalesRep)
curl -s -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"take":5}' http://localhost:5080/api/data/Inventory.Product/query
```

## 5. Entity eklemek

1. Bir modül projesinde (örn. `samples/Sample.Inventory/Entities/`) `partial` bir sınıf yazın:

   ```csharp
   [Entity(DisplayMember = nameof(Name))]
   public sealed partial class Supplier
   {
       public Guid Id { get; set; }
       [StringLength(120)] public string Name { get; set; } = "";   // [MaxLength] değil: AOT'de IL2026 verir
       [Reference<Category>] public Guid? CategoryId { get; set; }
   }
   ```

   Derleyin; hatalar `KEEL0xx` derleme hatası olarak gelir.

   Ortak kolonlar için `[EntityBase]` bir taban sınıf yazın (tablosu yoktur, kolonlar türeyen her entity'nin tablosuna önce
   gelir, üye kimlikleri `{Modül}.{Entity}.{Üye}` kalır). Örnek: `AuditedEntity` → `Inspection`. Entity yalnızca `object`'ten ya da
   `[EntityBase]` sınıftan türeyebilir; aksi `KEEL024` hatasıdır (miras üyeler sessizce düşmez).
2. `samples/Sample.Security/SampleRoles.cs` içinde rollere izin verin, örn.
   `.Allow(Supplier.EntityId, Read | Write | Create | Navigate)`.
3. Migration (host dizininden; `keel migrate` `db/` dizinini çalışma dizinine göre çözer):

   ```bash
   cd samples/Sample.Host
   dotnet run --no-launch-profile -- keel migrate diff add_supplier
   dotnet run --no-launch-profile -- keel migrate apply
   ```

   Yıkıcı değişiklikler `--allow-destructive` ister. Kısayol: `KEEL_MIGRATION=add_supplier scripts/dev-stack.sh`.
4. TS istemcisini yeniden üretin ve commit edin: `cd web && npm run generate`. (Güncel değilse `GeneratedClientTests` kırılır.)
5. Host'u yeniden başlatın: navigasyon, liste, detay ve lookup kod yazmadan gelir.

## 6. İş mantığı, doğrulama ve aksiyonlar

- **Mantık:** `EntityLogic<Product>` sınıfı yazın (`OnCreated`, `OnSaving`, `OnSaved`, `OnDeleting` + `ctx.Veto(...)`,
  `Validate(obj, ValidateContext ctx)`; eski adı `ValidationContext`). Örnek: `samples/Sample.Inventory/Logic/ProductLogic.cs`. Üretici sınıfı manifest'e kaydeder. Mantığın
  değiştirdiği değerler yalnızca üye yazma kontrolünü aşar. Entity/nesne izinleri ve referans kontrolleri yine uygulanır.
- **Sunucu kodu:** `runtime.OpenSession(user)` ya da gerekçesiyle birlikte `runtime.CreateSystemSession(tenantId, "gerekçe")`
  kullanın. Sistem oturumunun gerekçesi loglanır.
- **Doğrulama:** Kullanılabilecek kurallar:
  - veri anotasyonları;
  - `[Unique(Message = "...")]`: `keel migrate diff` benzersiz index'i ekler;
  - `[RuleCriteria("{json}", Message = "...", Member = "...")]`;
  - `Validate`.

  Hata 400 döner, gövde `errors: { "Price": ["..."], "": ["..."] }` şeklindedir ve detay formunda alanın altında görünür.
- **Hesaplanan üye:** `[Calculated(nameof(Price), nameof(Cost))] public decimal Margin => Price - Cost;`. Yalnız okunur ve
  bağımlı üyelerden biri okunamıyorsa gizlenir.
- **Aksiyon:** `EntityActions<Product>` içinde `[Action]` metotları yazın (örnek: `Logic/ProductActions.cs`). Seçenekler:
  - `Selection`;
  - `TargetCriteria`;
  - `Confirmation`;
  - popup için `[ParametersObject]` sınıfı;
  - tek seçim için enum veya `Choices`.

  Uç nokta `POST /api/actions/Inventory.Product.Activate` ve gövde `{ "ids": [...], "parameters": {...} }` şeklindedir.
- **Rol:** `.DenyAction(Product.EntityId + ".AdjustPrice")`. Deny her zaman kazanır. `AllowAction` veri erişimi vermez.
  Arayüzde liste satırları onay kutusuyla seçilir (Shift+tık ile aralık, başlık kutusuyla yüklenen tüm satırlar) ve
  aksiyonlar ActionBar'da çalışır.
- **Durum makinesi:** `EntityStateMachine<PurchaseOrder, PurchaseOrderStatus>` sınıfında `Configure` içinde `Member`, `State`,
  `Transition(...).When(...).RequireReason()` tanımlanır (örnek: `Logic/PurchaseOrderStateMachine.cs`). Her geçiş
  `Inventory.PurchaseOrder.StateMachine.Status.Order` gibi bir aksiyondur. Durum alanı yalnız geçişlerle değişir; doğrudan yazmak
  için role `.AllowSetState()` verin. Gerekçe gövdedeki `"reason"` alanıyla gelir ve denetim izine yazılır.

- **İptal:** her mantık bağlamı `ctx.Aborted` (isteğin `CancellationToken`'ı) taşır; I/O çağrılarına geçirin
  (`ctx.Session.GetAsync<T>(id, forUpdate: true, ctx.Aborted)`). `OnSaved` hataları commit'i geri almaz: loglanır (event 21),
  `keel.logic.saved_failures` sayacına yazılır ve istek başarılı döner.
- **Zaman aşımı:** `Keel:Database:StatementTimeout` (varsayılan 30 sn) her işlemde `SET LOCAL statement_timeout` uygular; aşan
  sorgu 503 (`code: "timeout"`) döner.
- **Eşzamanlılık:** `GET` yanıtındaki `$version` değeri `If-Match` başlığıyla geri gönderilir (PATCH, DELETE, tek nesneli
  aksiyon, link/unlink). Kayıt bu arada değiştiyse 409 (`code: "concurrency"`) döner; arayüz "This record was changed by another
  user" uyarısını ve Reload düğmesini gösterir.

## 7. Koleksiyonlar (master-detail)

- **Bire-çok:** üst sınıfa `[Collection<StockMovement>(nameof(StockMovement.ProductId), Name = "Movements")]` yazın. Alt sınıfta
  `[Reference<Product>]` olmalıdır; üretici bunu derlemede doğrular (KEEL022).
- **Parça (aggregated):** `Aggregated = true` kullanın. Satırlar üst nesneyle aynı istekte kaydedilir:
  `"Lines": [{...}, {"Id": ..., ...}, {"Id": ..., "$delete": true}]`. Hata anahtarları `Lines[2].Quantity` biçimindedir. Ters
  referans `OnDelete = DeleteBehavior.Cascade` olmalıdır. Satır izinleri üst nesneden miras alınmaz:
  `.AllowAggregated(PurchaseOrder.Collections.Lines, CRUD)`.
- **Çoka-çok:** `[ManyToMany<Tag>(Name = "Tags")]` gizli bir bağ tablosu üretir (`keel migrate diff`). Bağlamak için
  `POST /api/data/{varlık}/{id}/collections/Tags/link`, kaldırmak için `/unlink` kullanılır; gövde `{"ids": [...]}`.
- **Silme davranışı:** `[Reference<Category>(OnDelete = DeleteBehavior.SetNull)]`. Seçenekler Restrict (varsayılan, 400),
  SetNull ve Cascade. Bağlı nesneler oturum üzerinden işlenir, yetkisiz bir bağlı nesne varsa 403 döner ve işlem geri alınır.
- **Sorgu:** `POST .../collections/{ad}/query` normal QueryRequest alır. Kriterler için
  `{"collection":"Movements","op":"any|all|count",...}` kullanılır (`Crit.Any/All/Count`).
- **Arayüz:** detay görünümünde koleksiyon başına sayılı bir sekme açılır. "New" düğmesi üst referansı doldurur; parçalar formun
  içinde satır içi tabloda düzenlenir.

## 8. Bir görünümü ezmek

- **Görünüm:** `web/apps/sample/src/overrides/<ViewId>.tsx`, örn. `Product.DetailView.tsx`. Default export, framework
  görünümünü `Default` prop'u olarak alır ve sarabilir (örnek: Cost okunabiliyorsa Margin % / Markup % "Pricing ratios" paneli ekler).
- **Editör:** C# üyesine `[Member(EditorAlias = "sku")]`, UI'da `registry.registerEditor({ alias: 'sku' }, SkuEditor)`.
- **Slot:** `registry.registerSlot('actionBar', CopyLinkAction, { entityId: EntityIds.Product })`; diğer slot'lar
  `listView.toolbar`, `detailView.header`, `shell.header`.

Kayıt dosyası: `web/apps/sample/src/registry.ts`.

### Görünüm modeli, Conditional Appearance ve kayıtlı görünümler

- **Yerleşim (C#):** `EntityViews<T>` türeten bir sınıf (örn. `samples/Sample.Inventory/Views/ProductViews.cs`) grup, sekme ve
  koleksiyon yerleşimini, liste sütunlarını ve sıralamayı tanımlar. `Detail("Quick", ...)` adlı bir görünüm ekler; arayüzde
  `?view=Quick` ile açılır. Hatalar (bilinmeyen üye, yinelenen id) açılışta tek bir istisnada listelenir.
- **Katmanlar:** kod → uygulama JSON'u (`options.AddViewLayer("views.app.json", json)`, örnek: `samples/Sample.Host/views.app.json`)
  → veritabanı (`keel.model_difference`: tenant / rol / kullanıcı). Katmanlar sadece yerleşimi değiştirir. Erişimi her zaman
  birleştirmeden sonra çalışan trimmer belirler. Uç noktalar: `GET|PUT|DELETE /api/views/{viewId}/layers/{tenant|role|user}`
  (tenant ve rol için yönetici gerekir) ve `GET /api/views/report` (uygulanamayan op'lar).
- **Conditional Appearance:** `[Appearance("LowStock", Criteria = "...", TargetItems = "Stock", BackColor = "red.light", Bold = true)]`.
  Yalnızca UI içindir, güvenlik **değildir**: sunucu Enabled/Visible'ı uygulamaz.
- **Kayıtlı görünümler:** liste araç çubuğundaki "View: …" menüsü sıralama, sütunlar, filtreler ve gruplamayı kaydeder
  (`keel.view_variant`; sahibine özel RLS). Yeni tablolar için `keel migrate diff` / `keel migrate apply` çalıştırın.

### Denetim izi, outbox ve dışa aktarma

- **Denetim:** entity'ye `[Audited]` ekleyin (`samples/Sample.Inventory/Entities/Product.cs`). Değişiklikler commit işleminde
  `keel.audit_log`'a yazılır ve detay görünümünde **History** sekmesi çıkar; okunamayan üyeler gösterilmez, `[Sensitive]` üyeler
  "value hidden" olarak görünür. Zinciri doğrulamak: `dotnet run --no-launch-profile -- keel audit verify --all-tenants`.
- **Outbox:** `builder.Services.AddKeelEventHandler(sp => new LowStockHandler(...))` (örnek: `samples/Sample.Inventory/Events/`).
  Dağıtıcı `ConnectionStrings:KeelDispatcher` ile çalışır (`keel bootstrap-roles` rolü oluşturur; şifre
  `Keel:Postgres:DispatcherPassword`). Bekleyen ve ölü satırlar: `keel outbox list --dead`.
- **Dışa aktarma:** liste araç çubuğundaki indirme düğmesi geçerli filtre, sıralama ve görünür sütunlarla CSV veya Excel indirir
  (`Keel:Export:MaxRows`, varsayılan 50000). Rol bazında kapatmak: `.DenyExport(Product.EntityId)`; geçmişi kapatmak: `.DenyHistory(...)`.
- Yeni tablolar için `keel bootstrap-roles` (yeni `keel_dispatcher` rolü), ardından `keel migrate apply` çalıştırın.
- **Canlı güncellemeler:** iki tarayıcı penceresi açın (ör. admin ve alice). Birinde bir ürünü kaydedin; diğerindeki liste
  yeniden yüklemeden güncellenir, kaydedilmemiş değişiklik içeren form ise "Bu kayıt başka biri tarafından değiştirildi." uyarısını
  gösterir. Üst çubuktaki yeşil nokta akışın bağlı olduğunu gösterir. Akış `GET /api/events` (SSE) üzerinden gelir ve hiçbir değer
  taşımaz; tek düğümlü kurulumlarda `Keel:Live:Transport=local`, kapatmak için `Keel:Live:Enabled=false`.

## 9. Testler

```bash
dotnet build Keel.slnx            # 0 uyarı beklenir (TreatWarningsAsErrors, AOT/trim analizörleri açık)
dotnet test Keel.slnx             # Docker gerekir (Testcontainers: postgres:18, clickhouse 26.8)
cd web && npm run build && npm test
cd web/apps/sample && npx playwright install chromium && npx playwright test   # yerel yığın açık olmalı
scripts/smoke.sh http://localhost:5080 dotnet samples/Sample.Host/bin/Debug/net10.0/Sample.Host.dll
```

Playwright, host'u (:5080) ve Vite'ı (:5173) kendisi başlatır, çalışanları yeniden kullanır. Telemetri E2E testleri son 30
günde veri ister; seed eskiyse veriyi sıfırlayıp yeniden seed edin (`scripts/dev-stack.sh down -v && scripts/dev-stack.sh`).

## 10. Native AOT yayını

```bash
scripts/aot-check.sh                  # osx-arm64 + linux-arm64 + linux-x64 (docker); IL2xxx/IL3xxx = 0 olmalı
scripts/aot-check.sh --skip-linux     # yalnız yerel hedef;  --skip-run: başlatma/smoke adımını atla
dotnet publish samples/Sample.Host -c Release -r osx-arm64 -o artifacts/aot-manual   # PublishAot projede açık
```

`aot-check.sh` çıktıları `artifacts/aot/` altına yazar (`summary.txt`: uyarı sayıları, ikili boyutları, soğuk başlangıç,
smoke sonucu). Native ikili ayarlarını yanındaki `appsettings*.json` dosyalarından okur.
