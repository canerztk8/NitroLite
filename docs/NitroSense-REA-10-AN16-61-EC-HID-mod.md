# REA-10: AN16-61'de (NitroSense 5.2.84) işletim modu EC HID üzerinden nasıl ayarlanıyor?

> **Düzeltme (2026-12-24):** Bu belgedeki "EC HID'e mod yazan çerçeve yok" sonucu geçersiz; çerçeve `AcerQAAgent.exe` içinde
> bulundu. Bkz. REA-12, "Düzeltme" bölümü.

**Tarih:** 2026-12-01 · **Kapsam:** Acer'ın resmi AN16-61 (kullanıcı bilgisi: N25Q6, AMD Ryzen AI 7 350, BIOS 1.53) Windows 11 paketleri — NitroSense 5.2.84 ve içindeki servis bileşenleri
**Yöntem:** yalnız statik okuma + Ghidra 12.2 headless decompile + `app.asar` statik çıkarma. Bu çalışma boyunca **hiçbir** Acer servisine, named pipe'a, TCP portuna (46933), WMI metoduna ya da HID cihazına bağlanılmadı, yazılmadı, komut gönderilmedi. Hiçbir yükleyici çalıştırılmadı, hiçbir servis/sürücü kurulmadı, proje kodu değiştirilmedi.
**Girdi dosyaları:** `%TEMP%\rea-an1661\` (indirme + çıkarma + decompile); proje deposuna yalnız bu rapor eklendi.
**Önceki raporlar:** [REA-4 §5 EC HID protokolü](NitroSense-REA-4-decompile-bulgulari.md) · [REA-9 işletim modu + EC HID](NitroSense-REA-9-isletim-modu-ve-EC-HID.md)

---

## 0. Sonuç önce — aranan EC komutu **bulunamadı**

1. AN16-61 için yayınlanan **NitroSense 5.2.84** paketindeki hiçbir ikilide **işletim modunu EC HID'e (report 0xA0) yazan bir çerçeve yok** [Kesin, §3–§6]. EC HID üzerinden giden tek *yazma* komutu `SetDeviceStatus` ve kodda cihaz indeksi **yalnız 2** (klavye arka ışığı) [Kesin].
2. Zamanla değişen tek şey *kapı*: `AcerAgentService` 1.2.2111.3, `EC_HID_Support == 1` iken `OPERATING_MODE` set isteğinde modu **hiçbir yere yazmıyor**, sadece klavye ışığını moda göre yakıp `{"result":"0"}` (başarı) dönüyor [Kesin, §4.2]. Aynı dalda `predatorsense_hardware_service_` pipe'ına 0x15 **gönderilmiyor** [Kesin].
3. `AcerHardwareService` 1.2.2111.5'te pipe komutu **0x15 hâlâ `SetOperationMode`** ve hâlâ tek işi `SetGamingMiscSetting((mode<<8)|0x0B)` çağırmak [Kesin, §3.2]. Yani NitroLite'ın bugünkü çerçevesi **protokol olarak doğru**; AN16-61 firmware'i bu WMI alt komutunu kabul edip yok sayıyor.
4. Sonuç: **NitroLite için EC HID ile mod yazma önerilmez.** Bu sürümde doğrulanmış bir çerçeve yok; tahminle (`GetDeviceStatus` cihaz indeksi 1/3, yeni alt komut vb.) gönderilecek bir çerçeve EC'de tanımsız davranışa yol açabilir. Ayrıntı ve gerekçe §8–§9.

> REA-9'daki "agent set isteğinde `result 5` dönüyor" ifadesi **düzeltildi**: 1.2.2108.1'de de 1.2.2111.3'te de *set* dalı `"0"` (başarı) döner; `"5"` (desteklenmiyor) yalnız **GET** `OPERATING_MODE`, `SUPPORT_OPERATING_MODE`, `SUPPORT_OPERATING_MODE_CAPABILITY` ve `OVERCLOCKING` isteklerinde görülür [Kesin, §4.3].

---

## 1. Resmi indirmeler (yalnız acer.com)

Kaynak sayfa: `https://www.acer.com/us-en/support/product-support/AN16-61/downloads` (OS filtresi `ALL` = Windows 11 64-bit seti, `LC=en`, `BC=ACER`, `SC=PA_6`). Sayfa 43 kayıt listeliyor; işletim moduyla ilgili olanların hepsi indirildi. Üçüncü taraf site kullanılmadı; indirilen arşivler yalnız açıldı, **çalıştırılmadı**.

| # | Paket (Acer listesi) | Dosya adı | Boyut (bayt) | SHA-256 |
|---|---|---|---|---|
| 1 | Nitro Sense 5.2.84 (2026/10/08) | `Nitro Sense_Acer_5.2.84_W11x64_A.zip` | 992.355.311 | `a9e2ca1efff836a045b65e50ec54945488b4804e56b3f77852e9334f76d60908` |
| 2 | APP Base driver 1.0.0.5 (2026/01/08) | `APP Base driver_Acer_1.0.0.5_W11x64_A.zip` | 29.331 | `ff23b1fb1e4e0ea777928c9c4e9006d175fa12ff4789062ad78c232e10ea7e9c` |
| 3 | DES Driver 1.0.0.3020 (2026/01/08) | `DES Driver_Acer_1.0.0.3020_W11x64_A.zip` | 676.060 | `784cbb813d90e6ee66b8dd2619b089b00b08496409d515739f47359a3d5269d4` |
| 4 | Acer Assist 1.0.16 (2025/07/10) | `Acer Assist_Acer_1.0.16_W11x64_A.zip` | 31.353 | `c17972e28758b7bd683eee2b7a585d1470f275ebfafefbab29cbdf96f5d30a5b` |

