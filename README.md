<p align="center">
  <img src="src/UluBilge.Api/MCP/UluBilgePlugin/assets/icon.png" alt="UluBilge logosu" width="96">
</p>

# Ulu Bilge

**PostgreSQL verilerinize doğal dille soru sorun.**

UluBilge, ChatGPT ve Claude gibi Model Context Protocol (MCP) destekleyen yapay zekâ asistanlarını PostgreSQL verileriyle buluşturan, .NET 10 tabanlı açık kaynak bir REST API ve MCP sunucusudur.

Asistan veritabanının izin verilen şemasını keşfeder ve sorunuza uygun parametreli SQL hazırlar. UluBilge sorguyu doğrular, çalıştırır ve rapor sonucunu asistana iletir. Böylece farklı raporlama ihtiyaçları, her biri için ayrı bir endpoint geliştirmeden karşılanabilir.

Proje, Northwind örnek veritabanı üzerinde şema keşfi ve raporlama akışını gösterir.

**.NET 10 · ASP.NET Core · MCP · PostgreSQL · Npgsql · Dapper · CQRS**

[Web sitesi](https://ulubilge.uretimsistemi.com/) · [Hızlı başlangıç](#hızlı-başlangıç) · [MCP araçları](#mcp-araçları) · [Ubuntu için yayın dosyaları](#ubuntu-için-yayın-dosyaları) · [Testler](#testler) · [MIT lisansı](LICENSE.txt)

## Neler sunar?

- **Şemaya dayalı raporlama:** Asistan tablo ve view'leri, sütunları ve ilişkileri keşfederek soruya uygun sorguyu hazırlar.
- **Denetlenen SQL erişimi:** SqlParserCS'nin `PostgreSqlDialect` ayrıştırıcısı ile tek bir `SELECT` veya CTE sorgusu doğrulanır; izinli nesneler, fonksiyonlar, parametreler, satır sayısı, yanıt boyutu ve süre sınırları kontrol edilir. Sorgular salt okunur transaction içinde çalışır.
- **REST ve MCP için ortak iş mantığı:** Her iki erişim yolu aynı CQRS handler'larını, doğrulamayı ve Unit of Work yapısını kullanır.
- **OAuth ile bağlantı:** PKCE, dinamik istemci kaydı, rol ve kapsam kontrolleri, kısa ömürlü access token ve refresh token rotasyonu bulunur.
- **Geliştirici araçları:** Scalar/OpenAPI dokümantasyonu, MiniProfiler ile istek inceleme, NUnit testleri ve Bruno koleksiyonu içerir.
- **Türkçe ve İngilizce deneyim:** Web sitesi, OAuth ekranları ve örnek yemek menüsü iki dili destekler.

## Sorudan rapora

Asistanınıza şu tür sorular yöneltebilirsiniz:

> 1997 yılında kategori bazında indirim sonrası net satışları hesapla. Kargo bedelini dahil etme ve sonucu büyükten küçüğe sırala.

> Almanya'daki müşterileri şehirlerine göre grupla ve her şehirde kaç müşteri olduğunu göster.

Rapor akışı dört adımdan oluşur:

1. Kullanıcı, MCP istemcisi üzerinden giriş yapıp erişime izin verir.
2. Asistan, `get_database_schema` ile izin verilen şemayı ve sorgu sınırlarını alır.
3. Asistan, soruya uygun parametreli PostgreSQL sorgusunu `get_generic_report` aracına gönderir.
4. UluBilge sorguyu doğrular, PostgreSQL'de çalıştırır ve sonucu asistana döndürür.

Doğal dili yorumlayan ve SQL'i üreten model MCP istemcisinde çalışır. UluBilge içinde ayrıca bir LLM çalıştırılmaz.

## MCP araçları

Sunucu, Streamable HTTP üzerinden `/mcp` adresinde hizmet verir.

| Araç | Görevi |
| --- | --- |
| `get_database_schema` | İzinli tablo ve view'leri, sütunları, veri tiplerini, ilişkileri, şema sürümünü ve rapor sınırlarını getirir. |
| `get_generic_report` | Şemaya göre hazırlanmış parametreli SQL'i doğrulayıp çalıştırır; dinamik sütun ve satırlarla rapor döndürür. |
| `get_foods` | Günlük, haftalık veya aylık örnek öğle yemeği menüsünü Türkçe ya da İngilizce getirir. |

Menü aracıyla “Bugün öğle yemeğinde ne var?” veya “What is for lunch next week?” gibi sorular da sorulabilir. **Menüler örnek veridir; gerçek bir şirket menüsü kaynağı henüz bağlı değildir.**

## Hızlı başlangıç

.NET 10 SDK, Git ve erişebildiğiniz bir PostgreSQL sunucusu gerekir. Aşağıdaki Bash komutları Ubuntu'da depo kökünden çalıştırılır.

### 1. Projeyi alın

```bash
git clone https://github.com/ertugrulakdag/UluBilge.git
cd UluBilge
dotnet restore UluBilge.slnx
```

### 2. Veritabanı bağlantılarını ayarlayın

Uygulama veritabanının adı `Northwind`, sahibi `u_ulu_bilge` olabilir. Kullanıcı önceden oluşturulduktan sonra, henüz bulunmayan boş veritabanı PostgreSQL yöneticisiyle şöyle hazırlanır:

```bash
runuser -u postgres -- createdb --owner=u_ulu_bilge --encoding=UTF8 Northwind
runuser -u postgres -- psql -X -v ON_ERROR_STOP=1 -d Northwind \
  -c 'REVOKE ALL ON DATABASE "Northwind" FROM PUBLIC;'
```

Bu işlemleri tamamladıysanız doğrudan bağlantı ayarlarına geçin. Sunucuda doğrulama için:

```bash
psql -X -h 127.0.0.1 -p 5432 -U u_ulu_bilge -d Northwind -W \
  -c 'SELECT current_database(), current_user, inet_server_addr();'
```

Parola ve bağlantı bilgilerini ortam değişkenleriyle verin; `<parola>` alanını kendi değerinizle değiştirin:

```bash
export ConnectionStrings__ReadConnection='Host=127.0.0.1;Port=5432;Database=Northwind;Username=u_ulu_bilge;Password=<parola>;Application Name=UluBilge.Read;Timeout=15'
export ConnectionStrings__WriteConnection='Host=127.0.0.1;Port=5432;Database=Northwind;Username=u_ulu_bilge;Password=<parola>;Application Name=UluBilge.Write;Timeout=15'
```

Bu değişkenler aynı terminalden başlatılan API ve migration işlemlerinde JSON ayarlarını geçersiz kılar. Servis olarak çalıştırırken değerleri servis ortamına veya secret store'a aktarın.

| Dosya | Ayarlanacak alanlar |
| --- | --- |
| [API ayarları](src/UluBilge.Api/appsettings.json) | `ConnectionStrings:ReadConnection` ve `ConnectionStrings:WriteConnection` |
| [Migration ayarları](src/UluBilge.Migration/appsettings.json) | `ConnectionStrings:WriteConnection` |

Bağlantılar Npgsql 10.0.4 kullanır. API'de sorgular okuma bağlantısını ve salt okunur transaction'ı, komutlar yazma bağlantısını kullanır. İlk kurulumda iki bağlantıda da aynı veritabanı sahibi kullanılabilir; yayın ortamındaki yetki ayrımı aşağıda açıklanmıştır.

### 3. Veritabanını hazırlayın

```bash
dotnet build UluBilge.slnx -c Release
dotnet run --project src/UluBilge.Migration -c Release --no-build
```

Migration, depoyla gelen Northwind örnek verilerini, tablo/view/fonksiyonları ve kullanıcı, token, OAuth istemci tablolarını oluşturur. İlk kurulum için bu örneğe ayrılmış boş veritabanı gerekir. Scriptler mevcut tabloları silmez; uygulanan dosyalar `public.__migrationshistory` içinde tutulur ve sonraki çalıştırmalarda atlanır. Her migration dosyası kendi transaction'ı içinde uygulanır. API başlarken migration otomatik çalıştırılmaz.

**Mevcut SQL Server verileri otomatik taşınmaz.** Scriptler depodaki örnek veriyi yükler; mevcut siparişleri, kullanıcıları, tokenları veya OAuth istemci kayıtlarını SQL Server'dan kopyalamaz. Bu kayıtlar korunacaksa ayrıca dışa aktarma ve PostgreSQL'e veri aktarımı yapılmalıdır.

Yerel deneme hesabı `admin / admin` olarak oluşturulur. Yayına geçmeden önce bu hesabın parolasını değiştirin.

Nesneler `public` şemasında, küçük harfli adlarla oluşturulur: `public.orders`, `public.products`, `public.order_details` gibi. Tarihsel Northwind tarihleri `timestamp without time zone`, kimlik doğrulama zamanları UTC `timestamp with time zone` olarak saklanır. Raporlarda şema aracının döndürdüğü adları ve PostgreSQL sözdizimini kullanın:

```sql
SELECT customerid, companyname
FROM public.customers
WHERE country = @Country
ORDER BY companyname
LIMIT 10;
```

### 4. API'yi başlatın

```bash
dotnet run --project src/UluBilge.Api -c Release --no-build --launch-profile http
```

| Adres | Açıklama |
| --- | --- |
| [localhost:5156](http://localhost:5156/) | Web sitesi |
| [localhost:5156/docs](http://localhost:5156/docs) | Scalar API dokümantasyonu |
| [localhost:5156/openapi/v1.json](http://localhost:5156/openapi/v1.json) | OpenAPI belgesi |
| `http://localhost:5156/mcp` | MCP bağlantı adresi |

`http` profili Development ortamını kullanır. Scalar ve OpenAPI yalnızca Development ortamında açıktır. API açılırken rapor şeması veritabanından yüklenir; bu yüzden PostgreSQL bağlantısı hazır olmalıdır.

## MCP istemcisine bağlanma

MCP istemcinizde sunucu adresi olarak yerel geliştirmede `http://localhost:5156/mcp`, yayın ortamında `https://<sunucu-adresiniz>/mcp` kullanın. OAuth akışında UluBilge hesabınızla giriş yapıp erişime izin verin.

Bulutta çalışan istemciler için erişilebilir bir HTTPS adresi gerekir. `OAuth:ServerUrl` ayarına bu adresin kökünü yazın; `/mcp` eklemeyin. Ortam değişkeni karşılığı `OAuth__ServerUrl` olur.

## Mimari

REST controller'ları ve MCP araçları aynı uygulama katmanına bağlanır:

```mermaid
flowchart LR
    Client["REST istemcisi"] --> API["Controller'lar"]
    Assistant["MCP istemcisi"] --> MCP["MCP araçları"]
    API --> App["CQRS handler'ları"]
    MCP --> App
    App --> Data["Dapper / Unit of Work"]
    Data --> SQL[("PostgreSQL / Npgsql")]
```

| Proje | Sorumluluk |
| --- | --- |
| `UluBilge.Api` | REST endpoint'leri, MCP araçları, OAuth, web sayfaları ve OpenAPI |
| `UluBilge.App` | Command/query handler'ları, doğrulama, kimlik doğrulama ve işlem akışı |
| `UluBilge.Data` | Npgsql bağlantıları, Dapper repository'leri, Unit of Work, şema keşfi ve SqlParserCS 0.6.5 ile SQL denetimi |
| `UluBilge.Core` | Entity'ler, ortak modeller ve CQRS sözleşmeleri |
| `UluBilge.Migration` | PostgreSQL kurulum scriptleri ve migration geçmişi |

Proje bağımlılıkları `Api → App → Data → Core` yönündedir. Handler ve repository kayıtları Scrutor ile otomatik yapılır; bağlantı ve transaction yönetimi decorator'larla uygulanır.

## Ubuntu için yayın dosyaları

Ubuntu 26.04 x64 sunucusu için yayın dosyalarını hazırlayın:

```bash
dotnet publish src/UluBilge.Api/UluBilge.Api.csproj -c Release -r linux-x64 --self-contained false -o artifacts/publish/api
dotnet publish src/UluBilge.Migration/UluBilge.Migration.csproj -c Release -r linux-x64 --self-contained false -o artifacts/publish/migration
```

`--self-contained false`, sunucuda .NET 10 ASP.NET Core Runtime bulunmasını gerektirir. ARM64 sunucu için `linux-arm64` kullanın. Publish komutları yalnızca dosyaları üretir; Nginx veya çalışan serviste değişiklik yapmaz.

- **Ortam ve bağlantı:** API servisini `ASPNETCORE_ENVIRONMENT=Production` ile çalıştırın; yukarıdaki bağlantı değişkenlerini servis ortamında tanımlayın. Migration'ı veritabanının sahibiyle, API'yi gerekli uygulama yetkileriyle çalıştırın.
- **Adres ve anahtar:** HTTPS adresinizi `OAuth__ServerUrl` ile, kendi JWT imzalama anahtarınızı `Jwt__SigningKeyBase64` ortam değişkeni veya secret store üzerinden tanımlayın.
- **Nginx ve HTTPS:** Nginx reverse proxy, HTTPS ve güvenilen proxy başlıklarının uygulamada işlenmesi dağıtım sırasında birlikte yapılandırılmalıdır. Production ortamı HTTPS ister; yalnızca publish almak proxy kurulumunu tamamlamaz.
- **Veritabanı yetkileri:** `ReadConnection` için ayrı bir rol kullanın ve yalnızca uygulamanın okuduğu tablo/view'lerde `SELECT` yetkisi verin. Salt okunur transaction uygulama düzeyindeki ek kontroldür; PostgreSQL rol yetkilerini ayrıca sınırlandırın. Generic raporların kullanıcı/token/OAuth tablolarını görmesi şema filtreleriyle engellenir.
- **Derleme:** Release derlemesi kullanın. Debug derlemelerinde `RoleAuthorize` kullanılan REST endpoint'lerinde kimlik ve rol kontrolleri atlanır; MCP erişim kontrolleri her derlemede uygulanır.
- **Tanılama erişimi:** `/mini-profile/results-index` mevcut yapılandırmada Production dahil giriş gerektirmeden açılır. İstek ve yanıt ayrıntıları maskelenmeden kaydedildiğinden bu yolu yayın ortamınızda erişim kontrolüyle sınırlandırın.

## Testler

Veritabanı entegrasyon testleri geçici PostgreSQL veritabanları oluşturur ve test sonunda siler. `ULUBILGE_TEST_CONNECTION` bağlantısındaki test rolünün `postgres` veritabanına bağlanabilmesi ve `CREATEDB` yetkisi bulunması gerekir. Uygulamanın yayın hesabına bu yetkiyi vermek yerine ayrı bir test rolü kullanın:

```bash
export ULUBILGE_TEST_CONNECTION='Host=127.0.0.1;Port=5432;Database=postgres;Username=<test_kullanicisi>;Password=<test_parolasi>;Pooling=false'
export ULUBILGE_TEST_URL='http://localhost:5156'
dotnet test test/UluBilge.Test/UluBilge.Test.csproj -c Release --no-build
```

HTTP testleri ayrıca çalışan API ister; önce API'yi ayrı bir terminalde yukarıdaki `http` profiliyle başlatın. `ULUBILGE_TEST_URL` bu API'nin adresidir. Giriş hesabı varsayılan olarak `admin / admin` olur; `ULUBILGE_TEST_USERNAME` ve `ULUBILGE_TEST_PASSWORD` ile değiştirilebilir. HTTP testleri API üzerinden kayıt ekleyip silebildiği ve token oluşturduğu için API'yi de ayrı bir test veritabanına bağlayın.

## Katkı ve lisans

Hata bildirimleri ve geliştirme önerileri için issue, katkılarınız için pull request açabilirsiniz.

**Geliştirici:** [Ertuğrul Akdağ](https://github.com/ertugrulakdag) · **Lisans:** [MIT](LICENSE.txt)
