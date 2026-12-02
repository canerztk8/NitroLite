# NitroSense / Acer yığını — REA tam kapasite raporu (#3)

**Tarih:** 2026-11-26 · **Kapsam:** REA 6.10.1'in bu makinede (win32/x64) yapabildiği **her şey**; uygulama dosyaları **değiştirilmedi**
**Önceki raporlar:** [#1 uygulama içi analiz](NitroSense-5.0.1327-reverse-engineering.md) · [#2 servis ekosistemi + WMI + platform sınıflandırma](NitroSense-REA-2-servis-ekosistemi-ve-platform-analizi.md)
**Yöntem:** yalnız okuma; servis durdurulmadı, WMI metodu çağrılmadı, registry/WMI yazılmadı, hedef uygulama değiştirilmedi. Canlı CDP yalnız **pasif** okundu (`list-browser-targets`, tek `analyze-web-bundle`).

---

## 0. Özet

1. **REA'nın bu makinede 195 komutu var; 4 sağlayıcı kayıtlı.** Bunlardan decompile/disassembly ailesi (`decompile`, `decompile-all`, `function`, `inspect-native-load-image`, `inspect-native-instruction`, `inspect-native-api`, `inspect-native-data-type`) **kurulu bir analiz motoru olmadığı için çalışmıyor** — kanıt §2'de; çözüm tek bir ortam değişkeni.
2. **Çalışan her şey çalıştırıldı:** `analyze-javascript-application` + 11 `inspect-analysis-view` (önceki tur), bu turda `audit-release-exposure` ×4, `inspect-managed-members` ×2 (biri 21 MB çıktı), `inspect-managed-native-boundaries`, `inspect-go-binary`, `inspect-artifact` ×2, `compare-artifacts`, `list-browser-targets`, `analyze-web-bundle`, `inspect-byte-entropy` ×5, `inspect-pe-load-config` ×5, `inspect-signature` ×5 (PE'de yok), `inspect-binary-layout` ×5 (Linux-only), `inspect-native-initializers` ×5 (ELF/Mach-O only).
3. **En önemli yeni bulgu (yüksek önem):** `app.asar` içinde **RSA özel anahtarı** var — `assets/localhost.key` (1.679 B) ve kopyası `dist/main/assets/localhost.key`; yanında `localhost.crt`. Uygulama arayüzünü **`https://localhost:15150`** üzerinden bu anahtarla sunuyor [G].
4. **Uyumluluk açısından kritik:** uygulamanın kendi model kapısı `assets/SupportedModel.txt` içinde **15 model**; servis katmanı ise **42 model** `.ini` taşıyor. Yani "her uyumlu laptop" tanımı uygulama ile servis arasında **tutarsız** [G].
5. **AcerService.exe'nin kimliği çözüldü:** Go değil (`build_info: null`), PDB yolu `...\Temp\pkg.d7c6a10fb0263a69b4596321\node\out\Release\node.pdb` ve `D:\a\1\s\...` ⇒ **GitHub Actions'ta derlenmiş Node.js (SEA) paketi** [G].

---

## 1. REA yetenek envanteri (bu makinede)

`rea --help` → **195 komut**. `rea capabilities` → **4 sağlayıcı**:

| Sağlayıcı | Durum | Ne yapar |
|---|---|---|
| `rea-artifact-graph` | ✅ | `extract_artifact`, `inspect_artifact`, `decode_interface_builder`, `inspect_keyed_archive`, `trace_dylib_resolution` |
| `rea-dotnet-static` | ✅ | `inspect_managed_artifact`, `inspect_managed_members`, `inspect_managed_native_boundaries` |
| `sqlite` | ✅ | `inspect_sqlite_database` |
| `native-macos` | ❌ | macOS host gerektirir (bu makinede win32) |

Örtük (sağlayıcı listesinde görünmeyen ama çalışan) yerleşik katmanlar: PE okuyucu (`inspect-pe-imports/exports/certificates/resources/load-config`), `inspect-binary-hardening`, `inspect-byte-entropy`, `inspect-go-binary`, JavaScript uygulama grafiği (`analyze-javascript-application`), CDP tarayıcı gözlemi (`list-browser-targets`, `analyze-web-bundle`), `audit-release-exposure`, `compare-artifacts`.

### 1.1 Bu görev için kullanılabilir / kullanılamaz matrisi

| Yetenek | Durum | Kanıt |
|---|---|---|
| JS/Electron uygulama grafiği | ✅ | 6.696 dosya, 3.018.172 AST düğümü (rapor #2 §1.1) |
| PE import/export/imza/sertifika/kaynak/hardening | ✅ | 15 ikili |
| PE `load-config` (CFG, TLS, cookie) | ✅ | `notes/inspect-pe-load-config__*.json` |
| Byte entropy (packer/şifreleme tespiti) | ✅ | `notes/inspect-byte-entropy__*.json` |
| .NET üye/P-Invoke envanteri | ✅ | WinSW 21 MB, DataUpdate 290 KB |
| Arşiv envanteri + sürüm karşılaştırma | ✅ | 505 vs 503 giriş, `compare_artifacts` |
| Release exposure denetimi | ✅ | 4 hedef, 15 kontrol |
| Canlı sayfa (CDP) gözlemi | ✅ | Electron 22.3.27, tek sayfa |
| **Decompile / pseudocode** | ❌ | motor yok (§2) |
| **Disassembly / native-load-image** | ❌ | motor yok (§2) |
| `inspect-binary-layout` | ❌ | pwntools sağlayıcısı **Linux x64** ister |
| `inspect-native-initializers` | ❌ | yalnız ELF/Mach-O kabul ediyor |
| `inspect-signature` (PE) | ❌ | win32'de bu hedef için `capability_unavailable` |
| Android ailesi (`inspect-apk-*`, jadx) | ❌ | hedef yok + jadx kurulu değil |
| Firmware/UEFI ailesi | ❌ | hedef yok |
| `compare-application-versions` | ❌ | ikinci bir sürüm asar'ı yok |
| `evaluate-reconstruction-coverage` / `build-reconstruction-obligation-ledger` | ❌ | yeniden inşa (reconstruction) girdisi yok — bu proje için anlamsız |
| `inspect-sqlite-database` | ➖ | asar içinde `.db` bulunamadı |

---

## 2. Decompile turu neden yapılamadı — ve nasıl açılır

### 2.1 Kanıt [G]

`rea doctor` (16 kontrol): `hopper` ❌ (win32'de desteklenmiyor), `ghidra` ❌ (`GHIDRA_INSTALL_DIR is not set`), `ida-registration` ❌, `juna/kuna` ❌, `jadx` ❌. Java 25 kurulu (`C:\Program Files\Eclipse Adoptium\jdk-25.0.4.101-hotspot`), Ghidra yok.

`rea decompile AcerHardwareService.exe --procedure main`:

```text
code: provider_unavailable · operation: procedure_pseudo_code
candidates: ghidra, hopper, ida, kuna
  ghidra : not_configured — "Set GHIDRA_INSTALL_DIR to an extracted Ghidra 12.x (>=12.2) release directory."
  hopper : unsupported_host — "not supported on win32"
  ida    : not_configured — REA_IDA_MCP_CONFIG
  kuna   : not_configured + target_format_unsupported ("verified on ELF and thin Mach-O; pe is not admitted yet")
```

Aynı ret `inspect-native-load-image` için de döndü. ⇒ **Decompile bir eksiklik değil, kurulum eksikliği.**

### 2.2 Açmak için gereken (tek seferlik, kullanıcı kararı)

1. Ghidra **12.2+** indir, bir dizine çıkar (ör. `C:\tools\ghidra_12.2_PUBLIC`).
2. `setx GHIDRA_INSTALL_DIR "C:\tools\ghidra_12.2_PUBLIC"` (yeni kabuk gerekir).
3. `rea doctor` → `ghidra: healthy` görülmeli.
4. Sonra: `rea decompile <exe> --procedure <ad>` veya `rea decompile-all <exe> --output <dizin>`.

> Not: REA bu motoru **indirmez/kurmaz**; adım 1–2 kullanıcıya ait. Onay verilirse indirme+dizin hazırlığını ben yaparım, ancak bu bir sistem değişikliğidir ve ayrı izin ister.

### 2.3 Motor açıldığında ilk beş hedef ve her birinde aranacak tek soru

| Hedef | Aranacak | Neden |
|---|---|---|
| `AcerHardwareService.exe` | `SetGamingFanTable` çağrısı + 64-bit paketi kuran kod | Fan eğrisi tüm modellerde tek kod yoluyla yazılabilsin |
| `AcerSysHardwareService.exe` | `AcerGamingFunction` metot sarmalayıcıları + `DPS.ini` okuma | Yeni nesil (2026) sözleşme farkı |
| `AcerAgentService.exe` | PSSocket çerçeve ayrıştırıcısı (`{`/`}` sayacı), `AESkey/SupportAES` | Soket protokolünün bit düzeyi |
| `AcerECKeyboardController.dll` + `AcerECLightbarController.dll` | `HidD_SetFeature` tamponunu dolduran kod | EC feature rapor bayt şeması (batarya bandı, backlight) |
| `AcerLightingService.exe` | `Acer OpenRGB Client` paket üretimi | 40 RGB cihazı için tek istemci |

---

## 3. Bu turda çalıştırılan REA operasyonları (kanıt tablosu)

| # | Operasyon | Hedef | Sonuç | Kanıt / evidence_id |
|---|---|---|---|---|
| 1 | `audit-release-exposure` | `app.asar` | 15 kontrol: **1 yüksek, 1 orta, 2 düşük**, 8 bilinmeyen, 3 değerlendirilmedi | `notes/exposure-asar.json` · `ev_d587ad21…` |
| 2 | `audit-release-exposure` | `predatorservice…c634eb8e` | 1 düşük (PDB yolları) | `notes/exposure-predator.json` · `ev_ae9bfc91…` |
| 3 | `audit-release-exposure` | `sysmonitorservice…9a721f84\x64` | 1 düşük (PDB) | `notes/exposure-sysmon.json` · `ev_8ede282b…` |
| 4 | `audit-release-exposure` | `acerservicecomponent…c9ec0382` | 1 düşük — **GitHub Actions runner PDB yolu** | `notes/exposure-acerservice.json` · `ev_e58d3eec…` |
| 5 | `inspect-managed-members` | `AcerServiceWrapper.exe` | **21 MB** envanter: 780 TypeDef, 4.553 MethodDef, 1.884 Field, 1.750 MemberRef | `notes/winsw-members.json` · `ev_9352657c…` |
| 6 | `inspect-managed-native-boundaries` | `AcerServiceWrapper.exe` | **55 P/Invoke**, **119 native implementation**, .NET 4.0.30319 | `notes/winsw-boundaries.json` · `ev_1efd8162…` |
| 7 | `inspect-managed-members` | `DataUpdate.exe` (ADES) | .NET `DataUpdate 1.0.0.3020`: 6 tip, 26 metot, 18 alan, 98 member ref, 185 çağrı kenarı | `notes/dataupdate-members.json` · `ev_57fdcf0c…` |
| 8 | `inspect-go-binary` | `AcerService.exe` (43,1 MB) | **`build_info: null`** ⇒ Go değil | `notes/go-acerservice.json` · `ev_7d1da288…` |
| 9 | `inspect-artifact` | `main-0.483.0-92-prd.zip` | **505 giriş**, 496 düğüm, 505 kenar; `contentmanifest {"name":"aizone","version":"0.483.0"}` | `notes/ev-zip-483.json` · `ev_e9a9b7e6…` |
| 10 | `inspect-artifact` | `main-0.465.0-91-prd.zip` | **503 giriş** | `notes/ev-zip-465.json` · `ev_e81e5dae…` |
| 11 | `compare-artifacts` | 0.465 ↔ 0.483 | **494 aynı, 4 eklendi, 1 silindi, 8 değişti** | `notes/cmp-zips.json` · `ev_305a4bcf…` |
| 12 | `list-browser-targets` | canlı `127.0.0.1:9993` | Electron **22.3.27** / Chrome **108.0.5359.215**, **1 sayfa** | `notes/targets.json` · `ev_c35611bf…` |
| 13 | `analyze-web-bundle` | aynı canlı sayfa | 6 betik, 427.112 AST düğümü, webpack, **rota 0**, 28 çıkarım / 4 bilinmeyen | `notes/webbundle-live.json` · `ev_1ee19625…` |
| 14 | `inspect-byte-entropy` ×5 | 5 ikili | entropi 6,22–6,39; blok maksimumu 7,60–7,67 ⇒ **packer/şifreleme yok** | `notes/inspect-byte-entropy__*.json` |
| 15 | `inspect-pe-load-config` ×5 | 5 ikili | `guard_flags=256` (yalnız `CF_INSTRUMENTED`), **CFG fonksiyon tablosu 0**, security cookie var, TLS callback **2** (yalnız `AcerAgentService`) | `notes/inspect-pe-load-config__*.json` |
| 16 | `inspect-binary-layout` ×5 | 5 ikili | ❌ `pwntools` sağlayıcısı **Linux x64** ister | hata JSON'ları |
| 17 | `inspect-native-initializers` ×5 | 5 ikili | ❌ yalnız **ELF/Mach-O** | hata JSON'ları |
| 18 | `inspect-signature` ×5 | 5 ikili | ❌ PE için `capability_unavailable` (win32) | hata JSON'ları |
| 19 | `decompile` / `inspect-native-load-image` | 5+ ikili | ❌ motor yok (§2) | `doctor.json`, hata JSON'ları |

**PE sağlamlık tablosu [G]:**

| İkili | Entropy (dosya / max blok) | TLS callback | guard_flags | CFG fonksiyon | security cookie |
|---|---|---|---|---|---|
| `AcerHardwareService.exe` | 6,2165 / 7,608 | 0 | 256 [`CF_INSTRUMENTED`] | 0 | `0x14003e080` |
| `AcerAgentService.exe` | 6,3864 / 7,620 | **2** (`0x140073534`, `0x1400735ac`) | 256 | 0 | `0x1400a91c0` |
| `AcerLightingService.exe` | 6,3160 / 7,656 | 0 | 256 | 0 | `0x140039040` |
| `AcerSysHardwareService.exe` | 6,3044 / 7,671 | 0 | 256 | 0 | `0x140031080` |
| `SunrexUSBKeyboard.dll` | 6,2994 / 7,600 | 0 | 256 | 0 | `0x180014000` |

**Okuma [Ç]:** `CF_INSTRUMENTED` bayrağı set ama **CFG fonksiyon tablosu boş (0 kayıt)** ⇒ dolaylı çağrı koruması fiilen **etkin değil**; entropy 7,2 eşiğinin altında ⇒ paketlenmemiş/şifrelenmemiş, statik analize açık.

---

## 4. Yeni bulgular

### F1 — `app.asar` içinde RSA özel anahtarı (yüksek)
`assets/localhost.key` **1.679 B**, ilk satır `-----BEGIN RSA PRIVATE KEY-----`; kopyası `dist/main/assets/localhost.key`; yanında `assets/localhost.crt` (+ `dist/main/assets/localhost.crt`) **1.316 B**. REA bunu `text.credential_markers` kontrolünde **`exposed / high`** olarak işaretledi; ben asar başlığını okuyup içeriği doğrudan doğruladım. [G]

**Neden önemli:** uygulama arayüzünü `https://localhost:15150` üzerinden **bu anahtarla** sunuyor (F5). Anahtar her kurulumda aynı ⇒ aynı makinedeki herhangi bir süreç, arayüz bağlantısını taklit edebilir/şifre çözebilir; NitroSense'in "yerel HTTPS"i güvenlik sınırı değil, yalnız taşıma.

### F2 — Uygulama model kapısı 15 model, servis 42 model (uyumluluk çelişkisi)
`assets/SupportedModel.txt` (242 B, 15 satır): `Nitro AN16-41, AN16-51, AN17-41, AN17-51, AN17-71, ANV15-51, AN14-41, AN16-42, AN16-43, AN16-72, AN16-73, AN17-42, AN17-72, ANV14-61, ANV15-41, ANV16-41`. Servis paketinde ise **42 `.ini`** var (rapor #2 §5.2). Yani servis 42 modeli tanıyor, uygulama 15'ini listeliyor; `.ini`'lerde olup listede olmayan modeller (ör. `AN515-58`, `AN517-55`, tüm `PH*/PT*` Predator'lar) **uygulama katmanında görünmüyor**. [G]

### F3 — Kaynak haritaları paketle gönderilmiş (orta)
`main.js.map` **209.501 B** ve `preload/ddsc.js.map` **8.302 B** asar içinde; `sourcesContent` **yok** (0 gömülü, 1 haritasız). REA: `javascript.source_maps → exposed / medium`. [G]

### F4 — `AcerService.exe` = Node.js SEA, GitHub Actions'ta derlenmiş (bilinmeyen #9 kapandı)
`inspect-go-binary` → `build_info: null` (Go değil). `audit-release-exposure` PDB yolu: `C:\Users\runneradmin\AppData\Local\Temp\pkg.d7c6a10fb0263a69b4596321\node\out\Release\node.pdb` + `D:\a\1\s\...` ⇒ **GitHub Actions `runneradmin`** + Node.js kaynak ağacı. [G]

### F5 — Canlı uygulama: Electron 22.3.27, arayüz `https://localhost:15150` (CDP, pasif)
`list-browser-targets`: UA `... acernitrosense/5.0.1327 Chrome/108.0.5359.215 Electron/22.3.27`, **tek** sayfa hedefi. Tam URL:
`https://localhost:15150/main?theme=default&wssport=15150&Planet9=true&isCNIP=false&Enable3d=true&EnableAvatarVideo=undefined&EnableAvatarApng=undefined&fps=-1&useEmbedded=true&reCreateHome=true&sku=prd&devTool=false&showWhenReady=false` [G]

**Çıkarım [Ç]:** UI bir yerel HTTPS sunucusundan servis ediliyor; `wssport=15150` ⇒ MQTT-over-WSS **aynı porttan** (`wss://localhost:15150/mqtt`). `sku=prd` içerik kanalını, `devTool=false` hata ayıklamayı, `fps=-1` animasyon sınırını belirliyor. NitroLite bu arayüze bağlanacaksa **aynı sertifikayı** kullanmak zorunda değil; kendi istemcisini doğrudan 46933/WMI üzerinden kurmalı.

### F6 — Arayüz 6 betik, webpack; rota envanteri boş
`analyze-web-bundle`: 6 betik yakalandı/analiz edildi, 427.112 AST düğümü, `parsed_scripts: 6`, `parse_failures: 0`, `completeness: partial`; **`route_inventory.routes: 0`** ⇒ Angular yönlendirmesi dinamik (statik rota çıkmıyor). 28 çıkarımın çoğu WebGL uzantı adı (düşük güven) — yani bu yol, uygulama grafiğinin (`analyze-javascript-application`) yerini tutmuyor. [G]

### F7 — İçerik paketi sürüm farkı: 0.465 → 0.483
`compare-artifacts`: **494 aynı, 4 eklendi, 1 silindi, 8 değişti**. Eklenenler: `dataAssets/html/Gaia_Experience_Zone_files/` (`Gaia_Acer_Experience_Zone.html`, `banner.png`), `main.b0b5d77d32496bc6.js`; silinen `main.b7b8b06ff1287ba7.js`; değişenler: `contentmanifest.json`, `dataAssets/dataSet.json`, `dataAssets/html/dts_x_ultra/languages.json`, `index.html`, `dataAssets` ağacı. [G]

**Okuma [Ç]:** 0.483 farkı işlevsel değil **pazarlama/içerik** ağırlıklı ("Acer Experience Zone" banner'ı). Donanım yeteneği bu paketten gelmiyor.

### F8 — İçerik paketi bir "aizone" kataloğu, model haritası değil
`main-0.483.0-92-prd.zip` → 505 giriş; `dataAssets/dataSet.json` **427.869 B**, kök anahtarlar `zoneA/zoneB/zoneC`, her öğe `provider{en:"Acer"}, name{en:"LiveArt"}, description{çok dilli}`. Yani **uygulama mağazası içeriği**, model sınıflandırması değil. (Model sınıflandırması `.ini` + WMI katmanında — rapor #2 §5.) [G]

### F9 — WinSW kabuğunun gerçek yüzeyi
`AcerServiceWrapper.exe`: .NET 4.0.30319, 780 TypeDef / 4.553 MethodDef / 1.884 Field / 1.750 MemberRef, **55 P/Invoke** ve **119 native implementation** bildirimi. ⇒ Servis kabuğu "ince" değil; süreç/log/XML/komut satırı yüzeyinin tamamı bu tek ikilide. [G]

### F10 — ADES `DataUpdate.exe` tamamen .NET
`DataUpdate 1.0.0.3020`: 6 tip, 26 metot, 18 alan, 98 member ref, 185 çağrı kenarı; imza public key **yok** (`kind: none`) ⇒ assembly güçlü adla imzasız, yalnız dosya imzasına güveniliyor. [G]

### F11 — Sertleştirme gerçeğı: CFG fiilen kapalı, TLS callback'ler var
`guard_flags=256` yalnız `CF_INSTRUMENTED`; **CFG fonksiyon tablosu 0 kayıt** ⇒ dolaylı çağrı koruması yok. `AcerAgentService.exe`'de **2 TLS callback** (`0x140073534`, `0x1400735ac`) — `main`'den önce çalışan kod; soket/EC hazırlığı burada olabilir [Ç]. Entropy 6,2–6,4 ⇒ paketlenmemiş. [G]

### F12 — PDB yolu sızıntıları (dört paket)
`D:\project\predatorsense\PredatorSenseService\x64\Release\*.pdb`, `D:\project\acersystemmonitor\SystemMonitorService\x64\Release\*.pdb`, `C:\Users\runneradmin\...\node\out\Release\node.pdb` (AcerService), `C:\Jenkins\workspace\Acer\XSense\NitroSense_v5.0\...` (asar içi `binding.node`). Dördü de **düşük** önem ama üretim hattını (Jenkins + GitHub Actions) ifşa ediyor. [G]

---

## 5. Bunlar "her bilgisayara uyum" hedefi için ne anlama geliyor

| Bulgu | Uyumluluk sonucu |
|---|---|
| F2 (15 vs 42) | NitroSense'in **kendi** model listesi 15; servis 42 modeli tanıyor. NitroLite için doğru kaynak `.ini` + WMI + SMBIOS'tur; `SupportedModel.txt` bir *pazarlama* listesidir, yetenek listesi değil. |
| F5 (HTTPS 15150 + wssport) | Uygulamanın UI/MQTT kanalı tek portta: `https://localhost:15150` + `wss://localhost:15150/mqtt`. NitroLite bunları taklit etmek zorunda değil; **46933 PSSocket** ve **root\WMI** daha doğrudan ve kararlı yollar. |
| F1 (özel anahtar) | Aynı anahtar tüm kurulumlarda ⇒ "yerel HTTPS" bir yetki sınırı değil. NitroLite kendi TLS'ini üretmeli (varsayılan: `127.0.0.1`, kendi sertifikası). |
| F7/F8 (içerik paketi) | Yetenek farkı içerikten gelmiyor; sürüm yükseltmek uyumluluk kazandırmaz. Uyumluluk **servis paketi + .ini + firmware** üçlüsünde. |
| F4/F11 (Node SEA, CFG kapalı) | `AcerService.exe` tersine mühendislik için en "açık" hedef (Node SEA, CFG yok). Ama işlevi güncelleme indirme/çalıştırma; NitroLite'ın donanım yolunda yeri yok. |
| F9/F10 (WinSW, DataUpdate) | İkisi de altyapı; donanım yeteneği sağlamıyor. Uyumluluk için **ilgi dışı**. |
| §2 (decompile) | Fan tablosu/EC bayt düzeni hâlâ kapalı; açılması **tek kurulum** adımına bağlı. Bu, "tüm laptoplar" iddiasının son teknik eksiği. |

### 5.1 NitroLite için önerilen yetenek matrisi (kanıta dayalı)

| Yetenek | Birincil yol | Yedek yol | Gerekli mi |
|---|---|---|---|
| Sıcaklık/fan okuma | `root\WMI` → `AcerGamingFunction.GetGamingSysInfo` | 46933 `GET_MONITOR_DATA` | ✅ tüm modeller |
| Fan eğrisi yazma | `SetGamingFanTable` (yerleşim **?**) | — | ⛔ decompile bekliyor |
| Profil/mod | `SetGamingProfile` + `.ini` | 46933 `SET_DEVICE_DATA` | ✅ |
| GPU OC | `.ini` `[PCI\...SUBSYS_...]` + NVAPI `SetPstates20` | — | ✅ (21 DEV / 55 SUBSYS) |
| Klavye RGB | HID feature report (5 denetleyici DLL mantığı) | OpenRGB SDK `127.0.0.1:6742` | ✅ (40 cihaz) |
| Şarj bandı | HID şablonu `160,00,160,03,11,01,03,{status},{upper},{lower}` | — | ✅ (CCAgent kapalıyken de) |
| Klavye tipi | SMBIOS OEM Type 172 `pfunNum1` | — | ✅ |
| Panel güç | `DPS.ini` (`[Predator]`/`[Aspire]`) | — | ⚠️ anahtar anlamı **?** |
| BIOS ayar | — | — | ⛔ kapsam dışı (blast radius) |

---

## 6. Yapılamayanlar — ve nedeni (tek tek)

1. **`decompile`, `decompile-all`, `function`, `inspect-native-load-image`, `inspect-native-instruction`, `inspect-native-api`, `inspect-native-data-type`, `inspect-native-procedure-references`, `annotate-native-function`** → analiz motoru yok (Ghidra/IDA/Hopper/Kuna). *Çözüm §2.2.*
2. **`inspect-binary-layout`** → sağlayıcı `pwntools-elf`, yalnız Linux x64.
3. **`inspect-native-initializers`** → yalnız ELF/Mach-O; PE kabul edilmiyor.
4. **`inspect-signature` (PE)** → win32'de bu hedef için `capability_unavailable`; imza bilgisi `inspect-pe-certificates` + PowerShell `Get-AuthenticodeSignature` ile alındı (rapor #2).
5. **`compare-application-versions`** → ikinci bir NitroSense sürüm asar'ı yok (tek sürüm kurulu).
6. **`evaluate-reconstruction-coverage`, `build-reconstruction-obligation-ledger`** → girdi olarak "yeniden inşa edilmiş artefakt" ister; bu projede böyle bir çıktı yok, uydurma girdi üretmek yanıltıcı olur.
7. **Android/JADX, firmware/UEFI, Mach-O, wasm, managed-IL decompile** → hedef türü yok.
8. **`inspect-sqlite-database`** → asar içinde `.db`/`.sqlite` dosyası bulunamadı.
9. **`capture-electron-scenario`, `capture-browser-scenario`** → çalışan uygulamayı **sürmek** gerekir (etkileşim). Kullanıcı "uygulama dosyalarını değiştirme" dedi; pasif CDP ile yetinildi.
10. **`extract-artifact` (zip içeriğini diske açma)** → gerekmedi; `dataSet.json`/`contentmanifest.json` **bellekte** okundu (diske yazılmadı).

---

## 7. Kanıt dizini ve yeniden üretim

Tümü `%TEMP%\rea-ns\notes\` altında:

| Dosya | İçerik |
|---|---|
| `doctor.json` | 16 ortam kontrolü (hangi motor yok) |
| `exposure-asar.json`, `exposure-predator.json`, `exposure-sysmon.json`, `exposure-acerservice.json` | release exposure denetimleri (15 kontrol × 4 hedef) |
| `winsw-members.json` (21 MB), `winsw-boundaries.json`, `dataupdate-members.json` | .NET envanterleri |
| `go-acerservice.json` | `AcerService.exe` Go build-info: yok |
| `ev-zip-483.json`, `ev-zip-465.json`, `cmp-zips.json` | içerik paketi envanteri + sürüm farkı |
| `targets.json`, `webbundle-live.json` | canlı CDP gözlemi (Electron 22.3.27) |
| `inspect-byte-entropy__*.json` (5), `inspect-pe-load-config__*.json` (5) | PE sağlamlık verisi |
| `inspect-binary-layout__*`, `inspect-native-initializers__*`, `inspect-signature__*` | "neden çalışmadı" kanıtları |

```bash
# Ortam neyi destekliyor?
rea doctor ; rea capabilities --format json

# Release exposure (dosya ya da dizin)
rea audit-release-exposure "<asar|paket dizini>" --format json

# .NET üyeleri / P-Invoke sınırları
rea inspect-managed-members <exe> --format json
rea inspect-managed-native-boundaries <exe> --format json

# Arşiv envanteri + sürüm karşılaştırma
rea inspect-artifact <zip> --detail summary --evidence_output ev.json --format json
rea compare-artifacts '{"left":{"kind":"evidence-file","path":"…","evidence_id":"ev_…"},
                        "right":{"kind":"evidence-file","path":"…","evidence_id":"ev_…"}}'

# Canlı sayfa (pasif)
rea list-browser-targets http://127.0.0.1:9993 --format json
rea analyze-web-bundle http://127.0.0.1:9993 <targetId> --observation-ms 1500 --format json

# PE sağlamlık
rea inspect-byte-entropy <exe> --format json
rea inspect-pe-load-config <exe> --format json
```

---

## 8. Sıradaki adım (tek karar noktası)

Tek eksik yetenek **decompile**. Karar verilirse:

1. Ghidra 12.2+ kurulumu + `GHIDRA_INSTALL_DIR` (§2.2) → `rea doctor` yeşil.
2. `decompile-all` ile 5 hedefin (AcerHardwareService, AcerSysHardwareService, AcerAgentService, AcerECKeyboardController, AcerECLightbarController) fonksiyon dökümü alınır.
3. Cevaplanacak üç soru: fan tablosu 64-bit yerleşimi · EC feature rapor bayt şeması · PSSocket çerçeve/magic ayrıntısı.
4. Sonuç, "tüm uyumlu laptoplar" matrisinin son hücresini doldurur; geri kalan her şey (42 model `.ini`, 21 DEV / 55 SUBSYS, 40 RGB cihazı, WMI sözleşmeleri, 46933) bu raporda **kanıtlanmış** durumda.
