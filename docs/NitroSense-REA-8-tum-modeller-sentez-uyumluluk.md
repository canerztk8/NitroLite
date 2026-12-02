# NitroSense / Acer yığını — REA #8: sentez — tüm modeller kontrol araştırması ve NitroLite uyumluluk matrisi

**Tarih:** 2026-11-26 · **Kapsam:** "NitroSense kullanan tüm laptoplar nasıl kontrol ediliyor, hangi özellik kimde var?" sorusunun birleşik cevabı
**İlişki:** Bu rapor, paralel 10-ajanlı kampanyanın raporu [REA #7 — model uyumluluk matrisi](NitroSense-REA-7-tum-model-uyumluluk-matrisi.md) (SMBIOS Type 172 canlı ölçümü, INI matrisi, model evreni, NitroLite parite tablosu) ile bu oturumun üç salt-okunur alt-ajan çıktısını (kod envanteri, internet araştırması, yerel kurulum envanteri) birleştirir ve **çelişen iddiaları bu oturumda bizzat ölçerek çözümler** (§10).
**Yöntem:** Tamamen salt-okunur. Hiçbir uygulama/doküman dosyası değiştirilmedi; WMI/registry/EC/HID yazma yok; servis başlatma/durdurma yok; derleme yok. Ölçüm araçları: `reg query`/`Get-ItemProperty` (salt-okuma), `Get-CimInstance`, `netstat`, `Get-AppxPackage`, dosya okuma/grep, kamu web kaynakları.
**Önceki raporlar:** [#1](NitroSense-5.0.1327-reverse-engineering.md) · [#2](NitroSense-REA-2-servis-ekosistemi-ve-platform-analizi.md) · [#3](NitroSense-REA-3-tam-kapasite-raporu.md) · [#4](NitroSense-REA-4-decompile-bulgulari.md) · [#5](NitroSense-REA-5-siniflandirma-ve-model-veritabani.md) · [#6](NitroSense-REA-6-agent-service-ve-fan-kontrolu.md) · [#7 paralel kampanya](NitroSense-REA-7-tum-model-uyumluluk-matrisi.md) · [ACER_COMPATIBILITY.md](../ACER_COMPATIBILITY.md)

---

## 0. Özet

1. **Üç kuşak, üç cevap:** 2017-19 (NitroSense yok; Quick Access + EC), 2020-23 (model-bağlı paketler; "v4" = firmware'in tam PredatorSense seti), 2024-26 (Acer servis yığını). 2026 paketi model INI mekanizmasını **kaldırmış** (Ö INI) ve yetenek sorusu 4'e inmiş (`SUPPORT_SYSTEM_CAPABILITY` + `GetGamingSystemInformation` bitfield) — tek bir istemci üçüne de konuşamaz.
2. **Model başına gerçek veri üç dosyada:** `<Model>.ini` (DriverStore, **yalnız GPU OC MHz ofseti** + tek `[FanSupport]`), `ProgramData\OEM\NitroSense\Models\<Model>\Settings.json` (UI yetenek anahtarları), `RGBDevice.ini` (40 aydınlatma denetleyicisi). Model evrenine ek **SMBIOS OEM Type 172** (17 indeksli yetenek sabiti) firmware'de durur.
3. **Model evreni:** Acer'in canlı kataloğunda Nitro/Predator notebooklar için **105 tekil model kodu** belgelenmiş; 82'sinin bugün resmî Sense paketi var; filo 5 paket sürümüne çöküyor (NitroSense 5.2.84 / 3.01.3056, PredatorSense 5.2.109 / 3.00.3198 / 2.01.3005). PredatorSense 4.x ara adım var (PHN16-71: 4.1.635 → 5.0.1463 → 5.2.109).
4. **NitroLite kaplaması:** 59 profil (58 model + 1 catch-all). Acer'in 42 model INI'sinden **41'i** NitroLite'ta VAR (tek eksik `T7001` — ki içeriği md5 olarak `PTN16-51`'in kopyası). Ayrıca NitroLite, Acer'in INI'si OLMAYAN 22+ kodu (eski/EOL filo: AN515-44…47, PH315-52/53/54, PH18-73, PHN16-73, PHN18-72, PHIN16-71/-S, ANV16S-41, PHN16S-71, AN16-61, NL16-71g…) topluluk/özel rapor kanıtıyla taşıyor.
5. **En yüksek getirili sonraki işler:** (1) SMBIOS Type 172 ayrıştırıcısı (tüm modellerde tek kod yolu), (2) registry aynasının 17 değerinin tamamının okunması (4/17 okunuyor), (3) fan sayısının `SUPPORT_FAN_CONTROL/fan_index`'ten alınması (şu an 2 sabit kayıt, ikisi de `fan_index=0`), (4) `SupportAES` oturumu (AES-256-ECB; açıkken NitroLite sağır kalır), (5) 2026 stack (WebSocket) istemcisi.

---

## 1. NitroSense hangi makinelere kurulur — nesiller ve paketler

| Kuşak | Yıllar | Temsilciler | Uygulama | Kontrol yolu |
|---|---|---|---|---|
| Kuşak 0 | 2017-2019 | AN515-51, Nitro 5 Spin, AN715-51, Helios 300 PH317-51 | **NitroSense YOK** ("Quick Access 3.00.3038" tek uygulama; Acer indirme sayfası kanıtı) | EC (NBFC profilleri), eski acer-wmi GUID'leri (`WMID_GUID1 6AF4F258-…`, `WMID_GUID2 95764E09-…`, event `67C3371D-…`/`676AA15E-…`), Predator tarafında Jafar turbo+RGB WMI (fan YOK). EC `0x03` bit4 = "PredatorSense çalışıyor" bayrağı |
| Kuşak 1 | 2020-2021 | AN515-44/45/46/47 | NitroSense (model-bağlı ZIP) | Linuwu taksonomisinde dar "NitroSense" seti; AN515-45: 4-bölge RGB yalnız 4 efekt + DMI quirk; AN515-47: 4-bölge REDDİ + LCD overdrive etkisiz + şarj limiti kırık |
| Kuşak 2 "v4" | 2021-2023 | AN515-54…58, AN517-41/54/55, AN17-51 | NitroSense v4 | Firmware tam PredatorSense seti (`nitro_v4`); AN515-55/56: 4-bölge farklı protokol |
| Kuşak 3 | 2023-2025 | AN16/17-*, ANV*-*, PH16/18, PHN*, PT14/16, PTX17, PH3D15, PH315-55 | NitroSense 5.x | Bu raporun asıl konusu: servis yığını (§3) |
| Kuşak 4 | 2024-2026 | yeni nesil makinalar | NitroSense 5.x + **sysmonitorservice** | `AcerSysHardwareService` + `AcerSysMonitorService` (WebSocket, PDH) + `AcerSystemCentralService` (recovery tag); [REA-5 §6][REA-6 §9] |
| Lite | 2025+ | NL16-71g | **Hiçbiri** (Acer KB 17640: "Nitro Lite — AcerSense/NitroSense/ACC desteklemez") | NitroLite: donanım yolları kapalı, modlar Windows güç moduna yönlenir (fiziksel kanıt, issue 11) |
| El konsolu | 2024+ | Nitro Blaze 7/11 | kamu raporu yok — kapsam dışı | — |

**Paket sürümlerine çöküş (REA #7 §5, kanıtlı):** canlı filo yalnız 5 paket kullanır — `Nitro Sense 5.2.84` (28 kod), `Nitro Sense 3.01.3056` (22), `Predator Sense 5.2.109` (20), `Predator Sense 3.00.3198` (11), `Predator Sense 2.01.3005` (1: PH317-51). EOL filonun indirilebilir paketi kaldırılmış (PH315-51/52/53, PH317-52…55, PH517-51, PH717-71/72, PT315-51/52, PT515-51/52). 2026'da Nitro/Predator tuşu AcerSense'i açıyor; resmî MUX listesi Acer KA 15133 (16 kod).
**Tezler:** `faustus` ASUS projesidir (Acer fan tablosunu kamu tarafında Linuwu-Sense/fork'lar sunar); "AcerSense 2.0 = PredatorSense halefi" iddiası yalnız üçüncül blogda; "NitroSense 6" diye bir sürüm yok.

---

## 2. Acer'in sınıflandırma katmanları

| Katman | Acer'in yöntemi | Kanıt | NitroLite karşılığı |
|---|---|---|---|
| A. Sürücü HWID | `SWC\VEN_1025&DEV_165F…&SUBSYS_11/13 (Intel/AMD), &Gaming_*` etiketleri; ExeCopy bölümleri boş (etiket yalnız yönlendirme) | REA-2 §5.1 | kullanılmaz (PnP enum boş; yanlış taban) |
| B. Model INI | `<Model>.ini` (DriverStore): `[OC_GPU]` + PCI anahtarları; AgentServis destekli yalnız `[FanSupport]` | REA-5 §3; REA #7 §2 | model tablosu (profiles.json) + `unsupportedMethods`/quirkker |
| C. Aydınlatma donanımı | `RGBDevice.ini`: 40 cihaz (§4) | REA-2 §5.3; REA #7 §4 | `HidLightingControllers` + ENE yazıcı + OpenRGB istemci |
| D. SMBIOS Type 172 + `DPS.ini` | 17 indeksli yetenek sabiti (§3.4); `DPS.ini` Display Power Saver; klavye tipi ve lightbar indeksleri | REA-5 §2.2; REA #7 §3 | `SmbiosProbe` + profil bayrakları (Type 172 ayrıştırıcısı henüz YOK — §9 öneri 1) |
| E. Paket seti | `predatorservice` (1.2.108.3, 2025) ve `sysmonitorservice` (1.0.19+, 2026) iki nesil | REA-2 §5.5; yerel envanter | servis algılama (AgentHardwareController; 2026 soyutlaması yok) |

**Marka/model okuma:** `Win32_ComputerSystem.Model` ve `SystemFamily`. REA-5 "alt dizgi" diyordu; REA #7'nin decompile tekrar-okuması eşleşmenin **ilk kelime** üzerinden uzunluk+`memcmp` olduğunu ve varsayılanın `Predator` olduğunu, `SwiftX`'in iki-token özel kuralı olduğunu söylüyor (`0x140008a90:225-249`). NitroLite pratikte etkilenmiyor (kendi regex eşlemesi SMBIOS koduyla düz eşleşiyor), ama doküman artık iki okumayı kaydediyor.
**Model INI yolu çelişkisi (çözülemedi):** REA-5, kodun `ProgramData\oem\AcerAgentService\PredatorSense.ini` → `PS_INI_FILE_PATH` değeri okuduğunu iddia ediyor (kanıt `0x1400123a0:61`); REA #7 ayni decompile adresinde anahtarın bulunmadığını ve varsayılanın `<exedir>\<Model>.ini` olduğunu söylüyor. Bu makinede `ProgramData\oem\AcerAgentService` klasörü mevcut olmadığından (REA #7 §11) dosya düzeyinde çözülemez; NitroLite'ı etkilemez (INI okumuyor).

---

## 3. NitroSense 5.x yığını — kontrol mimarisi ve yetenek kaynakları

```
NitroSense.exe (Electron 22.3.27; arayüz https://localhost:15150, wssport=15150, SupportedModel.txt, CDP 9993)
   │  "ACER" + uint32 packetID + JSON {Function,Parameter} → TCP 127.0.0.1:46933
AAS/AcerCentralService.exe (AASSvc; orkestratör)
AcerAgentService.exe (dağıtıcı: 34 pipe işleyici; 14 SUPPORT_* sorusu; 2026'da 4)
   │  named pipe predatorsense_hardware_service_* (8 B istek / 9 B yanıt)
AcerHardwareService.exe (ROOT\WMI: AcerGamingFunction 25 metot + APGeAction + AcerGenericMethod + AcerBiosConfigurationTool; <Model>.ini; SMBIOS)
AcerLightingService.exe (HID / OpenRGB TCP 6742 / EC lightbar)
EC + firmware (gerçek yetenek sahibi)
```

### 3.1 WMI ABI (doğrulanmış ve düzeltilmiş)

`AcerGamingFunction` — **25 metot** (REA-4'ün "14"ü eksik; REA #7 §10-5):
- `GetGamingSysInfo` (`0x0001|(sensorId<<8)`; cevap VT_UI8: bit 23:8 değer, 7:0 durum; id 1=CPU sıcaklık, 2=CPU fan, 3=sys sıcaklık, 6=GPU fan, 10=GPU sıcaklık)
- `Get/SetGamingProfile` · `Get/SetGamingMiscSetting` (MUX **0x09** → bit 15:8 == 3 "switchable"; MUX yazım indeksi **0x02** 1=discrete/2=optimus/3=automatic; platform profili **0x0B**; mod maskesi **0x0A**: bit 0=Quiet, 1=Default/Balanced, 4=Extreme/Performance, 5=Turbo, 6=Eco — AN16-41'de ölçülen maske `0x73`, yani [0,1,4,5,6])
- `Get/SetGamingFanSpeed` · `Get/SetGamingFanBehavior` · `Get/SetGamingFanTable` (**ölü kod**: hiçbir istemci kullanmıyor — REA-6 §7; GetGamingFanTable girişsiz)
- `GetGamingLED` · `Get/SetFunction`
- `SetGamingLED` ve `SetGamingKBBacklight` parametresi **UInt8Array** (skalar değil — REA #7 düzeltmesi)
- `AcerGenericMethod` ve `AcerBiosConfigurationTool` — REA-4'te gözden kaçan iki ek sınıf (REA #7). `APGeAction` (CoolBoost + arka ışık zamanlayıcısı; giriş adı `uiInput`) çoğu modelde yok; NitroLite her iki sınıfı da dener (`AcerWmiExecutor.cs:38-41`).
- Batarya: `WMID_GUID5 {79772EC5-04B1-4BFD-843C-61E7F77B6CC9}` (sınıf GUID ile bulunur; metot adları denemeli: `Get/SetBatteryHealthControl` → `…Health` → `…Care` → `…ChargeMode`).
- Get → VT_UI4, Set → VT_UI8, **her Set'ten sonra 30 ms** (Acer servisinde). NitroLite'ın kendi kadansı: bölge RGB yazımları arasında `ZoneRunGapMs=40`.

### 3.2 Fan kontrolü (çözülmüş; REA-6 §6 + REA #7 parite)

- `SetGamingFanGroupBehavior` 64-bit = `(davranışSözcüğü<<16)|fanMaskesi`; fan başına 2 bit davranış (mode+1); özel eğri **iki paket** (auto fanlar 1, manuel fanlar 3b'11') + `custom_fan_data` JSON.
- NitroSense `/SetGamingFanGroupSpeed`; NitroLite `SetGamingFanSpeed` + `FanBitmapBoth=0x09` (`FanIdCpu=0x01`, `FanIdGpu=0x04`).
- **NitroLite eksik:** `BuildFanControlParameter` **iki sabit kayıt** gönderir ve ikisinin de `fan_index=0` (`AcerAgentClient.cs:1013-1036` — bu oturumda doğrulandı); servisin `ParseFanList`'ten okuduğu gerçek `fan_index` (`AgentFan`) gönderim yoluna bağlanmamış. PTX17-71 gibi 3 fanlı sınıf için `[FanSupport] CPU=1 GPU=2 System=0` (tek INI örneği) mevcut; GPU2 için `MUI_GPU2_Disable_Info` (çift adaptör şartı) var.

### 3.3 GPU OC ve ölü veri (REA #7 §2 — [ÖLÇÜLDÜ])

- 42 INI'nin bölüm birleşimi: `[OC_GPU]` 42/42; `[PCI\VEN_10DE…SUBSYS_…1025]` 146 tekil bölüm; `[OC_CPU]` 5, `[PL_CPU]` 5, `/[Intel…CPU…]` 3, `[SpecialHotkey]`/`[APPCenterDefault]`/`[HotkeyDefaultSettingGroup]` 3'er — **bu blokları okuyan ikili YOK** (her iki paket + app.asar + servislerin hepsi tarandı): PredatorSense 4.x kalıntısı, ölü veri. `[FanSupport]` yalnız 1 dosyada (PTX17-71) ve `AcerAgentService` okuyor.
- Birim: **MHz ofset** (ör. AN16-41 Extreme +50, Turbo +100; RAM 0). 5 farklı mod-anahtarı şeması: `Q/D/Ex/T` (17 dosya), `Q/B/P/T` (21), `Q/D/P` Turbo'suz (AN515-58, AN517-55), `Q/B/P` Turbo'suz (ANV15-41/42). Enum: `QUIET=0, DEFAULT=1, EXTREME=4, TURBO=5, ECO=6`; UI `DEFAULT`'u "Balanced", `EXTREME`'i "Performance" gösteriyor.
- Acer veri kusurları: AN515-58/AN517-55'te `GPUName` `DEV_25AD&…` iken bölüm başlığı `DEV_25AD_&…` → 6 GPU'nun OC değeri eşlenemez; `PH315-55s` ≡ `PH315-55` (md5), `T7001` ≡ `PTN16-51` (md5 → T7001 gerçek ayrı donanım değil, yasak/ad kodu); AN16-41'in 4. GPU'su farklı SUBSYS (168B1025).

### 3.4 SMBIOS Type 172 — firmware'in yetenek sayfası (REA #7 §3 — canlı ölçüldü)

`MSSmBios_RawSMBiosTables` içinde Type 172 (`0xAC`), LEN 57, sürüm baytı **2.89**: 17 üçlü `(indeks, değer)`; ayrıştırıcı `AcerHardwareService.exe!FUN_140020950`. Çözülen indeksler: `0x08` klavye tipi, `0x0A` RGB klavye, `0x0E` AC/PD/ÇiftAC (AC `&0x0F`, bit1 çift AC, bit2-3 PD), `0x0F` çalışma modu, `0x0D` custom POST, `0x17` EC lightbar. Çözülmemiş: `0x05` (=0x0F), `0x0B`, `0x0C`, `0x10`, `0x11`.

### 3.5 Registry aynası — HKLM\SOFTWARE\OEM\AcerAgentService (bu oturumda birebir ölçüldü)

Base: `Sleep_time=0xEA60`, `Model_Name_1st="Nitro AN16-41"`, `Model_Name_1st_brand="Nitro"`, `Operation_Mode_Support=1`, `BK_Hotkey_Number=0x84`, `GPU_Name1="NVIDIA GeForce RTX 4070 Laptop GPU"`, `EC_HID_Version=0`, `EC_HID_OC_Capability=0`, `EC_HID_Support=0`, `AC_Support=1`, `Two_AC_Support=0`, `Keyboard_Lang=3`, `Customize_POST_Support=0`.
Alt anahtarlar (**hepsi dolu** — REA #7'nin "\FanControl/\LightSetting/\Overclock boş" satırları bu ölçümle düzeltildi; ayrıca `reg query /s` alt değerleri göstermiyor, PowerShell `Get-ItemProperty` gösteriyor — üretim notu):
`AdvanceSettings: discrete_gpu_support=0, LCD_Overdrive_support=1, dgpu_mode_capability=7` · `FanControl: CurrentFanMode=0` · `Overclock: GPU_OC_Support=1` · `LightSetting: KeyBoardArea=4, KeyBoardColor=2` · `SupportAES: yok` (AES-256-ECB kanalı kapalı — açık olsaydı NitroLite'ın 46933 istemcisi şifrelenmiş yanıtı okuyamazdı; REA-6'nın "AES-CBC" tahmini düzeltildi).
NitroLite bu 17 değerden **4'ünü okuyor** (`AcerRegistrySnapshot.cs:85-88`).

### 3.6 Aydınlatma — 40 denetleyici, iki usage page, üç yazım yolu

| Aile | VID:PID | Adet | DLL | UsagePage |
|---|---|:-:|---|---|
| Chicony | `04F2:0117/0119/011A` | 3 | AcerUSBController | FF02 |
| Sunrex | `05AF:766A-E, 666A-E, 866A-E, 667A-E, 867A-E, 767A-E` | 30 | SunrexUSBKeyboard | FF02 |
| Darfon | `0D62:BA51, A00A/A01A/A20A/A21A` | 5 | DarfonUSBController | **FF01** |
| EC klavye | `EC\ACPI1` | 1 | AcerECKeyboardController | — |
| EC lightbar | `EC\ACPI2` | 1 | AcerECLightbarController | — |

- **`0CF2` (ENE KB5130) Acer'in tablosunda YOK** — NitroLite'ın yazılabilir tek denetleyicisi çevre RE'sidir (kbrgb/OpenRGB; PHN16S-71 + ANV16S-41 doğrulama sahipleri). Frame: feature report 11 B `A4 21 mode brightness speed dir R G B mask 00`; modlar 0x02/0x04/0x05/0x07/0x09; hostil idler (0x01/03/06/08/0C) asla gönderilmez.
- Zone vs per-key **donanım ailesine** bağlı: `EC\ACPI1` 4-zone; USB (Sunrex/Chicony/Darfon) per-key (122 tuş kodu). Lightbar dört bölge (Front/Left/Right/Rear) + LogoLED/HotkeyLED.
- Lightbar kare uzunluğu **Type 172 minor sürümüne bağlı**: <2.86 → 8 B, 2.86-2.90 → 12 B, ≥2.91 → 16 B (DLL'de `SetLightBarOnOff286/…291`).
- 8 B HID çerçevesinde **sağlama toplamı**: 8 baytın toplamı `0xFF`; komutlar `0x0130`, `0x0003`, `0x00B0` (REA-4 kaçırmıştı).
- `SetGamingRgbKb` zone ABI: `(R<<24)|(G<<16)|(B<<8)|zone`, zone **1-tabanlı**, bölge başına 30 ms (NitroLite 40 ms kadansı kullanıyor).
- NitroSense `Settings.json` `Lighting.{keyboard,lightbar,logo,lightbar_rear}` bu donanım envanteriyle birebir eşleşiyor; `RGBDevice.ini` (40) ile `Models\Settings.json` (16 model) birlikte per-model aydınlatma yeteneğini veriyor.
- OpenRGB (TCP 6742) üçüncü yol; AcerLightingService kendi istemcisi; Dynamic Lighting açıksa efekti restore etmiyor. Güvenlik notu: Acer'ın OpenRGB'si `0.0.0.0:6742` dinliyor.

---

## 4. NitroLite güncel durumu — kod tabanı envanteri (doğrulanmış)

### 4.1 Profil şeması ve sayımlar

`NitroLite.Core/Hardware/Profiles/profiles.json` (1540 satır, gömülü; okuma `ProfileCatalog.cs:615-627`). 59 kayıt (58 `match.modelCodes` + 1 `anyAcer`): `muxSwitch:true` 17 · `fourZoneKeyboard:true` 20 · `nitroHidKeyboard:true` 2 (anv16s-41, an16-61) · `sensors.verified:true` 1 (an16-41) · `sensors.supported:false` 1 (nl16-71g) · `unsupportedMethods` dolu 1 (nl16-71g) · `ecMmioProfile` 1 (anv15-52) · `kbZoneArm` 1 (ph315-53). Bilinmeyen alan reddedilir. `nitro-5-an515` profili catch-all değil: kod listesi AN515-54/55/56/57/58; `ph315-55` profili PH315-55S'i de içeriyor.

### 4.2 Eşleme ve önbellek

- Model kodu: SMBIOS `Model`'den regex (`DeviceIdentity.cs:90-103`; PH3D15 infix; desktop tek-harf hariç).
- Kazanan sıra: birebir kod → base kod (satış eki) → family/board → anyAcer; kaynak önceliği **user > remote > embedded**; kullanıcı dosyasında anyAcer yasak; `verified` yalnız aynı id+aynı sensor id'lerde korunur (`ProfileCatalog.cs:339-390,539`).
- Yetenek önbellek anahtarı `ModelCode|BIOS` (`CapabilityProbe.cs:251-261`); aydınlatma transport önbelleği aynı anahtar, 16 girişli LRU (`KeyboardLightingRouter.cs:60-76`).
- AN16-61|1.53 iki gerçek-konum kuralı: doğrudan mod yazımı kapatılıyor (`WmiHardwareController.cs:100-110`); MUX getter'ı reboot'a kadar aktif mod gösteriyor (`:635-648`).

### 4.3 Yetenek katmanı

`UnsupportedMethodGate` (sadece kapatır; `SetGamingMiscSetting` → Windows güç moduna yönlenir) · `ReadBackPolicy` (3 deneme, 120/320 ms; kalıcı engelleme 3 oturum) · `ModePolicy` (servis listesi veya 0x0A maskesi; Turbo/Extreme = priz + pil ≥ %40) · MUX = servis listesi + `dgpu_mode_capability` maskesi; Automatic yazımı bilinçli reddedilir (`AcerWmiExecutor.cs:417-419`) · `AgentHardwareController` (boş cevap önbelleğe yazılmaz; servis ölünce temizlenir).

### 4.4 Servis istemcisi ve parite (REA #7 §7)

`AcerAgentClient`: `ACER`+packetID+JSON, 46933; istekler INIT/VERSION, GET_MONITOR_DATA, OPERATING_MODE, GPU_MODE, SUPPORT_GPU_MODE_CAPABILITY, SUPPORT_OPERATING_MODE_CAPABILITY, SUPPORT_FAN_CONTROL, FAN_CONTROL, LIGHTING, WIN_KEY, BACKLIGHT_30S, GET_CONNECTED_DEVICE, GET_LIGHTING_EFFECT_CAPABILITY, BATTERY_BOOST; `SET_DEVICE_DATA` sert yetenek sorusu olarak hiç kullanılmaz. **Parite:** servis protokolü Tam; MUX Tam; fan eğrisi NitroSense'te bile yok (NitroLite fazla); eksikler: mod maskesi sorgusu, GPU OC (`nvapi` referansı yok), CPU OC/PL, klavye (yalnız ENE yazılabilir; Chicony/Sunrex/Darfon salt-okunur; lightbar/per-key yok), LCD overdrive (bilinçli kaldırıldı `7ec16f2`), ses modu (8 mod), servis olayları (abonelik var, işleyici yok), 2026 stack (WebSocket — sıfır referans).
**Yapısal iki kusur (REA #7 §7.1):** (1) iki bağımsız yetenek sistemi — şema probu (`CapabilitySnapshot`) raporu besliyor, UI'yi asıl yöneten `HardwareCapabilities`; Windows'ta olumsuz cevap "unknown"a yükseliyor. (2) `CapabilityProbe.Invalidate` hiçbir yerden çağrılmıyor (rescan yalnız diğer sistemi tazeliyor) — Timeout/AccessDenied kalıcılaşıabilir.
**Model kimliği:** NitroLite 4 WMI sınıfı + tek regex; `ComputerSystemProduct`/SKU/registry-BIOS okunmuyor (kısmi).

---

## 5. Per-model uyumluluk matrisi

Kapsama: **NLY** = NitroLite profilinde VAR · **INIA** = Acer 42-INI havuzunda VAR · **LSY** = topluluk kanıtı (LS#/DAMX#/acer-wmi-battery).

| Model | NitroLite | Acer INI | Topluluk | Dikkat |
|---|:-:|:-:|:-:|---|
| AN14-41 | NLY | INIA | — | kamu raporu yok |
| AN16-41 | NLY (fiziksel ✅) | INIA | LS#17 | referans makine |
| AN16-42/43 | NLY | INIA | LS#85/DAMX | mod şeması B (Q/B/P/T) |
| AN16-51 | NLY | INIA | — | kamu raporu yok |
| AN16-61 | NLY (kısmi fiziksel) | **YOK** | fiziksel | 2025 makinesi 1.2.108.3 INI havuzunda değil → Acer paketleri sürüme göre değişiyor; klavye HID + `AN16-61|1.53` özel kuralları |
| AN16-71 | NLY | INIA (A+B) | — | UI asar'ında ve Models'te yok — uygulama kapısı ile INI havuzu farklı |
| AN16-72/73 | NLY | INIA | — | B şeması |
| AN17-41/42 | NLY | INIA | DAMX#99/#64 | — |
| AN17-51 | NLY | INIA | LS#124/107 | kısa listelerde eksik sanılır; VAR |
| AN17-71/72 | NLY | INIA | — | kamu raporu yok |
| AN515-44 | NLY | — | MODELS.md#77 | 4-bölge özel protokol |
| AN515-45 | NLY | — | LS#139 | 4-bölge yalnız 4 efekt; DMI quirk; BIOS 1.08 |
| AN515-46 | NLY | — | LS | 4-bölge ✔ |
| AN515-47 | NLY | — | MODELS.md#94 | şarj limiti kırık; LCD overdrive etkisiz |
| AN515-54…58 | NLY (`nitro-5-an515`, kod listesi) | 58: INIA | LS "v4" | 58: Turbo yok şeması + bozuk GPUName bölümleri (6 GPU eşlenemez) + BIOS V2.19 şarj-limit etkisiz (DAMX#184) + MUX çelişkili Reddit |
| AN517-41/54 | NLY | — | LS | — |
| AN517-55 | NLY | INIA | DAMX "NV" | Turbo yok şeması + bozuk GPUName |
| AN515-51/52/53 | YOK (catch-all) | — | kuşak 0-1 | eski yığın; V4 çağrısı sessiz başarısız olabilir |
| AN715-51 | **YOK** | — | KB kuralı | listede yok |
| ANV14-61 | NLY | INIA | — | — |
| ANV15-41 | NLY | INIA | LS | **Turbo yok + RGB yok + MUX yok** (Models json: ModeSwitchKey=false) |
| ANV15-42 | NLY | INIA | — | Turbo yok şeması; ecMmioProfile=true |
| ANV15-51 | NLY | INIA | LS/quirk | performance profili I/O hatası; tuş 0xf5 scancode; NBFC yok; BIOS 1.60 quirk |
| ANV15-52 | NLY | INIA | — | tuş scancode sorunu |
| ANV16-41 | NLY | INIA | laptopmedia | Models json `keyboard:false`; kamu Turbo preset raporu VAR |
| ANV16-42 | NLY | — | MODELS.md#111 | — |
| ANV16-61/71 | NLY | INIA | — | kamu raporu yok |
| ANV16S-41 | NLY (HID) | — | LS/DAMX "425" | WMI RGB sessiz yazım; HID zorunlu |
| ANV17-41/61 | NLY | INIA | — | kamu raporu yok |
| PH315-52/53 | NLY | — | LS/K7 | turbo-only (platform profili yok); 53 kbZoneArm |
| PH315-54 | NLY | — | LS | — |
| PH315-55/55s | NLY (55S dahil) | INIA (55≡55s md5) | LS | OC_CPU+PL blokları **ölü veri** (okuyan yok); AppCenter/Hotkey blokları ölü |
| PH16-71 | NLY | INIA | DAMX | per-key RGB (4-bölge metotlarına cevapsız); 6 GPU, RAM_Turbo=200 |
| PH16-72 | NLY | INIA | kernel quirk | per-key; fan_speed RED, pwm yolu |
| PH18-71/72/73 | NLY | 71/72: INIA | LS#121/123 | 72 per-key; 73 kamu raporu |
| PHN14-51 | NLY | INIA | LS docs | — |
| PHN16-71 | NLY | INIA | LS | A şeması; PredatorSense 4.x → 5.x geçiş kanıtlı (model→sürüm aralığı) |
| PHN16-72 | NLY | INIA | LS (en tam rapor) | B şeması |
| PHN16-73 | NLY | — | LS | dinamik efekt ✔; statik renk YOK |
| PHN16S-71 | NLY (HID) | — | çelişki | fan 0-RPM (DAMX#270) vs LS#103; koşullu fan şart |
| PHN18-71/72 | NLY | 71: INIA | DAMX#123 | 72 klavye WMI cevapsız |
| PH3D15-71 | NLY | INIA (kod okuma fix'i) | — | 3D ekran; OC_CPU+PL ölü bloklar |
| PHIN16-71/-S | NLY (code unconfirmed) | — | — | DMI metni gerçek: "Predator PHIN16-71"/"PHIN16S-71" (REA #7 — kodlar geçerli!) |
| PT14-51 | NLY | INIA | kernel | fan_speed RED; pwm; Sense'te fan yok |
| PT16-51 | NLY | INIA | — | RAM_Turbo=0 |
| PTX17-71 | NLY | INIA | LS#83 | **3 fanlı sınıf** — tek `[FanSupport]` (CPU=1 GPU=2 System=0) |
| PTN16-51 | NLY | INIA | — | T7001'in md5 eşi |
| T7001 | **YOK** | INIA | — | gerçek ayrı donanım değil (md5 = PTN16-51); kod adı; profil şart değil ama raporda belirtilmeli |
| NL16-71g | NLY (desteklenmez işaretli) | — | Acer KB + topluluk | hiçbir Acer uygulaması/hook yok |
| Eski Predator'lar (PH317-51…55, PH517-51, PH717-71/72, PT314/315/316/515/516/917) | **YOK** | — | Jafar tablosu | PS 2.x/3.x — V4 metotları sessiz başarısız; PH717-71 kayar klavye + auto-OC; EOL filoda paket indirme kaldırılmış |

Önceki turun "AN515-5x sadece catch-all" tespiti bu turda düzeltildi: `nitro-5-an515` profili kod listesiyle birebir çalışıyor (§4.1).

---

## 6. Kanıtlı quirk ve kısıtlar (NitroLite planına çeviri)

| Konu | Kanıt | NitroLite önlemi |
|---|---|---|
| Turbo/CPU+GPU OCMod | Turbo = CPU+GPU OC + fan max ("One button CPU and GPU turbo boost"); Performance = CPU+GPU OC, fan kısık (§3 semantik) | mod kartları metinleri buna göre |
| Mod değişimi ön şartları | AC + batarya ≥ %40; çift-adaptörlü modelde iki adaptör de; GPU2 çift adaptör yoksa devre dışı (`MUI_GPU2_Disable_Info`) | `ModePolicy` pil/priz kapısı mevcut; çift-adaptör gerekmesi Two_AC_Support'a bağlanabilir |
| Sessiz başarılı yazım | ANV16S-41, PHN16S-71, PHN16-73: WMI kabul + LED duruyor | `nitroHidKeyboard:true` + ReadBackPolicy; "koşullu deneme" genellemesi |
| Turbo yok şemaları | AN515-58, AN517-55, ANV15-41/42 INI'lerinde Turbo anahtarı yok | bu modellerde Turbo kartını servis listesi yoksa gösterme |
| ANV15-41 | RGB yok, MUX yok, ModeSwitchKey=false | profil bayakları matching |
| per-key klavyeler | PH16-72, PH18-72 (2024 efekt seti), Helios 16+ | 4-bölge metotları cevapsız — bu modellerde RGB "yok" |
| LIGHTING klavye ta | `EC\ACPI1` 4-zone; USB 30 Sunrex per-key; Darfon FF01; Chicony 7-renk | RGBDevice.ini bağlama (§9 öneri 6) |
| GPU takas (KA 17951) | NitroSense/PS fan kontrol etmiyor | tanısal yönlendirme |
| Nitro Lite | hiçbir hook yok (fiziksel) | mevcut profil doğru |

---

## 7. 2026 nesli — sysmonitorservice

`sysmonitorservice` paketi (AcerSysHardwareService + AcerSysMonitorService WebSocket + AcerSystemCentralService recovery tag): **model INI mekanizması tamamen kalkmış (0 dosya)**, `SUPPORT_*` 4'e inmiş, yetenek `SUPPORT_SYSTEM_CAPABILITY` + `GetGamingSystemInformation` bitfield ile geliyor; fan sensör denizi CPU/GPU1/GPU2/**SYS1/SYS2**. 2024-25 yığını ile telemetri sözlüğü aynı anahtarları kullanıyor; NitroLite için istemci katmanının art arda transport (PSSocket / WebSocket) arkasına taşınması yeterli soyutlama.
`DPS.ini` `[Predator] 4C83AB41=0 / [Aspire] 4C83B641=0` — yalnız AcerSysHardwareService okur; değer anlamı hâlâ çözülmedi.
Treexy DB'de System Monitor Service 1.0.0.6 (2024-01-11); saha örneği AcerSystemCentralService.exe 2025-05 binary.

---

## 8. Kalan bilinmeyenler (dürüst liste — iki kampanya birleşimi)

1. `ProgramData\oem\AcerAgentService` klasörü bu makinede yok → dağıtılmış INI'ler, `Feature.ini` ([USBKeyboard] VID/PID), `PredatorSense.ini` gözlenemedi; `PS_INI_FILE_PATH` çelişkisi (§2) çözülemedi.
2. `[OC_CPU]`/`[PL_CPU]`/`Path`/`type*`/`option*` sayısal kodlarının anlamı — okuyan ikili (PredatorSense 4.x) bu makinede yok; **ölü veri** (yetenek kapısı yapılmamalı).
3. `DEV_xxxx` → pazarlama GPU adı eşlemesi: yalnız `DEV_2860` = RTX 4070 Laptop doğrulandı.
4. `SupportAES=1` senaryosu (aes-256-ecb) ve "Unsupport Command" yanıt şeması ölçülmedi.
5. Type 172 indeksleri `0x05`, `0x0B`, `0x0C`, `0x10`, `0x11`; `dgpu_mode_capability`'in 7 dışındaki değerleri.
6. `SetGamingKBBacklight` bayt sırası — çalışan bir HID yakalaması ister.
7. ~30 modelin fan sayısı/lightbar varlığı kamuya açık kaynakta yok — `?` varsayım değil tespit edilmesi gerekir.
8. MUX/graphics-mode ve `SetCPUOverclockingProfile`: açık kaynak önce-örneği sıfır; NitroLite tek başına çözmek zorunda.
9. 2017-19 kuşağının EC detayları: NBFC profilleri tek kanıt.
10. `T7001`: gerçek donanım değil gibi (md5 = PTN16-51) ama kimliği/amaçsı bilinmiyor.

---

## 9. Öneri listesi (öncelik sırası; bu oturumda uygulanmadı — salt-okunur)

1. **SMBIOS Type 172 ayrıştırıcısı** (§3.4) — tüm modellerde tek kod yolu; "her modeli destekle" hedefinin tek en yüksek getirili adımı (model tablosu büyütmek yerine firmware'e sor).
2. **Registry aynasını tam oku** (§3.5) — 17 değerden 13'ü bedava; `EC_HID_Support` (RGB yol seçimi için), `Two_AC_Support` (GPU2 kuralı), `LCD_Overdrive_support` (kaldırılan özellik — R3 yazım riskiyle yeniden değerlendirme notu).
3. **`<Model>.ini` okumaya başla** — sadece `[OC_GPU]` + `[FanSupport]`; `GPUName↔bölüm` birebir karşılaştır + `_` ekli başlıkları dene + eşleşmezse HATA (sessiz varsayılan yok); birim MHz.
4. **Fan sayısını sabitten kurtar** — `SUPPORT_FAN_CONTROL/fan_index` + `fan_custom_min/max` gönderim yoluna bağlansın (§3.2); `SYS1_FANSPEED` parse ediliyor ama kullanılmıyor.
5. **`Models\<Model>\Settings.json` oku** — `ModeSwitchKey`, `Lighting.{keyboard,lightbar,logo,lightbar_rear}`, `DisplayPort`, `TrueHarmony`, `ACDCModeSet`: INI'de olmayan UI yetenekleri.
6. **Lighting tablosunu `RGBDevice.ini`'ye bağla** — 40 HWID + UsagePage (FF01/FF02) + EC ACPI1/ACPI2; lightbar 4 bölge + logo/hotkey LED; Type 172 minor'a göre kare uzunluğu; sağlama toplamı.
7. **`SupportAES` oturumunu çöz** — çözülmeden şifreli modelli makinelerde 46933 kanalı hiç açılmayabilir (§3.5).
8. **Nesil soyutlaması** — 2023 (12 SUPPORT_*) / 2025 (14) / 2026 (4 + bitfield, WebSocket, INI yok) ayrı istemci stratejisi.
9. **Ölü veriyi yetenek kapısı yapma** — `[OC_CPU]`/`[PL_CPU]`/hotkey blokları hiçbir ikilide okunmuyor.
10. **İki yetenek sistemini birleştir + `CapabilityProbe.Invalidate` bağla** (§4.4 — rescan yolu).
11. **Mod adları** — enum `QUIET=0, DEFAULT=1, EXTREME=4, TURBO=5, ECO=6`; UI eşlemesi Balanced/Performance; mask bitleri (§3.1) — mevcut sabitler doğru, önceliği "maskeyi sormak".
12. **Yeni profiller** — AN715-51; AN515-51/52/53 (kuşak 0 işaretli); T7001 satırı rapor dışı bırakma kararı (md5 eşi var); pt316-51s (SMBIOS örneği bekleniyor).
13. **Lisans disiplini** — kernel `acer-wmi`/`acerhdf`/OpenRGB GPL-2.0; Linuwu-Sense/nbfc-linux/Jafar/Div-* GPL-3.0: yalnız davranış olgu alınabilir, kod/config kopyalanamaz.

---

## 10. Bu oturumda bizzat çözülen çelişkiler

| Çelişki | Taraf A | Taraf B | Çözüm (bu oturum ölçümü) |
|---|---|---|---|
| `LightSetting/FanControl/Overclock` alt anahtarları | child-envanter: dolu (`KeyBoardArea=4` vb.) | REA #7: "boş" | **Dolu** — `Get-ItemProperty`: `LightSetting: KeyBoardArea=4, KeyBoardColor=2`, `FanControl: CurrentFanMode=0`, `Overclock: GPU_OC_Support=1`, `AdvanceSettings: discrete=0, LCD_OD=1, dgpu=7` |
| `SupportAES` kaydı | REA #7: "yok, risk" | REA-6 §10: "AES role bilinmiyor" | `SupportAES` yok (bu makinede); şifreleme **aes-256-ecb**, `SupportAES≠0` iken etkin (REA #7) |
| AN515-5x kapsaması | child: "yalnız catch-all" | REA #7 corr. #10: yok | `nitro-5-an515` profili kod listesi AN515-54…58 (birebir) |
| Fan gönderimi | kod envanteri: ParseFanList okur | REA #7: gönderim 2 sabit kayıt, fan_index=0 | Doğru (ikisi de): okuma gerçek index'leri alıyor, gödergo sabit `fan_index=0` (`AcerAgentClient.cs:1028-1036`) |
| `reg query /s` boş dönmesi | child C: keşfeder görmez | PowerShell: görüyor | `reg query /s` alt değerleri listelemiyor; `Get-ItemProperty` kullanılmalı (üretim notu) |
| Marka eşleşmesi | REA-5: substring | REA #7: ilk kelime | İki decompile okuması da kayıtlı; NitroLite etkilenmiyor (kendi SMBIOS-regex eşlemesi) |

---

## 11. Kaynaklar

- **Kod (dosya:satır):** `profiles.json` (59), `ProfileCatalog.cs` (339-363/373-390/455-462/539/615-627), `DeviceIdentity.cs` (90-103), `AcerWmiExecutor.cs` (36-58/417-419/660/1024-1040), `AcerWmiProtocol.cs` (24-27/74-86/283-308/622-637), `AcerAgentClient.cs` (25/41-56/637-657/963-1022/1015-1036), `AgentHardwareController.cs`, `UnsupportedMethodGate.cs`, `ReadBackPolicy.cs` (144-161/307/530-537), `KeyboardLightingRouter.cs` (60-76), `EneKb5130Protocol.cs` (16-55/95-146), `HidLightingControllers.cs` (47-91/107-133), `OpenRgbClient.cs` (31/52-74), `WmiHardwareController.cs` (100-110/635-648/845), `CapabilityProbe.cs` (251-261), `SmbiosProbe.cs` (34-85).
- **Paralel kampanya kanıtları:** `/tmp/nitrolite-recon/01..10-*.md` (2 700+ satır; rapor başına harita REA #7 §12) + `docs/NitroSense-REA-7-tum-model-uyumluluk-matrisi.md`.
- **Yerel ölçümler (bu oturum):** `reg query`/`Get-ItemProperty` HKLM\SOFTWARE\OEM dökümü; DriverStore paketleri `predatorservice.inf_amd64_c634eb8e…` (42 INI+RGBDevice.ini) ve `…269fd3cb…`; `ProgramData\oem\AcerLightingService\LightingProfile.ini`; `ProgramData\oem\NitroSense\Models\*` (16 model, 3 md5 sınıfı); `Get-AppxPackage` (NitroSense 5.0.1327.0, ULICTekInc); 46933 LISTEN (PID); servis tablosu (3 çalışan).
- """ **İnternet (bu oturum, 35 kaynak):** Acer ürün sayfaları/KB (16481, 17640/17951/15133), acer-wmi-linuwu README, Linuwu-Sense (README/PR#139/PHN14-51.md), Div-Acer-Manager-Max Compatibility.md, acer-wmi-battery MODELS.md, JafarAkhondali modülü, torvalds acer-wmi.c, patchew/lkml acer-wmi fan patch'leri (2025-02 [v2], 2025-09 fix), nbfc-linux#188, askubuntu 1300102, Reddit AN515-58 MUX (17v175h/zs2ztk), treexy DB, BleepingComputer 811724, systemd PR#38415, cloudspress rehber, laptopmedia ANV16-41, tomsguide Blaze 7, hackbnw/faustus, FnnDK/acerctl, opensense.
- **Önceki raporlar:** REA #1-#6 + ACER_COMPATIBILITY.md (per-model kanıt zinciri: fiziksel AN16-41/AN16-61 + LS/DAMX/MODELS.md issue linkleri).

**Yeniden üretim (salt-okuma):** REA #7 §12'deki komut bloğu + yukarıdaki dosya path'leri. **Kısıt:** hiçbir uygulama dosyası değiştirilmedi; servis durdurulmadı; WMI metodu çağrılmadı; registry/HID/EC yazılmadı; derleme yapılmadı.