İndirme URL'leri (Acer sayfasındaki `href` değerleri, boşluklar `%20`):

```
https://global-download.acer.com/GDFiles/Application/Nitro%20Sense/Nitro%20Sense_Acer_5.2.84_W11x64_A.zip?acerid=639270422763622831&Step1=&Step2=&Step3=NITRO%20AN16-61&OS=ALL&LC=en&BC=ACER&SC=PA_6
https://global-download.acer.com/GDFiles/Driver/APP%20Base%20driver/APP%20Base%20driver_Acer_1.0.0.5_W11x64_A.zip?acerid=639034363315045413&Step1=&Step2=&Step3=NITRO%20AN16-61&OS=ALL&LC=en&BC=ACER&SC=PA_6
https://global-download.acer.com/GDFiles/Driver/DES%20Driver/DES%20Driver_Acer_1.0.0.3020_W11x64_A.zip?acerid=639034360964267088&Step1=&Step2=&Step3=NITRO%20AN16-61&OS=ALL&LC=en&BC=ACER&SC=PA_6
https://global-download.acer.com/GDFiles/Application/Acer%20Assist/Acer%20Assist_Acer_1.0.16_W11x64_A.zip?acerid=638877275792440241&Step1=&Step2=&Step3=NITRO%20AN16-61&OS=ALL&LC=en&BC=ACER&SC=PA_6
```

### 1.1 Kritik bulgu: "Acer Agent Service / predatorservice" ayrı paket değil

AN16-61 listesinde bağımsız bir "Acer Agent Service" / "predatorservice" sürücü paketi **yok** [Kesin, liste]. Agent + hardware + lighting ikilileri **NitroSense 5.2.84 paketinin içinde** geliyor:

```
NitroSense_Acer_5.2.84_W11x64/AgentService/driver/PredatorService.inf   (Class=SoftwareComponent, DriverVer 08/05/2026, 1.2.111.4)
NitroSense_Acer_5.2.84_W11x64/AgentService/driver/x64/{AcerAgentService.exe, AcerHardwareService.exe, AcerLightingService.exe, AcerCentralService.exe, AcerECKeyboardController.dll, AcerECLightbarController.dll, RGBDevice.ini, T7001.ini, …}
NitroSense_Acer_5.2.84_W11x64/AcerSystemMonitorService/x64/{AcerSysHardwareService.exe, AcerSysMonitorService.exe, AcerSystemCentralService.exe}
NitroSense_Acer_5.2.84_W11x64/AcerService/driver/swc/AcerService.exe
NitroSense_Acer_5.2.84_W11x64/UWP/92086ed242014d8fadab04e6217e62b4.appx  →  app/resources/app.asar  (NitroSense 5.2.84.0, ULICTekInc.NitroSenseforNotebook)
```

