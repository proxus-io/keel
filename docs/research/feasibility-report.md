# Keel — Fizibilite Raporu

**Tarih:** 2026-12-04 · **Konu:** XAF felsefesinde, reflection kullanmayan, Native AOT ile yayınlanabilen, model güdümlü bir
.NET 10 / C# 14 uygulama çatısı (çalışma adı **Keel**) ve onun React arayüzü.

**Bu rapor üç dosyadan oluşur** (her biri 500 satırın altında):

| Dosya | Bölümler |
|---|---|
| bu dosya | 1 Yönetici özeti · 2 XAF analizi · 3 Dünya örnekleri · 4 .NET 10 / C# 14 / AOT gerçekliği · 5 Mimari kararlar (ADR) |
| [feasibility-report-sprint1.md](feasibility-report-sprint1.md) | 6 Sprint-1'de ne inşa edildi · 7 Kanıtlar (testler, AOT, benchmark, ölçek) |
| [feasibility-report-risks.md](feasibility-report-risks.md) | 8 Bilinen sınırlar ve açık riskler · 9 Yol haritası ve karar kapıları · 10 Kaynakça |

**Yöntem ve kaynaklar:**
- Araştırma iş akışı: 6 araştırma konusu (XAF, alternatif çatılar, AOT backend, veri katmanı, frontend, güvenlik/platform),
  2 bağımsız doğrulama (fact-check) ve 1 eksiklik/risk eleştirisi. Doğrulamada düzeltilen iddiaların **düzeltilmiş** hâli
  kullanıldı; birincil kaynaktan doğrulanamayanlar "doğrulanamadı" diye işaretlendi.
- Onaylı plan (Sprint-1 "walking skeleton"), Sprint-1'in aşama notları, [bench/RESULTS.md](../../bench/RESULTS.md) ve depodaki kod.
- Etiketler: **[D]** kaynakla doğrulanmış, **[O]** olası (ikincil kaynak/arama özeti), **[Ç]** bizim çıkarımımız/değerlendirmemiz,
  **[Ö]** bu depoda ölçülmüş/gözlenmiş.
- Sürüm ve tarihler 2026-12-04 itibarıyladır; karar anında NuGet/npm'de yeniden kontrol edilmelidir.

---

## 1. Yönetici özeti

### 1.1 Karar

**Mümkün — ama "XAF'ın tamamı" olarak değil, odaklı bir "XAF çekirdeği" olarak.** Sprint-1 en riskli teknik
varsayımları gerçek kodla, uçtan uca kanıtladı **[Ö]**. Bundan sonraki belirsizlik teknik olmaktan çok tasarım (katmanlı
model) ve sahiplik (çatıyı uzun vadede kim taşıyacak) belirsizliğidir.

| | Kapsam |
|---|---|
| **Sprint-1'de var** | C# entity → şema, API, metadata; List/Detail/Lookup görünümleri; navigasyon; tip/üye/nesne RBAC; çok kiracılık (RLS + ClickHouse row policy); telemetri listesi, grafik ve istatistik; migration; TS istemci üretimi; görünüm/editör/slot ezme |
| **Faz 2–4'te yapılabilir** | Katmanlı model diff'leri, Controller/Action modeli, Conditional Appearance, validation paritesi, audit trail, BFF, export, i18n, telemetri rollup'ları, XAF göç araçları |
| **Kapsam dışı (ertele veya hazır al)** | Rapor/dashboard/workflow tasarımcıları, runtime model editörü, scheduler. Bunlar XAF'ta 15+ yıllık iştir; Grafana/Temporal gibi hazır araçlar önerilir **[Ç]** |

Eleştiri adımının değerlendirmesine göre 4–6 kıdemli mühendisle ilk üretim uygulaması yaklaşık 12–18 ay sürer **[Ç]**.
Sprint-1 bu tahmini doğrulamaz veya çürütmez; yalnızca teknik temelin tuttuğunu gösterir.

### 1.2 Ne kanıtlandı (Sprint-1, hepsi bu depoda ölçüldü) [Ö]

| Varsayım | Kanıt |
|---|---|
| Reflection'sız üretici zinciri yeterli | 3 modül ayrı assembly'lerde, derleme anında tek `KeelModules.All` kaydında birleşiyor. 300 entity'lik sentetik modelde tüm üreticiler 216 ms; sıcak temiz derleme 2,64 s |
| Sıfır uyarıyla AOT | osx-arm64, linux-arm64, linux-x64 hedeflerinde IL2xxx/IL3xxx = **0**; host ikilisi 18,9 / 20,3 / 19,7 MB |
| AOT'nin işletme kazancı | Soğuk başlangıç (ilk `/health` 200) ~70 ms vs JIT ~170 ms; başlangıç RSS 39 MB vs 99 MB |
| Kriter AST → güvenli SQL | 527/527 .NET testi; sızıntı süiti; 2.940 rastgele kriter + Unicode diferansiyeli (çağıran başına 1.371 kriter) SQL ile bellek içi değerlendirici arasında **0 uyuşmazlık** |
| Ölçekte gecikme | 1M PostgreSQL satırında liste ilk sayfa p95 0,76 ms (AOT) / 1,63 ms (JIT); 100M ClickHouse satırında 24 saat ilk sayfa p95 4,27 / 4,51 ms |
| Metadata'dan React UI | List/Detail/Lookup/Telemetri ekranları kod yazmadan; Playwright 17/17; axe ciddi/kritik ihlal yok; tarayıcıda 50.000 satırda 48 DOM satırı |

