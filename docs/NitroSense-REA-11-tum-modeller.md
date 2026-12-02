# REA-11: Acer Nitro/Predator model evreni — paketler, kontrol yolları ve uyumluluk veritabanı

**Tarih:** 2026-12-01 · **Kapsam:** acer.com'da yayınlanan 126 oyun modeli, 38 benzersiz ilgili paket (34'ü indirildi), 33 paket açıldı, 4 `app.asar`, 478 ikili envanteri, 2 yeni servis sürümü decompile edildi.
**Yöntem:** yalnız statik okuma + Ghidra 12.2 headless. Bu çalışma boyunca **hiçbir** Acer servisine, named pipe'a, TCP portuna, WMI metoduna ya da HID cihazına bağlanılmadı/yazılmadı; hiçbir yükleyici çalıştırılmadı, servis/sürücü kurulmadı. Proje kodu (`NitroLite.*`, `profiles.json`, `profile-flags.json`) **değiştirilmedi**; commit/push yok.
**Çıktılar:** bu rapor · [`acer-models/index.json`](acer-models/index.json) (model → paket metadata) · [`acer-models/candidates.json`](acer-models/candidates.json) (aday profil verisi, `verified:false`) · [`acer-models/PROGRESS.md`](acer-models/PROGRESS.md).
**Önceki raporlar:** [REA-4](NitroSense-REA-4-decompile-bulgulari.md) · [REA-6](NitroSense-REA-6-agent-service-ve-fan-kontrolu.md) · [REA-7](NitroSense-REA-7-tum-model-uyumluluk-matrisi.md) · [REA-8](NitroSense-REA-8-tum-modeller-sentez-uyumluluk.md) · [REA-9](NitroSense-REA-9-isletim-modu-ve-EC-HID.md) · [REA-10](NitroSense-REA-10-AN16-61-EC-HID-mod.md)
**Düzeltme (2026-12-01):** `candidates.json`'da `ecHid` alanı önce paket varlığından türetilmişti; bu yanlıştı ve düzeltildi — ayrıntı **§13**.

---

## 0. Sonuç önce

