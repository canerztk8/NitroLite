# NitroSense / Acer yığını — REA #5: Sınıflandırma motoru ve model veritabanı

**Tarih:** 2026-11-26 · **Kapsam:** `AcerHardwareService` sınıflandırma/başlatma yolu, `AcerLightingService`, `AcerCentralService`, `AcerSysHardwareService` decompile'ları
**Önceki rapor:** [#4 decompile bulguları (WMI ABI, IPC tablosu, EC HID)](NitroSense-REA-4-decompile-bulgulari.md)
**Yöntem:** statik decompile, Ghidra 12.2, salt-okuma. Hiçbir WMI metodu çağrılmadı, registry'ye yazılmadı, servis durdurulmadı.

> Bu rapor, ilk hedefteki **"her NitroSense kullanan laptopu nasıl sınıflandırıyor?"** sorusunun doğrudan cevabıdır: sınıflandırma tek bir yerde, `TsClientCommandProcessor::Initialize` içinde ve **dört ayrı sinyal** üzerinden yapılıyor.

---

## 0. Özet

1. **Sınıflandırma = WMI `Win32_ComputerSystem.Model` ve `.SystemFamily` içinde marka alt-dizgisi arama** (`Nitro`, `Predator`, `TravelMate`, `Swift`, `SwiftX`). Sonuç registry'ye iki değer olarak yazılıyor: `Model_Name_1st` ve `Model_Name_1st_brand` (§2.1).
2. **Yetenek bitleri SMBIOS'tan** — WMI `MSSMBios_RawSMBiosTables.SMBiosData` ham tablosu taranıp **Type 14** (`0x0E`) ve **Type 13** (`0x0D`) yapıları okunuyor. AC/PD/batarya sayısı ve "customize POST" yeteneği buradan geliyor (§2.2).
3. **Model veritabanı INI'lerle**: `PredatorSense.ini` → `PS_INI_FILE_PATH` → model `.ini` → `[OC_GPU] Count` + `GPUName%d` + her GPU için `Quiet/Default/Balanced/Extreme/Performance/Turbo` ve `RAM_*` frekansları; ayrıca `[USBKeyboard] Vid_ini_ON/Pid_ini_ON/Keyboard_ini_ON` (§3).
4. **`AcerLightingService` bir OpenRGB istemcisidir** — kendi socket kodu, **port 6742 (0x1A56)**, `get_deviceleds`/`set_deviceleds`; Windows 11 Dynamic Lighting açıksa efekti geri yüklemiyor (§4).
5. **`AcerCentralService` orkestratör**: iki servisi (`AcerAgentService.exe`, `AcerHardwareService.exe`) kurar/başlatır/durdurur, oturum açma-kilit olaylarını dinler, registry'deki sınıflandırma değerlerini okur (§5).
6. **`AcerSysHardwareService`** 2026 nesli; `DPS.ini` (`[Predator] 4C83AB41 = 0`, `[Aspire] 4C83B641 = 0`) ile marka seçiyor, `GetPrivateProfileIntW` ile eşik okuyor (§6).

---

## 1. Decompile kampanyası — durum tablosu

| Binary | Boyut | Fonksiyon | Durum |
|---|---|---|---|
| `AcerHardwareService.exe` | 283 KB | **556** | ✅ tamam (rapor #4) |
| `AcerLightingService.exe` | — | **509** | ✅ tamam |
| `AcerSysHardwareService.exe` (sysmonitor paketi) | 229 KB | **464** | ✅ tamam |
| `AcerCentralService.exe` | — | **1028** | ✅ tamam |
| `AcerAgentService.exe` | 21 MB | — | ⏳ sürüyor (en büyük hedef sona bırakıldı) |

Tüm çıktı `%TEMP%\rea-ns\dec\<hedef>\functions\0x…c` + `decompile-index.json` + `decompile-journal.jsonl`. Araç notu: Ghidra 12.2'nin switch kurtarma yolu (`-O2` ile derlenmiş switch'ler) REA tarafından "doğrulanmamış" sayılıyor; her decompile çıktısının sonunda bu **sağlayıcı sınırlaması** açıkça yazılıyor, fonksiyon bazında `decompile-journal.jsonl`'a düşülüyor. Yani "hiç satır atlamadan" incelendi, ama switch gövdelerinde Ghidra'nın `switchD_…` üretmesi normal — bu bir hata değil.

---

## 2. SINIFLANDIRMA MOTORU — `TsClientCommandProcessor::Initialize` (`0x140008a90`)

Servis açılışta tek bir fonksiyonda tüm platform kararını veriyor. Sıra şu:

### 2.1 Marka ve model (WMI)

```
0x140008a90:156   SELECT * FROM Win32_ComputerSystem  →  alan: "Model"
0x140008a90:196   HKLM\SOFTWARE\OEM\AcerAgentService\Model_Name_1st = Model
0x140008a90:228   Model içinde "Nitro"      (5 karakter)  → brand = Nitro
0x140008a90:242   Model içinde "Predator"   (8 karakter)  → brand = Predator
0x140008a90:249   Model içinde "TravelMate" (10 karakter) → brand = TravelMate
0x140008a90:253   HKLM\SOFTWARE\OEM\AcerAgentService\Model_Name_1st_brand = brand
```

Sonra **aynı sınıflandırma ikinci kaynaktan, `SystemFamily` ile tekrarlanıyor** — bu, `Model` boş/garip olduğunda yedek yol:

```
0x140008a90:271   SELECT * FROM Win32_ComputerSystem  →  alan: "SystemFamily"
0x140008a90:395   "Predator"   → brand
0x140008a90:433   "Nitro"      → brand
0x140008a90:445   "TravelMate" → brand
0x140008a90:485   "SwiftX" (6) → brand
0x140008a90:499   "Swift"  (5) → brand
0x140008a90:419/468  Model_Name_1st_brand yazımı (SystemFamily'den)
```

**NitroLite için anlamı:** Acer'in "hangi laptop" kararı **SMBIOS model numarası değil, pazarlama adıdır**. `PH3D15-71` gibi model kodları bu serviste **hiç geçmiyor** (grep: 0 sonuç). Yani:
- Model kodundan özellik çıkarmak isteyen bir uygulama, Acer'in yaptığı gibi **`Win32_ComputerSystem.Model` + `SystemFamily` metnini** kullanmalı,
- ve marka eşleşmesi **alt-dizgi** (substring) ile yapılmalı — tam eşleşme değil. `"Predator Helios Neo PHN16-71"` içinde `"Predator"` var → Predator.
- `SwiftX` kontrolü `Swift`'ten **önce** yapılıyor (sıra önemli: `"SwiftX"` içinde `"Swift"` de var).

### 2.2 Yetenek bitleri (SMBIOS ham tablosu)

```
0x14000a4b0 / 0x140020a70   ROOT\WMI : MSSMBios_RawSMBiosTables → SMBiosData (ham bayt dizisi)
0x140020950                 ham tabloyu yapıya ayrıştırır
0x140008a90:601             if (type == 0x0E)      ← OEM Type 14
0x140008a90:603             AC_Support        = value & 0x0F
0x140008a90:605             log "stSMBiosType172.pfunNum1[%d]: 0x%X"
0x140008a90:617             if (value & 0x02) → log "has two ac", Two_AC_Support = 1
0x140008a90:619             if (value & 0x0C) → PD_Support = 1, log "has pd"
0x140008a90:650             if (type == 0x0D)      ← Type 13
0x140008a90:651             asStack_42c[i] == 1 → Customize_POST_Support = 1
```

Yorum:

| Değer | Kaynak | Anlam |
|---|---|---|
| `AC_Support` (0–15) | SMBIOS Type 14, `& 0x0F` | kaç AC adaptörü desteklendiği |
| `Two_AC_Support` | Type 14, bit 1 | çift adaptör (yüksek güçlü modeller) |
| `PD_Support` | Type 14, bit 2\|3 | USB-C Power Delivery şarjı |
| `Customize_POST_Support` | Type 13, bayt 1 | BIOS boot logosu değiştirilebilir mi |
| `Operation_Mode_Support` | `FUN_14000a4b0` (yine SMBIOS) | performans modu anahtarı var mı — log: `"Support"` / `"Not Support"` |
| `Resolution` | `FUN_140013400` = `GetDeviceResolution` | `ROOT\CIMV2:CIM_VideoControllerResolution.HorizontalResolution` → `"%d,%d"` olarak registry'ye (`Customize_POST_Support==1` ise) |

**Not:** `GetDeviceResolution`, özel POST logosunun panel çözünürlüğüne göre üretilmesi için çalışıyor (`0x140013400` içinde `SELECT * FROM CIM_VideoControllerResolution`).

### 2.3 Initialize'ın yazdığı registry sözlüğü (tam)

`HKLM\SOFTWARE\OEM\AcerAgentService\` altında:

| Değer | Tip | Kaynak |
|---|---|---|
| `Model_Name_1st` | REG_SZ | `Win32_ComputerSystem.Model` |
| `Model_Name_1st_brand` | REG_SZ | alt-dizgi eşleşmesi (Nitro/Predator/TravelMate/Swift/SwiftX) |
| `Operation_Mode_Support` | DWORD | SMBIOS |
| `AC_Support` | DWORD | SMBIOS Type 14 `&0x0F` |
| `PD_Support` | DWORD | SMBIOS Type 14 bit 2-3 |
| `Two_AC_Support` | DWORD | SMBIOS Type 14 bit 1 |
| `Customize_POST_Support` | DWORD | SMBIOS Type 13 |
| `Resolution` | REG_SZ `"%d,%d"` | CIM_VideoControllerResolution |

Bu registry anahtarı **merkezi bir sözleşme**: `AcerCentralService` de aynı anahtarı okuyor (§5). NitroLite **okuyabilir** (yazması gerekmez) ve aynı bilgiyi kendisi de WMI+SMBIOS'tan üretebilir.

---

## 3. Model veritabanı — INI şeması (tam)

### 3.1 Yönlendirme zinciri

```
C:\ProgramData\oem\AcerAgentService\PredatorSense.ini
      └── anahtar: PS_INI_FILE_PATH = C:\ProgramData\oem\AcerAgentService\<MODEL>.ini
```

Kanıt: `0x1400123a0` (`search_cpu_gpu_oc_support`):

```
0x1400123a0:58   _wstat64i32("C:\ProgramData\oem\AcerAgentService\PredatorSense.ini", ...)
0x1400123a0:61   PS_INI_FILE_PATH değerini oku → local_468
0x1400123a0:64   log "PS_INI_FILE_PATH: %s"
0x1400123a0:69   [OC_GPU] Count
0x1400123a0:74   log "OC_GPU->Count: %s"
0x1400123a0:92   GPUName%d  (döngü: 1..Count)
0x1400123a0:94   her GPU adı bir **bölüm** (section) adı olarak kullanılıyor
```

### 3.2 Model INI'sinin anahtarları

`[OC_GPU]` bölümü:

| Anahtar | Anlam |
|---|---|
| `Count` | bu modelde tanımlı GPU sayısı |
| `GPUName1` … `GPUNameN` | GPU bölüm adları |

Her `GPUName%d` **kendi bölümü** oluyor; içinde 11 frekans anahtarı (float):

```
Quiet, Default, Balanced, Extreme, Performance, Turbo
RAM_Quiet, RAM_Default, RAM_Balanced, RAM_Extreme, RAM_Performance, RAM_Turbo
```

Log kanıtı: `"GPU Quiet overclock frequency: %f"`, `"GPU RAM_Extreme overclock frequency: %f"` vb. Ayrıca:

```
"Current overclock freqency: %d kHz"
"Need shift overclock freqency: %d kHz"
"Not support GPU overclock"
"GPU_OC_Support", "EC_HID_OC_Capability: %d"
"Current OP mode = %d, Enabled = %d, Turbo key = %d"
```

Yani **overclock profili modele göre INI'den geliyor**, EC'ye de "OC yeteneği" ayrıca soruluyor (`EC_HID_OC_Capability`).

### 3.3 Klavye HID adresi de aynı yerden

`Feature.ini` → `C:\ProgramData\OEM\AcerAgentService\Feature.ini`:

```
0x14001f540:17   [USBKeyboard] Vid_ini_ON
0x14001f540:22   [USBKeyboard] Pid_ini_ON
0x14001f540:27   [USBKeyboard] Keyboard_ini_ON
```

Bu üç değer, rapor #4 §6'daki `KeyboardHID::GetHIDDeviceHandle`'ın okuduğu `DAT_140041b68` / `DAT_140041cc4` global'lerini dolduruyor. **Yani klavye/lighting HID'sinin VID/PID'i model INI'sinden geliyor** — NitroLite bu iki dosyayı okuyarak cihazı bulabilir, kendi tablosunu yazmasına gerek yok.

---

## 4. `AcerLightingService` — OpenRGB istemcisi

Kanıt (decompile string'leri ve import'ları):

| Bulgu | Kanıt |
|---|---|
| OpenRGB sunucusuna **TCP ile bağlanıyor** | `socket`, `connect`, `send` ×20, `recv` ×6, `WSAStartup` |
| Port **6742** | sabit `0x1A56` (iki yerde) |
| Sunucuyu kendisi başlatabiliyor | `launch_openrgbclient()`, `Connect to OpenRGB Server`, `Connection attempt failed`, `CreateProcessAsUser` |
| Arayüz | `AcerLightingSvc_get_deviceleds()`, `AcerLightingSvc_set_deviceleds()`, `Device index: %d, LED count: %d` |
| Efekt parametreleri | `mode value=%d, speed=%d, brightness=%d, direction=%d, color=(0x%X,0x%X,0x%X), colortype=0x%X` |
| Windows 11 Dynamic Lighting | `Dynamic Lighting is enabled! Not restore RGB effect.` / `Dynamic Lighting still enabled!` |
| Fan/ışık gecikmeleri | `CallFlag_UpdateLEDs delay`, `CallFlag_UpdateMode delay` (komut kuyruğu) |
| Servis kurulumu | `-install` / `-uninstall`, `Change Service to Delay Auto Start`, `netsh advfirewall firewall add rule …` |

**NitroLite için anlamı:** Acer'in kendi aydınlatma yolu **OpenRGB SDK protokolü** (TCP 6742, istek/yanıt ikili çerçeve). NitroLite iki seçenekli:
1. **OpenRGB SDK istemcisi** olarak konuş (en taşınabilir; 40 cihaz tanımı `RGBDevice.ini`'de zaten var), veya
2. doğrudan HID'e git (rapor #4 §6: report ID 0, 8 bayt, komut `0x0130`) — daha hızlı ama model bazlı VID/PID tablosu ister.

`Direction Value not Correct` gibi doğrulamalar, efekt parametrelerinin aralık kontrolünden geçtiğini gösteriyor.

---

## 5. `AcerCentralService` — orkestratör ("Acer Agent Service Central")

1028 fonksiyon. Öne çıkanlar:

| String | Anlam |
|---|---|
| `AcerAgentService.exe`, `AcerHardwareService.exe` (8'er kez) | alt servisleri kurar/başlatır/durdurur |
| `SOFTWARE\OEM\AcerAgentService` (8 kez) | sınıflandırma registry'sini okur (§2.3) |
| `AACSvc` (9 kez) | kendi servis adı/kısaltması |
| `WTS_SESSION_UNLOCK` | oturum kilidi açılınca alt servisleri tetikler |
| `install` / `uninstall` | komut satırı modları |
| `Sleep_time` | yeniden başlatma bekleme ayarı |
| `zh-TW`, `zh-CN`, `ko-KR`, `ja-JP` | yerelleştirme |
| `CONOUT$`, `winsta0\default` | görünür süreç başlatma (logo/launcher) |
| `\n%s is stopped.\n` | servis durum izleme |

Yani **hiçbir donanım erişimi yok** — tamamen yaşam döngüsü yönetimi. NitroLite için ders: Acer, donanım servislerini **merkezi bir denetleyici** ile ayakta tutuyor; NitroLite tek süreçte çalışacaksa bu katmanı taklit etmek zorunda değil, ama **servis çakışmasını** (aynı EC HID/mutex, aynı WMI) hesaba katmalı.

---

## 6. `AcerSysHardwareService` (2026 nesli, sysmonitor paketi)

| Bulgu | Kanıt |
|---|---|
| Konum | `...\sysmonitorservice.inf_amd64_9a721f842c75068a\x64\AcerSysHardwareService.exe` (229.184 B, 2026-03-02) |
| `DPS.ini` yolu | `"\\DPS.ini"` + `"DPS_INI_FILE_PATH: %s"` |
| `DPS.ini` içeriği (bu makine) | `[Predator]` → `4C83AB41 = 0` ; `[Aspire]` → `4C83B641 = 0` |
| Okuma | `GetPrivateProfileIntW(section, "Default", -1, path)` ve `GetPrivateProfileIntW(lpAppName, key, -1, path)` |
| Marka kapısı | `"Predator"` / `"Aspire"` bölüm adları; `C:\Program Files\PredatorSense\Prerequisites\PredatorSenseLauncher.exe` |
| Klavye | `"Keyboard PredatorSense Key"` (hotkey adı) |

Yorum: `4C83AB41` / `4C83B641` **bölüm içi anahtar** olarak duruyor ve değeri `0`. Değerin anlamı (0 = kapalı / 0 = varsayılan) **hâlâ kesin değil**; bu servisin hangi anahtarı okuduğu `lpAppName` üzerinden dinamik geldiği için sabit string olarak yakalanamadı. **Bir sonraki adım:** bu iki anahtarın okunduğu yerin çevresindeki `MOV` sabitlerini incelemek.

Önemli: bu **2026 nesli** bir binary ve `AcerSysMonitorService.exe` (727 KB) + `AcerSystemCentralService.exe` (328 KB) ile aynı pakette. Yani Acer 2026'da servis mimarisini yeniden bölmüş: `SysHardware` (donanım), `SysMonitor` (izleme), `SystemCentral` (orkestrasyon). **NitroLite'ın "her uyumlu laptop" hedefi için iki nesil de desteklenmeli**: 2024-25 `predatorservice` paketi (Agent+Hardware+Lighting+Central) ve 2026 `sysmonitorservice` paketi (SysHardware+SysMonitor+SystemCentral).

---

## 7. Güncellenmiş NitroLite uygulama planı

| # | Adım | Dayanak |
|---|---|---|
| 1 | **Platform tespiti**: `Win32_ComputerSystem.Model` + `.SystemFamily` al, alt-dizgi ile marka bul (`SwiftX` → `Swift` sırası korunarak) | §2.1 |
| 2 | **Yetenek tespiti**: `MSSMBios_RawSMBiosTables.SMBiosData` ham tablosunu ayrıştır; Type 14 (`&0x0F` AC, bit1 çift AC, bit2-3 PD), Type 13 (custom POST) | §2.2 |
| 3 | **Model INI**: `PredatorSense.ini` → `PS_INI_FILE_PATH` → model INI; `[OC_GPU]` + `GPUName%d` + 12 frekans anahtarı; `Feature.ini [USBKeyboard]` → klavye VID/PID | §3 |
| 4 | **WMI yolu**: `AcerGamingFunction` (yoksa `APGeAction`), Get→VT_UI4/VT_UI8, Set→VT_UI8/VT_UI4, **30 ms bekleme** | rapor #4 §3 |
| 5 | **EC HID yolu**: VID 0x1025 + Usage 0x0001/0xFF05, report 0xA0, 64 bayt, Set→20 ms→Get, `Global\ECHIDFeatureVID_1025&PID_…` mutex, `GetDataVersion` el sıkışması | rapor #4 §5 |
| 6 | **Aydınlatma**: OpenRGB SDK (TCP 6742) ya da HID (report 0, 8 bayt, 0x0130) | §4 |
| 7 | **Nesil ayrımı**: `predatorservice` (Agent/Hardware/Lighting/Central) ve `sysmonitorservice` (SysHardware/SysMonitor/SystemCentral) — hangisi kuruluysa | §6 |
| 8 | **Yapılmaması gerekenler**: BIOS logo yazma (`Apply/RestoreBIOSLogo`), EC'ye mutex'siz yazma, Acer servisleri çalışırken WMI Set çağrıları | rapor #4 §4/§5 |

---

## 8. Kalan işler (dürüst liste)

1. `AcerAgentService.exe` decompile'ı **sürüyor** (en büyük binary). Bitince: socket çerçevesi, `AESkey/SupportAES`, port 46933, `SET_DEVICE_DATA` JSON→64-bit fan tablosu dönüşümü.
2. **Fan tablosu bit alanları** hâlâ çözülmedi (rapor #4 §7). En umutlu yer: `AcerAgentService`'in JSON işleyicisi ve `dist/widgets/main/main.*.js`.
3. ~~`AcerSysMonitorService.exe` ve `AcerSystemCentralService.exe` decompile edilmedi.~~ **Tamamlandı:** 1.825 + 1.028 fonksiyon; bulgular rapor #6 §9'da (WebSocket telemetri, `recovery_*.tag`).
4. `DPS.ini` anahtarlarının (`4C83AB41`/`4C83B641`) anlamı.
5. `APGeAction` sınıfının hangi firmware'de bulunduğu — **WMI okuma** ile (yazma değil) doğrulanabilir.

---

## 9. Yeniden üretim

```bash
export GHIDRA_INSTALL_DIR="C:\\tools\\ghidra_12.2_PUBLIC"
REA="node /c/Users/caner/AppData/Local/npm-cache/_npx/9b9809298fe40d2c/node_modules/rea-agents/scripts/rea.mjs"

# sınıflandırma motoru
sed -n '150,300p'  dec/hardware/functions/0x140008a90.c   # Model + brand
sed -n '590,690p'  dec/hardware/functions/0x140008a90.c   # SMBIOS Type 14 / 13

# model INI şeması
grep -n 'GetPrivateProfileStringW' -A3 dec/hardware/functions/0x1400123a0.c

# OpenRGB istemcisi
grep -ohE '\b(socket|connect|send|recv)\(' dec/lighting/functions/*.c | sort | uniq -c

# orkestratör
grep -ohE 'L"[^"]{4,60}"' dec/central/functions/*.c | sort | uniq -c | sort -rn | head -25
```

**Kısıt:** hiçbir uygulama dosyası değiştirilmedi; hiçbir servis durdurulmadı; WMI metodu çağrılmadı; registry yazılmadı; HID'e yazılmadı.