Yani kullanıcıdan istenen "Acer Agent Service sürücü paketi" = bu paketin `AgentService` klasörü [Kesin].
BIOS 1.53 (18,77 MB) listede var ama **indirilmedi**: içinde EC protokolü değil firmware flaş aracı bulunur ve çalıştırılmayacaktı (§10.3'te not).

---

## 2. Sürümler: AN16-61 paketi (5.2.84) vs bu makinedeki eski paket (1.2.2108.1)

Bu makinede kurulu eski set: `...\DriverStore\FileRepository\predatorservice.inf_amd64_c634eb8e856fb962\` (yalnız dosya okundu).

| Dosya | Eski (bu makine) | Yeni (AN16-61 / 5.2.84) | Boyut değişimi |
|---|---|---|---|
| AcerAgentService.exe | 1.2.2108.1 (758.576) | **1.2.2111.3** (695.376) | −63 KB |
| AcerHardwareService.exe | 1.2.2108.1 (283.944) | **1.2.2111.5** (310.352) | +26 KB |
| AcerLightingService.exe | 1.0.1050.7 (261.936) | **1.0.1051.3** (259.392) | −2,5 KB |
| AcerCentralService.exe | 1.2.2108.0 (327.472) | 1.2.2111.1 (326.736) | — |
| AcerECKeyboardController.dll | 1.0.3.10 (170.792) | **1.0.3.15** (172.352) | +1,5 KB |
| AcerECLightbarController.dll | 1.0.3.10 (216.360) | 1.0.3.14 (466.744) | +250 KB |
| AcerSysHardwareService.exe | 1.0.1019.0 | 1.0.1020.4 (238.672) | — |

Yeni ikililerin SHA-256 (x64):

```
9d67f15e8775ac7705d998be5a427a8c3b4b28d755ba5d3e25068f7a57434699  AcerAgentService.exe      1.2.2111.3
77672fd3ea582902c11796337c39e4bce8ebaa4c093c638749bc480742672ba0  AcerHardwareService.exe   1.2.2111.5
b5cc9d008d29482ea7be3beb34ffc94631f1726c1deb2b94588727b2978d1874  AcerLightingService.exe   1.0.1051.3
d1947e385dbdb4e06287b84d490670835bfe4db1c96047b6215b4f85767ed1d6  AcerECKeyboardController.dll 1.0.3.15
18183a4cae7e4bb72fb37c0bc433322573cc0199d78c0399433cb3612a3a4f2e  AcerECLightbarController.dll 1.0.3.14
8480e15eb8e375237a73f98791e92ef9b976fa644565d873cd3d6a78bb6370f3  AcerCentralService.exe    1.2.2111.1
```

Decompile kapsamı (Ghidra 12.2 headless, `FUN_<adres>` adlandırması, PDB'de sembol yok):
`AcerHardwareService.exe` 617 fonksiyon · `AcerAgentService.exe` 1.555 · `AcerLightingService.exe` 519 · `AcerECKeyboardController.dll` 352 · `AcerSysHardwareService.exe` 497. Karşılaştırma için eski `AcerHardwareService.exe` (556) ve `AcerAgentService.exe` (1.796) de aynı yöntemle decompile edildi.

---

## 3. `AcerHardwareService` 1.2.2111.5 — pipe protokolü ve EC HID

### 3.1 Pipe komut tablosu (tam, doğrulandı)

Tablo `FUN_1400054a0` içinde `{u32 anahtar; u32 pad; code* işleyici}` olarak kuruluyor ve `unordered_map`'e yazılıyor (`FUN_140015900`: anahtar = girişin **ilk 4 baytı**, değer = `+8`'deki işlev). Dispatcher `FUN_14000a790` çerçevenin ilk `u16`'sını anahtar olarak arıyor; bulunamazsa `"Unknown namedpipe command code: %d"` logluyor [Kesin].

| Komut | İşlev (2111.5) | Ad | Eski 2108.1'deki karşılığı |
|---|---|---|---|
| 0x0B | FUN_14000bec0 | `kSvcCmdGPUGetMaxFrequency` | aynı |
| 0x0C | FUN_14000c0a0 | `kSvcCmdGPUGetUsage` | aynı |
| 0x0D/0x0E | FUN_14000c280 / FUN_14000c410 | WMI FanGroupBehavior Set/Get | aynı |
| 0x0F/0x10 | FUN_14000c5a0 / FUN_14000c730 | WMI FanGroupSpeed Set/Get | aynı |
| 0x11/0x12 | FUN_14000c8c0 / FUN_14000ca50 | WMI FanTable Set/Get | aynı |
| **0x13** | **FUN_14000cbe0** | **`kSvcCmdGetOperationModeCapbility`** | aynı |
| **0x14** | **FUN_14000cd60** | **`kSvcCmdGetOperationMode`** | aynı |
| **0x15** | **FUN_14000cee0** | **`kSvcCmdSetOperationMode`** | aynı |
| 0x16 | FUN_14000d510 | `kSvcCmdGetDTSSoundModeCapability` | **yeni** |
| 0x17/0x18 | FUN_14000d9f0 / FUN_14000de70 | DTS SoundMode Get/Set | aynı |
| 0x19/0x1A | FUN_14000e100 / FUN_14000e290 | WMI GamingProfileConfiguration Set/Get | aynı |
| 0x1B/0x1C | FUN_14000e420 / FUN_14000e5b0 | WMI GamingMiscSetting Set/Get | aynı |
| 0x1D/0x1E | FUN_14000e740 / FUN_14000e8e0 | StickyKey Set/Get | aynı |
| 0x1F/0x20 | FUN_14000e9e0 / FUN_14000eb70 | WMI GeFunction / SetFunction | aynı |
| 0x21/0x22 | FUN_14000ee30 / FUN_14000ed00 | KB backlight 30s Get/Set | aynı |
| 0x23/0x24 | FUN_14000ef80 / FUN_14000f0b0 | WinMenuKey Set/Get | aynı |
| 0x25/0x26/0x27 | FUN_14000f210 / FUN_14000f490 / FUN_14000f570 | Apply/Restore/GetBIOSLogo | 0x27 **yeni** |
| **0x40** | **FUN_140010220** | **`kSvcCmdHIDGetSystemHealthInformation`** | **yeni** |
| 0x41/0x42 | FUN_140010540 / FUN_1400103f0 | HID KB backlight 30s Get/Set | aynı (0x41/0x42) |

**Cevap: 0x13/0x14/0x15 dışında mod ile ilgili yeni bir pipe komutu yok** [Kesin]. Moda dokunabilecek tek yeni komut 0x40 ve o da yalnız EC HID sağlık verisi okuyor (§3.4).

### 3.2 `SetOperationMode` (0x15) — 1.2.2111.5'te de yalnız WMI

`FUN_14000cee0` (`set_operation_mode`) tam gövde:

```c
if (*(uint *)(((ulonglong)*param_2 - 4) + param_1) < 5)
    uVar6 = *(uint *)((ulonglong)*param_2 + param_1);      // mod değeri (int32, 4 bayt alan)
...
uVar5 = (ulonglong)uVar6 << 8 | 0xb;                      // (mode<<8)|0x0B
FUN_1400081b0(local_248,0x100,L"WMI SetGamingMiscSettingFunction input: 0x%I64X",uVar5);
iVar2 = FUN_140024ef0(uVar5,&local_260);                  // ROOT\WMI AcerGamingFunction.SetGamingMiscSetting
if (iVar2 == 0) local_260 = 0xffffffff;                    // başarısızsa yanıt 0xFFFFFFFF
... FUN_14000d160(uVar4);                                  // GPU OC seviyesi: 0,1,2,3
FUN_14000aca0(param_3,param_4,1,4);                        // yanıt: 1 alan, 4 bayt (WMI çıktısı)
```

- EC HID dalı **yok**, `EC_HID_Support` bu işlevde hiç okunmuyor [Kesin].
- Yani NitroLite'ın `15 00 01 04 00 00 00 <int32>` çerçevesi 2111.5'te de agent'ın ürettiği çerçeveyle bayt bayt aynı [Kesin].

`GetOperationMode` (0x14, `FUN_14000cd60`) da değişmemiş: `GetGamingMiscSetting(0x0B)` → 8 baytlık ham değer. Firmware ne saklıyorsa onu yankılıyor.

### 3.3 EC HID cihazı ve çerçeve katmanı (değişmemiş)

`FUN_14001b760` (`EcHID::GetHIDDeviceHandle`): `local_c0 = 0x1ff05` (Usage/UsagePage filtresi), `local_80 = 0x174b1025` → **VID 0x1025 / PID 0x174B** [Kesin]. Mutex adı `FUN_14001bb20` içinde `Global\ECHIDFeatureVID_%04X&PID_%04X` (VID 0x1025 ile) [Kesin]. `TsHID::SetHIDFeature` = `FUN_14001ab30` (`HidD_SetFeature`, report ID 0xA0, 64 bayt) — tek `HidD_SetFeature` çağrısı bu ikilide [Kesin].

### 3.4 EC HID komut envanteri — **mod yazan komut yok**

| İşlev | Adres | İstek payload'ı (report ID 0xA0 hariç) | Not |
|---|---|---|---|
| `EcHID::GetDataVersion` | 0x14001c030 | `00 A0 00 00 00 …` | sürüm [4..5]/[6..7] |
| `EcHID::GetSystemStatus` | 0x14001c510 | `00 A0 00 00 <type> …` | çağıranlar: type **4** (OC yeteneği), **3** (AC), **2** (battery boost) |
| `EcHID::GetOCProfile` | 0x14001cae0 | `00 A0 02 00 02 00 00 00` | sabit `0x20002a000` |
| `EcHID::GetDeviceStatus` | 0x14001d1e0 | `00 A0 0A 00 02 02 00 00` | sabit `0x202000aa000`; indeks baytı kodda **2** |
| `EcHID::SetDeviceStatus` | 0x14001d870 | `00 A0 0A 00 01 02 01 00 <u16 a> <u16 b>` | sabit `0x10201000aa000`; **tek yazma komutu** |
| `EcHID::GetSystemHealthInformationV1` | 0x14001dec0 | `00 A0 00 00 <type>`, alt komut `8` (`local_288._2_2_ = 8`) | yeni okuma |

- `SetDeviceStatus`'un **tek çağıranı** `kSvcCmdHIDSetKBBLoff30sControl` (`FUN_1400103f0`) → klavye ışığının 30 saniyede kapanması (a = parlaklık, b = süre) [Kesin].
- `GetDeviceStatus`'un **tek çağıranı** `kSvcCmdHIDGetKBBLoff30sControl` (`FUN_140010540`), indeks 2 [Kesin].
- `EcHID::Set*` ailesinde `SetDeviceStatus` dışında hiçbir üye yok; RTTI/log etiketlerinde `SetOCProfile`, `SetOperatingMode`, `SetSystemStatus` **geçmiyor** [Kesin — string tablosu tam].
- Yanıt doğrulaması değişmemiş: `payload[0..1] == 0xE000` değilse `"HID return code: %04X"`, alt komut yankısı uyuşmazsa hata (`FUN_140020db0` satır 134–150) [Kesin].

### 3.5 `check_EC_HID_support` (0x1400115b0)

`GetDataVersion` → `EC_HID_Version`; `GetSystemStatus(4)` → `EC_HID_OC_Capability`; `GetOCProfile` **başarılıysa** `EC_HID_Support=1` + log `"Support EC HID device"` [Kesin]. `GetOCProfile`'un dönen verisi **hiç ayrıştırılmıyor**, yalnız başarı/başarısızlık ölçülüyor [Kesin] — yani REA-9 §E4'teki "GetOCProfile [5] baytı mod olabilir" tahmini bu sürümde **desteklenmiyor**; hiçbir tüketici o baytı mod olarak okumuyor.

### 3.6 Mod tuşu

`WindowsMessageLoop::WindowsInput` (`FUN_140017670`): `EC_HID_Support == 1` iken PredatorSense tuşu (WM_* 0x75) mesajı için `"EC HID transition mode ignore sense key action"` yazıp **hiçbir şey yapmıyor** (satır 69 ve 134) [Kesin]. Bu sürümde de tuşun EC tarafından işlendiği yorumu güçleniyor [Güçlü çıkarım].

---

## 4. `AcerAgentService` 1.2.2111.3 — mod isteğinin gerçek akışı

### 4.1 `EC_HID_Support` bayrağı nereden geliyor

`FUN_14001f800` (pipe bağlantı kurulumu, `\pipe\predatorsense_hardware_service_`):

```c
RegGetValueW(..., L"SOFTWARE\\OEM\\AcerAgentService", L"EC_HID_Support", ...);
DAT_14009ff88 = (int)local_38 == 1;                     // satır 61
```

Yani `DAT_14009ff88` = kayıt defterindeki `EC_HID_Support` değerinin 1 olması [Kesin].

### 4.2 SET `OPERATING_MODE` (FUN_14002b8b0) — EC HID makinesinde mod **yazılmıyor**

```
537:  memcmp(puVar10,"OPERATING_MODE",0xe) == 0
      → mod değeri JSON'dan int32 olarak okunur (dönüşüm yok)
576:  RegGetValueW(... L"LightSetting", L"KeyBoardArea", ...)
      → KeyBoardArea == 0 (per-key) ise renk tablosundan renk seçilip
668:    FUN_14001c700(0, 0x22, renk, 0, 0x32, 0)      // AcerLightingService: SetDeviceLightingMode(effect 0x22)
674: LAB_14002c80c:
675:  if (DAT_14009ff88 != '\0') {                     // EC_HID_Support == 1
679:     RegGetValueW(... L"LightSetting", L"KeyBoardHID", ...)
         → KeyBoardHID == 1 ise aynı renk tablosu (§4.4)
832:       FUN_14001c700(0, 0x22, renk, 0, 100, 0)
         → yanıt {"result":"0"} yazılır ve **return**     // pipe 0x15 GÖNDERİLMEZ
      }
858:  uVar13 = FUN_14003db10(uVar5);                   // yalnız EC_HID_Support == 0 iken buraya gelinir
      → PSSocket::Set_Operating_Mode → FUN_140019b90 → FUN_14005bf40(pipe, 0x15, 1, 4)
```

- `FUN_14001c700` = `namedpipe_lighting_service_function::SetDeviceLightingMode` (`devId, effectIndex, …`), log etiketi `"devId:%d effectIndex:%d speed:%d brightness:%d direction:%d color: #%02X%02X%02X%02X"` [Kesin].
- **EC HID makinesinde ne pipe 0x15, ne WMI, ne EC HID yazımı var; yalnız aydınlatma efekti + `result 0`** [Kesin].
- 1.2.2108.1'de de aynı yapı var (`FUN_14002b290` satır **597** `if (DAT_1400afb68 != '\0')`, satır **787** `FUN_14003d5b0(uVar8)` → `FUN_140019aa0` 0x15); iki sürümde de set yanıtı `"0"` [Kesin — eski binary'deki `DAT_14008ae60` sabiti `"0"` olarak okundu].

### 4.3 GET `OPERATING_MODE` (FUN_140028810)

```
246: memcmp(puVar10,"OPERATING_MODE",0xe) == 0
249:   if (DAT_14009ff88 != '\0') → yanıt {"result":"5"} ve return
```

`"5"` sabiti `DAT_14007e180`'den okundu (VA→dosya eşlemesi ile doğrulandı). Aynı davranış 2108.1'de de var (`DAT_14008af00` = `"5"`) [Kesin]. Yani EC HID makinesinde mod **firmware'den okunmuyor**; NitroSense modu kendi profilinden gösteriyor.

### 4.4 Flaş rengini ne seçiyor?

Aynı kodda iki özdeş renk tablosu var (satır 617–660 ve 781–800), **istek gövdesindeki mod tamsayısıyla indeksleniyor**:

```
0 #FFFFFF · 1 #00AEC7 · 2 #00AEC7 · 3 #00AEC7 · 4 #2E09C7 · 5 #C700FF · 6 #10DC00
```

Renk, `SetDeviceLightingMode(devId 0, effect 0x22, renk, yön 0, hız 50/100, parlaklık 0)` çağrısıyla **yazılan değer** olarak gidiyor [Kesin]. EC'nin bildirdiği bir moddan türetilmiyor. (REA-9'daki "BGR okunursa turuncu" gözlemi bu tabloyla tutarlı: `#00AEC7`.)

### 4.5 Agent'ta EC HID erişimi

`AcerAgentService.exe` içinde `HidD_*` / report 0xA0 kodu **yok**; EC HID'ye erişim tamamen `AcerHardwareService` ve `AcerSysHardwareService` üzerinden [Kesin, import taraması]. Agent'ın EC HID ile ilgili tek işi `kSvcCmdHID*` (0x40/0x41/0x42) çerçevelerini hardware servise iletmek.

---

## 5. `AcerLightingService` 1.0.1051.3 + `AcerECKeyboardController.dll` 1.0.3.15

- Lighting servisi EC HID'yi yalnız **klavye arka ışığı zamanlayıcısı** için kullanıyor: `EcHID::SetDeviceStatus` (`FUN_140020db0`, sabit `0x10201000aa000` → `00 A0 0A 00 01 02 01 00 …`), `GetDeviceStatus`, `GetDataVersion` [Kesin].
- `"SetOperatingMode"` dizgesi burada **`OpenRGBClient::OpenRGBSetOperatingMode`** olarak geçiyor: efekt 0x22'nin OpenRGB adı, işletim moduyla ilgisi yok [Kesin].
- `AcerECKeyboardController.dll`: `AcerECKeyboardController::SetMode(mode, speed, direction, brightness, r, g, b)` → 16 baytlık `input_data` kuran bir **aydınlatma** yolu; HID cihazı `AcerHIDKeyboard` (LightingHID) ve OpenRGB alan raporları [Kesin]. Bu, EC HID (0x174B / 0xA0) koleksiyonu **değil**.
- Sonuç: mod yazımı bu iki bileşende de yok [Kesin].

---

## 6. `AcerSysHardwareService` 1.0.1020.4 (system monitor)

- Kendi `check_EC_HID_support`'ı var, `HKLM\SOFTWARE\OEM\AcerSysMonitorService\EC_HID_Support` altına yazıyor [Kesin].
- EC HID üzerinden **tek yazma**: `EcHID::SetDeviceStatus` ← `kSvcCmdHIDSetDFRMode` (DFR = dinamik yenileme hızı) [Kesin].
- `SetGamingMiscSetting` yalnız **genel** `kSvcCmdWMISetGamingMiscSetting` işleyicisinde (`FUN_14000bad0`) var; bu bir WMI passthrough, moda özel değil [Kesin].
- `AcerSysMonitorService.exe` içindeki `OPERATING_MODE` dizgesi bir **aydınlatma efekti adı** (ASCII efekt tablosu, `WATER/FIREBALL/…/OPERATING_MODE/…`) [Kesin].

---

## 7. NitroSense 5.2.84 ön yüzü (`app.asar`)

`app/resources/app.asar` açıldı (6469 dosya). İlgili yer `dist/main/main.js` (+ `dist/widgets/main/main.ce24a9a875916226.js` renderer).

| Bulgu | Kanıt (arama anahtarı / karakter ofseti) |
|---|---|
| EC HID tespiti: `this.bEC_HID_Support = 1 == this.hidInfo.oc_profile` | `CheckHID` — `main.js` @124853 (`Does not support HID…` @125030) |
| EC HID makinesinde **mod okuması atılıyor**: `getUpdatedData(OPERATING_MODE)` → `return null` (log: `"EC_HID operating mode for lighting ,updated"`) | `IF_EC_HID_Machine_Func` + `I.updated` — `main.js` @125510 |
| EC HID makinesinde mod **yazımı atlanmıyor**: aynı işlev `I.set` için `return false` → `setData` devam eder, `Local_OpMode = t`, `adapter.setDeviceData("OPERATING_MODE", t)` | `IF_EC_HID_Machine_Func` `I.set`; `setData` içindeki `"[pss]hid. skip set data"` dalı **çalışmıyor** (`main.js` @122062, `setData` @126468) |
| `SUPPORT_OPERATING_MODE_CAPABILITY` okuması EC HID'de atlanıyor | `IF_EC_HID_Machine_Func` içinde `"EC_HID SUPPORT_OPERATING_MODE_CAPABILITY"` |
| Arayüz AC'de modu **senaryo profilinden** gösteriyor (`CurrentProfile.opMode`) | `get currentMode()` (REA-9 §6 ile aynı) |
| Renderer: `operatingMode` veri modeli `Vr.OPERATING_MODE` üzerinden main'e gidiyor | `dist/widgets/main/main.ce24a9a875916226.js` (~760268, ~1302720) |

Yani: **NitroSense UI modu gerçekten "ayarla" diyor** (set atlanmıyor), ama agent §4.2'deki EC HID dalında isteği yutuyor. Kullanıcının gördüğü "moda göre renkli flaş" tam olarak bu dalın aydınlatma çağrısıdır [Kesin].

---

## 8. Sorulara doğrudan cevaplar

| Soru | Cevap | Etiket |
|---|---|---|
| Bu sürümde `EC_HID_Support==1` dalı ne yapıyor? | Modu hiçbir yere yazmıyor; `KeyBoardHID==1` ise efekt 0x22 ile renk flaşı yapıp `result 0` dönüyor (`FUN_14002b8b0` 674–845) | [Kesin] |
| `HidD_SetFeature` çağıranlar / report 0xA0 çerçeveleri | 5 okuma (sürüm, sistem durumu, OC profili, cihaz durumu, sağlık) + 1 yazma (`SetDeviceStatus`); tablo §3.4 | [Kesin] |
| payload[2..5] alt komut/tip baytları | [2..3] u16 komut (0 sürüm, 2 OC profili, 8 sağlık, 0x0A cihaz durumu), [4] = 1 set / 2 get / tip numarası, [5] = cihaz indeksi (yalnız 2) | [Kesin] |
| Mod değerinin ofseti/dönüşümü (EC tarafı) | **Yok** — mod değeri EC çerçevesinde hiçbir zaman yer almıyor; yalnız `(mode<<8)|0x0B` WMI girişi ve renk tablosu indeksi | [Kesin] |
| Modu OKUYAN EC komutu | **Yok**. `GetOCProfile[5]` mod değil (hiç ayrıştırılmıyor); `GetSystemStatus` tipleri 2/3/4; `GetDeviceStatus` indeksi 2 | [Kesin] |
| `GetOCProfile[5]` mod mu? | Hayır; yalnız "OC profili var mı" başarı ölçütü | [Kesin] |
| Klavye flaşının rengini ne seçiyor? | **Yazılan mod değeri** → sabit renk tablosu → `SetDeviceLightingMode(0, 0x22, …)`; EC'nin bildirdiği mod değil | [Kesin] |
| Pipe tablosunda yeni mod komutu? | Yok. Yeni: 0x16 (DTS capability), 0x27 (GetBIOSLogo), 0x40 (HID health). 0x13/0x14/0x15 anlamları **değişmedi** | [Kesin] |
| `app.asar`'da EC HID'li modelde mod akışı | UI set gönderiyor → agent yutuyor; UI modu profilden gösteriyor | [Kesin] |
| AN16-61'de modu kim değiştiriyor? | Statik kanıta göre **hiçbir yazılım yolu yok**; mod tuşunu EC kendisi işliyor olmalı ("EC HID transition mode ignore sense key action") | [Güçlü çıkarım] |
| NitroLite neden hep turuncu? | NitroLite aydınlatma flaşı yapmıyor; firmware 0x0B'yi yok saydığı için mod değişmiyor, klavye varsayılan (Balanced = turuncu) kalıyor | [Güçlü çıkarım] |

### 8.1 Önemli ayrım: NitroLite agent'ı değil, hardware servisi konuşuyor

`NitroLite.Windows/Core/Hardware/Wmi/NativeProfileLog.cs:20` → `PipeName = "predatorsense_hardware_service_"`. NitroLite doğrudan **hardware service** pipe'ına 0x15 yazıyor; agent'ın §4.2'deki EC HID kısayolu bu yolu **etkilemiyor**. Yani NitroLite'ta WMI yazımı gerçekten oluyor, firmware yok sayıyor [Kesin + kullanıcı gözlemi].

---

## 9. NitroLite için öneri

### 9.1 Önerilen çerçeve: **YOK** (EC HID ile mod yazılmasın)

Diskteki resmi yığında (NitroSense 5.2.84 / agent 1.2.2111.3 / hardware 1.2.2111.5 / lighting 1.0.1051.3 / sysmonitor 1.0.1020.4) mod yazan bir EC HID çerçevesi **bulunamadı**. Tahminle `SetDeviceStatus` indeksi (1, 3, 4…) veya yeni bir alt komut denemek EC'de tanımsız davranış riski taşır. **Bayt bayt çerçeve önerilmiyor.**

### 9.2 Mevcut yol korunmalı (protokol doğru)

```
oku : 14 00 00                                   → 8 bayt (u64 ham) ; mod = (raw>>8)&0xFF ; raw&0xFF == 0 ise geçerli
yaz : 15 00 01 04 00 00 00 <int32 mode LE>       → 4 bayt (uint32) ; 0 = firmware kabul, 0xFFFFFFFF = WMI hatası
```

Bu çerçeveler 2111.5'te de birebir aynı [Kesin, §3.2]. Ek olarak: `raw` düşük baytı (status) 0 değilse okuma geçersiz sayılmalı (hardware servisi de böyle yapıyor).

### 9.3 "Uygulandı" iddiası EC HID makinelerinde kaldırılmalı

1. Tespit (salt okuma, G/Ç yok):
   - `HKLM\SOFTWARE\OEM\AcerAgentService` → `EC_HID_Support`, `EC_HID_Version`, `EC_HID_OC_Capability`;
   - yedek: SetupAPI ile VID `0x1025`, PID `0x174B`, `UsagePage 0xFF05`, `Usage 0x0001` koleksiyonunu **yalnız caps/attributes** okuyarak listelemek (feature raporu göndermeden).
2. `EC_HID_Support == 1` ise: write + read-back eşleşse bile durum **"yazıldı, firmware etkisi doğrulanamadı (EC HID platformu)"** olarak raporlanmalı; UI'da "mode is not software-controlled on this model" notu.
3. Log metni önerisi: `pipe 15 set -> 0; read-back matches; EC_HID_Support=1: NitroSense/agent also writes nothing (static REA-10), effect unverified`.

### 9.4 Opsiyonel, düşük riskli doğrulama (yalnız kullanıcı onayı + R3 süreci)

- `Global\ECHIDFeatureVID_1025&PID_174B` mutex'i alınarak **yalnız** `GetDataVersion` (`A0 | 00 A0 00 00 00 …`) ve `GetOCProfile` (`A0 | 00 A0 02 00 02 00 00 00`) okunabilir; ikisi de Acer'ın kendi kodunda okuma amaçlı kullanılıyor.
- **Bu bile feature raporu göndermektir**; Acer servisleri çalışırken mutex'siz yapılmamalı. Mod okumak için **kullanılmamalı**: bu rapordaki kanıta göre mod değeri bu yanıtlarda yok [Kesin].

### 9.5 Riskler

| Risk | Açıklama |
|---|---|
| Yanlış EC komutu | Bilinmeyen alt komut/cihaz indeksi EC'de tanımsız davranış: fan/güç durumu, klavye kilidi, EC donması, kalıcı EC ayarı. Geri alma yolu yok. |
| Mutex yarışı | `Global\ECHIDFeatureVID_1025&PID_174B` alınmadan yapılan her erişim AcerLightingService/HardwareService ile çakışır. |
| Yanlış "başarı" | Firmware 0x0B'yi kabul edip yok saydığı için read-back kanıt değil; kullanıcıya "uygulandı" demek yanıltıcı. |
| NitroSense ile çekişme | NitroSense AC/DC ve kilit olaylarında kendi profil modunu yeniden uygular (REA-9 §6). |
| GPU OC yan etkisi | Performance/Turbo WMI yolu GPU OC seviyesini değiştirir (hardware servisinin bilinçli davranışı). |

---

## 10. Kalan bilinmeyenler ve doğrulama yolu

1. **AN16-61'de gerçekten kurulu sürümler bilinmiyor.** Bu rapor Acer'ın AN16-61 için yayınladığı 5.2.84 setini analiz ediyor. Kullanıcıdan salt-okuma olarak istenebilecekler: `sc qc AASSvc` çıktısı, `AcerHardwareService.exe`/`AcerAgentService.exe` FileVersion, `HKLM\SOFTWARE\OEM\AcerAgentService` altındaki `EC_HID_Support`, `EC_HID_Version`, `EC_HID_OC_Capability`, `LightSetting\KeyBoardHID`, `LightSetting\KeyBoardArea`.
2. **Modu gerçekten kim değiştiriyor?** Statik kanıt "yazılım yazmıyor" diyor; EC'nin kendi tuş işlemesi en güçlü açıklama [Güçlü çıkarım]. Doğrulaması yalnız gözlemle olur: NitroSense'te mod değiştir → fan devri/GPU OC değişiyor mu? Mod tuşuna bas → değişiyor mu? (Bu raporda **çağrı yapılmadı**.)
3. **BIOS 1.53 paketi** analiz edilmedi (flaş aracı; çalıştırılmayacaktı). EC firmware'i içinde mod komutu varsa bile yalnız EC firmware decompile'ı ile bulunur; bu kapsam dışı.
4. **ARM64 varyantları** decompile edilmedi; x64 ile aynı kaynak oldukları varsayıldı [Tahmin].
5. **EC HID'in gerçek komut sözlüğü** Acer tarafından yayınlanmıyor; `SetDeviceStatus` cihaz indekslerinin tam listesi (2 dışında) hiçbir ikilide görünmüyor. Bu yüzden "indeks 1 = mod" gibi bir çıkarım **yapılmadı**.

---

## 11. Yeniden üretim

```bash
# 1) Resmi liste (43 kayıt) — sayfa HTML'i doğrudan API'siz okunabilir
curl -sS -A "Mozilla/5.0" "https://www.acer.com/us-en/support/product-support/AN16-61/downloads" -o an1661.html
# GDFiles URL'leri HTML içinde gömülü; boşluklar %20'ye çevrilerek indirilir.

# 2) Ghidra 12.2 headless decompile
export GHIDRA_INSTALL_DIR='C:\tools\ghidra_12.2_PUBLIC'
REA="<rea.mjs-yolu>"   # REA'nın rea.mjs yolu (kendi kurulumunuzdaki konum)
node "$REA" decompile-all "<x64>/AcerHardwareService.exe" --output dec/hw       --layout address
node "$REA" decompile-all "<x64>/AcerAgentService.exe"    --output dec/agent    --layout address
node "$REA" decompile-all "<x64>/AcerLightingService.exe" --output dec/light    --layout address
node "$REA" decompile-all "<x64>/AcerECKeyboardController.dll" --output dec/kbctl --layout address
node "$REA" decompile-all "<x64>/AcerSysHardwareService.exe"   --output dec/syshw --layout address

# 3) Pipe komut tablosu (anahtar +0, işleyici +8)
grep -n "local_.* = FUN_" dec/hw/functions/0x1400054a0.c        # yeni
grep -n "local_.* = FUN_" dec/hw_old/functions/0x140004ed0.c    # eski (karşılaştırma)

# 4) EC HID çerçeveleri
sed -n '/pseudocode/,$p' dec/hw/functions/0x14001d870.c   # SetDeviceStatus (00 A0 0A 00 01 02 01 00 …)
sed -n '/pseudocode/,$p' dec/hw/functions/0x14001cae0.c   # GetOCProfile  (00 A0 02 00 02 00 00 00)

# 5) Agent mod yolu
grep -n "OPERATING_MODE" dec/agent/functions/0x14002b8b0.c      # set
grep -n "OPERATING_MODE" dec/agent/functions/0x140028810.c      # get
sed -n '/pseudocode/,$p' dec/agent/functions/0x14001f800.c      # DAT_14009ff88 = EC_HID_Support==1

# 6) app.asar
node asar-extract.mjs app/resources/app.asar asar   # asar başlığı: u32@4 = header pickle boyu, u32@12 = json boyu
grep -n "bEC_HID_Support\|IF_EC_HID_Machine_Func" asar/dist/main/main.js
```

Decompile çıktıları `%TEMP%\rea-an1661\dec\` altında (geçici). Proje deposunda yalnız bu rapor var; hiçbir `NitroLite.*` dosyası değiştirilmedi, commit/push yapılmadı.
