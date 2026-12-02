# NitroSense / Acer yığını — REA #6: `AcerAgentService` — istemci protokolü ve fan kontrolü

**Tarih:** 2026-11-26 · **Kapsam:** `AcerAgentService.exe` tam decompile (1.796 fonksiyon), `PSSocket` API'si, JSON anahtar kataloğu, aydınlatma efektleri, pipe çerçevesi, **fan kontrol kelime düzeni**
**Önceki:** [#4 decompile bulguları](NitroSense-REA-4-decompile-bulgulari.md) · [#5 sınıflandırma ve model veritabanı](NitroSense-REA-5-siniflandirma-ve-model-veritabani.md)
**Yöntem:** statik decompile, Ghidra 12.2, salt-okuma.

---

## 0. Özet — bu turda çözülen 7 şey

1. **`PSSocket` API'sinin tamamı çıktı: 45 metot** (§2). Bu, NitroSense arayüzünün Acer servisine konuştuğu sözleşmenin tam listesi.
2. **JSON/telemetri anahtar kataloğu** çıktı: 14 `SUPPORT_*` yeteneği, 20+ telemetri anahtarı, 15+ ayar/olay anahtarı (§3).
3. **Aydınlatma efekt kataloğu**: 50'ye yakın efekt adı (`STATIC`, `BREATHING`, `MAG_*` ailesi, `RAIN_DROP`, `METEOR`…) (§4).
4. **Agent → HardwareService pipe çerçevesi** çözüldü: `\pipe\predatorsense_hardware_service_*`, 8 baytlık komut gövdesi, 9 baytlık yanıt (§5).
5. **FAN KONTROLÜNÜN BİT DÜZENİ ÇÖZÜLDÜ** — `SetGamingFanGroupBehavior`'a giden 64-bit: **`(davranışSözcüğü << 16) | fanMaskesi`**, davranış sözcüğünde **fan başına 2 bit** (§6). Bu, NitroLite'ın fan eğrisi özelliğini doğrudan yazabileceği ilk somut şema.
6. **`SetGamingFanTable` bu sürümde ÖLÜ KOD**: ne agent servisi ne JS paketleri o pipe komutunu gönderiyor (§7).
7. **2026 nesli paket çözüldü**: `AcerSysMonitorService` telemetriyi artık **WebSocket** ile yayıyor, `AcerSystemCentralService` `recovery_*.tag` ile çökme kurtarma yapıyor (§9).

---

## 1. Decompile durumu (tüm yığın)

| Binary | Seçilen | Yazılan | Hata |
|---|---|---|---|
| `AcerHardwareService.exe` | 826 | 556 | 0 |
| **`AcerAgentService.exe`** | 2.126 | **1.796** | 0 |
| `AcerLightingService.exe` | 767 | 509 | 0 |
| `AcerSysHardwareService.exe` | 735 | 464 | 0 |
| `AcerCentralService.exe` | 1.176 | 1.028 | 0 |
| `AcerSysMonitorService.exe` | 2.172 | 1.825 | 0 |
| `AcerSystemCentralService.exe` | 1.179 | 1.028 | 0 |
| **Toplam** | **8.981** | **7.206** | **0** |

"Seçilen" = Ghidra'nın decompile adayı saydığı fonksiyon (ithal/CRT/thunk dahil), "yazılan" = gerçekten gövdesi üretilen. Kalanlar `external` (hedefte gövdesi yok) — hata değil.

---

## 2. `PSSocket` API — 45 metot (tam liste)

İstemci (NitroSense arayüzü) ↔ agent servisi arasındaki tüm işlemler. Adlar RTTI/log etiketlerinden birebir:

**Okuma (get):**
`GetACStatus` · `GetBatteryBoostStatus` · `GetOperatingModeEnable` · `GetSupportedCapability` · `Get_Boot_Sound_Setting` · `Get_CPU_FanSpeed` · `Get_CPU_Temperature` · `Get_Custom_BIOS_Logo` · `Get_Fan_Amount` · `Get_Fan_Mode` · `Get_GPU_Count` · `Get_GPU_FanSpeed` · `Get_GPU_Frequency` · `Get_GPU_Idle_State` · `Get_GPU_Max_Frequency` · `Get_GPU_Mode` · `Get_GPU_Temperature` · `Get_GPU_Usage` · `Get_Initialization_data` · `Get_LCD_Overdrive` · `Get_Operating_Mode` · `Get_Operating_Mode_capability` · `Get_SYS1_FanSpeed` · `Get_SYS2_FanSpeed` · `Get_Sound_Mode` · `Get_Sticky_Key` · `Get_System_Temperature` · `Get_updated_data`

**Yazma (set):**
`Set_Backlight_30s` · `Set_Boot_Sound_Setting` · `Set_Custom_BIOS_Logo` · `Reset_Default_Custom_BIOS_Logo` · `Set_GPU_Mode` · `Set_LCD_Overdrive` · `Set_Operating_Mode` · `Set_Sound_Mode` · `Set_Sticky_Key` · `Set_Win_Key` · `Set_device_data`

**Yardımcılar:**
`Process_socket` (dağıtıcı) · `convertModeValue` · `convert_brightness` · `convert_color` · `findEffectMap` · `rebuildModeValue`

**Önemli:** `Get_Fan_Mode` / `Get_Fan_Amount` var ama **`Set_Fan_Table` yok**. Fan yazma yolu `Set_device_data` + `FAN_CONTROL` isteğiyle yürüyor (§6).

---

## 3. JSON / telemetri anahtar kataloğu

### 3.1 Yetenek anahtarları (`SUPPORT_*`)

```
SUPPORT_ADAPTOR_TYPE   SUPPORT_AUDIO_MODE      SUPPORT_CPU_INFO
SUPPORT_CUSTOM_BOOT_LOGO  SUPPORT_EC_HID_INFO  SUPPORT_FAN_CONTROL
SUPPORT_GPU_INFO       SUPPORT_GPU_MODE        SUPPORT_GPU_MODE_CAPABILITY
SUPPORT_KEYBOARD_INFO  SUPPORT_LCD_OVERDRIVE   SUPPORT_OPERATING_MODE
SUPPORT_OPERATING_MODE_CAPABILITY  SUPPORT_OEM_DEFAULT_LIGHTING_EFFECT
```

Bunlar `GetSupportedCapability` çıktısını oluşturuyor. **NitroLite aynı anahtarlarla konuşursa Acer arayüzüyle uyumlu olur**; kendi yetenek sorgusunu bu sözlükle yapmalı.

### 3.2 Telemetri

```
CPU_FANSPEED  CPU_TEMPERATURE  CPU_USAGE  CPU_FREQUENCY  CPU_MAX_FREQUENCY
CPU_CORE_AMOUNT  CPU_CORE_FREQUENCY
GPU1_FANSPEED  GPU2_FANSPEED  GPU1_TEMPERATURE  GPU1_USAGE  GPU1_FREQUENCY
GPU1_MAX_FREQUENCY  GPU1_IDLE_STATUS  GPU_MODE
SYS1_FANSPEED  SYS1_TEMPERATURE  SYS2_FANSPEED
RAM_TOTAL  RAM_USAGE  RAM_FREQUENCY
ETHERNET_UPLOAD  ETHERNET_DOWNLOAD  WIFI_UPLOAD  WIFI_DOWNLOAD
```

`GET_MONITOR_DATA` çerçevesi bu anahtarları taşıyor; `GET_CONNECTED_DEVICE` ayrı.

### 3.3 Ayar / olay

```
OPERATING_MODE  OPERATING_MODE_ENABLE  FAN_CONTROL  LCD_OVERDRIVE  SOUND_MODE
STICKY_KEY  WIN_KEY  BACKLIGHT_30S  BOOT_SOUND  BATTERY_BOOST
NVDIA_WHISPER_MODE  OVERCLOCKING  TURBO  GPU_MODE  LIGHTING  LIGHTING_SYNC
CUSTOM_BOOT_LOGO  ADAPTOR_STATUS  ADAPTOR_CHANGED
KEYBOARD_BACKLIGHT_30_SEC_EVENT  PRESS_TURBO_BUTTON  PRESS_BRIGHTNESS_HOTKEY_BUTTON
```

### 3.4 Profil adları

`QUIET` · `DEFAULT` · `BALANCED`? (INI'de var) · `EXTREME` · `TURBO` · `OPERATING_MODE` — `convertModeValue` / `rebuildModeValue` bu adları sayıya çeviriyor.

---

## 4. Aydınlatma efekt kataloğu (50 ad)

```
STATIC  STATIC_KEYBOARD  BREATHING  DIRECT_MODE  LIGHT_SHOW  LIGHTNING
AFTERGLOW  DAZZLING  DISCO  FILLING  FIREBALL  FIREWORK  GARDEN  HEARTBEAT
HEDGE  MATRIX  METEOR  MOTION_POINT  MOVIE  MUSIC  PINGPONG  RACING  RAIN_DROP
RIPPLE  ROTATE  ROWWAVE  SHIFTING  SHOOTER  SNAKE  SNAKE_RAINBOW  SPROUTING
STACK  STARBUST  STRATEGY  SWIPING  TWINKLING  VOICE  WATER  ZOOM_IN
MAG_STATIC  MAG_BREATHING  MAG_DIRECT  MAG_WAVE  MAG_SWIPING  MAG_SNAKE
MAG_ROWWAVE  MAG_RAINBOW  MAG_SLASH  MAG_SPOT  MAG_STAR  MAG_NEON  MAG_BLASTING  MAG_OFF
```

`MAG_*` = ikinci (adreslenebilir / bölge bazlı) aydınlatma kanalı. `convert_color`, `convert_brightness`, `findEffectMap` bu adları OpenRGB'nin efekt haritasına çeviriyor (`AcerLightingService` → OpenRGB, rapor #5 §4).

---

## 5. Agent → HardwareService pipe çerçevesi

`FUN_140019200` (her komut için ayrı sarmalayıcı, ör. `namedpipe_hardware_service_function::WMISetGamingFanGroupBehavior`):

```c
// pipe adı
"\pipe\" + "predatorsense_hardware_service_" + <son ek>       // FUN_140005fb0 ×2
CreateFile(..., 0xC0000000, ...)                              // FUN_140018430
// gövde: 8 bayt, sonra yanıt: 9 bayt okunuyor
ReadFile(pvStack_b8, local_a8, 9, &read, 0);
// log
"Send command input: %I64u error: %d"
"Rsponse data: %d"          // (Acer'in kendi yazım hatası)
```

Yanıt **9 bayt** okunuyor ve dönen değer `local_a3`, yani **5. bayttan sonraki 4 baytlık dword** (`0x140019200` içinde `uVar3 = local_a3; ... return uVar3;`). Yani çerçeve:

```
[0..4]   5 bayt  başlık / durum (Ghidra'da local_a8[5] içinde)
[5..8]   4 bayt  dword sonuç  ← istemciye dönen değer
```

Bu, hardware servisinin "4 baytlık yanıt" döndürmesiyle tutarlı (rapor #4 §4).

### 5.1 Agent'ın kullandığı pipe fonksiyonları (32 ad — tam liste)

```
GetOperatingMode  GetOperatingModeCapability  GetSoundMode  GetStickyKey
GpuGetCount  GpuGetFrequency  GpuGetIdleState  GpuGetMaxFrequency  GpuGetUsage
HIDGetBacklight30s  HIDSetBacklight30s  USBGetBacklight30s  USBSetBacklight30s
USBGetWinKey  USBSetWinKey
WMIGetFunction  WMIGetGamingFanGroupBehavior  WMIGetGamingFanGroupSpeed
WMIGetGamingMiscSetting  WMIGetGamingProfileConfiguration  WMIGetGamingSystemInformation
WMISetFunction  WMISetGamingFanGroupBehavior  WMISetGamingFanGroupSpeed
WMISetGamingMiscSetting  WMISetGamingProfileConfiguration
apply_bios_logo  get_bios_logo  restore_bios_logo
```

**Dikkat:** `WMISetGamingFanTable` / `WMIGetGamingFanTable` bu listede **yok** → §7.

---

## 6. FAN KONTROLÜNÜN BİT DÜZENİ (çözüldü)

### 6.1 Basit mod (`FAN_CONTROL` isteği, mod 2 değilse)

`0x14002b290`:

```c
uVar38 = (mode + 1);                                   // davranış sözcüğü, bit 0-1
uVar52 = (fanCount > 0);                               // fan maskesi, bit 0
for (i = 0; i < fanCount; i++) {
    uVar52 |= 1L << (3 + i);                           // fan i "aktif" biti
    uVar38 |= (mode + 1) << (6 + 2*i);                 // fan i davranışı, 2 bit
}
FUN_140019200(uVar38 << 0x10 | uVar52);                // → SetGamingFanGroupBehavior
```

**64-bit giriş düzeni:**

| Bit(ler) | Alan |
|---|---|
| 0 | `fanCount > 0` (grup etkin) |
| 3 … 3+N-1 | fan 0..N-1 "mevcut/aktif" maskesi |
| 16-17 | genel davranış kodu (`mode + 1`) |
| 22+2i … 23+2i | fan i davranış kodu (`mode + 1`), 2 bit |

### 6.2 Özel (custom) eğri (`FAN_CONTROL` + `custom_fan_data`)

`0x14003cdf0`:

```c
for (i = 0; i < fanCount; i++) {
    if (fanAuto[i] == 1) {  uVar12 |= 1L << (6 + 2*i);  uVar27 |= (1L << (3+i)); }
    else                 {  uVar20 |= 3L << (6 + 2*i);  uVar23 |= (1L << (3+i)); }
}
if (uVar27 != 0) send(uVar12 << 16 | uVar27);          // 1. paket: auto fanlar
if (uVar23 != 0) send(uVar20 << 16 | uVar23);          // 2. paket: manuel fanlar
```

Yani servis **iki ayrı paket** gönderiyor: otomatik fanlar (davranış `1`) ve manuel fanlar (davranış `3` = `0b11`).

### 6.3 Custom eğri verisinin JSON anahtarları

```
custom_fan_data     fan_custom_auto      fan_custom_min_speed
fan_custom_max_speed  fan_custom_speed   fan_index   fan_name
minimum_speed  maximum_speed  speed  speed_value
```

Registry karşılığı: `HKLM\SOFTWARE\OEM\AcerAgentService\FanControl\CurrentFanMode` (DWORD).

**NitroLite için:** fan eğrisi yazmak = `FAN_CONTROL` isteği + `custom_fan_data` dizisi + `(behavior<<16)|mask` paketleri. 64-bit «fan tablosu» gerekmiyor.

---

## 7. `SetGamingFanTable` — ölü kod kanıtı

| Arama | Sonuç |
|---|---|
| `AcerAgentService` decompile (1.796 fonksiyon) içinde `kSvcCmd*` | **0** |
| `AcerAgentService` içinde `FanTable` | **0** |
| `namedpipe_hardware_service_function::*` listesinde FanTable | **yok** |
| `AcerCentralService` decompile (1.028 fonksiyon) içinde `predatorsense_hardware_service` | **0** |
| `dist/main/main.js` içinde `predatorsense_hardware_service` | **0** |
| `dist/widgets/main/*.js` içinde `predatorsense_*` | **0** |

**Sonuç:** `SetGamingFanTable` / `GetGamingFanTable` WMI metotları firmware'de **mevcut** ve hardware servisi **destekliyor**, ama NitroSense 5.0.1327 bu makinede **hiç kullanmıyor**. Fan kontrolü `SetGamingFanGroupBehavior` + `SetGamingFanGroupSpeed` üzerinden yürüyor (§6). Yani rapor #4 §7'deki "64-bit fan tablosu gizemi" pratikte **kapanmıştır**: kullanılmayan bir arayüz. NitroLite uyumluluk için yine de iki yolu deneyebilir, ama öncelik §6'daki düzendir.

---

## 8. Registry sözleşmesi (agent servisinin kullandıkları)

| Anahtar | Değer | Kullanan |
|---|---|---|
| `HKLM\SOFTWARE\OEM\AcerAgentService` | `Model_Name_1st`, `Model_Name_1st_brand` | sınıflandırma (rapor #5 §2) |
| aynı | `EC_HID_Version` (10 kez), `EC_HID_OC_Capability` | EC el sıkışma sonucu (rapor #4 §5.4) |
| aynı | `Resolution`, `Customize_POST_Support`, `Two_AC_Support` | POST/logo (rapor #5 §2.2) |
| `…\AcerAgentService\FanControl` | `CurrentFanMode` (7 kez) | fan modu kalıcılığı |
| `…\AcerAgentService\LightSetting` | `KeyBoardArea` (23 kez) | aydınlatma bölgesi |

`EC_HID_Version` burada **kalıcı** tutuluyor: demek ki hardware servisi EC sürümünü registry'ye yazıyor, agent okuyor. NitroLite aynı değeri okuyarak EC çerçeve sürümünü **hiç cihaza dokunmadan** öğrenebilir.

---

## 9. 2026 nesli paket — `sysmonitorservice` (yeni bulgu)

`...\sysmonitorservice.inf_amd64_9a721f842c75068ad\` üç servis içeriyor; üçü de decompile edildi:

| Binary | Fonksiyon | Rol |
|---|---|---|
| `AcerSysHardwareService.exe` | 464 | donanım erişimi (rapor #5 §6) |
| `AcerSysMonitorService.exe` | **1.825** | telemetri + **WebSocket sunucusu** |
| `AcerSystemCentralService.exe` | 1.028 | "Acer SysMonitor Central" — yaşam döngüsü |

### 9.1 `AcerSysMonitorService` — modern telemetri

| Kanıt | Anlamı |
|---|---|
| `"0x9 received ping."`, `"0xA received pong."`, `"Connection: Upgrade"` | **WebSocket** (RFC 6455) çerçeve işleyicisi, elle yazılmış |
| `"Code to execute when binding fails on all attempted ports"` | port aralığı denemesi (sabit port yok) |
| `InitConfig::InitialPDH` | PDH (Performance Data Helper) sayaçları — CPU/GPU/RAM/disk |
| `EC_HID_Support`, `EC_HID_Version` | EC HID el sıkışma sonucunu registry'den okur |
| `GPU_Name`, `Get_GPU_*` , `Get_SYS1/2_FanSpeed` | rapor #6 §3'teki telemetri sözlüğünün aynısı |
| `"AcerLightingService_NamedPipe"` | aydınlatma servisiyle **isimli pipe** üzerinden konuşuyor |

**Kritik fark:** 2024-25 neslinde arayüz ↔ servis haberleşmesi **kendi PSSocket protokolü**, 2026 neslinde **WebSocket**. NitroLite iki nesli destekleyecekse protokol katmanını soyutlamalı.

### 9.2 `AcerSystemCentralService` — 2026 orkestratörü

```
"Acer SysMonitor Central", "Acer System Monitoring Central in OnStart/OnStop"
AcerSysHardwareService.exe   AcerSysMonitorService.exe   AcerAgentService
HKLM\SOFTWARE\OEM\AcerSysMonitorService
ecovery_hardware_service.tag
HKLM\SOFTWARE\OEM\AcerSysMonitorService
ecovery_service.tag
HKLM\SOFTWARE\OEM\AcerSysMonitorService\Log
```

`recovery_*.tag` dosyaları **çökme kurtarma** işareti: servis beklenmedik şekilde öldüyse merkezi servis yeniden başlatıyor. Rapor #5 §6'daki "iki nesil" tespiti doğrulandı ve tamamlandı.


---

## 10. Kalan bilinmeyenler

1. **`AESkey`** string'i var (agent içinde) ama anahtarın nasıl türetildiği/kullanıldığı henüz izlenmedi (muhtemelen yerel socket trafiği için AES-CBC; `AESNI` string'i de geçiyor).
2. **Dinlenen TCP portu** — `htons(` dört yerde, sabit `46933` decompile'da **görünmedi** (port muhtemelen config/registry'den veya `bind` sırasında hesaplanıyor). Doğrulama: `netstat -ano | findstr <pid>` (çalışan servis üzerinde, salt-okuma).
3. `AcerSysMonitorService.exe` ve `AcerSystemCentralService.exe` decompile'ları sürüyor.
4. `DPS.ini` anahtarlarının (`4C83AB41`/`4C83B641`) anlamı.

---

## 11. Yeniden üretim

```bash
export GHIDRA_INSTALL_DIR="C:\\tools\\ghidra_12.2_PUBLIC"
REA="node /c/Users/caner/AppData/Local/npm-cache/_npx/9b9809298fe40d2c/node_modules/rea-agents/scripts/rea.mjs"
PKG="/c/Windows/System32/DriverStore/FileRepository/predatorservice.inf_amd64_c634eb8e856fb962"

$REA decompile-all "$PKG/AcerAgentService.exe" --output dec/agent --layout address

grep -ohE 'PSSocket::[A-Za-z0-9_]+' dec/agent/functions/*.c | sort -u
grep -ohE 'namedpipe_hardware_service_function::[A-Za-z0-9_]+' dec/agent/functions/*.c | sort -u
sed -n '/pseudocode/,$p' dec/agent/functions/0x14002b290.c   # FAN_CONTROL + bit düzeni
sed -n '/pseudocode/,$p' dec/agent/functions/0x14003cdf0.c   # custom_fan_data → 2 paket
sed -n '/pseudocode/,$p' dec/agent/functions/0x140019200.c   # pipe sarmalayıcı
```

**Kısıt:** hiçbir uygulama dosyası değiştirilmedi, hiçbir servis durdurulmadı, WMI metodu çağrılmadı, registry/HID yazılmadı.