**Kanıtlanmayanlar:** katmanlı model diff'leri, audit, action/controller modeli, BFF, 10M satırlık PostgreSQL, gerçek bir
XAF modülünün taşınması, 1.000 entity'de IDE deneyimi ve üretim operasyonu (yedek, gözlemlenebilirlik, yükseltme).

### 1.3 En büyük 5 risk (Sprint-1 sonrası güncel sıralama) [Ç]

| # | Risk | Sprint-1'de ne öğrendik | Azaltma |
|---|---|---|---|
| 1 | **Sorgu/güvenlik derleyicisinin doğruluğu** (veri sızıntısı) | Diferansiyel testler gerçek hatalar buldu: DateTime alt-mikrosaniye farkı (9 uyuşmazlık), Unicode büyük/küçük harf ve sıralama farkı (eski davranışa dönünce 27–30 ve 18 uyuşmazlık). Aşama incelemeleri de FK üzerinden varlık kahini ve kapsam dışı INSERT açıklarını buldu. Hepsi düzeltildi; ama bu sınıf hata sürecek | Diferansiyel testleri her özellikle büyütmek; yeni sorgu yüzeyi (export, audit diff, action) sızıntı süitine girmeden açılmaz |
| 2 | **Kapsam ve sahiplik** | Çatı, SQL derleyicisi, migration differ'ı, ClickHouse istemcisi ve UI runtime'ı bizim ürünümüz oldu | Kalıcı ekip, dokümantasyon, sürüm politikası; kapsam kapısı (§9) |
| 3 | **Katmanlı model / özelleştirme tasarımı** | Henüz yapılmadı. Bugünkü ezme mekanizması derleme zamanı (`overrides/<ViewId>.tsx`) | Faz 2'nin ilk işi; XAF pilot modülüyle doğrulanır |
| 4 | **Üretici merkezli geliştirici deneyimi** | 300 entity'de her düzenleme ~50–60 ms üretici maliyeti (p95 < 200 ms), entity sayısıyla doğrusal; AOT/trim analizörü modül derlemesinin ~%40'ı | Dönüşümü hafifletmek, modülleri bölmek; 1.000 entity'de ölçmek |
| 5 | **AOT ekosistem vergisi** | Kendi istemcilerimizi yazdık (ClickHouse HTTP/RowBinary, OpenAPI, TS). Yan etkiler: `[MaxLength]` IL2026 veriyor, RDG interceptor kullandığı için kapalı, kurulu .NET 10.0.0 runtime'ı bir güvenlik açığı taşıyor, Verify 33.x ücretli lisansa geçti | Her yeni paket AOT canary'den geçer; az bağımlılık; sürümler tam pinli |

### 1.4 Öneri

1. **Faz 2'ye geç**, ama ilk kapı olarak (a) katmanlı model tasarımını ve (b) gerçek bir XAF modülünün (5–15 entity) taşınmasını koy.
2. **"AOT-capable" kuralını koru** (reflection yok, IL uyarısı sıfır), ama servis başına AOT/JIT seçimi yap: ölçümlerde
   veritabanının belirlediği çağrılarda JIT ile AOT gürültü sınırında; AOT'nin kazancı başlangıç, bellek ve ucuz çağrılarda
   istek başına yük (§7.5).
3. Kalan açık riskleri (§8) Faz 2 backlog'una bağla; özellikle update yeniden kontrolünün okuma kapsamını da denetlemesi ve
   ClickHouse sorgu yüzeyinin diferansiyel testi.

---

## 2. XAF analizi

### 2.1 Güncel durum (Aralık 2026)