1. **Model evreni 126 koddur** ve tahminle üretilmedi: Acer'ın kendi `sitemap_usen.xml` dosyasındaki `product-support/<MODEL>` URL'lerinden çıkarıldı (10.034 ürün içinden oyun Regex'i). Her modelin indirme sayfası ayrı ayrı çekildi: **4.973 satır** metadata [Kesin, §2].
2. **Kontrol mimarisi model başına değil, nesil başına üçe ayrılıyor** [Kesin, §4]:
   - **Nesil A (2017–2022, Sense 2.x/3.x):** servis yok; UWP uygulaması + `Plugs/<Model>/` veri klasörü; kontrol WMI üzerinden; **fan sayısı ve klavye tipi model başına `HW_Support.ini`'de**.
   - **Nesil B (2022–2026, Sense 5.x):** `AcerAgentService` + `AcerHardwareService` + `AcerLightingService` + `AcerSystemMonitorService`; iki named pipe (`predatorsense_hardware_service_`, `systemmonitoring_hardware_service_`) + WMI + EC HID (report 0xA0).
   - **Nesil C (2026, `AcerSense` 1.2.2002.0, yalnız NL16-71G):** Inno Setup paketi; bu turda **açılmadı** (7-Zip/innoextract yok) → **kanıt yok** (§10.1).
3. **Pipe komut tablosu iki modern sürümde birebir aynı**: 36 anahtar (`0x07…0x27`, `0x40…0x42`). `0x13` = mod yeteneği, **`0x14` = mod oku, `0x15` = mod yaz**, `0x11/0x12` = fan tablosu yaz/oku [Kesin, §5]. NitroLite'ın bugünkü `0x14`/`0x15` kullanımı **doğru**.
4. **EC HID'de mod/fan yazan komut hâlâ yok.** Yeni bulgu: EC HID cihaz indeksi **3 = panel DFR modu** (`AcerSysHardwareService`, çerçeve `00 A0 0A 00 01 03 …`); indeks **2 = klavye arka ışığı** (`AcerHardwareService`) [Kesin, §6]. REA-10'un "indeks yalnız 2" ifadesi bu raporla **düzeltildi**.
5. **AN16-61'in model INI'si yok.** 5.2.x paketlerinde 42 model + `T7001` için `<Model>.ini` var; AN16-61 yok → GPU OC tablosu uygulanmıyor ve fan sayısı INI'den gelmiyor [Kesin, §7].
6. **Aynı sürüm numarası farklı ikili demek:** `AcerAgentService 1.2.2111.3` NitroSense 5.2.84'te `9d67f15e…`, Predator Sense 5.2.109'da `fa8c50e6…` [Kesin, §3]. NitroLite sürüm numarasına göre davranış ayırmamalı.

---

## 1. Yöntem, kaynaklar ve sınırlar

| Adım | Araç / komut | Sonuç |
|---|---|---|
| Model listesi | `https://www.acer.com/sitemap_usen.xml` (robots.txt'te ilan edilmiş sitemap; `/*/api/` yasak olduğu için API kullanılmadı) | 10.034 `product-support` modeli; oyun Regex'i → **126** |
| Model sayfaları | `https://www.acer.com/us-en/support/product-support/<MODEL>/downloads` | 126/126 HTTP 200, 0 hata; 2 sn aralık, 2 eşzamanlı istek |
| Paket seçimi | Ad bazlı: `Nitro Sense, Predator Sense, AcerSense, Acer Care Center, DES Driver, APP Base driver, DisplayBacklightCtrl, Game Assist, Quick Access, Acer QuickPanel, SpatialLabs EC` | **38 benzersiz** (dosya adı + sürüm) paket, **9,10 GB** |
| İndirme | `global-download.acer.com` (Acer'ın kendi CDN'i), sıradan tarayıcı UA, 2 sn aralık, 2 eşzamanlı | **34/34 başarılı, 4,11 GB**, hepsi SHA-256 |
| Çıkarma | `unzip` (hiçbir yükleyici çalıştırılmadı) | 33 paket, 4 `app.asar` (kendi yazılan `asar.mjs`) |
| Envanter | PowerShell `VersionInfo` (salt okuma) + SHA-256 | **478 ikili** |
| Model verisi | INI/JSON ayrıştırma | 43 modern model INI'si ×2 paket, 69 `Feature.ini`, 63 `HW_Support.ini` |
| Decompile | Ghidra 12.2 headless (`rea.mjs decompile-all`) | `AcerHardwareService 1.2.2111.4`, `AcerSysHardwareService 1.0.1020.0` |

**İndirilmeyenler (bilinçli):** `SpatialLabs EC 1.4.400/1.4.403` (2 GB × 2 — SpatialLabs **Experience Center**, 3D uygulaması, donanım kontrol yolu değil; yalnız PH315-55s listeliyor) ve `Acer QuickPanel 2.0.189/2.0.199` (2.0.204 ile aynı dal, tek model). BIOS paketleri **yalnız metadata** olarak `index.json`'da; hiçbiri indirilmedi.
**Tekilleştirme:** 38 benzersiz dosya; `PredatorSense_Acer_5.2.109_W11x64.zip` ile `Predator Sense_Acer_5.2.109_W11x64.zip` **farklı ad, aynı içerik** — üç ikilinin SHA-256'sı birebir aynı [Kesin]. Yalnız bir kez decompile edildi.

---

## 2. Model evreni

`index.json` → `counts`: **126 model**, **4.973 satır**, 38 benzersiz ilgili paket, 9,10 GB.

| Sense paketi | Model sayısı | Not |
|---|:-:|---|
| Nitro Sense **5.2.84** (2026-10-08) | 38 | modern nesil, EC HID'li makineler dahil (AN16-61) |
| Predator Sense **5.2.109** (2026-10-06/27) | 26 | modern nesil, Predator tarafı |
| Nitro Sense **3.01.3056** (W10/W11) | 23 | legacy, `Plugs/` veri klasörü |
| Predator Sense **3.00.3198** | 11 | legacy, `plugs/` + `Feature.ini` |
| Predator Sense **2.01.3005 / 2.00.3011** | 1 + 1 | PH317-51, PT715-51 — 2017 UWP |
| **AcerSense 1.2.2002.0** | 1 | NL16-71G — 2026, açılmadı (§10.1) |
| **Hiç Sense yok** | 25 | AN515-31/41/51, AN516-73G1/74G1, ANV16-I11/I12, NL15-71G, PH315-51/52/53, PH317-52/53/54/55, PH517-51/61, PH717-71/72, PT167Q, PT315-51/52, PT515-51/52, PT917-71 |

**Doğrulama notu:** PT167Q bir **projektör** kodudur (indirme sayfası 0 satır) — oyun Regex'i onu yanlışlıkla yakaladı, raporun hiçbir sayımında "Sense'li model" olarak kullanılmadı. AN516-73G1/74G1 ve ANV16-I11/I12 sayfaları dolu ama Sense paketi listelemiyor; bu modellerde Acer kontrol yazılımı **yok** [Kesin, sayfa içeriği].

Model kodları aileye göre: Nitro `AN15x/AN16/AN17/AN18/AN14/ANV/NL`, Predator `PH16/PH18/PH315/PH317/PH517/PH717/PHN/PT/PTN/PTX`. Sitemap'te `AN-A380`, `AN-B570` gibi masaüstü kartları da var; Regex `^AN\d` ile dışlandı.

---

## 3. Paket envanteri ve sürümler

### 3.1 Üç modern bileşen seti

| Bileşen | NitroSense 5.2.84 | Predator Sense 5.2.109 | Bu makinedeki eski set (REA-10) |
|---|---|---|---|
| AcerAgentService.exe | 1.2.2111.3 · `9d67f15e…` | 1.2.2111.3 · `fa8c50e6…` | 1.2.2108.1 |
| AcerHardwareService.exe | **1.2.2111.5** · `77672fd3…` | **1.2.2111.4** · `d0750f28…` | 1.2.2108.1 |
| AcerCentralService.exe | 1.2.2111.1 | 1.2.2111.0 | 1.2.2108.0 |
| AcerLightingService.exe | 1.0.1051.3 · `b5cc9d00…` | 1.0.1051.3 · `19f4988b…` | 1.0.1050.7 |
| AcerSysHardwareService.exe | 1.0.1020.4 | 1.0.1020.0 | 1.0.1019.0 |
| AcerSysMonitorService.exe | 1.0.1020.2 | 1.0.1020.0 | — |
| AcerSystemCentralService.exe | 1.0.1020.2 | 1.0.1020.0 | — |
| AcerECKeyboardController.dll | 1.0.3.15 | 1.0.3.15 | 1.0.3.10 |
| AcerECLightbarController.dll | 1.0.3.14 | 1.0.3.14 | 1.0.3.10 |
| AcerCCAgent.exe / QA / DI | 1.6.50 | 1.5.51 | — |
| AcerService.exe (swc) | 1.0.279.0 | 1.0.274.0 | — |
| UWP app.asar | 6.469 dosya | 6.894 dosya | — |

**Aynı sürüm ≠ aynı ikili.** `AcerAgentService` iki pakette de "1.2.2111.3" yazıyor ama SHA-256 farklı [Kesin, `inventory.json`]. NitroLite yetenek tespiti **sürüm numarasına** değil, **davranışa/ölçüme** dayanmalı (REA-10 §9.3 ile aynı sonuç).

### 3.2 Hangi ikili hangi yolu kullanıyor (`path-scan.json`)

| İkili | EC HID | `…hardware_service_` | `systemmonitoring_…` | WMI `AcerGamingFunction` | OpenRGB |
|---|:-:|:-:|:-:|:-:|:-:|
| AcerHardwareService.exe | ✔ | ✔ | – | ✔ | – |
| AcerAgentService.exe | – | ✔ | – | – | – |
| AcerLightingService.exe | ✔ | – | – | ✔ | ✔ |
| AcerSysHardwareService.exe | ✔ | – | ✔ | ✔ | – |
| AcerSysMonitorService.exe | – | – | ✔ | – | – |
| AcerECKeyboardController.dll | – | – | – | ✔ | – |
| AcerECLightbarController.dll | – | – | – | ✔ | – |
| SunrexUSBKeyboard.dll / DarfonUSBController.dll / OpenRGB.exe | – | – | – | – | ✔ |
| AcerService.exe (swc) | – | – | – | – | – |

→ Aydınlatmanın **üç** yolu var (EC HID, WMI, OpenRGB USB); hangisinin kullanılacağı donanım kimliğine göre seçiliyor. Bu, REA-8 §3.6 ile tutarlı [Kesin].

---

## 4. Üç nesil, üç mimari

### 4.1 Nesil A — Sense 2.x/3.x (2017–2022): servis yok, veri modelde

Paket yapısı: `<Ürün>.msi` + `Plugs/<Model>/` (NitroSense 3.01.3056) veya `plugs/<Model>/` (PredatorSense 3.00.3198). Her klasörde model verisi:

```
Plugs/Nitro AN515-58/Feature.ini     → MachineType, YearType, Planet9
Plugs/Nitro AN515-58/HW_Support.ini  → LightingType, ZoneDefaultColor, FanSupport, FanDtail, KeyboardSetting
Plugs/Nitro AN515-58/NitroSense.ini  → [OC_GPU] + [PCI\VEN_…] OC tabloları
```

- `HW_Support.ini [FanSupport] CPU/GPU/System` **model başına fan sayısı** [Kesin, 25 Nitro + 13 Predator dosyası].
- `[LightingType] Type:1` + `PerKey=0` + `[ZoneDefaultColor] Zone1..4` → **4 bölge, per-key yok** (incelenen 38 modelin tamamında) [Kesin].
- `[FanDtail] Type:1` (yazım Acer'ın), `[KeyboardSetting] Backlight/Sticky_Key/Windowskey1` [Kesin].
- Kontrol WMI üzerinden: `NitroSense.exe` içinde `SetGamingMiscSetting` dizesi var (legacy UWP EXE) [Kesin, `pkg/appxbundle/x64/NitroSense.exe`].

### 4.2 Nesil B — Sense 5.x (2022–2026): servisler + iki pipe + WMI + EC HID

Akış (REA-4/6/8/10 ile aynı, bu turda 5.2.109'da doğrulandı):

```
UI (NitroSense/PredatorSense UWP)
  → AcerAgentService  (OPERATING_MODE, fan politikası, profil)
      → predatorsense_hardware_service_ pipe (0x0D…0x15, 0x40…0x42)
      → WMI AcerGamingFunction (fan/telemetri)
  → AcerLightingService → EC HID (0xA0) | WMI | OpenRGB
  → AcerSystemMonitorService → systemmonitoring_hardware_service_ (0x40, 0x43, 0x44)
```

`AcerAgentService` içinde `EC_HID_Support == 1` ise `OPERATING_MODE` set isteği **modu hiçbir yere yazmaz**, yalnız klavye flaşı yapar — REA-10 §4.2'de adres adres kanıtlandı; bu turda 5.2.109 ikilisi **farklı SHA-256** olmasına rağmen aynı davranış doğrulandı (aynı sürüm numarası, aynı sınıf adları, `KYD100::EcHID` kümesi birebir) [Kesin].

### 4.3 Nesil C — `AcerSense` 1.2.2002.0 (2026)

Yalnız **NL16-71G** için yayınlanmış, 151 MB, **Inno Setup** paketi (`Inno Setup` işareti offset 732.940). 7-Zip/innoextract bu makinede yok; **çalıştırılmadı** ve açılmadı [Kesin: açılmadı]. İçinde EC HID/pipe var mı → **bilinmiyor** (§10.1). Bu model için `candidates.json`'da `generation: "acersense-2026"`, tüm yetenek alanları `null`.

---

## 5. `predatorsense_hardware_service_` komut tablosu — tam liste

2111.4 (`FUN_140004ed0`) ve 2111.5 (`FUN_1400054a0`) tabloları **aynı 36 anahtar**; işleyici adresleri farklı, isimler aynı [Kesin].

| Kod | Yetenek (`kSvcCmd…`) | Kod | Yetenek |
|---|---|---|---|
| 0x07 | WMIGetGamingSystemInformation | 0x1B | WMISetGamingMiscSetting |
| 0x08 | GPUGetCount | 0x1C | WMIGetGamingMiscSetting |
| 0x09 | GPUGetIdleState | 0x1D | SetStickyKey |
| 0x0A | GPUGetFrequency | 0x1E | GetStickyKey |
| 0x0B | GPUGetMaxFrequency | 0x1F | WMIGeFunction (Acer'ın yazımı) |
| 0x0C | GPUGetUsage | 0x20 | WMISetFunction |
| 0x0D | WMISetGamingFanGroupBehavior | 0x21 | GetKBBLoff30sControl |
| 0x0E | WMIGetGamingFanGroupBehavior | 0x22 | SetKBBLoff30sControl |
| 0x0F | WMISetGamingFanGroupSpeed | 0x23 | SetWinMenuKeyControl |
| 0x10 | WMIGetGamingFanGroupSpeed | 0x24 | GetWinMenuKeyControl |
| 0x11 | WMISetGamingFanTable | 0x25 | ApplyBIOSLogo |
| 0x12 | WMIGetGamingFanTable | 0x26 | RestoreBIOSLogo |
| **0x13** | **GetOperationModeCapbility** (Acer yazımı) | 0x27 | GetBIOSLogo |
| **0x14** | **GetOperationMode** | 0x40 | HIDGetSystemHealthInformation |
| **0x15** | **SetOperationMode** | 0x41 | HIDGetKBBLoff30sControl |
| 0x16 | GetDTSSoundModeCapability | 0x42 | HIDSetKBBLoff30sControl |
| 0x17 | GetDTSSoundMode | | |
| 0x18 | SetDTSSoundMode | | |
| 0x19 | WMISetGamingProfileConfiguration | | |
| 0x1A | WMIGetGamingProfileConfiguration | | |

**Anahtar → işleyici eşlemesi kanıtı:** tablo kaydı 16 bayt, `{key@+0, pad, handler@+8}`; dağıtıcı `FUN_14000a790` hash tablosunda `*(uint*)(node+0x10)` ile gelen kodu karşılaştırıyor. `0x15 → FUN_14000cee0` (içinde `kSvcCmdSetOperationMode`), `0x14 → FUN_14000cd60` (`GetGamingMiscSetting(0xB)` çağırıyor, 8 bayt yanıt). Yani **NitroLite'ın `0x14`/`0x15` seçimi doğru** [Kesin].

### 5.1 `systemmonitoring_hardware_service_` tablosu (1.0.1020.0, `FUN_140005720`)

| Kod | Yetenek | Kod | Yetenek |
|---|---|---|---|
| 0x0B | GPUGetMaxFrequency | 0x1A | WMISetGamingMiscSetting |
| 0x0C | GPUGetUsage | 0x1B | WMIGetGamingMiscSetting |
| 0x18 | WMISetGamingProfileConfiguration | 0x1E | WMIGeFunction |
| 0x19 | WMIGetGamingProfileConfiguration | 0x1F | WMISetFunction |
| 0x40 | HIDGetSystemHealthInformation | **0x43** | **HIDGetDFRMode** |
| | | **0x44** | **HIDSetDFRMode** |

→ **Panel DFR (Dynamic Frame Rate) modu** ilk kez bu raporda belgelendi; altında EC HID cihaz indeksi 3 var (§6). NitroLite için **aday** ama doğrulanmamış — bu rapor hiçbir çağrı yapmadı.

---

## 6. EC HID envanteri (report 0xA0)

Çerçeve biçimi (REA-10 ile aynı): `[0..1] = 00 A0`, `[2..3] = u16 komut`, `[4] = 1 set / 2 get`, `[5] = cihaz indeksi`, `[6..7] = 00 00`, gerisi 64 bayta tamamlanır.

| Komut | Çerçeve (ilk 8 bayt) | Cihaz | İkili | Adres |
|---|---|:-:|---|---|
| GetDataVersion | `00 A0 00 00 00` | – | hw 2111.5 | `0x14001c030` |
| GetSystemStatus (tip 2/3/4) | `00 A0 00 00 <tip>` | – | hw 2111.5 | `0x14001c510` |
| GetOCProfile | `00 A0 02 00 02 00 00 00` | – | hw 2111.5 | `0x14001cae0` |
| GetDeviceStatus | `00 A0 0A 00 02 **02** 00 00` | 2 | hw 2111.4 | `0x14001daf0` |
| SetDeviceStatus | `00 A0 0A 00 01 **02** 01 00` | 2 | hw 2111.4 | `0x14001e180` |
| GetDeviceStatus | `00 A0 0A 00 02 **03** 00 00` | **3** | syshw 1.0.1020.0 | `0x14001b390` |
| SetDeviceStatus | `00 A0 0A 00 01 **03** …` | **3** | syshw 1.0.1020.0 | `0x14001ba20` |
| GetSystemHealthInformationV1 | alt komut 8 | – | hw | REA-10 §3.4 |

**Cihaz indeksi 3 = panel DFR modu** [Kesin]: `0x14001b390`/`0x14001ba20` içindeki sınıf adı `acer::KYD100::EcHID::Get/SetDeviceStatus`; çağıranlar `0x14000d5d0` (`kSvcCmdHIDGetDFRMode`, log `"Output Panel DFR mode: "`) ve `0x14000d7a0` (`kSvcCmdHIDSetDFRMode`). Aynı iki çerçeve 1.0.1020.4'te de var (`0x1400167d0`, `0x140016e60`) — sürüm farkı yok [Kesin].

**Değişmeyen sonuç:** modu, fan devrini, fan eğrisini EC HID'e yazan komut **yok**; `EcHID` sınıfının tüm üyeleri şunlar [Kesin, `acer::KYD100::EcHID::*` dize kümesi, hw 2111.4 ve 2111.5 birebir]:
`CreateGlobalMutex, LockGlobalMutex, GetDataVersion, GetSystemStatus, GetOCProfile, GetOCProfileCap, GetACStatus, GetBatteryBoostStatus, GetSystemHealthInformation, GetSystemHealthInformationV1, GetDeviceStatus, SetDeviceStatus`.
Ayrıca `KYD100::KeyboardHID` (USB klavye, report **0x130**, `SetKeyboardBacklightingOff30s`, `SetWinMenuKeyControl`) ve `KYD100::TsHID` (dokunmatik) sınıfları **EC HID değil**, ayrı cihazlar [Kesin].

---

## 7. Model verisi: ne var, ne yok

### 7.1 Modern `<Model>.ini` (5.2.x, `AgentService/driver/x64/`)

5.2.84 ve 5.2.109 setleri **birebir aynı**: 42 model dosyası + `T7001.ini`, 159 `[PCI\VEN_…]` bölümü, tüm GPU OC değerleri aynı [Kesin, `ini-5284.json` = `ini-52109.json` diff = 0].

Bölüm envanteri: `[OC_GPU]` 42/42, `[PCI\VEN_…]` 159, `[OC_CPU]` 5, `[PL_CPU]` 5, Intel CPU blokları 3, `[SpecialHotkey]`/`[APPCenterDefault]`/`[HotkeyDefaultSettingGroup1..3]` 3, **`[FanSupport]` yalnız `Predator PTX17-71.ini`** (`CPU=1 GPU=2 System=0`) [Kesin].

Mod anahtarı taksonomisi (Acer'ın kendi verisi, 43 dosya):
| Şema | Dosya |
|---|:-:|
| `Quiet/Balanced/Performance/Turbo` | 21 |
| `Quiet/Default/Extreme/Turbo` | 15 |
| `Quiet/Default/Extreme` (Turbo yok) | 2 |
| `Quiet/Balanced/Performance` (Turbo yok) | 2 |
| `Quiet/Default/Performance` (Turbo yok) | 2 |
| bölüm yok (`RGBDevice.ini`) | 1 |

→ `Balanced ≡ Default`, `Performance ≡ Extreme` (REA-7 §2.3 ile aynı). **Değer birimi MHz ofset** (REA-7 §2.2); `RAM_*` VRAM ofseti.

**AN16-61 dahil 30 modern modelin INI'si yok** [Kesin]: `AN16-61, AN16-A91, AN16S-61, AN18-61, ANV14-62, ANV15-A31, ANV16-72, ANV16-A31, ANV16-A71, ANV16-I31, ANV16-I51, ANV16S-41/61/71/I51, ANV17-I31, PH16-73, PH18-73, PH18-I71/I72, PHN14-71, PHN16-73, PHN16-I31/I71, PHN16S-71/I51/I71, PHN18-72, PHN18-I71, PT14-52T`.
Sonucu: `PSSocket::Get_Fan_Amount` (`agent 0x14003a8c0`) önce `GetPrivateProfileStringW(L"FanSupport", L"CPU"…)` okuyor, dosya yoksa `NULL` dönüp WMI'a düşüyor; GPU OC tablosu da yok → **AN16-61'de fan sayısı WMI'dan, GPU OC yok** [Kesin kod + `[Güçlü çıkarım]` etkisi].

### 7.2 Legacy `HW_Support.ini` / `Feature.ini` (3.x `Plugs/`)

Plug klasörlerinde **38 `HW_Support.ini`** (25 Nitro + 13 Predator) ve **41 `Feature.ini`** var; bunlardan **32'si** 126'lık model listesiyle adıyla eşleşiyor (kalanı listede olmayan eski kodlar: `AN515-42/52/53`, `AN715-41`, `ANX`, `T9300`, `N9500-A`) [Kesin]. `candidates.json` bunları modele özgü alanlara taşıyor: `keyboard` (32), `fanCount` (33: 32 Plug + `Predator PTX17-71.ini`), `modes`/`gpuOc` (48), `legacyFeatures`. Paket düzeyindeki kabiliyetler (`ecHidDetection`, `chargeLimitWmi`, `panelDfr`) ayrı `packageCapabilities` altında tutuluyor; `chargeLimit`, `panelOverdrive`, `modeSwitchKey` modele özgü kaynak olmadığı için **null** (§13).

| Örnek | MachineType | FanSupport | LightingType | Bölge | Modlar (`Feature.ini`) |
|---|:-:|---|---|:-:|---|
| AN515-58 | 2 | CPU+GPU | Type 1, PerKey 0 | 4 | – (Nitro'da `OperationModeSupport` yok) |
| AN515-46/47 | 2 | CPU+GPU | Type 1, PerKey 0 | 4 | – |
| PH315-55 | 10 | CPU+GPU | Type 1 | 4 | Quiet+Normal+Extreme+Turbo |
| PH517-52 | 9 | CPU+GPU | Type 1 | 4 | Quiet+Normal+Extreme+Turbo, **MagForce=1** |
| PT516-51s/52s | 8 | 1 CPU + 2 GPU | Type 1 | 4 | Quiet+Normal+Extreme+Turbo |
| PT314-51s/52s, PT315-53, PT316-51s | 8 | CPU+GPU | Type 1 | 4 | Quiet+Normal+Extreme+Turbo |

`Feature.ini` ayrıca `MainFunction` (FanControl, Lighting, Monitoring, Overclocking, Hotkey, SoundMode, GameSync), `OverclockSupport`/`OverclockDetial` (GPUOCWMIRule, GPUOCWMINewRule), `PowerLimitSupport`, `AdapterType.SupportTwoAC`, `SilentMode`, `MobileSupport`, `KeyboardType.PerKey` bayraklarını taşıyor — **NitroLite için hazır yetenek tablosu** [Kesin].

### 7.3 Şarj limiti

`AcerQAAgent.exe` içinde `i3d::AcerWMI::GetBatteryHealthControl`, `SetBatteryHealthControl(BatteryIndex, BatteryHealthControl)` ve `BatteryHealthControlStatus` sembolleri var [Kesin, string]. Yani şarj limiti **WMI** yolundan, Quick Access ajanı üzerinden yürüyor; NitroSense 5.x servislerinde (`AcerHardwareService`, pipe) şarj limiti komutu **yok** [Kesin: pipe tablosunda böyle bir kod yok]. NitroLite'ın hangi WMI sınıfına gideceği bu turda **çözülmedi** (§10.3).

**Kanıt düzeyi uyarısı:** bu bir **paket düzeyi** kanıttır (ajanın ikilisi şarj limiti WMI çağrısını içeriyor), **modele özgü** değildir. Aynı ajan 126 modelin çoğuna kuruluyor; bir modelin gerçekten şarj limiti sunduğunu göstermez (EC/BIOS tarafı reddedebilir). Bu yüzden `candidates.json`'da `chargeLimit` **her modelde `null`** ve kabiliyet yalnız `packageCapabilities.chargeLimitWmi` altında duruyor (§13).

---

## 8. Sürüm farkları

| Karşılaştırma | Fark |
|---|---|
| `AcerAgentService` 1.2.2111.3 (5.2.84) ↔ 1.2.2111.3 (5.2.109) | Farklı ikili, aynı sınıf/EC HID kümesi; davranış farkı **bulunamadı** |
| `AcerHardwareService` 1.2.2111.4 ↔ 1.2.2111.5 | Pipe tablosu **36/36 aynı**; EC HID çerçeveleri aynı; 2111.5'te ek olarak `KYD100::GPU::NvAPIWrapper` sınıfları var (Predator derlemesinde yok) [Kesin] |
| `AcerSysHardwareService` 1.0.1020.0 ↔ 1.0.1020.4 | EC HID kümesi ve DFR çerçeveleri aynı [Kesin] |
| 1.2.2108.1 (eski, bu makine) → 2111.x | REA-10 §2: mod yolu değişmedi, yalnız `EC_HID_Support` kapısı |
| 5.2.84 ↔ 5.2.109 model INI'leri | Birebir aynı (43 dosya, 159 bölüm, 0 fark) |
| Legacy 3.01.3056 ↔ 3.00.3198 | Aynı `Plugs` şeması; Predator tarafında `Feature.ini` zengin, Nitro tarafında yalnız MachineType/YearType |

**Yeni komut:** pipe tarafında yeni kod **yok** (0x07…0x42 sabit). Tek yeni yetenek **0x43/0x44 panel DFR** (yalnız `systemmonitoring` servisinde, her iki 1020.x sürümünde de var).

---

## 9. NitroLite için öneriler

### 9.1 Nesil → yol eşlemesi

| Nesil | Mod yazma | Fan | Aydınlatma | Telemetri |
|---|---|---|---|---|
| **A** (Sense 2.x/3.x) | WMI `SetGamingMiscSetting((mode<<8)|0x0B)` | WMI fan tablosu | WMI + (bazı modellerde) USB | WMI |
| **B** (Sense 5.x) | pipe `0x15` (EC HID modelinde firmware yok sayabilir) | pipe `0x11/0x12`, `0x0D…0x10` | EC HID 0xA0 idx 2 / WMI / OpenRGB | pipe `0x07`, `0x40` |
| **C** (`AcerSense`) | **bilinmiyor** | bilinmiyor | bilinmiyor | bilinmiyor |

### 9.2 `profiles.json`'a eklenebilecek alanlar (öneri — uygulanmadı)

| Alan | Kaynak | Kapsam |
|---|---|---|
| `fanCount` | legacy `HW_Support.ini [FanSupport]` (32 model) veya WMI ölçümü | 32 modelde statik, gerisinde ölçüm |
| `keyboard.lightingType` / `perKey` / `zoneCount` | legacy `[LightingType]`, `[ZoneDefaultColor]` | 32 model |
| `modeNames[]` | modern `<Model>.ini` mod anahtarları veya `Feature.ini [OperationModeSupport]` | 34 modern + 13 Predator legacy |
| `gpuOcTable` | `<Model>.ini [OC_GPU]` + `[PCI\VEN_…]` | 34 modern model (AN16-61 **yok**) |
| `powerLimit` / `magForce` / `silentMode` / `twoAcAdapter` | `Feature.ini` | 13 Predator legacy |
| `hasModelIni` | `AgentService/driver/x64/<Model>.ini` varlığı | 64 modern modelin 34'ü |

### 9.3 Dürüst "desteklenmiyor" listesi

- **`SpatialLabs` (3D), `Acer QuickPanel`, `Game Assist`, `XPERI DTS Utility`, `Acer Assist`** kontrol yolu değil; NitroLite bunlara dokunmamalı [Kesin, §1 + `path-scan.json`].
- **25 modelde hiç Acer kontrol yazılımı yok** → o modellerde yalnız WMI'ın firmware'de açık bıraktığı metotlar denenebilir; statik kanıt yok.
- **Panel DFR (0x43/0x44)** yalnız `systemmonitoring` servisi olan makinelerde var; EC HID cihaz 3'e yazar. Doğrulanmadan açılmamalı.
- **`AcerECKeyboardController.dll`** WMI kullanıyor, EC HID değil — per-key RGB için doğru adres bu olabilir ama bu turda decompile edilmedi (§10.4).

### 9.4 Yapılmaması gerekenler

1. EC HID `SetDeviceStatus` cihaz indeksi 1/4/5… **denenmemeli**: Acer'ın kodunda yalnız 2 ve 3 var, diğerleri tanımsız [Kesin].
2. `EC_HID_Support == 1` iken pipe `0x15`'in "başarı" dönmesi **etki kanıtı değil** (REA-10 §9.3).
3. Sürüm numarasına göre davranış ayırmak yanıltıcı: 1.2.2111.3 iki farklı ikili (§3.1).

---

## 10. Kalan bilinmeyenler

1. **`AcerSense` 1.2.2002.0 (NL16-71G)** açılmadı — Inno Setup. Inno açabilen bir araç (innoextract) ile tek paket çıkarılabilir; o zaman nesil C'nin yolu belli olur.
2. **`AcerLightingService` 1.0.1051.3** decompile edilmedi (REA-10'da yalnız string taraması yapıldı). EC HID idx 2 dışında per-key yazımı varsa burada.
3. **Şarj limiti WMI sınıfı** doğrulanmadı: `AcerQAAgent` içinde `i3d::AcerWMI::SetBatteryHealthControl` var ama hangi WMI sınıf/metot adına bağlandığı statik olarak izlenmedi.
4. **`AcerECKeyboardController.dll` / `AcerECLightbarController.dll`**: WMI tabanlı, per-key/zone yazımı bu turda decompile edilmedi.
5. **ARM64 varyantları** decompile edilmedi; x64 ile aynı kaynak varsayıldı [Tahmin].
6. **Model→EC HID eşlemesi statik veriyle çözülemez:** EC HID varlığı çalışma anında `GetOCProfile` ile ölçülüyor (REA-10). `candidates.json`'da `ecHid.value` bu yüzden model adına **bilinmiyor (`null`)**; paketin algılama yeteneği ayrı alanda: `ecHid.packageCanDetect` / `packageCapabilities.ecHidDetection`. Tek istisnalar: AN16-41 `false` (ölçülmüş kayıt değeri, REA-9 §1) ve AN16-61 `null` + `strong-inference` (HID koleksiyonu var, kayıt yok) — bkz. §13.
7. **`Acer QuickPanel` 2.0.189/2.0.199** ve `SpatialLabs EC` indirilmedi (§1).

---

## 11. Yeniden üretim

```bash
# 0) çalışma alanı (depo dışı)
WS=%TEMP%\rea-acer-all ; mkdir -p %WS%\{dl,pkg,full,dec,web\models}

# 1) model listesi — sitemap (robots.txt'te ilan edilmiş, API değil)
curl -sS -A "Mozilla/5.0" https://www.acer.com/sitemap_usen.xml -o web/sitemap_usen.xml
#   product-support/<MODEL> URL'leri → oyun Regex'i (AN\d|ANV|NL|PHN?|PTX?|PTN) → 126 model

# 2) model sayfaları (2 sn aralık, 2 eşzamanlı)
node fetch-models.mjs        # web/models/<MODEL>.json  (tablo satırları: ad, açıklama, üretici, tarih, sürüm, data-size, href)

# 3) metadata indeksi
node gen-index.mjs           # docs/acer-models/index.json

# 4) tekilleştirilmiş indirme (BIOS hariç, 34 paket, 4,11 GB)
node dl.mjs                  # dl/*.zip + downloads.json (SHA-256)
bash extract.sh              # full/<paket>/ + pkg/<paket>.list.txt

# 5) UWP app.asar
find full -iname '*.appx' | grep -vi microsoft. | while read a; do
  unzip -q -o "$a" -d pkg/appx/$(basename "$a" .appx)
  node asar.mjs pkg/appx/$(basename "$a" .appx)/app/resources/app.asar pkg/asar/<hash>
done

# 6) envanter
powershell -File verinfo.ps1 > verinfo.json ; node inventory.mjs   # 478 ikili: FileVersion + SHA-256

# 7) model verisi
node ini-db.mjs "<...>/AgentService/driver/x64" ini-5284.json      # 43 INI, mod taksonomisi, GPU OC
node ini-db.mjs "<Predator 5.2.109 .../x64>"     ini-52109.json     # diff = 0
node feat-db.mjs                                                   # features.json (41 model Plug verisi)

# 8) decompile (yalnız yeni sürümler)
export GHIDRA_INSTALL_DIR='C:\tools\ghidra_12.2_PUBLIC'
node rea.mjs decompile-all "<Predator 5.2.109>/AgentService/driver/x64/AcerHardwareService.exe"       --output dec/hw21114    --layout address
node rea.mjs decompile-all "<Predator 5.2.109>/AcerSystemMonitorService/x64/AcerSysHardwareService.exe" --output dec/syshw10200 --layout address
node table-map.mjs dec/hw21114 0x140004ed0          # pipe tablosu (36 kod)
node table-map.mjs dec/syshw10200 0x140005720       # sysmonitor tablosu (11 kod, 0x43/0x44 DFR)
```

---

## 12. Kanıt dizini

| İddia | Kanıt |
|---|---|
| 126 model, 4.973 satır | `docs/acer-models/index.json` (`counts`), `web/models/*.json` |
| Pipe tablosu 36 kod, iki sürümde aynı | `dec/hw21114/functions/0x140004ed0.c`, REA-10 için `0x1400054a0.c`; `table-map.mjs` çıktısı §5 |
| `0x13/0x14/0x15` anlamı | `0x14000d4d0.c` (`GetOperationModeCapbility`), `0x14000d650.c` (`GetGamingMiscSetting(0xB)`), `0x14000d7d0.c` (`SetGamingMiscSettingBehavior`) |
| EC HID idx 2 = klavye | `0x14001daf0.c` (`0x202000aa000`), `0x14001e180.c` (`0x10201000aa000`) |
| EC HID idx 3 = panel DFR | `dec/syshw10200/functions/0x14001b390.c`, `0x14001ba20.c`, `0x14000d5d0.c`, `0x14000d7a0.c` |
| sysmonitor 0x43/0x44 | `dec/syshw10200/functions/0x140005720.c` |
| EC HID sınıf üyeleri (mod/fan yok) | `acer::KYD100::EcHID::*` dize kümesi, hw 2111.4 + 2111.5 birebir |
| 43 model INI'si, mod taksonomisi | `ini-5284.json`, `ini-52109.json` (diff 0) |
| AN16-61 INI yok | `ini-5284.json` anahtar kümesi; `Nitro AN16-61.ini` yok |
| `[FanSupport]` yalnız PTX17-71 | `ini-5284.json` → `fanSupport != null` sayısı = 1 |
| Fan sayısı INI'den | `agent 0x14003a8c0` (`PSSocket::Get_Fan_Amount`, `GetPrivateProfileStringW(L"FanSupport",…)`) |
| Legacy fan/klavye verisi | `full/NitroSense_Acer_3.01.3056_W11x64/…/Plugs/*/HW_Support.ini`, `features.json` |
| Predator yetenek bayrakları | `full/PredatorSense_Acer_3.00.3198_W11x64/…/plugs/*/Feature.ini` |
| Şarj limiti WMI | `AcerQAAgent.exe` içinde `i3d::AcerWMI::SetBatteryHealthControl` |
| Aynı sürüm ≠ aynı ikili | `inventory.json` SHA-256 (agent 2111.3 iki farklı hash) |
| Legacy app WMI kullanıyor | `pkg/appxbundle/x64/NitroSense.exe` içinde `SetGamingMiscSetting` |
| Hangi ikili hangi yol | `path-scan.json` (§3.2 tablosu) |

**Depo durumu:** yalnız `docs/NitroSense-REA-11-tum-modeller.md`, `docs/acer-models/index.json`, `docs/acer-models/candidates.json`, `docs/acer-models/PROGRESS.md` eklendi. Hiçbir ikili/paket depoya konmadı; `NitroLite.*`, `profiles.json`, `profile-flags.json` değişmedi; commit/push yapılmadı.

---

## 13. Düzeltme kaydı — `ecHid` ve aynı hata sınıfındaki diğer alanlar (2026-12-01)

### 13.1 Hata neydi

`candidates.json`'ın ilk sürümünde `ecHid` alanı **paketin içinde EC HID kodu bulunmasından** türetilmişti: Sense 5.x paketi kurulabilen her modele `true`, legacy (Sense 2.x/3.x) her modele `false`. Bu **yanlış bir çıkarımdı** [Kesin].

`EC_HID_Support` modele ya da pakete göre sabit bir özellik değil; `AcerHardwareService` bu değeri **çalışma anında ölçüyor** (REA-10 §3.5):

1. `check_EC_HID_support` önce EC HID üzerinden `GetDataVersion` (`00 A0 02 00 02 …`) deniyor,
2. sonra `GetOCProfile` (`00 A0 02 00 02 …` çerçevesinin profil yanıtı),
3. `GetOCProfile` başarılıysa `HKLM\SOFTWARE\OEM\AcerAgentService\EC_HID_Support = 1` yazıyor, değilse `0`.

Aynı `AcerHardwareService.exe` hem EC HID olan hem olmayan makinelere kuruluyor; o yüzden ikilinin içinde EC HID sınıfı (`acer::KYD100::EcHID::*`) bulunması **o makinenin EC HID olduğunu göstermez** [Kesin].

**Karşı kanıt:** gerçek bir **AN16-41** (BIOS 1.27, NitroSense 5.x servisleri kurulu, yani `packageCanDetect: true`) makinede kayıt defteri değeri `EC_HID_Support = 0` okundu; aynı makinede `Model_Name_1st = "Nitro AN16-41"`, `KeyBoardArea = 4` (REA-9 §1, satır 21). Yani paket "algılayabilir", makine ise EC HID **değil**.

### 13.2 Yeni şema

```json
"ecHid": {
  "value": null,                  // model adına bilinmiyor; yalnız modele özgü kanıt varsa true/false
  "packageCanDetect": true,       // paketteki servis EC HID'yi algılayabiliyor mu (paket yeteneği)
  "evidence": "runtime",          // exact | runtime | strong-inference
  "source": "...",
  "note": "EC_HID_Support, AcerHardwareService tarafından çalışma anında GetOCProfile ile ölçülür; paket varlığı makinenin EC HID olduğunu göstermez."
}
```

`evidence` değerleri: **exact** = modele özgü dosya (o modelin `<Model>.ini`/`Settings.json`/`HW_Support.ini`/`Feature.ini` satırı) veya gerçek cihaz ölçümü; **runtime** = değer ancak makinede çalışırken ölçülür; **strong-inference** = güçlü ama dolaylı kanıt (ör. HID koleksiyonu görülmüş, kayıt okunmamış).

Modele özgü tek iki istisna:

| Model | `value` | `evidence` | Kanıt |
|---|---|---|---|
| AN16-41 | `false` | `exact` | REA-9 §1: `EC_HID_Support = 0` (BIOS 1.27, servisler kurulu) |
| AN16-61 | `null` | `strong-inference` | REA-10 §0/§1 + issue 3 donanım raporu: `VID 0x1025 / PID 0x174B / UsagePage 0xFF05 / Usage 0x0001 / report 0xA0` koleksiyonu var; `EC_HID_Support` kaydı **henüz okunmadı** |

AN16-61 için `value` bu yüzden `null`: HID koleksiyonunun varlığı `GetOCProfile`'ın başarılı olduğunu kanıtlamaz (cihaz açılıp yanıt vermeyebilir). Kayıt okunana kadar `true` yazmak, düzeltilen hatanın aynısını tekrarlamak olurdu.

### 13.3 Sayılar

| Alan | Önce | Sonra | Değişen model |
|---|---|---|---|
| `ecHid.value` | `true` 64 · `false` 61 · `null` 1 | `true` **0** · `false` **1** · `null` **125** | **125** (64 `true` → 63 `null` + AN16-41 `false`; 61 `false` → `null`; NL16-71G `null` kaldı) |
| `ecHid.packageCanDetect` | yok | `true` 64 · `false` 61 · `null` 1 | yeni alan |
| `chargeLimit` | 64 modelde string (`AcerQAAgent` → `SetBatteryHealthControl` dizesinden) | **126 `null`** | 64 |
| `modeSwitchKey` | 12 modelde `Feature.ini [MagForce]`'den türetilmiş (13 `Feature.ini`'de `MagForceKeyLighting` var, 12'si 126'lık listeye eşleşiyor) | **126 `null`** | 12 |
| `panelOverdrive` | 126 `null` | 126 `null` | 0 |
| `fanCount` | 32 | 33 | +1 (`Predator PTX17-71.ini [FanSupport]`) |
| `serviceSet` | düz sözlük | `{value, source, evidence:"exact"}` | 126 (şema) |

Korunan modele özgü alanlar (hepsi `evidence: "exact"`, kaynak o modelin kendi dosyası): `keyboard` 32, `fanCount` 33, `modes` 48, `gpuOc` 48, `ini` 38, `legacyFeatures` 35. `mux` ve `fanRpm` tüm modellerde `null` (statik kaynak yok). `verified` her kayıtta `false`.

### 13.4 Paket kabiliyetleri artık ayrı: `packageCapabilities`

Paket düzeyindeki üç kabiliyet model alanlarından çıkarılıp her modelin `packageCapabilities` bloğuna taşındı (`evidence: "package"` / `"package-string"`):

| Alan | Değer | Kaynak |
|---|---|---|
| `ecHidDetection` | `true` (Sense 5.x) | `AcerHardwareService.exe` → `check_EC_HID_support` → `GetDataVersion`/`GetOCProfile` → kayıt defteri yazımı |
| `chargeLimitWmi` | `"AcerQAAgent.exe → i3d::AcerWMI::SetBatteryHealthControl / GetBatteryHealthControlStatus"` | `AcerQAAgent.exe` dize tablosu |
| `panelDfr` | `true` (systemmonitoring olan paketlerde) | `AcerSysHardwareService.exe` pipe `0x43/0x44` + EC HID `SetDeviceStatus` indeks 3 |

Bu üç alan **"bu modelde çalışır" demek değil**; "bu paket bu yolu biliyor" demek. Modelin gerçekten sunup sunmadığı ancak cihazda ölçülür (fan sayısı, şarj limiti desteği, panel tipi).

### 13.5 Aynı hata sınıfı için tarama

Kural: *bir donanım özelliği yalnız "paket şunu içeriyor" diye modele yazılmaz; ya o modelin kendi veri dosyası ya da cihaz ölçümü gerekir.* Bu kurala göre taranan alanlar:

| Alan | Eski kaynak türü | Karar |
|---|---|---|
| `ecHid` | paket ikilisi | **düzeltildi** → `null` + `packageCanDetect` |
| `chargeLimit` | paket ikilisindeki dize | **düzeltildi** → `null` + `packageCapabilities.chargeLimitWmi` |
| `panelOverdrive` | — | zaten `null` |
| `modeSwitchKey` | `Feature.ini [MagForce]` (Predator'da **manyetik anahtar**, mod tuşu değil) | **düzeltildi** → `null`; `MagForce` artık yalnız `legacyFeatures.magForce` altında, doğru adıyla |
| `mux`, `fanRpm` | — | `null` |
| `keyboard`, `fanCount`, `modes`, `gpuOc`, `ini`, `legacyFeatures` | o modelin kendi INI/`Settings.json` dosyası | korundu (`exact`) |
| `serviceSet`, `packages`, `bios` | Acer destek sayfası (modele özgü indirme listesi) | korundu (`exact`) |

### 13.6 Sonuç — NitroLite için anlamı

- `ecHid` bir **profil alanı olarak kullanılamaz**. NitroLite, EC HID yolunu seçmeden önce `AcerHardwareService` ile aynı ölçümü kendisi yapmalı: `GetDataVersion` → `GetOCProfile`; başarısızsa WMI/pipe yoluna düşmeli. Modele göre `true` varsaymak AN16-41'de yanlış yola götürür (gerçek değer `0`).
- `chargeLimit` için de aynısı: `AcerQAAgent` dizesi yalnız "bu WMI metodu var" demek; şarj limiti desteği cihazda `GetBatteryHealthControlStatus` ile okunmalı.
- `EC_HID_Support` kaydı **yazılmış** bir önbellek değeri; okumak serbest, ama tek başına kanıt değil (servis hiç çalışmamışsa kayıt yok/eski olabilir).
