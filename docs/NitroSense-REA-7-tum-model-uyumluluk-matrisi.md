# NitroSense / PredatorSense — REA #7: bütün modeller nasıl yönetiliyor, hangi özellik kimde var

**Tarih:** 2026-11-26 · **Yöntem:** 10 paralel salt-okuma ajan (4 kod, 3 ikili decompile, 3 internet) · **Değişiklik yok:** hiçbir dosya, servis, registry, HID veya firmware yazılmadı; WMI metodu çağrılmadı.

**Amaç:** NitroLite'ı, Acer NitroSense/PredatorSense'in kontrol ettiği **her** laptopla uyumlu hale getirmek için "bu makineler nasıl yönetiliyor ve hangi özellik kimde var" sorusunu kapatmak.

**Önceki turlar:** [#4 decompile](NitroSense-REA-4-decompile-bulgulari.md) · [#5 sınıflandırma](NitroSense-REA-5-siniflandirma-ve-model-veritabani.md) · [#6 agent servisi](NitroSense-REA-6-agent-service-ve-fan-kontrolu.md). Bu tur **#5 ve #6'nın dört iddiasını düzeltiyor** (§10).

Ajan raporları (tam kanıt zinciri, 2 700+ satır): `/tmp/nitrolite-recon/01..10-*.md`. Aşağıdaki her satır o raporlardan birine ya da bu raporda **bizzat yaptığım** ölçüme dayanır; ikisi ayrı işaretlenir — **[ÖLÇÜLDÜ]** = bu makinede ben doğruladım, **[AJAN]** = ajan kanıtıyla geldi, **[DOĞRULANMADI]** = çıkarım.

> **Sürüm notu:** NitroLite iddiaları `fc0803d` HEAD'inde yeniden doğrulandı. Kampanya sürerken `main`'e iki commit geldi (`be574a7` fan aralığı sıkıştırma + yetenek önbelleği, `fc0803d` güvenlik denetimi düzeltmeleri); bu iki commit §7'deki iki satırı kısmen iyileştirdi, aşağıda güncel hâli yazıyor.


---

## 0. Tek sayfada cevap

**Soru:** Acer, tek bir generic servis ikilisiyle 105 farklı modeli nasıl yönetiyor?

**Cevap:** Modelin ne olduğunu **uygulama** bilir, makinenin ne yapabildiğini **firmware** söyler. Acer'ın servis ikililerinde model kodu neredeyse hiç yok — yedi ikilide toplam **iki** sabit model dizesi var (`"Nitro ANV15-51"`, `"Nitro ANV15-41"`, `AcerLightingService` OpenRGB kara listesi) **[AJAN 06 §6]**. Geri kalan her şey üç kanaldan gelir:

| Katman | Kaynak | Neyi belirler | Doğrulama |
|---|---|---|---|
| 1 | **SMBIOS OEM Type 172** (firmware) | 17 indeksli yetenek değeri: klavye tipi, RGB tipi, AC/çift-AC, çalışma modu, lightbar, POST, PD | **[ÖLÇÜLDÜ]** — canlı dump §3'te |
| 2 | **`HKLM\SOFTWARE\OEM\AcerAgentService`** | Katman 1'in çözülmüş hâli: 17 değer, dünya-okunur | **[ÖLÇÜLDÜ]** — `reg query` §3.2 |
| 3 | **`SUPPORT_*` paketleri** (TCP 46933) | 14 (2025) / 12 (2023) / 4 (2026) yetenek sorusu; her biri bir registry DWORD'ünü veya `.ini`'yi yansıtır | **[AJAN 06 §4]** |

Model başına **gerçek** veri taşıyan yalnız üç dosya var, ve üçü de farklı soruyu cevaplar:

| Dosya | Kim okur | Ne taşır | Kaç model |
|---|---|---|---|
| `<Model>.ini` (DriverStore) | `AcerHardwareService.exe` + `AcerAgentService.exe` | **Yalnız** GPU OC frekans ofsetleri (MHz) + `[FanSupport]` | 42 |
| `ProgramData\OEM\NitroSense\Models\<Model>\Settings.json` | NitroSense UI | Mod tuşu, klavye/lightbar/logo aydınlatma, DisplayPort, TrueHarmony | 16 **[ÖLÇÜLDÜ]** |
| `RGBDevice.ini` (DriverStore) | `AcerLightingService.exe` + OpenRGB | 40 HID denetleyici: VID/PID + UsagePage + DLL | 1 (paylaşımlı) |

**Sonuç:** "hangi modelde ne var" sorusunun tek bir tablosu yok — üç kaynak + firmware cevabı birleşiyor. NitroLite bugün bu üç kaynağın **hiçbirini** okumuyor; %100 elle yazılmış `profiles.json`'a ve tek SMBIOS `Model` dizesine bağlı **[AJAN 01 §1.1]**.

---

## 1. Yönetim mimarisi — bir laptopa giden tam yol

```
NitroSense.exe (Electron, 5.0.1327)
  │  SupportedModel.txt → 16 model (bu build)
  │  ProgramData\OEM\NitroSense\Models\<Model>\Settings.json → UI özellik anahtarları
  │  "ACER" + Uint32(packetId) + JSON  →  TCP 127.0.0.1:46933
  ▼
AASSvc = AcerCentralService.exe            (orkestratör, [AJAN 06])
  ▼
AcerAgentService.exe                       (dispatcher: 34 pipe işleyici, 14 SUPPORT_*)
  │  named pipe predatorsense_hardware_service_*
  ▼
AcerHardwareService.exe                    (WMI + .ini + SMBIOS Type 172)
  │  root\WMI: AcerGamingFunction (25 metot), AcerGenericMethod, AcerBiosConfigurationTool, APGeAction
  ▼
AcerLightingService.exe                    (HID / OpenRGB / EC lightbar)
  ▼
EC + firmware
```

Ek olarak **AcerCareCenter** (`wss://localhost:4343`, servis `AcerCCAgentSvis`) batarya limiti için ikinci bir yol; ve **2026 nesli** (`AcerSysMonitorService` WebSocket, `AcerSystemCentralService`) tamamen ayrı bir hat **[AJAN 06 §9] [AJAN 09 §2]**.

### 1.1 Nesil farkı — aynı soruya üç farklı cevap

| | 2023 paketi | 2025 paketi (bu makine) | 2026 paketi |
|---|---|---|---|
| binary tarihi | 2023-07-21 | 2025-08-13 (1.2.108.3) | 2026-03-02 |
| model `.ini` | 18 | **42** | **0** — mekanizma kalkmış |
| `SUPPORT_*` sayısı | 12 | **14** | **4** |
| fan sensörü | CPU/GPU1 | CPU/GPU1/**GPU2** | CPU/GPU1/GPU2/**SYS1/SYS2** |
| yetenek taşıyıcı | registry | registry + `SUPPORT_*` | tek `SUPPORT_SYSTEM_CAPABILITY` + `GetGamingSystemInformation` bitfield |

**NitroLite üç kuşağı ayrı ayrıştırmalı** [AJAN 09 §2]. Tek bir prob üçüne birden konuşamaz.

---

## 2. `.ini` model veritabanının gerçek şeması

42 model dosyası (26 Nitro + 15 Predator + `T7001`), 43 dosya − `RGBDevice.ini` **[ÖLÇÜLDÜ]** — önceki tur "41" diyordu, doğrusu **42** (41 perakende kod + `T7001`).

### 2.1 Bölüm birleşimi (42 dosyanın tamamı) **[ÖLÇÜLDÜ]**

| Bölüm | Dosya | Okuyan ikili |
|---|:-:|---|
| `[OC_GPU]` | **42/42** | `AcerHardwareService.exe` |
| `[PCI\VEN_10DE&DEV_…&SUBSYS_…1025]` | 42 dosya / 146 tekil bölüm | `AcerHardwareService.exe` |
| `[OC_CPU]` | 5 | **hiçbiri** (ölü veri) |
| `[PL_CPU]` | 5 | **hiçbiri** (ölü veri) |
| `[Intel(R) Core(TM) i9-10980HK …]` / `[i7-10875H …]` | 3 | **hiçbiri** |
| `[SpecialHotkey]` | 3 | **hiçbiri** |
| `[APPCenterDefault]` | 3 | **hiçbiri** |
| `[HotkeyDefaultSettingGroup1..3]` | 3 each | **hiçbiri** |
| `[FanSupport]` | **1** — yalnız `Predator PTX17-71.ini` (`CPU=1 GPU=2 System=0`) | `AcerAgentService.exe` |

**Kritik:** `[OC_CPU]`, `[PL_CPU]` ve hotkey blokları bu makinedeki **hiçbir** ikilide geçmiyor (her iki paket + `app.asar` + Acer\*Agent tarandı) → **PredatorSense 4.x kalıntısı, ölü veri** **[AJAN 05 §8]**. NitroLite bunları yetenek kapısı yapmamalı.

**Şemada olmayanlar:** MUX, fan eğrisi, PL1/PL2, TGP, sıcaklık limiti, sensör id'si, klavye zone sayısı — **hiçbiri `.ini`'de yok**. Bunlar firmware'den gelir.

### 2.2 Değer birimi

`GPU Quiet overclock frequency: %f` log'u → değer **yüzde değil, MHz ofset** **[AJAN 05 §8]**. Ölçülen örnek: AN16-41 → Quiet 0, Default 0, Extreme +50, Turbo +100, tüm `RAM_*` 0.

### 2.3 Mod anahtarı taksonomisi — 5 farklı şema **[ÖLÇÜLDÜ]**

| Şema | Model sayısı | Modeller |
|---|:-:|---|
| `Quiet/Default/Extreme/Turbo` | 17 | AN16-41, AN16-51, AN16-71, AN17-41, AN17-51, AN17-71, ANV15-51, ANV15-52, PH16-71, PH18-71, PH315-55, PH315-55s, PH3D15-71, PHN16-71, PT14-51, PT16-51, PTX17-71 |
| `Quiet/Balanced/Performance/Turbo` | 21 | AN14-41, AN16-42, AN16-43, AN16-72, AN16-73, AN17-42, AN17-72, ANV14-61, ANV16-41, ANV16-42, ANV16-61, ANV16-71, ANV17-41, ANV17-61, PH16-72, PH18-72, PHN14-51, PHN16-72, PHN18-71, PTN16-51, T7001 |
| `Quiet/Default/Performance` (**Turbo yok**) | 2 | AN515-58, AN517-55 |
| `Quiet/Balanced/Performance` (**Turbo yok**) | 2 | ANV15-41, ANV15-42 |

> Düzeltme: bir ajan "`Balanced` hiçbir dosyada yok" dedi — **yanlış**, 23 dosyada var (ben saydım). `Balanced` ile `Default`, `Performance` ile `Extreme` aynı modun iki adı: servis enum'u `QUIET=0, DEFAULT=1, EXTREME=4, TURBO=5, ECO=6` (2 ve 3 boş), UI `DEFAULT`'u "Balanced", `EXTREME`'i "Performance" diye gösteriyor **[AJAN 09 §5]**.

### 2.4 Kapatılan şüphe: `NitroSenseConfig.msi` model verisi taşımıyor **[ÖLÇÜLDÜ]**

Önceki envanter bu 132 MB'lık MSI'yı "incelenmedi, daha yeni model dosyaları taşıyor olabilir" diye bırakmıştı. Read-only MSI veritabanı sorgusu (`WindowsInstaller.Installer` COM, kurulum yapılmadı) sonucu:

- Paket kimliği: `ProductName = NitroSense Config`, `ProductVersion = 5.0.1327`, `Manufacturer = ULIC Tek Inc.`, hedef `Common\NitroSense` (+ `Planet9`, `Prerequisites`).
- **199 dosya**: 58 dil `.pak`, `libcef.dll` (197 MB), CefSharp/Newtonsoft/MQTTnet DLL'leri, Planet9 banner/görsel varlıkları, ve 675–704 baytlık birkaç başlatıcı `Settings.json`'ı.
- **Sıfır** model `.ini`, **sıfır** `Feature.ini`, **sıfır** `Models\` klasörü, **sıfır** model kodu.

→ Per-model veri için **dördüncü bir kaynak yok**. Üç kaynak (§0) tamdır.

### 2.5 Acer'ın kendi verisindeki kusurlar

1. **Kırık GPU referansı:** `AN515-58` ve `AN517-55`'te `GPUName` değeri `DEV_25AD&…` iken bölüm başlığı `DEV_25AD_&…` (fazladan `_`) → **6 GPU'nun OC değeri isimle bulunamaz**. Kalan 39 dosya temiz **[AJAN 05 §11.1]**.
2. **`PH315-55s` = `PH315-55`** (md5 aynı), **`T7001` = `PTN16-51`** (md5 aynı) → ayrı donanım değil.
3. **`RAM_Turbo=0` ama `Turbo=100`** olan 8 model var → "Turbo'da VRAM'e dokunma" demek, "desteklenmiyor" değil.
4. **`AN16-41`'in 4. GPU'su farklı SUBSYS** (`168B1025` vs `16791025`) → aynı model kodu iki alt-sistemle sevk edilmiş.

---

## 3. Yeteneğin gerçek kaynağı: SMBIOS Type 172

### 3.1 Canlı ölçüm **[ÖLÇÜLDÜ]**

`MSSmBios_RawSMBiosTables` → `Size: 1684`, Type 172 offset **1600**, `LEN=57`:

```
AC 39 17 00 02 59 | 01 FF 00 | 02 01 00 | 03 FF 00 | 04 01 00 | 05 0F 00 | 06 FF 00 |
                    07 FF 00 | 08 04 00 | 09 01 00 | 0A 02 00 | 0B 01 00 | 0C 01 00 |
                    0D 01 00 | 0E 01 00 | 0F 01 00 | 10 FF 00 | 11 FF 00
```

- `0xAC`=tip 172, `0x39`=57 uzunluk, `0x1750`=handle, `0x02`=?, **`0x59`=89 → sürüm 2.89**
- `(57−6)/3 = **17**` üçlü, her biri `(indeks, değer_lo, değer_hi)`, yapı offset 6'dan başlar.
- Ayrıştırıcı: `AcerHardwareService.exe!FUN_140020950` (+4 major, +5 minor, +8 count, +0x0C indeksler, +0x10C u16 değerler) **[AJAN 07 §1]**

**Çözülen indeksler:** `0x08`=EC klavye tipi (burada **4**), `0x0A`=RGB klavye (burada **2** = RGB), `0x0E`=AC_Support(&0x0F) + bit1 çift-AC + bit2/3 PD (burada **1** → AC var, çift-AC yok), `0x0F`=çalışma modu (**1**), `0x0D`=custom POST, `0x17`=EC lightbar (burada **yok**), `0x05`=**0x0F** (anlamı açık değil) **[AJAN 07 §1] [DOĞRULANMADI]**.

### 3.2 Registry aynası — en ucuz okuma yolu **[ÖLÇÜLDÜ]**

`HKLM\SOFTWARE\OEM\AcerAgentService` (dünya-okunur, yükseltme gerekmez):

| Değer | Bu makinede | SMBIOS/`SUPPORT_*` karşılığı |
|---|---|---|
| `Model_Name_1st` | `Nitro AN16-41` | `Win32_ComputerSystem.Model` |
| `Model_Name_1st_brand` | `Nitro` | **ilk kelime** ile marka eşleşmesi (§10 düzeltmesi) |
| `Operation_Mode_Support` | `1` | idx `0x0F` |
| `AC_Support` / `Two_AC_Support` | `1` / `0` | idx `0x0E` |
| `EC_HID_Support` / `_Version` / `_OC_Capability` | `0` / `0` / `0` | `SUPPORT_EC_HID_INFO` |
| `Customize_POST_Support` | `0` | idx `0x0D` |
| `Keyboard_Lang` | `3` | `SUPPORT_KEYBOARD_INFO.keyboard_language` |
| `BK_Hotkey_Number` | `0x84` | — |
| `GPU_Name1` | `NVIDIA GeForce RTX 4070 Laptop GPU` | `SUPPORT_GPU_INFO` |
| `Sleep_time` | `0xEA60` | — |
| `\AdvanceSettings\dgpu_mode_capability` | **`7`** | `SUPPORT_GPU_MODE_CAPABILITY` (Optimus+Discrete+Auto) |
| `\AdvanceSettings\discrete_gpu_support` | `0` | `SUPPORT_GPU_MODE` |
| `\AdvanceSettings\LCD_Overdrive_support` | **`1`** | `SUPPORT_LCD_OVERDRIVE` |
| `\FanControl`, `\LightSetting`, `\Overclock` | **boş** (değer yok) | `SUPPORT_FAN_CONTROL`, `SUPPORT_KEYBOARD_INFO` |
| `SupportAES` | **yok** | §7.2 riski |

**NitroLite bu 17 değerin yalnız 4'ünü okuyor** (`AcerRegistrySnapshot.cs:85-88`, `fc0803d`'de doğrulandı), geri kalanı rapor edilmiyor. `LightSetting\KeyBoardArea` bu makinede **hiç yok** — yani NitroLite'ın "klavye zone" cevabı burada boş kalıyor.

### 3.3 WMI bit semantiği (HW servisi) **[AJAN 06 §4.1]**

| WMI çağrısı | Bit kuralı | Registry sonucu |
|---|---|---|
| `GetGamingProfileConfigurationFunction(0)` | `(out>>0x30)&0xff`; `0xFF→0`, `1→1`, aksi `(v!=0)+1` | `LCD_Overdrive_support ∈ {0,1,2}` |
| `GetGamingMiscSettingFunction(9)` | `b1=(out>>8)&0xff`; `discrete=((out&0x400)==0 && (out&0xff)==0) ? b1!=0 : 0` | `discrete_gpu_support` + `dgpu_mode_capability` |
| `GetGamingMiscSettingFunction(10)` | hata → `0xFFFFFFFF`; 8 bayt, bit 0..6 mod maskesi | çalışma modu yeteneği |

**Ölçülen:** AN16-41 mod maskesi `[0,1,4,5,6]` = Quiet, Default, Extreme, Turbo, Eco.

---

## 4. Klavye aydınlatması — 40 denetleyici **[ÖLÇÜLDÜ]**

`RGBDevice.ini`, `Count=40`:

| Aile | VID:PID | Adet | DLL | UsagePage |
|---|---|:-:|---|---|
| Chicony | `04F2:0117`, `0119`, `011A` | 3 | `AcerUSBController` | `FF02` |
| Sunrex | `05AF:766A–E`, `666A–E`, `866A–E`, `667A–E`, `867A–E`, `767A–E` | **30** | `SunrexUSBKeyboard` | `FF02` |
| Darfon | `0D62:BA51`, `0D62:A00A/A01A/A20A/A21A` | 5 | `DarfonUSBController` | **`FF01`** |
| EC klavye | `EC\ACPI1` | 1 | `AcerECKeyboardController` | — |
| EC lightbar | `EC\ACPI2` | 1 | `AcerECLightbarController` | — |

- **`0CF2` (ENE) Acer'ın tablosunda YOK.** NitroLite'ın bildiği tek yazılabilir denetleyici ENE `0CF2:5130`; bu bilgi Acer'dan değil, OpenRGB / linuwu-sense'ten geliyor **[AJAN 10 §4]**.
- **UsagePage protokol ayrımıdır:** Sunrex/Chicony `FF02`, Darfon `FF01`.
- **Zone vs per-key donanım ailesine bağlı, DLL'e değil:** `EC\ACPI1` = 4 zone; Chicony/Sunrex/Darfon = per-key (122 tuş kodu) **[AJAN 07 §7]**.
- **Lightbar dört bölge:** `AcerECLightbarController.dll` → `AcerEC{Front,Left,Right,Rear}LightbarController` + `AcerHID{Lightbar,LogoLED,HotkeyLED}Controller` — NitroSense `Settings.json` `Lighting.{keyboard,lightbar,logo,lightbar_rear}` ile birebir.
- **Kare uzunluğu firmware sürümüne bağlı:** Type 172 minor `<2.86` → 8 bayt, `2.86–2.90` → 12, `≥2.91` → 16; DLL'de `SetLightBarOnOff286` / `…291` fonksiyon adları var **[AJAN 07 §2]**.
- **HID çerçevesinde sağlama toplamı var:** 8 baytın toplamı `0xFF` olmalı; komutlar `0x0130`, `0x0003`, `0x00B0` **[AJAN 07 §4]** — REA-4 bunu kaçırmıştı.
- **`SetGamingRgbKb` zone ABI:** `(R<<24)|(G<<16)|(B<<8)|zone`, zone **1-tabanlı**, zone başına 30 ms bekleme **[AJAN 07 §3]**.
- **NitroLite bunun %10'unu yapıyor:** 7 denetleyici tanıyor, yalnız ENE yazılabiliyor, Chicony/Sunrex/Darfon salt-okunur, lightbar yok, per-key yok **[AJAN 02 §3]**.

---

## 5. Model evreni — 105 kod

[AJAN 08] Acer'ın canlı destek kataloğu + Wayback arşivi + yerel `.ini` birleştirildi:

| Ölçüm | Değer |
|---|---|
| Belgelenen tekil model kodu | **105** |
| Bugün resmî Sense paketi olan (CONFIRMED) | **82** |
| Destek sayfası var, paket yok | **20** |
| Yalnız arşiv kanıtı | 3 (`G9-591`, `G9-791`, `PHN16S-I51`) |
| Acer'ın canlı kataloğundaki Nitro/Predator notebook slug'ı | 81 |

**Canlı filo yalnız 5 paket sürümüne çöküyor:**

| Paket | Kod sayısı |
|---|:-:|
| `Nitro Sense 5.2.84` (W11x64) | 28 |
| `Nitro Sense 3.01.3056` | 22 |
| `Predator Sense 5.2.109` | 20 |
| `Predator Sense 3.00.3198` | 11 |
| `Predator Sense 2.01.3005` | 1 (PH317-51) |

- **PredatorSense 4.x'in varlığı kanıtlı:** `Predator Sense_Acer_4.1.635` (PHN16-71, Wayback 2026-01-28); aynı makine sonra 5.0.1463 → 5.2.109'a taşınmış → doğru model "model → **sürüm aralığı**".
- **Yerel 2025 paketi 2025/26 filosunu kapsamıyor:** `AN16-61`, `AN16S-61`, `AN18-61`, `PH16-73`, `PH18-73`, `PHN16-73`, `PHN16S-71`, `PT14-52T`, `PHN14-71` `.ini`'si yok. Tersi de var: `AN16-71/72` yerelde var, US sitesinde paket yok.
- **EOL filosunun indirmesi kaldırılmış:** PH315-51/52/53, PH317-52…55, PH517-51, PH717-71/72, PT315-51/52, PT515-51/52.
- **Gerçek anahtar DMI metni, ve BIOS'ta yazım hatası var:** `"Predator PHIN16-71"`, `"PHIN16S-71"`.
- **Resmî MUX listesi** (Acer KA 15133) 16 kod veriyor. 2026'da Nitro/Predator tuşu **AcerSense**'i açıyor; Nitro Lite / Aspire Lite / Swift Lite hiçbir Acer uygulamasını desteklemiyor.

---

## 6. Özellik matrisi — aile × özellik

`Y` var · `N` yok · `?` bilinmiyor (varsayılmamalı) · `–` anlamsız. Kaynak: [AJAN 09 §11] + §2.3 + §4.

| Aile (kapsanan kodlar) | Fan | Mod taksonomisi | Turbo=CPU+GPU | CPU OC / PL | GPU OC | Klavye | Lightbar | MUX / GPU modu | Overdrive | Batarya limiti | Özel |
|---|:-:|---|:-:|:-:|:-:|---|:-:|:-:|:-:|:-:|---|
| Nitro 5 **AN515-58 / AN517-55** | 2 | `Q/D/P` — **Turbo yok** | N | `[OC_CPU] Count=0`, `[PL_CPU]` var | Y | ? | ? | Y (BIOS + app) | ? | Y | CoolBoost **N** |
| Nitro 16 **AN16-41/42/43** | 2 | A / B | Y (41) | – | Y | **4-zone** (41) | ? | **Y** (`[7]`) | **Y** (`[1]`) | ? | Eco modu |
| Nitro 16 **AN16-51/71/72/73** | ? | A / B | Y | – | Y | ? | ? | ? | ? | ? | — |
| Nitro 17 **AN17-41/42/51/71/72** | ? | A / B | Y | – | Y | ? | ? | ? | ? | ? | — |
| Nitro V 15 **ANV15-41/42/51/52** | ? | B (41/42) / A (51/52); **Turbo yok** | N | – | Y | **N** (41: RGB yok) | N | **N** (MUX yok) | ? | ? | — |
| Nitro V 16 **ANV16-41/42/61/71** | 2 | B | Y | – | Y | ? | ? | ? | ? | ? | — |
| Nitro V 14/17 **ANV14-61, ANV17-41/61** | ? | B | Y | – | Y | ? | ? | ? | ? | ? | — |
| Helios 300 **PH315-55/55s** | ? | A | Y | **Y** (`OC_CPU 1` + `PL_CPU`) | Y | ? | ? | ? | ? | ? | hotkey/APPCenter blokları (ölü) |
| Helios 16 **PH16-71/72** | ? | A (71) / B (72) | Y | – | Y | ? / **PERKEY** (72) | ? | Y | ? | ? | 2024 per-key efekt seti (72) |
| Helios 18 **PH18-71/72** | 2 | A / B | Y | – | Y | ? / **PERKEY** (72) | ? | Y | ? | ? | aynı |
| Helios Neo 16 **PHN16-71/72/73** | 2 | A (71) / B (72) | Y | – | Y | zone / 4-zone | **logo** | ? | ? | Y | — |
| Helios Neo 18 **PHN18-71** | 2 | B | Y | – | Y | ? | ? | ? | ? | ? | — |
| Neo 14 **PHN14-51** | ? | B | Y | – | Y | ? | ? | ? | ? | ? | — |
| Triton **PT14-51, PT16-51, PTN16-51, T7001** | ? | A (14/16) / B | Y | – | Y | ? | ? | ? | ? | ? | PT14-51: Sense'te fan yok |
| Triton 17 X **PTX17-71** | **3** | A | Y | – | Y | ? | ? | ? | ? | ? | tek `[FanSupport]` |
| Helios 3D 15 **PH3D15-71** | ? | A | Y | **Y** | Y | ? | ? | ? | ? | ? | **3D ekran** (3840×2160 / 1920×2160) |
| Helios 700 **PH717-71** (pakette yok) | 2 | eski, 4 seviye | Y | Y | Y | ? | ? | ? | ? | ? | **kayar klavye + auto-OC** |

> Boşluklar bilinçli: kamuya açık kaynak çoğu modelde fan sayısını/lightbar'ı doğrulamıyor. **`?` = tespit et, varsayma.**

### 6.1 Mod semantiği **[AJAN 09 §5]**

| | Anlam |
|---|---|
| `Quiet` | Sessiz; fan kontrolü kapalı |
| `Balanced` (=`DEFAULT`) | Dengeli |
| `Performance` (=`EXTREME`) | **CPU + GPU OC var, fan kısık** |
| `Turbo` | **CPU + GPU OC + fan max** ("One button CPU and GPU turbo boost") |
| `Eco` | Batarya odaklı; fan kontrolü kapalı |

**Kısıtlar (Acer'ın kendi metinleri):** mod değişimi AC + batarya ≥ %40; çift-adaptörlü modelde **iki adaptör de** gerekli; `Turbo` yalnız AC + ≥%40; `GPU2` çift adaptör yoksa devre dışı (`MUI_GPU2_Disable_Info`). Bu, fan topolojisini SMBIOS `Two_AC_Support` bitine bağlıyor.

---

## 7. NitroLite bugün nerede — parite tablosu

[AJAN 01/02/03/04]

| Alan | NitroSense | NitroLite | Durum |
|---|---|---|---|
| Model kimliği | `Win32_ComputerSystem.Model` + `SystemFamily` | 4 WMI sınıfı + tek regex (`SmbiosProbe.cs:26-78`, `DeviceIdentity.cs:90-92`) | **Kısmi** — `ComputerSystemProduct`/SKU/registry-BIOS okunmuyor |
| Per-model veri | `.ini` + `Models\<Model>\Settings.json` + `RGBDevice.ini` | **hiçbiri** | **Yok** (§0) |
| Yetenek kaynağı | SMBIOS Type 172 → registry → `SUPPORT_*` | registry 4/17 değer + WMI şema probu | **Kısmi** |
| Servis protokolü | `"ACER"+packetId+JSON` @46933 | birebir aynı (`AcerAgentClient.cs:41-42`) | **Tam** — bağımsız doğrulandı |
| Fan | 1–3 fan, `fan_index`, custom min/max | **sabit 2 kayıt** — `AcerAgentClient.cs:1035`, ikisi de `fan_index=0`; servisin `fan_custom_min/max_speed` aralığı artık sıkıştırmada kullanılıyor (`:1013`) ama **sayı** sabit | **Eksik** — 3 fanlı PTX17-71 kör |
| Fan eğrisi | yok (Acer'da yok) | **var** (kapalı çevrim + 85/90/95 °C + stall watchdog) | **Fazlası** |
| Modlar | 5–6 mod, firmware maskesi | model tablosundan | **Kısmi** — maskeyi sormuyor |
| GPU OC | `.ini` MHz ofsetleri, NVAPI ile uygular | **yok** (0 `nvapi`/`SetPstates` referansı) | **Eksik** |
| CPU OC / PL | `[OC_CPU]`/`[PL_CPU]` + `SetCPUOverclockingProfile` | **yok** (0 `pl1`/`pl2`) | **Eksik** |
| Klavye | 40 denetleyici, per-key + 4-zone + lightbar + logo | yalnız ENE yazılabilir | **Büyük eksik** |
| Efektler | ~50 | 9 listeler, 6 (WMI) / 5 (ENE) kodlar | **Kısmi** |
| MUX / GPU modu | `SUPPORT_GPU_MODE_CAPABILITY` bitmask | registry `dgpu_mode_capability` | **Tam** (en olgun alan) |
| LCD Overdrive | `SUPPORT_LCD_OVERDRIVE` (burada `1`) | **bilinçli kaldırıldı** (`git 7ec16f2`) | **Eksik** |
| Ses modu (`SOUND_MODE`/DTS) | 8 mod | **yok** | **Eksik** |
| Servis olayları | Turbo tuşu, adaptör, backlight | `ServiceEventReceived` abonesiz | **Eksik** |
| 2026 nesli | WebSocket + 4 `SUPPORT_*` | **0 referans** | **Kör** |

### 7.1 Yapısal iki kusur

1. **İki bağımsız yetenek sistemi:** `CapabilitySnapshot` (şema probu, önbellekli) yalnız raporu besliyor; UI'yi yöneten gerçek sistem `HardwareCapabilities` (AASSvc / `--wmi-worker`). A'nın "unsupported" kararı UI'yi **bağlamıyor** — üstelik Windows'ta UI negatifi "unknown"a yükseltiyor (`WindowsPlatformSnapshot.cs:82`, `MainViewModel.cs:7635-7640`) **[AJAN 01 §2.1]**.
2. **Önbellek geçersizleştirilemiyor:** anahtar `ModelCode|BIOS`, `ProbeVersion=2`, `CapabilityProbe.Invalidate` **hiçbir yerden çağrılmıyor**; "rescan" yalnız B'yi tazeliyor → bir Timeout/AccessDenied kalıcılaşıyor **[AJAN 01 §2.4]**.

### 7.2 En yüksek kırılma riski: `SupportAES`

NitroSense istemcisi `HKLM\SOFTWARE\OEM\AcerAgentService\SupportAES ≠ 0` ise trafiği `AESkey` ile **`aes-256-ecb`** şifreliyor (base64); `AcerAgentService.exe` içinde `SupportAES`/`AESkey`/`AESNI` string'leri var **[AJAN 04 §2]**. Bu makinede anahtar **yok** (`reg query /s` → 0 eşleşme) **[ÖLÇÜLDÜ]**, o yüzden her şey çalışıyor. `SupportAES=1` olan bir modelde NitroLite **tamamen sağır** olur. REA-6'nın "AES-CBC" tahmini yanlış.

---

## 8. Uyumluluk için yapılması gerekenler — öncelik sırasıyla

1. **SMBIOS Type 172 ayrıştırıcısı yaz** (§3.1). 17 indeksli değer, tüm modellerde tek kod yolu. Bu, "her modeli destekle" hedefinin **tek en yüksek getirili** adımı: model tablosu büyütmek yerine firmware'e sormak.
2. **Registry aynasını tam oku** (§3.2) — 17 değerin 13'ü bedava. `EC_HID_Support`, `AC_Support`, `Two_AC_Support`, `Operation_Mode_Support`, `LCD_Overdrive_support`, `Keyboard_Lang`, `GPU_Name1`.
3. **`<Model>.ini` oku, sadece `[OC_GPU]` + `[FanSupport]` için.** `GPUName` ↔ bölüm adı **birebir** karşılaştır, `_` son ekli başlıkları da dene, eşleşmezse **hata olarak raporla** (§2.4). Birim MHz ofset.
4. **Fan sayısını sabitten kurtar:** `SUPPORT_FAN_CONTROL` cevabındaki `fan_index` + `fan_custom_min/max_speed` kullan (§7). `SYS1_FANSPEED` zaten parse edilip gösterilmiyor.
5. **`Models\<Model>\Settings.json` oku** (§4 / **[ÖLÇÜLDÜ]**): `ModeSwitchKey`, `Lighting.keyboard/lightbar/logo/lightbar_rear`, `DisplayPort`, `TrueHarmony`, `ACDCModeSet`. Bu dosya, `.ini`'nin taşımadığı UI yeteneklerini taşıyor.
6. **Lighting tablosunu `RGBDevice.ini`'ye bağla:** 40 HWID + `UsagePage` (`FF01`/`FF02`) + EC `ACPI1`/`ACPI2`; lightbar'ın dört bölgesi ve `logo`/`hotkey` LED'i. Chicony/Sunrex/Darfon'a yazma yolu açmadan "her modelde aydınlatma" olmaz.
7. **`SupportAES` oturumunu çöz** (§7.2) — çözülmeden yeni nesil modellerde kanal hiç açılmayabilir.
8. **Nesil ayrımı yap** (§1.1): 2023 (12 `SUPPORT_*`), 2025 (14), 2026 (4 + `GetGamingSystemInformation`). Tek prob üçüne konuşamaz.
9. **Ölü veriyi yetenek kapısı yapmayı bırak:** `[OC_CPU]`, `[PL_CPU]`, hotkey blokları hiçbir ikilide okunmuyor (§2.1).
10. **İki yetenek sistemini birleştir** ve `CapabilityProbe.Invalidate`'ı bağla (§7.1).
11. **`Balanced`/`Performance` eşlemesini** servis enum'una göre yap: `DEFAULT↔Balanced`, `EXTREME↔Performance`, 2 ve 3 boş (§2.3).

---

## 9. Özellik tespit kuralı — varsayma, sor

| Soru | Doğru kaynak | Yanlış yol |
|---|---|---|
| Kaç fan? | `SUPPORT_FAN_CONTROL` `fan_index` → yoksa WMI `GetGamingFanBehavior` | `.ini` `[FanSupport]` (yalnız 1/42) |
| Hangi modlar? | `SUPPORT_OPERATING_MODE_CAPABILITY` (WMI Misc 10 bitmask) | model adı |
| GPU OC tavanı? | `.ini` `[OC_GPU]` (MHz) | marka/model tahmini |
| CPU OC var mı? | `SUPPORT_EC_HID_INFO` + `[OC_CPU]` (ölü → firmware) | `.ini` bölümü |
| MUX? | `SUPPORT_GPU_MODE_CAPABILITY` (Misc 9) | "Nitro 16 ise vardır" |
| Klavye tipi? | Type 172 idx `0x08`/`0x0A` + `SUPPORT_KEYBOARD_INFO` | VID |
| Lightbar? | Type 172 idx `0x17` + `Models\Settings.json` | yokluk varsayımı |
| Overdrive? | `SUPPORT_LCD_OVERDRIVE` (`GetGamingProfileConfiguration(0)` bayt 6) | — |
| Çift adaptör? | Type 172 idx `0x0E` bit1 → `Two_AC_Support` | — |
| Kare uzunluğu? | Type 172 **minor** (<2.86/2.86-2.90/≥2.91) | tek sabit |

---

## 10. Önceki raporların düzeltmeleri

| # | Nerede | Yanlış | Doğrusu |
|---|---|---|---|
| 1 | REA-5 §2 | Marka eşleşmesi substring | **ilk kelime**, uzunluk+`memcmp`, varsayılan `"Predator"`; `SwiftX` iki-token kuralı (`0x140008a90:225-249`) |
| 2 | REA-5 §3.1 | `PS_INI_FILE_PATH` anahtarı var | Anahtar **yok**; yol `<exedir>\<Model>.ini`, yalnız `ProgramData\oem\AcerAgentService\PredatorSense.ini` varsa override (`0x1400123a0:52-64`) |
| 3 | REA-6 §7 | `kSvcCmd*` → agent servisi | `kSvcCmd*` **`AcerHardwareService.exe`**'de; 34 işleyici orada |
| 4 | REA-6 §10 | AES-CBC tahmini | **`aes-256-ecb`**, anahtar `SupportAES`/`AESkey`, yalnız `SupportAES≠0` iken |
| 5 | REA-4 §3.1 | Tüm `AcerGamingFunction` metotları `VT_UI8` | `SetGamingLED`/`SetGamingKBBacklight` **UInt8Array**; `GetGamingFanTable` **girişsiz**; toplam **25** metot (14 değil) |
| 6 | REA-4 §3 | — | `AcerGenericMethod`, `AcerBiosConfigurationTool` **ilk kez** raporlanıyor (2 yeni sınıf) |
| 7 | REA-4 §5 | HID çerçevesi | **8 bayt toplamı `0xFF`** sağlama toplamı var; komutlar `0x0130`, `0x0003`, `0x00B0` |
| 8 | §1 inventory | 18 model `.ini` | 42 (bayat paket 18'di) |
| 9 | §1 inventory | `RGBDevice.ini`: 3 Chicony + 5 Sunrex + 2 EC | **3 Chicony + 30 Sunrex + 5 Darfon (`FF01`) + 2 EC = 40** |
| 10 | §1 inventory | NitroLite'ta eksik 8 model | **Geçersiz**: `profiles.json` 42 modelin 41'ini kapsıyor; tek eksik `T7001` |
| 11 | §1 inventory | "Tipik Nitro: Extreme +50, Turbo +100" | 5 farklı şema var; `Extreme=50` yalnız 6 dosyada |
| 12 | ACER_COMPATIBILITY §4.1 | — | NitroLite'ta **22 kodun** Acer'da `.ini`'si yok (AN515-44…57, PH315-52/53/54, PH18-73, PHN16-73, PHN18-72, PHIN16-71/S-71, ANV16S-41, PHN16S-71, NL16-71G, AN16-61) |
| 13 | Bu tur ajanı 03 | "`Balanced` hiçbir dosyada yok" | **23 dosyada var** (ben saydım, §2.3) |

---

## 11. Açık boşluklar — dürüst liste

**Kapatılamaz (bu makinede kanıt yok):**
1. `ProgramData\oem\AcerAgentService\` dizini **mevcut değil** → dağıtılmış `.ini`'ler, `Feature.ini` (`[USBKeyboard]` VID/PID), `PredatorSense.ini` gözlenemedi; yalnız DriverStore varsayılanları kanıtlanabilir **[AJAN 06 §11]**. Dizin adı `OEM` ↔ `oem` çelişkisi de çözülmedi.
2. `[OC_CPU]`/`[PL_CPU]`/`Path`/`SpecialType`/`type*`/`option*` sayısal kodlarının anlamı — okuyucu ikili (PredatorSense 4.x) bu makinede yok.
3. 24 `DEV_xxxx` → pazarlama GPU adı eşlemesi: yalnız `DEV_2860` = RTX 4070 Laptop doğrulandı.
4. `SupportAES=1` senaryosu ve "Unsupport Command" yanıt şeması ölçülmedi.
5. Type 172 idx `0x05`=`0x0F`, `0x0B`, `0x0C`, `0x10`, `0x11` anlamları çözülmedi; `SUPPORT_GPU_MODE_CAPABILITY` bitmask'ının 7 dışındaki değerleri bilinmiyor.

**Ölçüm gerektiren (donanım):**
6. `SetGamingKBBacklight` bayt sırası — çalışan bir HID yakalaması ister.
7. 3 fanlı sınıf (PTX17-71) ve **2026 nesli** bir cihaz: fan eğrisi/`SYS2`, `SUPPORT_SYSTEM_CAPABILITY` bitfield'ı, WebSocket protokolü.
8. ~30 modelin fan sayısı ve lightbar varlığı hiçbir kamuya açık kaynakta yok.
9. MUX / graphics-mode ve `SetCPUOverclockingProfile`: **sıfır** açık kaynak önce-örneği var — NitroLite bunları tek başına çözmek zorunda.

**Lisans:** kernel `acer-wmi`, `acerhdf`, OpenRGB = GPL-2.0; Linuwu-Sense, nbfc-linux, Jafar, Div-* = GPL-3.0. NitroLite clean-room: **yalnız davranışsal olgu** alınabilir, kod veya config kopyalanamaz **[AJAN 10 §14]**.

---

## 12. Kanıt dizini

| Ajan | Rapor |
|---|---|
| 01 model tespiti / yetenek keşfi | `/tmp/nitrolite-recon/01-code-core.md` |
| 02 özellik paritesi | `02-code-features.md` |
| 03 profil veritabanı / testler / Linux | `03-code-profiles.md` |
| 04 Acer sözleşmesi (istemci) | `04-code-acer-contract.md` |
| 05 `.ini` matrisi (42 model) | `05-rea-ini-matrix.md` |
| 06 sınıflandırma / per-flag tablo | `06-rea-classification.md` |
| 07 donanım yüzeyi / WMI / EC | `07-rea-hardware-surface.md` (decompile: `dec-hardware/`) |
| 08 model evreni (105 kod) | `08-net-model-universe.md` |
| 09 nesil özellikleri | `09-net-features-per-gen.md` |
| 10 topluluk protokolleri / lisans | `10-net-community-protocol.md` |

**Yeniden üretim (salt-okuma):**

```bash
PKG="/c/Windows/System32/DriverStore/FileRepository/predatorservice.inf_amd64_c634eb8e856fb962"

# 1) model INI birleşimi
for f in "$PKG"/Nitro*.ini "$PKG"/Predator*.ini "$PKG"/T7001.ini; do grep -o "^\[[^]]*\]" "$f"; done | sort -u

# 2) mod taksonomisi
for f in "$PKG"/*.ini; do echo -n "$(basename "$f"): "; grep -o "^\(Balanced\|Performance\|Extreme\|Default\|Turbo\)=" "$f" | sort -u | tr -d '=' | tr '\n' ' '; echo; done

# 3) registry yetenek aynası
reg query "HKLM\SOFTWARE\OEM\AcerAgentService" /s

# 4) SMBIOS Type 172 (canlı)
powershell -NoProfile -Command "Get-CimInstance -Namespace root/wmi -ClassName MSSmBios_RawSMBiosTables | % { \$b=\$_.SMBiosData; for(\$i=0;\$i -lt \$b.Count-1;){ \$t=\$b[\$i]; \$l=\$b[\$i+1]; if(\$l -lt 4){break}; if(\$t -eq 172){ 'TYPE172 LEN='+\$l; (\$b[\$i..(\$i+\$l-1)]|%{'{0:X2}' -f \$_}) -join ' ' }; \$n=\$i+\$l; while(\$n -lt \$b.Count-2 -and (\$b[\$n] -ne 0 -or \$b[\$n+1] -ne 0)){\$n++}; \$i=\$n+2 } }"

# 5) per-model UI yetenek dosyaları
cat "/c/ProgramData/OEM/NitroSense/Models/Nitro AN16-41/Settings.json"

# 6) NitroSenseConfig.msi içeriği (kurulum YOK, yalnız veritabanı okuma)
#    PowerShell: WindowsInstaller.Installer COM → OpenDatabase(path, 0) → 'SELECT * FROM File'
#    Sonuç: 199 dosya, model .ini yok (§2.4)
```

**Kısıt:** hiçbir uygulama dosyası değiştirilmedi, hiçbir servis durdurulmadı, WMI metodu çağrılmadı, registry/HID/servis yazılmadı. Bu belge dışında repoya hiçbir şey eklenmedi.
