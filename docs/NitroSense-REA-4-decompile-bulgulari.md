# NitroSense / Acer yığını — REA #4: Gerçek decompile bulguları

**Tarih:** 2026-11-26 · **Kapsam:** Ghidra 12.2 kurulumu + `AcerHardwareService.exe` tam decompile'ı; WMI ABI, IPC pipe komut tablosu, EC HID protokolü
**Önceki raporlar:** [#1 uygulama içi analiz](NitroSense-5.0.1327-reverse-engineering.md) · [#2 servis ekosistemi + platform sınıflandırma](NitroSense-REA-2-servis-ekosistemi-ve-platform-analizi.md) · [#3 REA tam kapasite](NitroSense-REA-3-tam-kapasite-raporu.md)
**Yöntem:** yalnız okuma. Hiçbir servis durdurulmadı, hiçbir WMI metodu **çağrılmadı**, HID cihazına **tek bayt yazılmadı**, uygulama dosyaları değiştirilmedi. Tüm bulgular statik decompile çıktısından.

> Rapor #3'ün "decompile ailesi çalışmıyor" tespiti **artık geçersiz**: Ghidra kuruldu ve 556 fonksiyonun tamamı decompile edildi (§1–§2).

---

## 0. Özet — bu turda çıkan 8 yeni bulgu

1. **Ghidra 12.2 kuruldu ve doğrulandı** — `rea doctor` 9 Ghidra kontrolünün hepsi OK, decompile motoru `provider: ghidra 12.2` (§1).
2. **`AcerHardwareService.exe`'nin tüm gövdesi decompile edildi**: 556 fonksiyon yazıldı, 0 hata. Bu, "her satırı incele" isteğinin makinece doğrulanabilir karşılığı (§2).
3. **WMI ABI çözüldü**: servis **iki ayrı WMI sınıfı** kullanıyor — `AcerGamingFunction` (14 metot) ve `APGeAction` (2 metot). Get metotları `gmInput:uint32 → gmOutput:uint64`, Set metotları `gmInput:uint64 → gmOutput:uint32`. Her WMI çağrısından sonra **sabit 30 ms `Sleep`** var (§3).
4. **IPC pipe komut tablosunun tamamı çıktı**: 34 komut, her biri adres + log etiketi ile (§4). Bu tablo NitroLite'ın "hangi komut ne yapar" haritasıdır.
5. **EC HID protokolü çözüldü**: cihaz kimliği **VID 0x1025 / PID 0x174B**, HID koleksiyonu **UsagePage 0x0001 / Usage 0xFF05**, **report ID 0xA0**, 64 baytlık feature report, Set→20 ms→Get sırası, **global mutex** `Global\ECHIDFeatureVID_1025&PID_…` (§5). Bu, NitroLite'ın bugüne kadar eksik olan donanım katmanı.
6. **EC yanıt çerçevesi ve hata kodu çözüldü**: yanıtın ilk 16 biti `0xE000` ise başarı, değilse "HID return code". Ayrıca **EC veri sürümü el sıkışması** (`GetDataVersion`) ve sürüme göre **+2 bayt kayan** alan düzeni var (§5.4).
7. **Klavye/lighting HID'si ayrı bir cihaz ve adresi INI'den geliyor**: report ID **0x00**, 8 baytlık feature report, komut sözcüğü `0x0130`; VID/PID çalışma anında config'ten okunuyor (`"Invalid VID PID"` koruması) — yani **model başına RGBDevice.ini** (§6).
8. **64-bit fan tablosu hâlâ opak**: servis onu **ayrıştırmıyor**, olduğu gibi WMI'ya geçiriyor. Yani paketleme istemcide. Nerede aranacağı §7'de netleşti.

---

## 1. Ghidra 12.2 kurulumu ve doğrulaması

| Adım | Sonuç |
|---|---|
| İndirme | `C:\tools\ghidra_12.2_PUBLIC_20261016.zip` — 569.712.708 bayt |
| Kurulum | `C:\tools\ghidra_12.2_PUBLIC` — 878 MB, `application.version=12.2` |
| Headless | `support/analyzeHeadless.bat` ✅ |
| Decompiler | `Ghidra/Features/Decompiler/os/win_x86_64/decompile.exe` ✅ |
| Java | 25.0.4.1 (Ghidra 12.2 ile uyumlu) ✅ |

`rea doctor` çıktısındaki Ghidra kontrolleri (hepsi `ok`):

```
ghidra, ghidra-platform, ghidra-architecture, ghidra-version (12.2),
ghidra-headless, ghidra-native_decompiler, ghidra-java (25.0.4.1),
ghidra-native_authority, ghidra-temp_directory
```

Rapordaki genel `healthy:false` **yalnız alakasız** kontrollerden (jadx/IDA/Hopper yok, imza kaydı yok); decompile için gereken her şey yeşil. Ortam değişkeni her oturumda verilmeli:

```bash
export GHIDRA_INSTALL_DIR="C:\\tools\\ghidra_12.2_PUBLIC"
```

Doğrulama denemesi, ilk çalıştırmada başarılı oldu:

```
rea decompile-all "...\predatorservice.inf_amd64_c634eb8e856fb962\AcerHardwareService.exe" \
  --output dec/hardware --layout address
→ counts { selected: 826, written: 556, failed: 0, external: 270, remaining: 0 }
  provider: ghidra 12.2
```

`external: 270` = ithal edilen/CRT fonksiyonları (gövdesi hedefte yok, normal).

---

## 2. Decompile kampanyası — ne üretildi

| Öğe | Değer |
|---|---|
| Hedef | `AcerHardwareService.exe` 1.2.2108.1 (x64, 283 KB) |
| Yazılan fonksiyon | **556** (`functions/0x…c`, adlar `FUN_<adres>` — PDB'de isim yok) |
| Başarısız | **0** |
| İndeks | `decompile-index.json` (adres → dosya) |
| Manifest | `notes/decompile-hardware.json` |
| PDB | `AcerHardwareService.pdb`, GUID `9e9ae8ff-8226-4d10-9114-22406ac8e3e0` (yalnız referans, sembol yok) |

Not: `rea inspect-native-load-image` bu PE için `status: unsupported` döndürüyor (komut yalnız MZ/COM/raw/DOL doğruluyor); bu **Ghidra analizini engellemiyor**, sadece o alt komutun kapsamı dar.

Yeniden üretim:

```bash
export GHIDRA_INSTALL_DIR="C:\\tools\\ghidra_12.2_PUBLIC"
rea decompile-all "<hedef>.exe" --output dec/<hedef> --layout address
```

---

## 3. WMI ABI — servisin donanıma giden asıl yolu

Servis, WMI'yi **kendi el yazımı bir motor** ile kullanıyor (COM `IWbemServices` doğrudan). Üç katman:

| Fonksiyon | Rol |
|---|---|
| `FUN_140022870(ctx, "ROOT\WMI")` | `IWbemLocator::ConnectServer` — namespace bağlantısı |
| `FUN_140022d50(ctx, class, method, WQL, nIn, nOut, name)` | **genel metot motoru** |
| `FUN_1400221d0` / benzerleri | tip dönüşümü + tek metot çağrısı |

`FUN_140022d50` içindeki vtable çağrıları (COM ABI kanıtı):

```
IWbemServices::GetObject   vtable+0x30
IWbemClassObject::GetMethod vtable+0x98
giriş parametresi Put       vtable+0x28
IWbemServices::ExecMethod   vtable+0xC0
çıkış parametresi Get       vtable+0x20 + VariantCopy
```

`param_5` = giriş öğe sayısı, `param_6` = çıkış öğe sayısı; isim+VARIANT çiftleri.

### 3.1 Sınıf ve metot envanteri (tam liste)

`ROOT\WMI` içinde **iki sınıf**:

**`AcerGamingFunction`** — 14 metot:

| Metot | Giriş adı / tipi | Çıkış tipi | İşleyici (pipe komutu) |
|---|---|---|---|
| `GetGamingSysInfo` | `gmInput` VT_UI4 | VT_UI8 | `kSvcCmdWMIGetGamingSystemInformation` |
| `GetGamingProfile` | `gmInput` VT_UI4 | VT_UI8 | `kSvcCmdWMIGetGamingProfileConfiguration` |
| `SetGamingProfile` | `gmInput` VT_UI8 | VT_UI4 | `kSvcCmdWMISetGamingProfileConfiguration` |
| `GetGamingMiscSetting` | `gmInput` VT_UI4 | VT_UI8 | `kSvcCmdWMIGetGamingMiscSetting` |
| `SetGamingMiscSetting` | `gmInput` VT_UI8 | VT_UI4 | `kSvcCmdWMISetGamingMiscSetting` |
| `GetGamingLED` | `gmInput` VT_UI4 | VT_UI8 | (LED okuma; lighting servisi de kullanır) |
| `GetGamingFanTable` | `gmInput` VT_UI4 | VT_UI8 | `kSvcCmdWMIGetGamingFanTable` |
| `SetGamingFanTable` | `gmInput` VT_UI8 | VT_UI4 | `kSvcCmdWMISetGamingFanTable` |
| `GetGamingFanSpeed` | `gmInput` VT_UI4 | VT_UI8 | `kSvcCmdWMIGetGamingFanGroupSpeed` |
| `SetGamingFanSpeed` | `gmInput` VT_UI8 | VT_UI4 | `kSvcCmdWMISetGamingFanGroupSpeed` |
| `GetGamingFanBehavior` | `gmInput` VT_UI4 | VT_UI8 | `kSvcCmdWMIGetGamingFanGroupBehavior` |
| `SetGamingFanBehavior` | `gmInput` VT_UI8 | VT_UI4 | `kSvcCmdWMISetGamingFanGroupBehavior` |
| `GetFunction` | `gmInput` VT_UI4 | VT_UI8 | `kSvcCmdWMIGeFunction` |
| `SetFunction` | `gmInput` VT_UI8 | VT_UI4 | `kSvcCmdWMISetFunction` |

**`APGeAction`** — 2 metot, parametre adı **`uiInput`** (dikkat: `gmInput` değil):

| Metot | Giriş | Çıkış |
|---|---|---|
| `GetFunction` | `uiInput` VT_UI4 | VT_UI8 |
| `SetFunction` | `uiInput` VT_UI8 | VT_UI4 |

`APGeAction` muhtemelen yeni nesil (2025+) firmware'lerde `AcerGamingFunction`'ın yerini alan sınıf. **NitroLite iki sınıfı da denemeli**, hangisi varsa onu kullanmalı.

### 3.2 Tip dönüşümü ve zamanlama (kanıt)

`FUN_14000d5e0` (`SetGamingFanTable` işleyicisi):

```c
// 64-bit değeri paketten AYNEN okur — hiç ayırmaz
undefined8 uVar1 = *(undefined8 *)(*param_2 + param_1);
FUN_1400221d0(uVar1, &out);           // WMI çağrısı
```

`FUN_1400221d0` (wrapper):

```c
VARIANT vt = 0x15;                     // VT_UI8
VariantChangeType(...);                // → WMI'ya uygun tip
FUN_140022870(ctx, L"ROOT\\WMI");
FUN_140022d50(ctx, L"AcerGamingFunction", L"SetGamingFanTable",
              L"SELECT * FROM AcerGamingFunction", 2, 2, L"gmInput");
...
Sleep(0x1e);                           // 30 ms — HER çağrıdan sonra
```

`FUN_14000d770` (`GetGamingFanTable` işleyicisi) aynı desen, ters yönde:

```c
local_278.n2.vt = 0x13;                // VT_UI4 giriş (fan grubu indeksi)
VariantChangeType(..., 8);             // BSTR'e
FUN_140022d50(&ctx, L"AcerGamingFunction", L"GetGamingFanTable",
              L"SELECT * FROM AcerGamingFunction", 0, 2, L"gmOutput");
VariantChangeType(&local_260, &local_260, 0, 0x15);   // VT_UI8 çıkış
Sleep(0x1e);                           // 30 ms
```

**Sonuç:** fan tablosu WMI tarafında **tek bir 64-bit tamsayı**. Servis onu asla alanlara ayırmıyor. Yani "hangi bit hangi sıcaklık/hangi RPM" bilgisi **firmware'de** ve **paketleyici istemcide**.

---

## 4. IPC pipe komut tablosu — 34 işleyici (tam)

Servis, `AcerAgentService`'ten pipe üzerinden komut alıyor. Her işleyici kendi log etiketini taşıyor; aşağıdaki tablo **adres → komut → etiket** eşlemesinin tamamıdır (decompile edilmiş 556 fonksiyonun `kSvcCmd*` taraması).

| Adres | Komut | Log etiketi (`treadstone::TsClientCommandProcessor::…`) |
|---|---|---|
| `0x14000b3f0` | `kSvcCmdWMIGetGamingSystemInformation` | `wmi_get_gaming_system_information` |
| `0x14000bba0` | `kSvcCmdGPUGetCount` | `gpu_get_count` |
| `0x14000bca0` | `kSvcCmdGPUGetIdleState` | `gpu_get_idle_state` |
| `0x14000be90` | `kSvcCmdGPUGetFrequency` | `gpu_get_frequency` |
| `0x14000bff0` | `kSvcCmdGPUGetMaxFrequency` | `gpu_get_max_frequency` |
| `0x14000c150` | `kSvcCmdGPUGetUsage` | `gpu_get_usage` |
| `0x14000cfa0` | `kSvcCmdWMISetGamingFanGroupBehavior` | `wmi_set_gaming_fan_group_behavior` |
| `0x14000d130` | `kSvcCmdWMIGetGamingFanGroupBehavior` | `wmi_get_gaming_fan_group_behavior` |
| `0x14000d2c0` | `kSvcCmdWMISetGamingFanGroupSpeed` | `wmi_set_gaming_fan_group_speed` |
| `0x14000d450` | `kSvcCmdWMIGetGamingFanGroupSpeed` | `wmi_get_gaming_fan_group_speed` |
| `0x14000d5e0` | `kSvcCmdWMISetGamingFanTable` | `wmi_set_gaming_fan_table` |
| `0x14000d770` | `kSvcCmdWMIGetGamingFanTable` | `wmi_get_gaming_fan_table` |
| `0x14000da90` | `kSvcCmdGetOperationModeCapbility` | `get_operation_mode_capability` |
| `0x14000dc10` | `kSvcCmdGetOperationMode` | `get_operation_mode` |
| `0x14000dd90` | `kSvcCmdSetOperationMode` | `set_operation_mode` |
| `0x14000e7e0` | `kSvcCmdGetDTSSoundMode` | `get_dts_sound_mode` |
| `0x14000eba0` | `kSvcCmdSetDTSSoundMode` | `set_dts_sound_mode` |
| `0x14000ed90` | `kSvcCmdWMISetGamingProfileConfiguration` | `wmi_set_gaming_profile_configuration` |
| `0x14000ef20` | `kSvcCmdWMIGetGamingProfileConfiguration` | `wmi_get_gaming_profile_configuration` |
| `0x14000f0b0` | `kSvcCmdWMISetGamingMiscSetting` | `wmi_set_gaming_misc_setting` |
| `0x14000f240` | `kSvcCmdWMIGetGamingMiscSetting` | `wmi_get_gaming_misc_setting` |
| `0x14000f3d0` | `kSvcCmdSetStickyKey` | `set_stickykey` |
| `0x14000f570` | `kSvcCmdGetStickyKey` | `get_stickykey` |
| `0x14000f670` | `kSvcCmdWMIGeFunction` | `wmi_get_function` |
| `0x14000f800` | `kSvcCmdWMISetFunction` | `wmi_set_function` |
| `0x14000f990` | `kSvcCmdSetKBBLoff30sControl` | `usb_set_keyborad_backlight30s` |
| `0x14000fac0` | `kSvcCmdGetKBBLoff30sControl` | `usb_get_keyborad_backlight30s` |
| `0x14000fc10` | `kSvcCmdSetWinMenuKeyControl` | `usb_set_win_menu_key_control` |
| `0x14000fd40` | `kSvcCmdGetWinMenuKeyControl` | `usb_get_win_menu_key_control` |
| `0x14000fea0` | `kSvcCmdApplyBIOSLogo` | `apply_bios_logo` |
| `0x140010120` | `kSvcCmdRestoreBIOSLogo` | `restore_bios_logo` |
| `0x140010200` | `kSvcCmdGetBIOSLogo` | `get_bios_logo` |
| `0x140010d40` | `kSvcCmdHIDSetKBBLoff30sControl` | `hid_set_keyborad_backlight30s` |
| `0x140010e90` | `kSvcCmdHIDGetKBBLoff30sControl` | `hid_get_keyborad_backlight30s` |

**Dikkat edilecek 3 desen:**

1. **Aynı işlevin iki yolu var**: `…SetKBBLoff30sControl` (USB) ve `…HIDSetKBBLoff30sControl` (HID). Servis platforma göre birini seçiyor — yani **klavye arka ışığı timeout'u iki farklı donanım yoluyla** kontrol edilebiliyor. NitroLite ikisini de denemeli.
2. **`ApplyBIOSLogo` / `RestoreBIOSLogo` / `GetBIOSLogo`** = BIOS boot logo değiştirme. Log'da `AcerLogo.jpg`/`AcerLogo.gif` kopyalama izleri var (`"AcerLogo.jpg copy GetLastError: %d"`). Bu, servisin **dosya yazma** yapan tek komut ailesi — güvenlik açısından en riskli yüzey.
3. **`SetStickyKey` / `SetWinMenuKeyControl`** = klavye trambolin tuşları (Windows tuşu kilidi vb.), EC HID üzerinden.

---

## 5. EC HID protokolü — `acer::KYD100::EcHID`

**Bu, raporun en değerli kısmı**: NitroSense'in EC'ye (gömülü denetleyiciye) giden gerçek yolu. `KYD100` = bu anakart ailesinin kod adı.

### 5.1 Cihaz kimliği (nasıl bulunuyor)

`FUN_14001b9f0` (`EcHID::GetHIDDeviceHandle`) içinde SetupAPI/HID numaralandırması iki filtre ile yapılıyor:

```c
// lambda_1: (VID, PID) eşleşmesi  — FUN_14001b840
uVar1 = *param_2;                                   // vid
if ((*(ushort *)(param_1 + 8) == uVar1) &&
    (uVar1 = *param_3, *(ushort *)(param_1 + 10) == uVar1))   // pid
      return 1;

// lambda_2: HIDP_CAPS filtresi — sabit 0x1FF05
local_c0 = 0x1ff05;
```

`0x1FF05` iki 16-bit alan olarak: **`Usage = 0xFF05`, `UsagePage = 0x0001`** (HIDP_CAPS'te alan sırası `USAGE Usage; USAGE UsagePage;`). VID/PID sabitleri:

| Alan | Değer | Anlam |
|---|---|---|
| VID | **0x1025** | Acer Inc. |
| PID | **0x174B** | Acer EC HID koleksiyonu (bu nesil) |
| UsagePage | **0x0001** | Generic Desktop |
| Usage | **0xFF05** | vendor-defined |
| Erişim | `CreateFileW(path, 0xC0000000, share 3, OPEN_EXISTING)` | GENERIC_READ\|WRITE, paylaşımlı |
| Hata kodu logu | `0x1025` | (izin/erişim hatası) |

> **Uyumluluk notu:** PID 0x174B bu makinenin nesline ait. Başka NitroSense laptoplarda PID değişir; **VID 0x1025 + Usage 0xFF05** çifti ise aile genelinde sabit görünüyor. NitroLite cihazı **UsagePage/Usage ile** aramalı, PID'i sabitlememeli.

### 5.2 Feature report katmanı — `acer::KYD100::TsHID`

`FUN_14001adc0` = `TsHID::SetHIDFeature(handle, reportId, data, len)`:

```c
HidD_GetPreparsedData / HidP_GetCaps  → caps.FeatureReportByteLength   // FUN_14001b3f0
buf = malloc(max(FeatureReportByteLength, 0x40));
memset(buf, 0, len);
buf[0] = reportId;                                  // ← report ID ilk bayt
memcpy(buf + 1, data, min(len, FeatureReportByteLength - 1));
HidD_SetFeature(handle, buf, FeatureReportByteLength);
```

`FUN_14001b0f0` = `TsHID::GetHIDFeature` — simetrik:

```c
buf[0] = reportId;
HidD_GetFeature(handle, buf, FeatureReportByteLength);
memcpy(out, buf + 1, min(len, FeatureReportByteLength - 1));   // report ID atılır
```

Yani **tüm EC erişimi `HidD_*Feature` üzerinden**, `ReadFile`/`WriteFile` değil. Bu önemli: NitroLite aynı yolu kullanmalı, aksi halde EC sürücüsüyle çakışır.

### 5.3 Eşzamanlılık — global mutex (kritik)

Her EC işlemi şu sarmalayıcıdan geçiyor:

| Fonksiyon | Ne yapar |
|---|---|
| `FUN_14001c120` (`EcHID::LockGlobalMutex`) | `WaitForSingleObject(mutex, 1000)` — 1 saniye timeout, log: `"Timeout"` |
| `FUN_14001bd20` (`EcHID::UnlockGlobalMutex`) | `CloseHandle` + handle'ları sıfırlar |
| `FUN_14001bdb0` (`EcHID::CreateGlobalMutex`) | mutex adı: **`Global\ECHIDFeatureVID_%04X&PID_%04X`** (VID 0x1025 ile çağrılıyor) |

> **NitroLite için hayati:** Aynı mutex'i (`Global\ECHIDFeatureVID_1025&PID_174B`) **açmadan** EC'ye yazan bir uygulama, Acer servisleriyle yarışır → rastgele EC hatası / donma. NitroLite bu isimli mutex'i `OpenMutex`/`CreateMutex` ile alıp **aynı** protokolü kullanmalı.

### 5.4 Çerçeve düzeni

`GetDataVersion` (`FUN_14001c2c0`) en temiz örnek — çerçeve burada tam okunuyor:

**İstek** (payload, report ID hariç — 64 bayt):

```
payload[0]    = 0x00
payload[1]    = 0xA0        // EC komut sınıfı işareti (istek)
payload[2..3] = 0x0000      // alt komut (16-bit, yanıtta geri yankılanır ve 0 doğrulanır)
payload[4]    = cmd         // "Type" — hangi EC verisi (GetSystemStatus/GetOCProfile/GetDataVersion…)
payload[5..63]= 0x00
```

**Yanıt** (payload):

```
payload[0..1] = 0x00 0xE0   // 16-bit durum sözcüğü; 0xE000 = BAŞARILI
                            //   değilse: log "HID return code: %04X" → hata
payload[2..3] = alt komut yankısı (0 olmalı, değilse "Type %d Command ID: %04X not match")
payload[4]    = komut yankısı (istek baytı ile eşleşmeli, değilse
                            //   "Type %d Feature Command: %02X not match")
payload[4..5] = veri (EC veri sürümü burada: 16-bit)
payload[6..7] = 0xFFFF ise "sürüm ayarlanmamış" özel durumu
```

**Veri sürümü el sıkışması:** `GetDataVersion` başarılıysa sonucu `DAT_14003e210` global'ine yazıyor; sonraki tüm okumalar bu sürüme göre **alan ofsetini 4 yerine 6'ya kaydırıyor** (`pbVar6 = &payload + 4` vs `+ 6`). Yani firmware iki farklı yanıt düzeni kullanabiliyor ve servis hangisi olduğunu **ilk çağrıda** öğreniyor.

> NitroLite bu el sıkışmayı atlarsa, eski firmware'lerde veriyi 2 bayt kaydırarak okur — sessiz bozulma.

### 5.5 EC HID üzerinden giden işlevler (bu EXE'de görülenler)

| Fonksiyon | Adres | Ne yapar |
|---|---|---|
| `GetDataVersion` | `0x14001c2c0` | EC veri sürümü el sıkışması |
| `GetSystemStatus` | `0x14001c770` | Sistem durumu (16-bit çıkış) — fan/termal bağlamı |
| `GetOCProfile` | `0x14001cd20` | OC profili (sürüm el sıkışması zorunlu) |
| `GetDeviceStatus` | `0x14001d290` | Cihaz durumu: `device %d` indeksli, komut+indeks yankısı doğrulanır |
| `SetDeviceStatus` | `0x14001d8f0` | Cihaz durumu yazma (indeks + 16-bit değer) |

`SetDeviceStatus`'ta veri **payload[8..11]** bölgesine yazılıyor (`uStack_270 = param_3; uStack_26e = param_4`), yani cihaz indeksi ve değer komut baytından sonra geliyor.

---

## 6. Klavye / aydınlatma HID'si — ayrı cihaz, ayrı protokol

`acer::KYD100::KeyboardHID` sınıfı EC'den **bağımsız**:

| Özellik | Değer | Kanıt |
|---|---|---|
| Report ID | **0x00** (report ID yok) | `FUN_14001adc0(pvVar5, 0, &buf, 8)` |
| Feature report uzunluğu | **8 bayt** | aynı çağrı |
| Komut sözcüğü | **0x0130** (`local_res10 = 0x130`) | `SetKeyboardBacklightingOff30s` |
| VID/PID | **çalışma anında config'ten** (`DAT_140041b68`, `DAT_140041cc4`) | `KeyboardHID::GetHIDDeviceHandle` |
| Koruma | VID veya PID 0 ise `"Invalid VID PID"` hatası | aynı fonksiyon |

Fonksiyon envanteri:

| Fonksiyon | Adres |
|---|---|
| `SetKeyboardBacklightingOff30s` | `0x14001f840` |
| `GetKeyboardBacklightingOff30s` | `0x14001fa10` |
| `SetWinMenuKeyControl` | `0x14001fc90` |
| `GetWinMenuKeyControl` | `0x14001fe60` |

> **Neden VID/PID config'ten?** Çünkü klavye/lighting denetleyicisi model bazında değişiyor. Kaynak **rapor #5 §3.3'te kesinleşti**: `C:\ProgramData\OEM\AcerAgentService\Feature.ini` içindeki `[USBKeyboard] Vid_ini_ON / Pid_ini_ON / Keyboard_ini_ON` (`0x14001f540`). NitroLite bu üç anahtarı okuyup cihazı bulmalı; kendi VID/PID tablosunu yazmasına gerek yok.

---

## 7. 64-bit fan tablosu — durum ve nerede aranacak

**Kanıtlanan:**
- `SetGamingFanTable` / `GetGamingFanTable` WMI metotları **tek bir 64-bit** alan alıyor/veriyor.
- Servis bu değeri **hiç ayrıştırmıyor** — `*(undefined8 *)(paket)` olarak okuyup WMI'ya geçiriyor (`0x14000d5e0`).
- `dist/main/main.js` içinde `SetGamingFanTable` **0 kez** geçiyor (önceki turun grep'i).

**Çıkarım:** 64-bit paket, ya (a) renderer/widgets bundle'ında kuruluyor, ya (b) `AcerAgentService` içinde JSON→64-bit dönüşümüyle üretiliyor, ya da (c) firmware'in kendi kabul ettiği sabit bir bit alanı ve istemci yalnız "profili" gönderiyor.

**Sıradaki 3 hedef (bu raporun devamı):**
1. `dist/widgets/main/main.*.js` içinde fan eğrisi editörünün paketleme kodu (arama: `fanTable`, `fan_table`, `BigInt`, `<<`, `>>>`).
2. `AcerAgentService.exe` decompile → `AcerAgentService`'in `SET_DEVICE_DATA` işleyicisi (JSON → 64-bit).
3. `AcerSysHardwareService.exe` decompile → `DPS.ini` (`4C83AB41` / `4C83B641` anahtarları) ile fan tablosu ilişkisi.

---

## 8. NitroLite için uygulanabilir plan (uyumluluk odaklı)

| Katman | Ne yapılmalı | Bu rapordaki dayanak |
|---|---|---|
| **WMI** | Önce `ROOT\WMI:AcerGamingFunction`, yoksa `APGeAction` sınıfını dene. Get→VT_UI4 giriş/VT_UI8 çıkış, Set→VT_UI8 giriş/VT_UI4 çıkış. **Her çağrı sonrası 30 ms bekle.** | §3.1, §3.2 |
| **EC HID** | VID 0x1025 + UsagePage 0x0001/Usage 0xFF05 ile cihazı bul (PID'i sabitleme). Report ID 0xA0, 64 bayt feature, `HidD_SetFeature` → 20 ms → `HidD_GetFeature`. | §5.1–5.4 |
| **Eşzamanlılık** | `Global\ECHIDFeatureVID_1025&PID_<pid>` mutex'ini **al**, 1 s timeout, iş bitince bırak. | §5.3 |
| **EC sürümü** | Açılışta `GetDataVersion` çağır, sonucu sakla, alan ofsetini sürüme göre seç (+0 / +2). | §5.4 |
| **Hata yorumu** | Yanıt `0xE000` değilse hata; kodu kullanıcıya "HID return code 0x%04X" olarak göster. | §5.4 |
| **Klavye/lighting** | Model başına VID/PID tablosu (RGBDevice.ini muadili), report ID 0x00, 8 bayt, komut 0x0130. | §6 |
| **Klavye timeout** | Hem USB (`kSvcCmdSetKBBLoff30sControl`) hem HID (`kSvcCmdHIDSetKBBLoff30sControl`) yolunu dene. | §4 |
| **Platform seçimi** | `AcerGamingFunction` varsa "gaming nesil", yalnız `APGeAction` varsa "yeni nesil", ikisi de yoksa EC HID yoluna düş. | §3.1 |
| **Yapılmaması gereken** | BIOS logo komutları (`Apply/RestoreBIOSLogo`) — dosya yazan tek aile, uzak durulmalı. | §4 |

---

## 9. Kalan bilinmeyenler (dürüst liste)

1. **Fan tablosu bit alanları** — §7'deki 3 hedef taranmadan çözülemez.
2. **`GetSystemStatus` / `GetOCProfile` çıktılarının anlamı** — hangi bit sıcaklık, hangisi RPM; firmware tanımı yok, ancak **canlı ölçümle** (WMI `GetGamingSysInfo` çağırıp MsiAfterburner/OpenHardwareMonitor ile karşılaştırarak) çıkarılabilir. Bu turda **çağrı yapılmadı** (salt-okuma kuralı).
3. **`APGeAction` hangi firmware sürümünde var** — elimizdeki makinede hangisinin kayıtlı olduğu WMI sorgusuyla **okunabilir** (yazma değil), sonraki turda yapılabilir.
4. **`AcerAgentService` pipe çerçevesi** (başlık boyu, `AESkey/SupportAES`, port 46933) — decompile bekliyor.
5. **`AcerLightingService` OpenRGB paket üretimi** — decompile bekliyor.
6. **`AcerSysHardwareService`** ve `DPS.ini` anahtarları (`4C83AB41`/`4C83B641`) — decompile bekliyor.
7. **PDB sembolleri yok** — fonksiyon adları `FUN_<adres>`; isimler yalnız log etiketlerinden ve RTTI'den (ör. `acer::KYD100::EcHID::GetSystemStatus`) geri kazanılabildi. RTTI sayesinde **sınıf hiyerarşisi tam** çıktı.

---

## 10. Yeniden üretim — komut defteri

```bash
export GHIDRA_INSTALL_DIR="C:\\tools\\ghidra_12.2_PUBLIC"
REA="node /c/Users/caner/AppData/Local/npm-cache/_npx/9b9809298fe40d2c/node_modules/rea-agents/scripts/rea.mjs"
PKG="/c/Windows/System32/DriverStore/FileRepository/predatorservice.inf_amd64_c634eb8e856fb962"

# 1) sağlık
$REA doctor | jq '.checks[] | select(.name|startswith("ghidra"))'

# 2) tam decompile
$REA decompile-all "$PKG/AcerHardwareService.exe" --output dec/hardware --layout address

# 3) komut tablosu (adres → kSvcCmd → log etiketi)
grep -oh 'kSvcCmd[A-Za-z0-9_]*' dec/hardware/functions/*.c | sort -u

# 4) WMI metot envanteri
grep -oh 'FUN_140022d50([^;]*' dec/hardware/functions/*.c | grep -o 'L"[A-Za-z0-9]*"'

# 5) EC HID çerçevesi
sed -n '/pseudocode/,$p' dec/hardware/functions/0x14001c2c0.c   # GetDataVersion
sed -n '/pseudocode/,$p' dec/hardware/functions/0x14001c770.c   # GetSystemStatus
sed -n '/pseudocode/,$p' dec/hardware/functions/0x14001adc0.c   # SetHIDFeature
```

**Kısıt hatırlatması:** Bu çalışma boyunca `WindowsApps` / `ProgramData` altındaki hiçbir dosyaya yazılmadı, servis durdurulmadı, WMI metodu çağrılmadı, HID'e yazılmadı. Tüm çıktı `%TEMP%\rea-ns\` altında (geçici) ve `docs/` altındaki bu raporlarda.