- Son kararlı sürüm **26.1.7** (2026-12-04), **26.2.2-beta** 2026-11-23'te çıktı; v26.1 paketleri net8.0, net9.0 ve net10.0
  hedefliyor **[D]** ([NuGet](https://www.nuget.org/packages/DevExpress.ExpressApp.MultiTenancy/)).
- v26.2 yol haritası: asgari sürüm .NET 10, .NET 11/EF Core 11 desteği, Web API şablonu Minimal API'ye geçiyor, AI modülü
  üretime hazır, XAFML XML şeması geliyor, Blazor runtime Model Editor 2027'ye ertelendi. **AOT, trimming, reflection
  azaltma veya source generator'dan söz edilmiyor** **[D]**
  ([v26.2 roadmap](https://community.devexpress.com/Blogs/xaf/archive/2026/08/24/xaf-cross-platform-net-app-ui-and-web-api-service-year-end-roadmap-v26-2.aspx)).
- v26.1 yol haritası ölçeklenebilirliği "önümüzdeki birkaç ana sürümün temel odağı" ilan ediyor ve yük altında belleği
  azaltmak için Application Model değişiklikleri planlıyor **[D]**
  ([v26.1 roadmap](https://community.devexpress.com/Blogs/xaf/archive/2026/03/03/xaf-cross-platform-net-app-ui-and-web-api-service-june-2026-roadmap-v26-1.aspx)).
- ASP.NET Core AOT tablosu Blazor Server, MVC, OData ve Session'ı "Not supported" sayıyor **[D]**
  ([MS Learn](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/native-aot?view=aspnetcore-10.0)). XAF Blazor,
  Blazor Server'a; XAF Web API Service, OData'ya dayanır. Dolayısıyla **XAF yapısal olarak AOT ile yayınlanamaz** **[Ç]**.
  DevExpress'in aksini söyleyen bir beyanı bulunamadı.

### 2.2 Belgelenmiş acı noktaları

| Konu | Bulgu | Güven |
|---|---|---|
| Stateful UI | Blazor Server her sekme için bir circuit tutar; kopan circuit'ler varsayılan 3 dakika bellekte kalır ([MS Learn](https://learn.microsoft.com/en-us/aspnet/core/blazor/host-and-deploy/server/memory-management?view=aspnetcore-10.0)) | [D] |
| Oturum başına bellek | Oturum başına 10–20 MB planlanması; tek sunucuda yüzlerce/binlerce eşzamanlı istemci için XAF Blazor'ın "önerilemediği" ([deployment](https://docs.devexpress.com/eXpressAppFramework/403362/deployment/asp-net-core-blazor/deployment-recommendations-net-core)) | [O] — sayfa 403 döndü, arama özetinden |
| Yüksek yük | "v26.1'de high-load desteği üretime hazır değil, en erken v26.2"; v25.2'nin kilit çekişmesi yüzünden ~200 kullanıcıda takıldığı ([release notes](https://docs.devexpress.com/eXpressAppFramework/405329/what-is-new/latest-release-notes)) | doğrulanamadı (403); v26.2 roadmap dolaylı destekliyor |
| Ölçek örneği | 2022 AKS denemesi: 2 düğümde en fazla 20 pod ile ~300 eşzamanlı kullanıcı; "XAF web uygulamaları yüksek yük için tasarlanmadı, stateful'dur" ([blog](https://community.devexpress.com/Blogs/xaf/archive/2022/09/06/deploy-and-scale-an-xaf-blazor-server-app-use-azure-kubernetes-service-to-serve-hundreds-of-users.aspx)) | [D] |
| Başlangıç | Reflection ile tip keşfi + model üretimi + XAFML parse; ModelCache ve keşif ayarları bu yüzden var; bir müşteride 20 s → 10 s ([KB T731177](https://supportcenter.devexpress.com/ticket/details/t731177)) | [O] |
| XAFML birleştirme | Model diff'leri kaynak kontrolünde zor birleşiyor; DB kaydı varsa dosya diff'i yok sayılıyor ([model difference storages](https://docs.devexpress.com/eXpressAppFramework/113697/ui-construction/application-model/model-difference-storages)) | [O] |
| Test edilebilirlik | DevExpress standart yaklaşımı "ağır ve karmaşık" buluyor; XafApplication + ITypesInfo mock'u, sanal olmayan metotlar ([KB T848996](https://supportcenter.devexpress.com/ticket/details/t848996)) | [O] |
| Özel editör | Blazor'da Component Model + Adapter + Property Editor; v24.1'de kırıcı değişiklik ([T1230710](https://supportcenter.devexpress.com/ticket/details/t1230710)) | [O] |
| ORM kilidi | XPO "bakım modunda", geliştirici bulmak zor, ORM'ler arası geçiş kolay değil ([EF Core vs XPO](https://docs.devexpress.com/eXpressAppFramework/404186/why-we-recommend-ef-core-over-xpo)) | [O] |
| Audit maliyeti | Audit kayıtlarının kaydı "ciddi zaman alabilir" ([Audit Trail](https://docs.devexpress.com/eXpressAppFramework/112782/data-security-and-safety/audit-trail-module-overview)) | [O] |
| Konumlandırma | "XAF acemiler için değil"; özel kontrollerle kazanç az; Universal abonelik $2.299,99 ([newcomers](https://www.devexpress.com/products/net/application_framework/xaf-considerations-for-newcomers.xml)) | [D] |

### 2.3 Korunacak kavramlar ve Keel'deki karşılıkları

| XAF kavramı | Keel karşılığı | Sprint-1 durumu |
|---|---|---|
| Types Info (metadata) | Derleme anında üretilen değişmez `ModelRegistry` / `EntityDescriptor` | Var |
| Modüller ve bağımlılıklar | `[assembly: KeelModule("X", DependsOn = …)]`, host üreticisi bağımlılık sırasıyla birleştirir | Var |
| ListView / DetailView / Lookup | Metadata'dan React görünümleri; `listView`/`detailView` kimlikleri | Var (DashboardView yok) |
| PropertyEditor seçimi | Editör kaydı: alias → referans → veri tipi | Var |
| Tip/üye/nesne güvenliği, policy'ler, deny-wins | `RoleDefinition` (DenyAll/ReadOnlyAll/AllowAll), kriterler SQL'e derlenir | Var |
| Navigation | `meta.navigation`, gruplar; Navigate + Read gerekir | Var |
| Application Model katmanları | Planlanan JSON diff katmanları (ADR-10) | **Yok** — Faz 2 |
| Controller / Action (Simple, Popup, SingleChoice, Parametrized) | Bugün: ActionBar + `actionBar` slotu | Kısmi — Faz 2 |
| Validation context'leri, Conditional Appearance | Bugün: metadata'dan zod (required, uzunluk, aralık, ölçek) | Kısmi — Faz 2 |
| Audit Trail | Planlanan aynı-transaction audit (ADR-11) | **Yok** — Faz 3 |
| Multi-Tenancy | Satır başına `tenant_id` + RLS (XAF'ın kiracı başına veritabanı modelinden farklı) | Var |

### 2.4 Kaçınılacak tasarım hataları ve Keel'in yanıtı

| XAF'taki sorun | Keel'in yaklaşımı |
|---|---|
| Çalışma anında reflection ile Types Info | Roslyn artımlı üreticileri; çalışma anında reflection yok, AOT analizörleri her derlemede açık |
| Her başlangıçta XAFML parse | Metadata derlenmiş; `/api/meta` rol kümesi başına önbellekli, ETag + 304 |
| Stateful sunucu UI | Stateless JSON API + SPA; yatay ölçek için oturum durumu yok |
| Birleştirilemeyen XML diff'ler | Ezmeler sıradan TSX dosyaları; gelecekteki diff'ler kanonik JSON ve stable ID ile (ADR-10) |
| Test edilemeyen `XafApplication` | Saf kütüphaneler: derleyici, güvenlik motoru ve değerlendirici host olmadan test edilir (Runtime 215 test) |
| Ağır özel editör kalıbı | Editör = tek bir React bileşeni + `registerEditor` |
| ORM'e kilitlenme | ORM yok; üretilen descriptor + kendi SQL derleyicisi + Npgsql |

---

## 3. Dünya örnekleri ve çıkarılan dersler

İncelenen sistemler üç gruba ayrılıyor: **(1) bir kez üret, sonra sahiplen**, **(2) modeli standart koda derle**, **(3)
metadata'yı çalışma anında yorumla**. Jmix ve XAF melezdir.

| Sistem | Model yaklaşımı | Özelleştirme | Güvenlik | Keel için ders |
|---|---|---|---|---|
| **Jmix 3.0** (30 Haz 2026; Spring Boot 4, Vaadin 25.1) | Entity kod; "Runtime View Templates" liste/detay görünümlerini başlangıçta anotasyonlardan üretir ([blog](https://www.jmix.io/blog/jmix-3-0-is-released/)) | `extends` ile kimliğe göre eşlenen XML descriptor ([extension](https://docs.jmix.io/jmix/modularity/extension.html)) | JPQL politikası DB'de, predicate politikası bellekte; ikisini birden tanımlamak öneriliyor ([row-level](https://docs.jmix.io/jmix/security/row-level-roles.html)) | SQL predicate + bellek içi değerlendirici ikilisi → Keel'in derleyici + `CriteriaEvaluator` tasarımı |
| **ABP 10** (2025-11-18, .NET 10) | Suite ile kod üretimi | Taban sınıf yeniden üretilir, `*.Extended.cs` korunur; React sayfalarında kanca yok, yeniden üretim üzerine yazar ([Suite](https://abp.io/docs/latest/suite/customizing-the-generated-code)) | Modül entity extension'ları runtime metadata ile ([object extensions](https://abp.io/docs/latest/framework/fundamentals/object-extensions)) | Dosya içi işaretler kırılgan; üretilen ve elle yazılan dosya ayrılmalı. Castle/Autofac proxy'leri AOT'ye engel [O] |
| **Dataverse** | Formlar ve görünümler veri satırları (FormXml, FetchXml) | Bileşen başına katmanlar: system → managed → tek unmanaged; yalnızca app/form/sitemap birleşir, diğerleri "top wins" ([layers](https://learn.microsoft.com/en-us/power-platform/alm/solution-layers-alm)) | Sütun güvenlik profilleri; korunan sütun admin'e bile kapalı ([column security](https://learn.microsoft.com/sv-se/power-apps/developer/data-platform/column-level-security)) | Katman birleştirme kuralı az sayıda bileşen tipine sınırlanmalı |
| **Frappe** | DocType JSON tek doğruluk kaynağı; tablo, form, liste aynı tanımdan ([customize](https://docs.frappe.io/framework/user/en/basics/doctypes/customize.md)) | Custom Field + Property Setter kayıtları, taban DocType'a dokunmadan | Perm level'lar + `permission_query_conditions` liste sorgularına SQL ekler ([permissions](https://docs.frappe.io/framework-git/security/permission-model)) | Özelleştirme = tabana karşı veri olarak delta; güvenlik koşulu sorguya enjekte |
| **Odoo 19** | XML `arch`, kalıtımla çözülür | `inherit_id`, extension/primary modu, xpath konumları, öncelik sırası ([views](https://www.odoo.com/documentation/19.0/developer/reference/user_interface/view_records.html)); frontend'de registry + `patch()` ([patching](https://www.odoo.com/documentation/19.0/developer/reference/frontend/patching_code.html)) | — | XPath kalıtımı güçlü ama kırılgan; registry önce, patch son çare |
| **Salesforce** | Çalışma anı motoru tüm bileşenleri metadata'dan üretir ([multi-tenant](https://developer.salesforce.com/wiki/multi_tenant_architecture)) | Dynamic Forms görünürlük kuralları | `WITH USER_MODE`: FLS WHERE dahil her yerde ([user mode](https://developer.salesforce.com/docs/atlas.en-us.apexcode.meta/apexcode/apex_classes_enforce_usermode.htm)) | Görünmeyen alan filtrede de kullanılamamalı → Keel'in "bilinmeyen alanla aynı 400" kuralı |
| **Mendix 11** | Yorumlayıcı runtime (.mda); yorumlamayı codegen round-trip sorununa çözüm olarak sunuyor ([runtime](https://docs.mendix.com/refguide/runtime/)) | React pluggable widget'lar | — | UI'yi yorumlamak AOT'ye maliyet getirmez; tarayıcıda yorumla |
| **OutSystems** | Yorumlayıcı yok, standart .NET üretir ([architecture](https://www.outsystems.com/evaluation-guide/architecture-of-generated-apps/)) | O11'de "detach" | — | Derlenmiş çıktı performans verir, ama özelleştirme platform içinde kalmalı |
| **Directus 11** | Veritabanını yansıtır | Uygulama uzantıları: interface/display/layout/panel ([extensions](https://directus.com/docs/guides/extensions/overview)) | Rollerden bağımsız, eklemeli policy'ler | Adlandırılmış genişletme noktaları (slot) iyi çalışır |
| **Hasura DDN** | HML metadata derleme anında doğrulanır | — | ModelPermissions (satır) ve TypePermissions (alan) sorgu planına derlenir ([permissions](https://hasura.io/docs/3.0/auth/permissions/model-permissions)) | Bildirimsel predicate → sorgu planı; Keel'in modeline en yakın örnek |
| **PostgREST 13 / Supabase** | Şema introspection + şema önbelleği ([schema cache](https://postgrest.org/en/stable/schema_cache.html)) | — | RLS | Bayat önbellek sık hata; Keel metadata'yı derler ve şema sapmasını `/health/ready` ile denetler |
| **react-admin / Refine** | Guesser/Inferencer API yanıtından JSX tahmin eder, konsola kopyalanmak üzere yazar ([ListGuesser](https://marmelab.com/react-admin/ListGuesser.html)) | Eject | Refine `accessControlProvider` kendi başına hiçbir şeyi zorlamaz ([docs](https://refine.dev/core/docs/authorization/access-control-provider/)) | "Üret, sonra sahiplen" üretim için değil; yetki UI'da değil sunucuda zorlanmalı |
| **Wasp / Amplication / Radzen** | Wasp TS spec'i React/Node uygulamasına derliyor ([blog](https://wasp.sh/blog/2026/06/15/wasp-typescript-spec)); Radzen partial class + kancalar ([docs](https://www.radzen.com/blazor-studio/documentation/databases)) | — | — | Amplication 2025'te bakım moduna geçti [O]: codegen platformlarının ömrü riski |

**Çıkarılan dersler [Ç]:**

1. **"Her şey otomatik" ile "her şey ezilebilir" birlikte ancak şu dört özellikle sağlanıyor:** model sorgulanabilir bir
   artefakttır; görünümler veridir; ezmeler tabana karşı deltadır; çizim, adlandırılmış slot'ları olan bir bileşen kaydından geçer.
2. **Kod üretip düzenletme (codegen-then-edit) round-trip sorununa takılıyor.** Yalnızca üreticinin bir dosyaya,
   geliştiricinin başka bir dosyaya sahip olduğu düzende yaşıyor (generation gap). Keel'de üretilen `*.g.ts` ve `*.g.cs`
   dosyalarına dokunulmaz; ezmeler ayrı dosyalardadır.
3. **Sunucuda derle, tarayıcıda yorumla.** AOT yalnızca .NET sürecini kısıtlar; UI'yi metadata'dan yorumlamak bedava.
   Kural: *metadata yorumla: evet; tip yorumla: hayır*.
4. **Satır güvenliği sorguya derlenmeli, bellek içi kontrol ikinci savunma olmalı** (Jmix, Hasura, Frappe, Cerbos
   `PlanResources` ([docs](https://docs.cerbos.dev/cerbos/latest/recipes/filtering-resources))). ReBAC (OpenFGA) sayfalı ve
   sıralı listelere doğrudan predicate veremez ([search with permissions](https://openfga.dev/docs/interacting/search-with-permissions)).
5. **İncelenen .NET model güdümlü çatıların (ABP, XAF, Serenity, Radzen) hiçbiri kendini Native AOT'ye hazır sunmuyor** [O]. Alan boş.

---

## 4. .NET 10 / C# 14 / AOT gerçekliği

### 4.1 Platform

- **.NET 10 LTS**, 10 Kasım 2028'e kadar destekli **[D]** ([duyuru](https://devblogs.microsoft.com/dotnet/announcing-dotnet-10/)).
- **.NET 11 (STS) ve C# 15** 2026-11-10'da çıktı; .NET 8 ve 9'un desteği aynı gün bitti **[D]**
  ([InfoQ](https://infoq.com/news/2026/11/dotnet-11-release)).
- **C# 14:** extension member'lar, `field` anahtar sözcüğü, partial constructor/event, null-conditional atama vb. **[D]**
  ([MS Learn](https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-14)). Keel bunları şimdilik zorunlu kılmıyor;
  üretilen kod `partial` sınıflara üye ekliyor.

### 4.2 Ne hazır, ne değil

| Bileşen | AOT durumu | Kaynak | Keel kararı |
|---|---|---|---|
| Minimal API | **Kısmi**; RDG interceptor kullanır | [AOT tablosu](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/native-aot?view=aspnetcore-10.0) [D] | Uç noktalar doğrudan `RequestDelegate`; RDG kapalı |
| JWT bearer, HealthChecks, CORS, RateLimiting, OutputCaching | Destekli | aynı [D] | JWT bearer kullanılıyor |
| MVC, OData, Blazor Server, Session, SPA, cookie/OIDC ("Other Authentication") | **Desteklenmiyor** (10/11/12 için aynı tablo, güncelleme 2026-12-03) | aynı [D] | Kullanılmıyor; SPA doğrudan Keycloak'a PKCE ile gider, BFF ileride JIT |
| ASP.NET Core Identity | Değil: `AddIdentity` `RequiresUnreferencedCode` taşır | [source.dot.net](https://source.dot.net/Microsoft.AspNetCore.Identity/IdentityServiceCollectionExtensions.cs.html) [D] | Harici IdP (Keycloak) |
| EF Core NativeAOT + precompiled query | "highly experimental… not yet suited for production use" (2026-06-24); dinamik sorgu yok | [MS Learn](https://learn.microsoft.com/en-us/ef/core/performance/nativeaot-and-precompiled-queries) [D] | EF Core yok |
| EF Core `Migrate()` | `RequiresDynamicCode` | [API](https://learn.microsoft.com/en-us/dotnet/api/microsoft.entityframeworkcore.relationaldatabasefacadeextensions.migrate?view=efcore-9.0) [D] | Kendi migration differ'ı + JIT komutları |
| Npgsql | 8.0'dan beri AOT/trim uyumlu (`NpgsqlSlimDataSourceBuilder`); POCO JSON eşlemesi değil | [8.0 notları](https://www.npgsql.org/doc/release-notes/8.0.html), [10.0 notları](https://www.npgsql.org/doc/release-notes/10.0.html) [D] | Npgsql 11.0.0, slim builder, JSON DOM |
| SignalR | Kısmi: yalnız JSON protokolü, strongly-typed hub yok; aspnetcore#56179 büyük ölçüde 9.0'da kapandı, struct IAsyncEnumerable hub **parametresi** hâlâ desteklenmiyor | [9.0 notları](https://learn.microsoft.com/en-us/aspnet/core/release-notes/aspnetcore-9.0?view=aspnetcore-9.0) [D, düzeltilmiş] | Gerekirse SSE (`TypedResults.ServerSentEvents`, .NET 10) |
| Microsoft.AspNetCore.OpenApi | .NET 9'dan beri AOT uyumlu; .NET 10'da OpenAPI 3.1; .NET 11'de 3.2 + Microsoft.OpenApi 3.x (yine kırıcı) | [10.0 notları](https://learn.microsoft.com/en-us/aspnet/core/release-notes/aspnetcore-10.0?view=aspnetcore-10.0), [11 kırıcı değişiklik](https://learn.microsoft.com/aspnet/core/breaking-changes/11/microsoft-openapi-3x) [D] | OpenAPI 3.1 JSON'u `Utf8JsonWriter` ile kendimiz yazıyoruz; nesne modeli churn'ünden bağımsız |
| Interceptor'lar | Roslyn deposu "9.0.2xx'ten beri stabil" diyor; MS Learn (2026-12-03) ve EF dokümanı hâlâ "experimental" | [Roslyn](https://github.com/dotnet/roslyn/blob/main/docs/features/interceptors.md), [MS Learn](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/compiler-messages/source-generator-errors) [D] | Çekirdekte yok (ADR-4) |
| Source generator çıktısı | Yalnız C# eklenebilir; C# dışı çıktı isteği roslyn#49935 açık | [roslyn#49935](https://github.com/dotnet/roslyn/issues/49935) [D] | TS/DDL/OpenAPI `keel emit` komutlarıyla (ADR-5) |
| Config binder / `[OptionsValidator]` üreticileri | Reflection'sız | [MS Learn](https://learn.microsoft.com/en-us/dotnet/core/extensions/options-validation-generator) [D] | Keel ayarlarını elle okuyor (`KeelOptions.ReadFrom`) |

### 4.3 Paket ekosistemi (doğrulamada düzeltilmiş sürümler)

| Paket | Durum (2026-12-04) | Not |
|---|---|---|
| Dapper.AOT | 1.1.0 (2026-09-11, net10.0); issue #148 (eski `InterceptsLocation` biçimi, CS9270) hâlâ açık ([releases](https://github.com/DapperLib/DapperAOT/releases)) [D] | Kullanılmıyor |
| ClickHouse.Driver | 1.7.0 (2026-12-03); AOT/trim beyanı yok; POCO yolları AOT altında yorumlanan expression tree ([NuGet](https://www.nuget.org/packages/ClickHouse.Driver)) [D] | Kendi HTTP + RowBinary istemcimiz |
| Npgsql | 11.0.0 (2026-11-20, net10.0); deneysel multiplexing kaldırıldı ([notlar](https://www.npgsql.org/doc/release-notes/11.0.html)) [D] | Pooling + batch kullanılıyor |
| EF Core / Npgsql EF 11 | 11.0.0 yalnızca net11.0 [D] | .NET 10'da 10.x'te kalınmalı |
| Quartz.NET | 4.9.2 (2026-12-02); 8 paket `IsAotCompatible` ([AOT](https://www.quartz-scheduler.net/documentation/quartz-4.x/how-tos/trimming-and-native-aot.html)) [D] | İş zamanlayıcı ihtiyacında aday |
| TickerQ | 11.x yalnız net11.0; .NET 10 için 10.6.0 ([NuGet](https://www.nuget.org/packages/TickerQ)) [D] | Aday (10.x) |
| OpenIddict | 7.10.1; ~3 haftada 4 GHSA (biri file:// URI RCE) ([releases](https://github.com/openiddict/openiddict-core/releases)) [D] | Gömülü IdP yerine Keycloak |
| Keycloak | 26.8.x, Apache-2.0 ([downloads](https://www.keycloak.org/downloads)) [D]; Zitadel v3'ten beri AGPL-3.0 ([blog](https://zitadel.com/blog/apache-to-agpl)) [D] | Keycloak 26.8 |

### 4.4 Bu depoda karşılaşılan AOT gerçekleri [Ö]

- `[MaxLength]` özniteliğinin constructor'ı IL2026 üretiyor; örnekler `[StringLength]` kullanıyor (üretici ikisini de okur).
- Request Delegate Generator interceptor'la çalıştığı için kapatıldı; delegate tabanlı bir `Map*` çağrısı derlemeyi IL2026/IL3050 ile kırar.
- SDK 10.0.100'ün getirdiği runtime/ILCompiler 10.0.0, GHSA-p3jp-9v83-76w9 (CVE-2026-111497, Brotli decoder) açığını taşıyor.
  NuGet audit (NU1903) restore'u durdurdu; uyarı bastırılmadı, `Directory.Build.targets` AOT runtime paketlerini 10.0.15'e
  yükseltiyor. JIT çalıştırmaları ve testler makinedeki 10.0.0 ile koşuyor (§8).
- 300 entity'de ILLink trim analizörü modül yeniden derlemesinin ~0,8 s'sini (~%40) alıyor; üreticiler değil (§7.6).

### 4.5 Bu durum kalıcı mı? [Ç]

- **Evet, orta vadede.** AOT uyumluluk tablosu 10.0, 11.0 ve 12.0 için aynı; cookie/OIDC, OData ve MVC için yol haritası sinyali
  yok. JIT BFF + AOT API topolojisi geçici değil, kalıcı varsayılmalı.
- EF Core'un yakalanan parametre düzeltmesi (efcore#35887) 12.0-preview1 kilometre taşında ([issue](https://github.com/dotnet/efcore/issues/35887))
  [D]; EF Core NativeAOT'nin EF 12'den (yaklaşık Kasım 2027, STS) önce deneysellikten çıkması beklenmemeli. **Kendi veri
  katmanımız bir geçiş çözümü değil, uzun vadeli bir taahhüttür.**
- Paket sağlayıcıları net11-only hatlara geçiyor; .NET 10 LTS'te kalmak 10.x hatlarına pinlenmek demek. .NET 10 desteği
  Kasım 2028'de bittiği için .NET 12 LTS'e geçiş planlanmalı.

---

## 5. Mimari kararlar (ADR'ler)

Numaralar onaylı plandaki ADR'lerdir. "Durum" Sprint-1 sonundaki gerçek durumdur.

| # | Karar | Gerekçe | Durum |
|---|---|---|---|
| ADR-1 | **"AOT-capable" değişmezdir:** reflection yok, IL2xxx/IL3xxx sıfır, `TreatWarningsAsErrors`, uyarı bastırma yok. Servis başına AOT/R2R/JIT seçilir | Microsoft AOT kazancını boyut, başlangıç ve bellek olarak tanımlıyor, throughput iddiası yok [D]; JIT servisler aynı kodu paylaşabilsin | **Uygulandı.** `scripts/aot-check.sh` üç hedefte 0 uyarı |
| ADR-2 | **Modeli derle, görünümleri yorumla:** sunucu tarafı derleme anında üretilir, UI tarayıcıda metadata'dan çizilir | §3 ders 2–3 | **Uygulandı** (diff katmanları hariç) |
| ADR-3 | **AOT süreçte EF Core yok:** kriter AST → beyaz listeli, parametreli SQL; Npgsql slim | §4.2 | **Uygulandı.** `SqlCompiler` (PG + CH lehçeleri). Plandaki binary COPY writer'ları yazılmadı |
| ADR-4 | **Interceptor yok;** üretilmiş kayıtlar, partial üyeler | Resmî durum tutarsız (§4.2) | **Uygulandı;** ek olarak RDG de kapalı |
| ADR-5 | **C# dışı çıktılar CLI ile** (TS, DDL, OpenAPI, model JSON) | Üreticiler yalnız C# ekler | **Uygulandı, farklı biçimde:** ayrı `Keel.Cli`/`Keel.Model` yerine `Keel.Tooling` komutları host içinde, derlenmiş `ModelRegistry`'den çalışır (`dotnet Sample.Host.dll keel emit ts …`) |
| ADR-6 | **Kimlik:** AOT API yalnız JWT bearer; harici IdP Keycloak; SPA oturumu ileride JIT BFF ile | Cookie/OIDC AOT'de yok; OpenIddict yama yükü | **Uygulandı;** Sprint-1'de SPA PKCE ile, BFF Faz 3 |
| ADR-7 | **Yetkilendirme:** süreç içi RBAC+ABAC, XAF semantiği, kriterler SQL'e; aynı kriterin bellek içi değerlendiricisi ikinci kontrol | Liste görünümünde veri yüklemeden filtre | **Uygulandı;** insert kapsam kontrolü, update yeniden kontrolü, referans okunabilirlik kontrolü dahil |
| ADR-8 | **Çok kiracılık:** `tenant_id` + RLS (ENABLE + FORCE), sahip olmayan ve BYPASSRLS'siz uygulama rolü, transaction başına `set_config(…, true)`; CH'de `tenant_id` ORDER BY başında + row policy | Basit eşitlik politikaları hızlı | **Uygulandı;** CH row policy kısıtlı `keel_host` kullanıcısıyla |
| ADR-9 | **UI yığını (tamamı açık kaynak):** React 19 + Compiler, Vite, TanStack Router/Query/Table/Virtual, Mantine 9, react-hook-form + zod | AG Grid Enterprise/MUI X Pro ücretli; AG Grid her front-end geliştiriciye lisans ister [D] | **Uygulandı;** Orval yerine kendi `keel emit ts` üreticimiz |
| ADR-10 | **Katmanlı model:** derlenmiş taban + JSON diff katmanları (module → app → tenant → role → user), stable ID, tipli operasyonlar; diff güvenliği/depolamayı değiştiremez | Dataverse, Odoo, Frappe dersleri | **Yapılmadı** — Faz 2 |
| ADR-11 | **Audit:** aynı transaction'da, append-only, partition'lı, hash-chain'li tablo; outbox ile CH'ye | PG'de system-versioned temporal tablo yok; PG19 da FOR PORTION OF getirmedi [D] | **Yapılmadı** — Faz 3 |
| ADR-12 | **Telemetri:** `[Telemetry]` → MergeTree DDL; RowBinary writer; zorunlu zaman aralığı; keyset | ClickHouse.Driver AOT beyanı yok | **Uygulandı;** rollup MV'leri yok (Faz 4) |
| ADR-13 | **Modüller derleme anında birleşir:** `[assembly: KeelModule]` + host üreticisi | AOT'de `Assembly.Load` eklentisi yok | **Uygulandı** (3 modül) |
| ADR-14 | **Gerçek zamanlı:** SSE; SignalR yalnız gerekirse | SignalR AOT'de kısmi | **Yapılmadı** — Faz 4 |
| ADR-15 | **AOT dışı işler** ayrı JIT servislerde (BFF, migrator, workflow, export) | Sıcak yol AOT kalır | **Kısmi:** `keel migrate` JIT komut olarak çalışır; diğerleri yok |

**Sprint-1 sırasında alınan ek kararlar:**

| Karar | Gerekçe ve kanıt |
|---|---|
| Metin sütunları `COLLATE "C"`; eşitlik ve sıralama code-point düzeninde; `contains/startsWith/endsWith` `lower(x COLLATE "pg_c_utf8") LIKE lower($n COLLATE "pg_c_utf8")`; .NET tarafında PostgreSQL 18.7'den alınmış katlama tablosu (`KeelText`) | SQL ile değerlendirici aynı sonucu vermeli. .NET'in kendi büyük/küçük harf dönüşümü 29 kod noktasında PostgreSQL'den farklı. Diferansiyel test eski davranışta 27–30 ve 18 uyuşmazlık buldu, yenisinde 0 [Ö] |
| Okunamayan ve olmayan referans aynı 400'ü alır; INSERT/UPDATE referans kontrolü aynı transaction'da | FK üzerinden varlık kahinini kapatır |
| Yeni nesne çağıranın kapsamında olmalı (aksi 403, geri alma) | Kapsam dışı nesne yaratmayı engeller |
| Görünen üyesi (display member) anahtar olmayan her entity için `(tenant_id, display, id)` indeksi üretilir | 1M satırda lookup açılışı 37,8 → 0,35 ms (JIT p50) [Ö] |
| Okunamayan üye filtre/sıralama/gruplama/aggregate'te bilinmeyen alanla birebir aynı 400 | Yan kanal kahinini kapatır (Salesforce USER_MODE dersi) |
| Keyset cursor'ları HMAC-SHA256 ile imzalı ve entity, filtre, sıralama ve kiracıya bağlı | Cursor kurcalama ve başka sorguda tekrar kullanım 400 |
| `/health/ready` şemayı derlenmiş modelle karşılaştırır (`Keel:Database:SchemaCheck`) | AOT uygulama şema değiştirmez, yalnız doğrular |
