# Keel — Fizibilite Raporu, Bölüm 6–7: Sprint-1 ve kanıtlar

[← Ana rapor (1–5)](feasibility-report.md) · [Bölüm 8–10: sınırlar, yol haritası, kaynakça →](feasibility-report-risks.md)

Bu bölümdeki her sayı bu depoda gözlendi. Kaynakları: Sprint-1 aşama notları, [bench/RESULTS.md](../../bench/RESULTS.md),
`bench/results/` altındaki ham çıktılar ve bu raporun yazıldığı gün yeniden koşulan `dotnet build`/`dotnet test`/`npm test`.

---

## 6. Sprint-1'de ne inşa edildi

### 6.1 Proje haritası

`src/` altında 104 C# dosyası (~11.100 satır), `web/packages/keel-react/src` altında ~3.550 satır TypeScript/TSX var.

| Yol | İçerik |
|---|---|
| `src/Keel.Abstractions` | Öznitelikler (`[Entity]`, `[Telemetry]`, `[Reference<T>]`, `[Member]`, `[KeelModule]`, `[KeelRoles]`), `EntityDescriptor`/`ModelRegistry`, kriter düğümleri (`Crit`), rol ve izin tipleri |
| `src/Keel.Generators` | 3 artımlı üretici: `EntityGenerator` (descriptor, `Fields`, `Read/Write` erişimcileri), `ModuleGenerator` (modül manifesti), `HostGenerator` (`KeelModules.All`); KEEL001–KEEL015 tanıları |
| `src/Keel.Runtime` | Kriter/sorgu JSON okuyucu-yazıcıları, `FieldResolver`, `SecurityEngine`, `SqlCompiler` (PostgreSQL ve ClickHouse lehçeleri), imzalı keyset cursor, `CriteriaEvaluator`, `KeelText` (metin kuralları), gövde okuyucu |
| `src/Keel.Data.Postgres` | Npgsql slim data source, executor (tenant `set_config` + komut tek batch'te), DDL + RLS üretimi, snapshot tabanlı migration differ ve runner, şema doğrulayıcı |
| `src/Keel.Data.ClickHouse` | HTTP istemci, RowBinary kodlayıcı, `TelemetryWriter` (tamponlu kanal), JSON ingest, MergeTree DDL, kiracı row policy |
| `src/Keel.AspNetCore` | `AddKeel()`, `MapKeel()`, `MapKeelHealth()`; JWT (Keycloak + geliştirici token'ı), ProblemDetails, `/api/meta` (rol kümesine göre kırpılmış, ETag) |
| `src/Keel.Tooling` | `keel emit ts` / `openapi` / `ddl`, `keel migrate diff` / `apply`, `keel ch apply`, `keel bootstrap-roles` |
| `samples/` | 3 modül: Inventory (Category, Product, Customer, Warehouse, StockMovement), Telemetry (Device, SensorReading), Security (6 rol); `Sample.Host` (AOT host, `keel seed`, `keel dev-token`) |
| `web/packages/keel-react` | Runtime kütüphanesi: istemci + React Query hook'ları, kabuk ve rotalar, registry, ListView, DetailView, LookupEditor, ActionBar, telemetri görünümleri |
| `web/apps/sample` | Vite uygulaması: Keycloak PKCE girişi, üretilmiş `keel.g.ts`, ezme/editör/slot örnekleri, Playwright testleri |
| `tests/` | Generators, Runtime, Data, AspNetCore, Integration (sızıntı + diferansiyel), `Keel.AotCanary` |
| `bench/`, `scripts/`, `deploy/` | Benchmark aracı ve sonuçları; `dev-stack.sh`, `smoke.sh`, `aot-check.sh`; docker compose (PG 18, CH 26.8, Keycloak 26.8) |

### 6.2 Uçtan uca akış

**Derleme anı.** `EntityGenerator` her `partial [Entity]`/`[Telemetry]` sınıfı için `Descriptor`, `EntityId`,
`Fields.*` sabitleri ve `Read(IValueSource)`/`Write(IValueSink)` erişimcilerini üretir; reflection yoktur. Modül
assembly'si bir manifest taşır; host'taki üretici referans verilen assembly'lerin özniteliklerini **sembollerden** okur ve
`Keel.Generated.KeelModules.All` listesini bağımlılık sırasıyla üretir.

**Araç anı (JIT).** Aynı host ikilisi `keel …` komutlarını çalıştırır: `bootstrap-roles` (`keel_owner`, `keel_app`
NOBYPASSRLS), `migrate diff` (snapshot karşılaştırması → SQL dosyası), `migrate apply` (danışma kilidi, checksum),
`ch apply` (MergeTree tabloları + kısıtlı `keel_host` kullanıcısı + row policy), `emit ts` (TS istemci + zod şemaları).

**Çalışma anı, bir liste isteği** (`POST /api/data/Inventory.Product/query`):

1. `KeelAuthentication` JWT'yi doğrular (Keycloak ya da geliştirici token'ı); `sub` ve `tenant_id` GUID değilse 401.
2. `SecurityEngine.For(roller)` rol kümesi için önbellekli `EffectivePermissions` döner; entity için `EntityPermissions`
   okuma/yazma/silme predicate'lerini ve üye izinlerini taşır.
3. `QueryRequestJson` gövdeyi okur: `{"filter":…, "sort":[…], "groupBy":…, "aggregates":[…], "take":100, "after":"…"}`.
   Bilinmeyen özellik, derinlik/boyut sınırı ihlali 400'dür.
4. `SqlCompiler` her alanı metadata beyaz listesinden çözer. Okunamayan alan, bilinmeyen alanla aynı mesajı alır. Sonra kiracı
   predicate'i, izin predicate'i ve kullanıcı filtresi tek bir parametreli SQL'de birleşir. Referanslar LEFT JOIN'dir ve hedefin
   okuma predicate'ini taşır. Örnek: SalesRep için her ifadede kiracı predicate'inin yanında `t.owner_id = $2` bulunur.
5. `PostgresExecutor` tek batch'te `set_config('app.tenant_id', …, true)` + ifadeyi çalıştırır. RLS (FORCE) ikinci savunma hattıdır.
6. Satırlar okuyucudan `Utf8JsonWriter`'a akar (`RowPageWriter`); `take+1`. satır varsa HMAC imzalı bir `next` cursor üretilir.

**UI.** `KeelProvider` `/api/meta`'yı kullanıcı başına ETag ile önbelleğe alır. Navigasyon, liste sütunları, filtreler ve
detay formu (zod) bu metadata'dan oluşur. Detay görünümü `GET` yanıtındaki `$canWrite`/`$canDelete` ile salt okunur
açılabilir; kaydetme yalnızca değişen alanları `PATCH` eder.

**Yazma yolu.** INSERT/UPDATE tek transaction'dır: kiracı ayarı → referans okunabilirlik kontrolü → `INSERT … RETURNING`
(veya UPDATE) → dönen satır `CriteriaEvaluator` ile yazma/okuma kapsamına karşı denetlenir. İhlal geri alınır ve 403 döner.
Sonuç sırası: 404 (satır yok) → 409/400 bütünlük → 400 okunamayan referans → 403 kapsam dışı.

### 6.3 Bir entity eklemek

```csharp
// samples/Sample.Inventory/Entities/Product.cs (kısaltılmış). Modül projesi Keel.Generators.props'u import eder
// ve [assembly: Keel.KeelModule("Inventory")] taşır.
[Entity(DisplayMember = nameof(Name))]
public sealed partial class Product
{
    public Guid Id { get; set; }                         // anahtar: Id adlı Guid (veya [Key])
    [StringLength(200)] public string Name { get; set; } = "";
    [StringLength(40)] [Member(EditorAlias = "sku")] public string Sku { get; set; } = "";
    [Range(0, 1_000_000)] public decimal Price { get; set; }
    public decimal Cost { get; set; }
    [Reference<Category>] public Guid? CategoryId { get; set; }
    [Member(Caption = "Owner")] public Guid OwnerId { get; set; }
    [Member(ReadOnly = true)] public DateTimeOffset UpdatedAt { get; set; }
}
```

Erişim bir `[KeelRoles]` metodunda verilir; tüm adlar üretilmiş sabitlerdir:

```csharp
RoleDefinition.Create(SalesRep, PermissionPolicy.DenyAllByDefault)
    .Allow(Product.EntityId, Create | Navigate)
    .AllowObjects(Product.EntityId, Crit.IsCurrentUser(Product.Fields.OwnerId), Read | Write)
    .DenyMembers(Product.EntityId, Read, Product.Fields.Cost)
    .Allow(Category.EntityId, Read | Navigate)
    .Build(),
```

Sonra migration ve TS istemcisi:

```bash
cd samples/Sample.Host
dotnet run --no-launch-profile -- keel migrate diff add_supplier   # db/migrations/<ts>_add_supplier.sql + snapshot.json
dotnet run --no-launch-profile -- keel migrate apply
cd ../../web && npm run generate                                    # keel.g.ts + keel.model.g.json
```

Hatalar derleme hatasıdır (örn. KEEL009: referans hedefi `[Entity]` değil). Telemetri sınıfları `[Reference]` kullanamaz
(ClickHouse PostgreSQL tablolarına JOIN yapamaz). Commit edilmiş `keel.g.ts` modelden geri kalırsa `GeneratedClientTests` kırılır.

### 6.4 Bir görünümü özelleştirmek

`web/apps/sample/src/overrides/<ViewId>.tsx` dosyası o kimlikli görünümü ezer; Vite `import.meta.glob` dosyaları derleme
anında toplar. Ezme, framework görünümünü `Default` olarak alır ve sarabilir:

```tsx
// overrides/Product.DetailView.tsx (kısaltılmış)
export default function ProductDetailView({ Default, ...props }: DetailViewProps & { Default: ComponentType<DetailViewProps> }) {
  const costReadable = props.entity.members.some((m) => m.name === ProductMeta.fields.Cost && m.canRead)
  return <Default {...props} renderExtra={costReadable ? (ctx) => <MarginPanel ctx={ctx} /> : undefined} />
}
```

```ts
// registry.ts
const registry = createDefaultRegistry()
  .registerEditor({ alias: 'sku' }, SkuEditor)                                   // [Member(EditorAlias = "sku")]
  .registerSlot('actionBar', CopyLinkAction, { entityId: EntityIds.Product })    // slot katkısı
registerViewOverrides(registry, import.meta.glob('./overrides/**/*.tsx', { eager: true }) as OverrideModules)
```

Slot'lar: `listView.toolbar`, `detailView.header`, `actionBar`, `shell.header`. Editör çözümü: alias → referans (lookup) → veri tipi.

### 6.5 Plandan sapmalar

- **RDG kullanılmadı** (interceptor kullanıyor); uç noktalar metadata güdümlü genel `RequestDelegate`'ler. Entity başına üretilmiş uç nokta yok.
- **`Keel.Model` (netstandard2.0) ve ayrı `Keel.Cli` yok:** üreticiler kendi eşitlenebilir modellerini kullanıyor, C# dışı
  çıktılar host içindeki `Keel.Tooling` komutlarıyla derlenmiş `ModelRegistry`'den üretiliyor.
- **Orval yerine kendi TS üreticimiz** (`keel emit ts`: DTO'lar, kimlik sabitleri, zod 4 şemaları); OpenAPI 3.1 ayrıca üretiliyor.
- **Verify.XunitV3 32.0.0'a pinli:** 33.x OSMF EULA'ya (bakım ücreti) geçti ve beyan olmadan derlemeyi durduruyor (§8).
- **TypeScript 7.0.2 ve TanStack Table v9.3.1** kullanıldı (planın varsaydığından yeni).
- Plandaki **binary COPY writer'ları** ve **yaklaşık count** yazılmadı.

---

## 7. Kanıtlar

### 7.1 Test sayıları

2026-12-04'te, bu rapor yazılırken yeniden koşuldu [Ö]:

| Komut / proje | Sonuç |
|---|---|
| `dotnet build Keel.slnx --no-incremental` | 0 uyarı, 0 hata (`TreatWarningsAsErrors`, AOT/trim analizörleri açık) |
| Keel.Generators.Tests | 47/47 (Verify snapshot'ları, KEEL001–015 tanıları, önbelleklenebilirlik) |
| Keel.Runtime.Tests | 215/215 (kriter JSON, golden SQL, izin matrisi, cursor kurcalama, değerlendirici doğruluk tabloları) |
| Keel.Data.Tests | 66/66 (gerçek postgres:18 ve clickhouse 26.8, Testcontainers; RLS, migration, RowBinary, kod noktası collation paritesi) |
| Keel.AspNetCore.Tests | 41/41 (`WebApplicationFactory`, auth, meta, OpenAPI sözleşmesi, TS güncelliği) |
| Keel.Integration.Tests | 158/158 (sızıntı süiti + diferansiyel) |
| **Toplam .NET** | **527/527**, 0 başarısız, 0 atlanan |
| `npm test` (web) | 44/44 (keel-react 37, sample 7) |
| Playwright (gerçek Keycloak girişleri, Chromium) | 17/17 — Aşama D'de; bu raporda yeniden koşulmadı |
| `scripts/smoke.sh` native ikiliye karşı | 53/53 — Aşama D'de |

### 7.2 Sızıntı süiti kapsamı

Gerçek `Sample.Host`, Testcontainers PG + CH üzerinde, gerçek `keel` komutlarıyla hazırlanmış veritabanında:

1. **Kiracı yalıtımı:** list, get, lookup, update, delete, groups.
2. **Üye güvenliği:** `Product.Cost` Sales/Viewer için list/get/lookup'ta yok; filtre (iç içe), sort, select, groupBy ve
   aggregate'te kullanımı bilinmeyen alanla **birebir aynı** 400.
3. **Nesne kriterleri:** yabancı ürüne PATCH, olmayan id ile aynı 404; sahipliği devretme 403 + geri alma; yalnız-nesne
   okuma rolü yalnızca kendi satırlarını görür (lookup dahil).
4. **Referans/lookup:** Category okuyamayan rol `Category.Name`'i hiç almaz; kısmen okunabilen kategoriler filtre, sort ve
   groupBy'da NULL gibi davranır.
5. **Gruplar ve sayımlar:** toplamlar, groupBy, sum/min/max/count yalnız okunabilir satırları içerir.
6. **Mass assignment:** bilinmeyen üye, `tenant_id` varyantları, path → 400; salt okunur üye → 403; update gövdesinde Id → 400.
7. **IDOR:** altı entity'de başka kiracının id'leri olmayan id ile aynı sonucu verir; başka kiracının kaydına referans "eksik referans" ile aynı.
8. **Telemetri:** zaman aralığı zorunlu (eksik/boş/ters 400; satır sorgusunda 31 günden fazlası 400); kiracı başına sayılar tam; rol 403'leri.
9. **RLS (keel_app ile doğrudan SQL):** ayarsız 0 satır; uyumsuz kiracıyla INSERT/UPDATE 42501; `row_security=off` reddedilir.
10. **Meta kırpma**, 11. **cursor kurcalama/tekrar**, 12. **token** (yok, bozuk, yanlış anahtar/audience, süresi dolmuş, `alg=none`) → 401.

Sonradan eklenenler (Aşama A ve D): kapsam dışı INSERT 403, FK varlık kahini, ClickHouse row policy (ayarsız kısıtlı kullanıcı
0 satır görür), NUL/eşlenmemiş surrogate → 400, NULL alanlı deny kuralları, telemetri ingest penceresi.

### 7.3 Diferansiyel test (SQL ↔ bellek içi değerlendirici)

| Deney | Hacim | Sonuç |
|---|---|---|
| Rastgele kriter ağaçları, 7 çağıran (admin, Sales, sahibe-özel, kısmi katalog, kategori-kör, Viewer) | 2.940 ağaç (~%15'i bilerek geçersiz; 400 mesajı da eşleşmeli) | 0 uyuşmazlık |
| Sıralı keyset sayfalama | 280 koşu, tam sıra karşılaştırması | 0 |
| Grup/aggregate | 280 sorgu | 0 |
| Yazma predicate'i (PATCH 200 ↔ 404) | 640 PATCH, 4 çağıran | 0 |
| Unicode (Türkçe, Almanca, aksanlı, Yunanca, Kiril, tam genişlik, emoji) | çağıran başına 1.371 kriter | 0 |
| Kod noktası katlama | her kod noktası sunucuya karşı; 1.460 eşleme (187 aralık) | 0 |

**Testin keskinliği:** OperandConverter düzeltmesinden önce aynı koşu 9 uyuşmazlık (DateTime alt-mikrosaniye) buldu.
Eski büyük/küçük harf eşleştirmesi ve eski sıralama tek tek geri getirildiğinde Unicode diferansiyeli 27–30 ve 18 uyuşmazlık
verdi; kod geri yüklendi. Sınır: diferansiyel yalnızca PostgreSQL'i kapsıyor (§8).

### 7.4 Native AOT

`scripts/aot-check.sh`, Aşama D (2026-12-04). IL2xxx/IL3xxx: üç hedefte host ve canary için **0**; canary 23/23.

| Hedef | Host ikilisi | Canary | Soğuk başlangıç (süreç → ilk `/health` 200) |
|---|---|---|---|
| osx-arm64 | 18,9 MB (19.807.320 B) | 4,9 MB | native 130 / 71 / 70 ms; JIT 217 / 177 / 178 ms; smoke 53, sonrasında RSS 45 MB |
| linux-arm64 (docker) | 20,3 MB (21.327.104 B) | 5,2 MB | konteyner içinde 69 / 29 / 33 ms |
| linux-x64 (docker, arm64'te emülasyon) | 19,7 MB (20.606.024 B) | 5,1 MB | 394 / 290 / 299 ms — **emülasyon, temsil edici değil** |

İlk native açılış macOS'un yeni ikiliyi denetlemesini içerir (~50 ms). Benchmark host'u (§7.5): RSS başlangıçta AOT
38–39 MB / JIT 99 MB, tepe 179–183 MB / 270–280 MB.

### 7.5 Benchmark: AOT vs JIT (1M ürün, 100M okuma)

Ortam: Apple M4 Max (14 çekirdek), 36 GB; PostgreSQL 18.7 imaj varsayılanları (shared_buffers 128 MB), ClickHouse 26.8;
istemci, host ve iki veritabanı aynı makinede. Çağrı başına 50 ısınma, c=1'de 300, c=16'da 800 istek; tüm koşularda 0 hata.
Süreler ms ([RESULTS §1](../../bench/RESULTS.md)).

**c=1, p50 / p95 / p99:**

| Çağıran | Çağrı | JIT | AOT |
|---|---|---|---|
| admin | liste ilk sayfa | 1,42 / 1,63 / 1,75 | 0,65 / 0,76 / 0,86 |
| admin | keyset sayfa 50 | 0,65 / 0,95 / 1,73 | 0,65 / 0,75 / 0,90 |
| admin | `contains` Name | 0,68 / 0,85 / 1,20 | 0,68 / 0,85 / 0,90 |
| admin | indekssiz sıralama (Price desc, 1M) | 86,22 / 90,74 / 94,09 | 87,91 / 93,11 / 96,40 |
| admin | group Status sum(Price) | 48,77 / 52,99 / 59,00 | 48,28 / 51,77 / 53,23 |
| admin | lookup açılış | 0,35 / 0,45 / 0,54 | 0,40 / 0,55 / 0,65 |
| admin | lookup arama | 3,13 / 4,54 / 5,60 | 3,27 / 4,24 / 4,93 |
| admin | get by id | 0,50 / 0,93 / 1,23 | 0,44 / 0,60 / 1,24 |
| admin | patch | 1,04 / 2,52 / 3,10 | 1,06 / 1,39 / 2,02 |
| admin | create | 2,26 / 4,48 / 21,64 | 1,15 / 1,52 / 2,02 |
| SalesRep | liste ilk sayfa | 0,81 / 1,00 / 1,42 | 0,79 / 0,92 / 1,00 |
| SalesRep | `contains` Name | 10,34 / 13,00 / 13,86 | 10,20 / 11,56 / 12,39 |
| SalesRep | lookup arama | 25,85 / 28,02 / 29,30 | 26,14 / 29,03 / 32,35 |
| admin | telemetri 1 saat, tek cihaz | 3,19 / 4,10 / 4,50 | 3,04 / 4,27 / 7,55 |
| admin | telemetri 24 saat, ilk sayfa | 3,41 / 4,51 / 6,46 | 3,53 / 4,27 / 4,88 |
| admin | telemetri 7 gün group avg | 95,38 / 100 / 104 | 94,46 / 99,68 / 102 |

**c=16, istek/s (JIT → AOT):** liste ilk sayfa 5.966 → 8.655; get 10.129 → 12.866; patch 3.445 → 5.935; create 3.200 → 5.308;
lookup açılış 12.331 → 12.739; indekssiz sıralama 41 → 42; telemetri 7 gün 15 → 15.

**Yorum:** ~1 ms'den uzun her çağrıda süreyi veritabanı belirliyor; JIT ve AOT gürültü sınırında. AOT'nin kazancı ucuz
çağrılardaki istek başına yük, başlangıç ve bellek. c=16'daki tavan veritabanı CPU'su.

**Güvenlik maliyeti (AOT, c=1, p50/p95, admin → SalesRep):** liste 0,65/0,76 → 0,79/0,92; get 0,44/0,60 → 0,42/0,61;
tam taramalarda SalesRep daha hızlı (sıralama 87,9/93,1 → 28,2/30,6), çünkü 1M yerine 40k satır işliyor. Gerçek maliyet
seçici bir filtreyle çarpıştığında çıkıyor: `contains` 0,68/0,85 → 10,2/11,6; lookup arama 3,27/4,24 → 26,1/29,0. Zorlanan
RLS planlarda **One-Time Filter** olarak görünüyor; satır başına maliyeti yok.

**İndeks kararı (önce → sonra, JIT p50, c=1):** display indeksi ile admin lookup açılış 37,79 → 0,35 ms, admin lookup arama
54,63 → 3,13 ms, SalesRep lookup açılış 26,30 → 0,71 ms; c=16 lookup açılış 88 → 12.331 istek/s. Bedel: hiçbir şey
eşleşmeyen arama what-if'te 55 → 150 ms. Sahip sütunu indeksi denendi, kazanç yok (`contains` 9,6 → 27,7 ms'ye kötüleşti).
Sıralama indeksi (Price) 107 → 0,38 ms veriyor ama otomatik değil; opt-in olarak öneriliyor.

**ClickHouse:** 7 günlük gruplama 36,7M satır (1,13 GiB) okuyarak 7,8M satırı topluyor (aylık partition). Kopya veride günlük
partition 86,6 → 34,4 ms; tarih öncelikli sıralama anahtarı 29,9 ms ama ilk sayfayı 4,3 → 6,3 ms'ye kötüleştiriyor. DDL
değiştirilmedi; öneri olarak kaydedildi.

**Yükleme:** 1M ürün 10,5 s (+ VACUUM ANALYZE 0,45 s); 100M okuma 6,5 s (+ OPTIMIZE FINAL 8,8 s), diskte 698,6 MiB.

### 7.6 Üretici ve derleme ölçeği: 300 sentetik entity

Tek modül, 300 entity, 7.399 satır, 402 yabancı anahtar; aynı analizörler ve paket sürümleri ([RESULTS §5](../../bench/RESULTS.md)).

| Ölçüm | Sonuç |
|---|---|
| Temiz derleme, derleme sunucuları kapalı / sıcak | 4,45 s / 2,64 s (0 uyarı) |
| Değişiklik yokken artımlı derleme | 631 / 642 / 631 ms |
| Bir entity'ye üye ekleme, artımlı derleme | 2,52 / 2,33 / 2,29 s |
| Derleyicinin raporladığı üretici süresi (modül) | EntityGenerator 171 ms, ModuleGenerator 27 ms; tümü 216 ms |
| AOT/trim analizörleri açık vs kapalı (modül yeniden derleme) | ~2,1 s vs ~1,3 s → ~0,8 s (~%40) |
| IDE tarzı (uzun yaşayan `GeneratorDriver`), bir entity düzenleme | medyan 57,7 ms, p95 170 ms |
| İlgisiz dosya düzenleme / değişiklik yok | 48,8 ms / 0,21 ms |
| Host'un AOT yayını | 15,1 s, IL2xxx/IL3xxx 0, 19,5 MB (entity başına kabaca 2,4 KB) |
| Native ikiliyle `keel emit ddl` | 107 ms, 300 tablo, 402 FK |

Sonuç: üreticiler derleme darboğazı değil; trim analizörü öyle. IDE'de her düzenleme tüm entity dönüşümünü yeniden koşuyor
(`ForAttributeWithMetadataName` davranışı); maliyet entity sayısıyla doğrusal.

### 7.7 UI ölçümleri

- Headless Chromium, telemetri, 30 günlük aralık: 10.000 satır (50 sayfa) 2,6 s'de yüklendi, kare medyanı 16,7 ms / p95 46 ms;
  50.000 satır (250 sayfa) 16,6 s (sayfa başına 67 ms), DOM'da hep 48 satır, kare medyanı 16,6 / p95 18 / en çok 48,7 ms,
  JS heap 307 MB.
- Kütüphane `dist/index.js` 98,42 kB (gzip 29,23 kB). En büyük üretim parçası Mantine: 918,51 kB (gzip 266,13 kB).
- axe: liste, detay (açık/koyu) ve telemetri ekranlarında ciddi veya kritik ihlal yok.
- E2E kapsamı: admin, alice, sam, victor, tina ile gerçek Keycloak girişleri; Cost sütunu yalnız admin'de; victor'da
  New/Save/Delete yok; sam tam 10 satır görüyor; PATCH gövdesi yalnızca değişen alan (`{Price:150}`); meta 304.

### 7.8 Bu kanıtlar neyi kanıtlamaz

- Mutlak sayılar tek dizüstü bilgisayara aittir; ayarlanmış bir sunucuda farklı çıkar. Karşılaştırmalar (JIT/AOT, önce/sonra,
  admin/SalesRep) asıl bulgudur. Her yapılandırmada tek koşu var; yazma kuyrukları (tails) aynı yapılandırmada bile 2 kata kadar oynuyor.
- JIT host makinedeki 10.0.0 runtime'ında, AOT host 10.0.15 paketleriyle çalıştı; aynı yama seviyesi değil.
- Ölçülmeyenler: linux host'ların benchmark'ı, Keycloak token'larıyla yük, 10M PostgreSQL satırı, UI'nin 1M satırlık veride
  davranışı, 1.000 entity.
