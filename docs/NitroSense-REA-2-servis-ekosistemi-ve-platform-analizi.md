# NitroSense 5.0.1327 — REA derin analiz #2: Acer servis ekosistemi, WMI sözleşmeleri ve platform sınıflandırması

**Rapor kimliği:** REA-2 · tarih 2026-11-26 · kapsam: Acer yazılım yığınının **tamamı** (uygulama + 10 servis + 3 yardımcı süreç + 36 sürücü paketi + WMI/ACPI sözleşmeleri)
**Önceki rapor:** [`NitroSense-5.0.1327-reverse-engineering.md`](NitroSense-5.0.1327-reverse-engineering.md) — uygulama içi sınıflandırma zinciri, 42 model tablosu, mod semantiği. **Bu rapor onu tekrar etmez**; aynı artefaktın *servis ve platform* katmanını, REA kanıt zincirini ve "her uyumlu laptopta tam işlev" boşluk analizini ele alır.
**Yöntem:** yalnız okuma. Decompile **yok**. Etiketler: **[G]** gözlem (dosya/offset/komut kanıtı), **[Ç]** çıkarım (kanıttan türetilmiş, doğrulanmamış), **[?]** bilinmiyor.
**Yapılmayanlar:** hiçbir dosya silinmedi/değiştirilmedi, hiçbir servis durdurulmadı/başlatılmadı, WMI metodu **çağrılmadı** (yalnız `Get-CimClass` ile imza okundu), hedef uygulama çalıştırılmadı, registry'ye yazılmadı.

---

## 0. Özet — bu turda ne bulundu (yeni olan)

1. **Sınıflandırma iki katmanlı bir veri modelidir:** model `.ini` → `[OC_GPU]` içindeki `GPUName%d` listesi → her GPU için `PCI\VEN_10DE&DEV_xxxx&SUBSYS_yyyy1025` bölümü → `Quiet/Default/Extreme/Turbo` + `RAM_*` overclock değerleri. 42 modelde toplam **159 GPU bölümü, 21 farklı NVIDIA `DEV_`, 55 farklı `SUBSYS_`** [G]. Bu, "her laptopu nasıl sınıflandırıyor" sorusunun veri düzeyindeki cevabıdır.
2. **Servis ekosistemi 10 servis + 2 çocuk süreç:** yalnız 3 servis ayakta (`AASSvc`, `AcerLightingService`, `AcerCCAgentSvis`) + `AASSvc`'nin iki çocuğu; **7 servis `Disabled`** — uygulamanın işlevinin büyük kısmı bu makinede kapalı servislere bağlı [G].
3. **46933'ün sahibi `AcerAgentService.exe`**, servis değil `AcerCentralService`'in çocuk süreci; soket + `PSSocket` JSON protokolü + named pipe topolojisi doğrulandı [G].
4. **`root\WMI` sınıflarını bir Acer ikilisi sağlamıyor:** `ACPI\PNP0C14\APGE` (Microsoft ACPI-WMI mapper) sağlıyor; Acer tarafı yalnız tüketici. `AcerGamingFunction` bu makinede **25 metot** [G].
5. **Yeni WMI yüzeyleri:** `AcerGenericMethod`, `AcerBiosConfigurationTool` (BIOS parolası alan metotlar), `APGeAction`, `AcerGenericEvent`/`APGeEvent` [G].
6. **`ASMSvc` = `AcerSystemCentralService` (sysmonitorservice 1.0.19.0)** — yeni nesil telemetri üçlüsü; HWID ile platform (Intel/AMD/Qcom) × hat (Gaming) sınıflandırması yapan **8 HWID satırı** [G].
7. **Güvenlik:** `AcerCCAgent`/`AcerDIAgent` TLS **özel anahtarı** `Users:(RX)` ile okunabilir; `OpenRGB.exe` **`0.0.0.0:6742`** dinliyor; NitroSense `--no-sandbox --ignore-certificate-errors --remote-debugging-port 9993` ile açılıyor [G].
8. **Acer'ın REA ile çıkarılabilen tüm hizmetleri** §2'de tek tek, dosya/sürüm/imza/import/export/WMI/port/registry düzeyinde listelendi.

---

## 1. REA kanıt zinciri (bu raporun dayanağı)

### 1.1 Uygulama analizi

| Alan | Değer |
|---|---|
| Artefakt | `...\ULICTekInc.NitroSenseforNotebook_5.0.1327.0_x64__nt9dgb7efx6bt\app\resources\app.asar` |
| SHA-256 | `f64d9e04455d12586ff266cd173b744a106bb2b77c2222a6325595f40b53b312` |
| Parent evidence | `ev_da65805316a7a25fdef68ab497ca9c66544e70699685b343d4d72630dac177be` |
| Umbrella evidence | `ev_e882321687ebd88e3784a3d724fc844762dcd4839b3887fe39ecb7e308c3c379` |
| Bundle | `%TEMP%\rea-ns\evidence.json` (419.718.026 B), özet `summary.json` (24 KB) |

**REA istatistikleri [G]:** ilgili dosya **6.696**, okunan metin **36.523.034 B**, parse edilen JS **6.030** (atlanan 0, geçersiz UTF-8 0), **3.018.172 AST düğümü**, **34.546 bulgu**, **34 modül**, **6 parse hatası** (3 dosya sözdizimsel olarak çözülemedi), iç içe asar **0**.

**Electron semantiği [G]:** `electron_semantics: partial`; tarayıcı penceresi **2**, `preload_entrypoints 0`, `context_bridge_apis 0`, `exposed_api_members 0`, `utility_processes 0`, `protocol_registrations 0`, `native_addon_bindings 5` (5'i de çözüldü), IPC **20 işlem** (5 literal kanal, 14 dinamik), renderer gönderimi 14, renderer dinleyicisi 3, main handler 3, **eşleşmiş çift 0**, `sender_validation_observations 4`.

**Yorum [Ç]:** `preload`/`contextBridge` sıfır olması, uygulamanın izole bir köprü katmanı kullanmadığını gösterir. 20 IPC işleminin **tamamı** `node_modules` kaynaklıdır — uygulamanın kendi kanalları değil, kütüphane kanallarıdır:

| Kanal | Yön | Kaynak (dosya:satır) |
|---|---|---|
| `REMOTE_BROWSER_DEREFERENCE` | send | `node_modules/@electron/remote/dist/src/renderer/remote.js:15` |
| `REMOTE_BROWSER_WRONG_CONTEXT_ERROR` | send | `remote.js:331` |
| `REMOTE_RENDERER_CALLBACK` | on | `remote.js:321` |
| `REMOTE_RENDERER_RELEASE_CALLBACK` | on | `remote.js:321` |
| `electron-store-get-data` | on + send-sync | `node_modules/electron-store/index.js:23,40` |
| *(14 dinamik kanal)* | send/send-sync/on | `remote.js` (160, 178, 185, 214, 294, 353, 359, 365, 372, 379), `server.js:312`, `index.js:30` |

Uygulamanın kendi mesajlaşması IPC değil: **MQTT-over-WebSocket** + **PSSocket TCP (46933)** + `DESKTOP_MSG` yayınları. Bu üç kanal §3'te.

### 1.2 Seçilmiş görünüm (view) sorguları

REA bundle'ı yeniden açmadan projeksiyon üretir; her çağrı bundle'ı *authenticate* ettiği için ~6,4 GB heap ister (`NODE_OPTIONS=--max-old-space-size=20480` ile çalıştırıldı, ~70 sn/sorgu) [G].

| Sorgu | Sonuç |
|---|---|
| `javascript-facts` kinds=`ipc-channel` | 20 satır, `coverage: page 20/20 exhausted`, tümü `dynamic` (kanal değeri `null`) |
| `javascript-facts` kinds=`endpoint` | **251 aday** (200'ü incelendi); gerçek URL'ler runtime'da şablonla kurulduğu için çoğu aday *anahtar adı* (ör. `autoCheckUpdate`, `MonitorDataPeriod`, `IsAgreePrivacyPolicy`); yalnız 4'ü URL/rota (`/api/js/mqtt_ddsc.js`, `/mqtt`) |
| `javascript-facts` kinds=`native-addon,native-export` | 20 satır: 5 native eklenti bağı + `main.js:25` native export erişimleri |
| `javascript` collection=`modules` | **15.931** JS modülü (ilk 48: `node_modules/**` — `lodash`, `rxjs`, `inquirer` …) |
| `javascript-facts` kinds=`electron-*` | **6.737** dosya (asar girişleri + chunk'lar), ilk sayfa 64 |

**Sınırlar [G]:** `application.status=partial`; semantik grafik **100.000 düğüm** tavanına dayandı (`semantic_unknowns: 100000`), 634'er "resource-limit" kaydı 11 ailede, 15.719 dinamik çağrı, 36.296 belirsiz hedef, 3.482 dinamik özellik. 507 kaynakta semantik bilinmeyen, 147 kaynak "limited", 6 "not-examined". **Bu, "her satırı okundu" iddiasının sınırıdır:** AST düzeyinde tamamı tarandı, anlamsal çözümleme tavana takıldı — bu yüzden servis katmanı ayrıca ikili düzeyinde incelendi (§2).

### 1.3 İkili (PE) analizi

Her ikili için REA `inspect-pe-imports`, `inspect-native-exports`, `inspect-pe-certificates`, `inspect-pe-resources`, `inspect-binary-hardening`, `inspect-go-binary`, `inspect-managed-artifact` çalıştırıldı; ek olarak ASCII+UTF-16LE string dökümü (min 5 karakter). Ham JSON'lar `%TEMP%\rea-ns\svc-*\` altında.

### 1.4 Native eklenti bağları (REA `native-addon` / `native-export`, 19 satır, exhausted)

[G] Uygulamanın yerel (native) bağımlılıkları — hepsi `node_modules` altında, WinRT köprüleri:

| Paket | Dosya(lar) | Rol [Ç] |
|---|---|---|
| `xsense_native` | `build/Release/xsense_native.node`, `bin/win32-x64-110/xsense_native.node` | Acer'a özgü yerel katman (EC/HID/servis) |
| `win-audio` | `build/Release/audio.node`, `bin/win32-x64-110/win-audio.node` | Ses seviyesi/oturum kontrolü |
| `@nodert-win11/windows.devices.lights` | `build/Release/binding.node` | WinRT `LampArray` (klavye RGB) |
| `@nodert-win10-rs4/windows.devices.enumeration` | `build/Release/binding.node`, `bin/win32-x64-110/...node` | WinRT cihaz numaralandırma |
| `@nodert-win10-rs4/windows.applicationmodel` | `build/Release/binding.node`, `bin/win32-x64-110/...node` | UWP uygulama modeli |
| `@nodert-win10-rs4/windows.management.deployment` | `build/Release/binding.node`, `bin/win32-x64-110/...node` | UWP paket kurulum/sorgu |
| `@nodert-win10-rs4/windows.services.store` | `build/Release/binding.node`, `bin/win32-x64-110/...node` | Store güncelleme akışı |

`native_export_verification: not-performed`, `dynamic_member_access: false`, `namespace_access: true` → tüm erişimler **namespace import** biçiminde, dinamik üye erişimi yok. Not: `xsense_native.node` için REA **"14 integrity contradiction"** kaydı düşmüştür (§1.2 sınırları) — bu dosyaların baytları asar başlığındaki özetle çelişiyor; **gözlem güvenilmez** kabul edilmelidir.

---

## 2. Acer servis ekosistemi
 — tam envanter

### 2.0 Topoloji (canlı süreç ağacı + kanallar) [G]

```text
services.exe (1756)
├── AASSvc ───────── AcerCentralService.exe (4472, oturum 0)      [Running/Auto]
│   ├── AcerAgentService.exe     (4920, oturum 0) → TCP 127.0.0.1:46933 LISTEN
│   │      └── pipe sunucu: \\.\pipe\predatorsense_agent_service_
│   └── AcerHardwareService.exe (12508, oturum 1)
│          ├── pipe istemci: predatorsense_hardware_service_
│          ├── root\WMI: AcerGamingFunction, APGeAction, APGeEvent
│          └── HID feature report (acer::KYD100::EcHID) + NVAPI + ADLX + DTS
├── AcerLightingService.exe (4452)                                 [Running/Auto]
│   ├── pipe istemci: \\.\pipe\AcerLightingService_NamedPipe
│   ├── HID (5 denetleyici DLL'i) + GetGamingKBBacklight (WMI)
│   └── OpenRGB.exe (3968, oturum 1) → TCP 0.0.0.0:6742 LISTEN
├── AcerCCAgent.exe (4464)                                         [Running/Auto]
├── ASMSvc → AcerSystemCentralService.exe                          [Stopped/Disabled]
├── AcerDeviceEnablingServiceV2 → ADESv2Svc.exe                    [Stopped/Disabled]
├── AcerEZSvc → AcerEZService.exe                                  [Stopped/Disabled]
├── AcerServiceSvc → AcerServiceWrapper.exe → AcerService.exe      [Stopped/Disabled]
├── AcerDIAgentSvis → AcerDIAgent.exe                              [Stopped/Disabled]
├── AcerQAAgentSvis → AcerQAAgent.exe                              [Stopped/Disabled]
└── AcerDeviceInfoAgentService.exe                                 [Stopped/Disabled]
```

İstemciler: `NitroSense.exe` (PID 21348) ve `NitroLite.Desktop.exe` (PID 7600) → 46933 [G].

### 2.1 Servis tablosu (canlı `Win32_Service`, salt okuma) [G]

| Servis | Durum | Başlangıç | PID | İkili | Sürüm |
|---|---|---|---|---|---|
| `AASSvc` | Running | Auto | 4472 | `DriverStore\...\predatorservice.inf_amd64_c634eb8e856fb962\AcerCentralService.exe` | 1.2.2108.0 |
| `AcerLightingService` | Running | Auto | 4452 | aynı paket `\AcerLightingService.exe` | 1.0.1050.7 |
| `AcerCCAgentSvis` | Running | Auto | 4464 | `System32\AcerCCAgent.exe` | 1.5.21 |
| *(çocuk)* `AcerAgentService` | çalışıyor | — | 4920 | aynı paket `\AcerAgentService.exe` | 1.2.2108.1 |
| *(çocuk)* `AcerHardwareService` | çalışıyor | — | 12508 | aynı paket `\AcerHardwareService.exe` | 1.2.2108.1 |
| `AcerDeviceEnablingServiceV2` | Stopped | **Disabled** | 0 | `acerdeviceenablingservicecomponent.inf_amd64_0a9a6f50fc73b215\ADESv2Svc.exe` | 1.0.0.3020 |
| `AcerEZSvc` | Stopped | **Disabled** | 0 | `ezservicecomponent.inf_amd64_0956e84e8c72d1ab\AcerEZService.exe` | 0.483.0.0 |
| `AcerServiceSvc` | Stopped | **Disabled** | 0 | `acerservicecomponent.inf_amd64_c9ec0382fd426cdf\AcerServiceWrapper.exe` | 1.0.275.0 |
| `AcerDIAgentSvis` | Stopped | **Disabled** | 0 | `System32\AcerDIAgent.exe` | 1.5.10 |
| `AcerQAAgentSvis` | Stopped | **Disabled** | 0 | `System32\AcerQAAgent.exe` | 1.5.24 |
| `AcerDeviceInfoAgentService` | Stopped | **Disabled** | 0 | `System32\AcerDeviceInfo\AcerDeviceInfoAgentService.exe` | 1.0.23.324 |
| `ASMSvc` | Stopped | **Disabled** | 0 | `sysmonitorservice.inf_amd64_9a721f842c75068a\x64\AcerSystemCentralService.exe` | 1.0.19.0 (exe 1.0.1019.0) |

**Kritik gözlem [G]:** bu makinede **7 servis kapalı**. ADES gizlilik onayı (`X-Sense_PrivacyPolicyConsensus_ADESV2`), Acer Care Center batarya sınırı, Quick Access kısayolları, cihaz envanteri yüklemesi ve sysmonitorservice telemetrisi bu durumda **çalışmaz**; uygulama `[ADES] Reconnect To Service` döngüsüne girer.

### 2.2 `AcerCentralService.exe` — `AASSvc`, watchdog/başlatıcı

| | |
|---|---|
| Boyut / mimari | 327.472 B, PE32+ amd64, `DllCharacteristics 0x8160` (ASLR+HighEntropyVA+NX+CFG) |
| Sürüm / tarih | 1.2.2108.0, TimeDateStamp 2025-08-11 07:09:09 UTC |
| İmza | Valid; dış imza **Microsoft Windows Hardware Compatibility Publisher** (WHQL), PE PKCS#7 içinde **Acer Incorporated** (EV, serial 20828393, GlobalSign GCC R45 EV) |
| Import | 6 DLL / 153 fonksiyon — **WS2_32 yok, ole32 yok** ⇒ ne soket ne WMI |
| Export | yok |
| PDB | `D:\project\predatorsense\PredatorSenseService\x64\Release\AcerCentralService.pdb` |

[G] Servis iskeleti (`StartServiceCtrlDispatcherW`, `RegisterServiceCtrlHandlerExW`, `-install`/`-uninstall`) + süreç yönetimi: `CServiceInstance::LaunchService`, `::monitorProcess`, `::isProcessRunOnSessionID`, `CreateProcessAsUserW`, `winsta0\default`, `winlogon.exe`. Kurtarma: `%PROGRAMDATA%\OEM\AcerAgentService\recovery_service.tag` → `AcerAgentService.exe`, `recovery_hardware_service.tag` → `AcerHardwareService.exe`. Olaylar: tam `WTS_SESSION_*` seti + `PBT_APMSUSPEND/APMRESUMEAUTOMATIC/APMRESUMESUSPEND`. Registry: `SOFTWARE\OEM\AcerAgentService`, `...\Log`.
[G] String'lerde geçen servis adları: `AACSvc`, `PSSvc`, `PSSVC` — SCM'de kayıtlı `AASSvc` ile **uyuşmuyor** (ölü string / eski ad).
[G] INF'te `AddService` yalnız `AASSvc` ve `AcerLightingService` için var; `AcerAgentService` ve `AcerHardwareService` **servis değil**, bu sürecin çocukları.

### 2.3 `AcerAgentService.exe` — 46933 soket sunucusu, toplayıcı/dağıtıcı

| | |
|---|---|
| Boyut / sürüm | 758.576 B, 1.2.2108.1 (2025-08-11 07:09:49 UTC) |
| Import | 24 DLL / 345 fonksiyon: `WS2_32` (ordinal→isim: `WSAStartup, socket, bind, listen, accept, connect, recv, send, select, setsockopt, ioctlsocket, inet_addr, inet_pton, inet_ntop, WSARecv, WSASend, WSAIoctl`) + `IPHLPAPI!GetIfTable2` + `pdh` + `ole32` + `SHELL32` |
| Ağ katmanı | gömülü **cppnet/wepoll** (`\Device\Afd\Wepoll`, `wepoll.c`, `NtCreateKeyedEvent/NtCancelIoFileEx`) |
| Soket | `"Socket server start on 127.0.0.1:%d, BEGIN"`, `"Socket listen start"`, `"accept socket filed! errno:%d"`; **[G] `46933` literali ikilide yok** (sayısal sabit) |
| Canlı kanıt | `127.0.0.1:46933 LISTENING PID 4920`; istemci `NitroSense.exe` + `NitroLite.Desktop.exe` |
| Pipe | **sunucu** `\\.\pipe\predatorsense_agent_service_`; **istemci** `predatorsense_hardware_service_`, `AcerLightingService_NamedPipe` |
| WMI | yalnız `root\CIMV2`: `Win32_Processor.Name/MaxClockSpeed`, `Win32_ComputerSystem.TotalPhysicalMemory`, `Win32_PhysicalMemory.ConfiguredClockSpeed` — **`AcerGamingFunction` yok** |

[G] `PSSocket` komutları: `INITIALIZATION(0)`, `GET_MONITOR_DATA(10)`, `GET_UPDATED_DATA(20)`, `GET_CONNECTED_DEVICES(30)`, `GET_LIGHTING_EFFECT_CAPABILITY(40)`, `SET_DEVICE_DATA(100)`, `NOTIFIACTION(120)`; hata yolu `Parse Magic value Failed.` → **JSON-over-TCP**, çerçeve `{`/`}` sayacıyla ayrıştırılıyor.
[G] JSON anahtar evreni (örnekler): `CPU_USAGE, CPU_TEMPERATURE, RAM_TOTAL, GPU1_FANSPEED, ETHERNET_UPLOAD, WIFI_DOWNLOAD, FAN_CONTROL, OPERATING_MODE, OVERCLOCKING, SOUND_MODE, STICKY_KEY, LCD_OVERDRIVE, GPU_MODE, BACKLIGHT_30S, WIN_KEY, BOOT_SOUND, CUSTOM_BOOT_LOGO, imageSource, LIGHTING_SYNC, ADAPTOR_STATUS, BATTERY_BOOST, NVDIA_WHISPER_MODE, device_index, device_type, active_mode_index, vector_of_modes, mode_flags, speed_value, color_mode`.
[G] 38 aydınlatma efekti adı: `STATIC_KEYBOARD, BREATHING, AFTERGLOW, SNAKE, RIPPLE, STARBUST, RAIN_DROP, HEDGE, ROTATE, FILLING, LIGHTNING, MOTION_POINT, SHIFTING, WATER, FIREBALL, HEARTBEAT, DAZZLING, MATRIX, SWIPING, RACING, SPROUTING, DISCO, PINGPONG, ROWWAVE, LIGHT_SHOW, MAG_* (11), METEOR, TWINKLING, SNAKE_RAINBOW, STACK, ZOOM_IN`.
[G] Registry: `SOFTWARE\OEM\AcerAgentService{,\Log,\LightSetting,\AdvanceSettings,\FanControl}` → `KeyBoardArea, KeyBoardColor, Keyboard_Type/Lang, GPU_Name, discrete_gpu_support, dgpu_mode_capability, LCD_Overdrive_support, Customize_POST_Support, Resolution, EC_HID_OC_Capability, EC_HID_Version, SupportGPUFan2, CurrentFanMode, AESkey, SupportAES`.
[G] INI anahtarları: `FanSupport, BK_Hotkey_Number, Two_AC_Support, EC_HID_Support, Model_Name_1st, PS_INI_FILE_PATH`.

### 2.4 `AcerHardwareService.exe` — WMI + HID/EC + NVAPI/ADLX köprüsü

| | |
|---|---|
| Boyut / sürüm | 283.944 B, 1.2.2108.1 (2025-08-11 07:09:19 UTC) |
| Import | 23 DLL / 283 fonksiyon; **HID.DLL(7)**: `HidD_GetFeature/SetFeature, HidD_Get/FreepreparsedData, HidP_GetCaps, HidD_GetAttributes, HidD_GetHidGuid`; **SETUPAPI(6)**; ole32/OLEAUT32; **WS2_32 YOK**; `CreateNamedPipeW/ConnectNamedPipe` |
| WMI | `ROOT\WMI`: `AcerGamingFunction`, `APGeAction`, `APGeEvent`; `ROOT\CIMV2`: `Win32_ComputerSystem`, `Win32_Volume Where Label='ESP'`, `CIM_VideoControllerResolution`, `MSSMBios_RawSMBiosTables`; örnek seçimi `InstanceName` ile |
| WMI metot literalleri | `GetFunction/SetFunction`, `SetGamingProfile/GetGamingProfile`, `GetGamingLED`, `GetGamingSysInfo`, `GetGamingLEDBehavior`, `Set/GetGamingFanBehavior`, `Set/GetGamingFanSpeed`, `Set/GetGamingFanTable`, `Set/GetGamingMiscSetting` |
| WMI olayı | RTTI `.?AVTsWmiEventSink@treadstone@@`, `.?AUIWbemObjectSink@@` → `treadstone::TsWmiEventSink::Initialize/Indicate` |
| EC | **HID feature report**: `acer::KYD100::EcHID` (`CreateGlobalMutex/LockGlobalMutex/GetDataVersion/GetDeviceStatus/SetDeviceStatus`), mutex `Global\ECHIDFeatureVID_%04X&PID_%04X`; `acer::KYD100::TsHID`, `KeyboardHID`, `Logger` |
| GPU | dinamik yükleme: `nvapi64.dll` (`NvAPI_Initialize, EnumPhysicalGPUs, GPU_GetAllClockFrequencies, Get/SetPstates20, GetDynamicPstatesInfoEx, GPU_GetThermalSettings, GPU_GetVbiosOEMRevision, Coproc_GetCoprocStatus`), `amdadlx64.dll` (`ADLXHelper`, `g_ADLXHelp`), `gdi32` |
| Ses | `DtsApoAppWin32DLL.dll` |
| Pipe | istemci: `predatorsense_hardware_service_`; 35 `kSvcCmd*` komutu |

[G] **`inpoutx64` / `DeviceIoControl` / `\\.\ACPIDriver` izi yok** — `inpoutx64.dll` pakette duruyor (14 export: `Inp32, Out32, IsInpOutDriverOpen, DlPort*`) ama statik olarak kullanılmıyor; onu kullanan tek ikili `OpenRGB.exe`. EC erişimi **HID feature report** üzerinden. (Önceki notlardaki "EC için inpoutx64" varsayımı **düzeltildi**.)
[G] INI: `C:\ProgramData\oem\AcerAgentService\PredatorSense.ini` → `[OC_GPU] Count, GPUName%d`; GPU bölümünde `Quiet, Default, Balanced, Extreme, Performance, Turbo, RAM_Quiet, RAM_Default, RAM_Balanced, RAM_Extreme, RAM_Performance, RAM_Turbo, GPU_OC_Support`. `Feature.ini` → `Vid_ini_ON, Pid_ini_ON, USBKeyboard, Keyboard_ini_ON`.
[G] Registry: `SOFTWARE\OEM\AcerAgentService{,\Log,\LightSetting,\AdvanceSettings,\Overclock}`; `SYSTEM\CurrentControlSet\Control\CI\Policy` (`SkuPolicyRequired` → S mode); Khronos OpenCL/Vulkan anahtarları.
[G] Başlatıcılar: NitroSense/PredatorSense/XSense/QuickPanel Launcher + `LaunchUWPApp.exe`, `ms-windows-store://pdp/?productid=9NJLTC67KQVQ|9NT9VKD8QCW7`; Sense tuşu `WM 0x75/0x6F/0x70/0x77`.

### 2.5 `AcerLightingService.exe` — RGB/LED, OpenRGB istemcisi

| | |
|---|---|
| Boyut / sürüm | 261.936 B, 1.0.1050.7 (2025-05-22 06:15:11 UTC) |
| Import | 24 DLL / 271 fonksiyon; **WS2_32 yalnız istemci** (`connect/recv/send/select/getaddrinfo`; `bind/listen/accept` yok) + HID(7) + SETUPAPI(3) + ole32 + `CreateServiceW/StartServiceW/ControlService` + `CreateProcessAsUserW` |
| WMI | `ROOT\WMI` + `AcerGamingFunction` → **`GetGamingKBBacklight`** tek metot (`gmInput/gmOutput/gmReturn`); `service_common_function::WMIGetKeyboardType`, `::WMIGetECKeyboardBrightness`; `ROOT\CIMV2` `Win32_ComputerSystem.Model`; `MSSMBios_RawSMBiosTables` |
| Klavye tipi | **SMBIOS OEM Type 172 (0xAC)** `pfunNum1` alanı → `KeyboardType_support`; `AcerHardwareService` karşılığı "Keyboard Lighting is PerKey / is %d area / is RGB / is Single Color" |
| OpenRGB | `"Acer OpenRGB Client"`, `127.0.0.1`, `OpenRGB.exe --server`, `startupOpenRGB/NeedLaunchOpenRGB/RemoveOpenRGB`, `netsh advfirewall firewall add rule name="OpenRGB1"`, engel listesi `"Nitro ANV15-51"`, `"Nitro ANV15-41"`, `QuerySystemUserToken`/`winlogon.exe`; **`6742` literali yok** |
| Canlı kanıt | `0.0.0.0:6742 LISTENING PID 3968 OpenRGB` — **`127.0.0.1` değil, tüm arayüzler** |
| Profil | `C:\ProgramData\OEM\AcerLightingService\LightingProfile\LightingProfile.ini`: `[RGBDevices] Count, RGBDevice%d` → `ActiveMode, ActiveMAGMode, LightingType, ModeCount, Mode%I64u, brightness(_min/_max), colors_min/max, color_mode, color, direction, speed(_min/_max), flags, nameLen, value, PerKeyColor Key%I64u, MAGPerKeyColor MAGKey%I64u` |

[G] Canlı `LightingProfile.ini`: `ModeCount=9`, modlar `Direct, STATIC, BREATHING, NEON, WAVE, SHIFTING, ZOOM, METEOR, TWINKLING`; `LightingType=1`; `[AcerECKeyboard Device_PerKeyColor] Key1..Key4`.
[G] Denetleyici DLL'leri EXE'ler tarafından **statik import edilmiyor** (geç yükleme): `AcerECKeyboardController.dll` (7 export), `AcerECLightbarController.dll` (31), `AcerUSBController.dll` (7), `DarfonUSBController.dll` (9), `SunrexUSBKeyboard.dll` (3); hepsi `CreateRGBController_*` + `CheckDeviceStatus`.
[G] Servis adı stringde `ALSvc`, `-install/-uninstall`, `SOFTWARE\OEM\AcerLightingService\Log`.

### 2.6 `AcerCCAgent.exe` — `AcerCCAgentSvis` (Care Center)

| | |
|---|---|
| Sürüm / tarih | 1.5.21, 2025-04-01; **native C++**, .NET değil (`cli-directory-absent`) |
| İmza / hardening | WHQL (Microsoft WHPC); `guard_cf=disabled`, `cfg_instrumented=enabled`, ASLR+NX |
| Yığın | JUCE (IPC/pipe), easylogging++, OpenSSL 3 statik (vcpkg `x64-windows-static`), uWebSockets (TLS WS sunucu) |
| Import / export | 17 DLL / export yok |
| Build izi | `D:\works\acer\_QuickAccess\qa.git\src\Common\{WMI,WebSocket,HID,SMBIOS}\...` |

[G] WMI: `ROOT\CIMV2` + `ROOT\WMI`; `Win32_ComputerSystem/BIOS/BaseBoard/ComputerSystemProduct/DiskDrive/OperatingSystem/PhysicalMemory/DesktopMonitor/SystemEnclosure`, `WmiMonitorID`, `MSFT_PhysicalDisk`, `Win32_VideoController`, **`SELECT EventDetail FROM APGeEvent`** (olay tüketicisi), `i3d::AcerWMIEvent::OnEvent`.
[G] **Şarj sınırı %80 değil, bant modeli:** gömülü 10.182 B JSON manifest (offset 5.183.249) → `BatteryBoundary` = `UpperBound ∈ {95, 90, 75}` (45 = invalid), `LowerBound ∈ {50, 55, 60}`; örnek `{Status:1, UpperBound:95, LowerBound:55}`; HID yazma şablonu `160,00,160,03,11,01,03,{status},{upper},{lower}`.
[G] Batarya: `IOCTL_BATTERY_QUERY_TAG/_INFORMATION/_STATUS`, `SYSTEM_BATTERY_STATE`, sürücü sınıfları `i3d::AcerHID / AcerHID2025 / AcerHID2025v2 / AcerHIDArm`; `MaximumCapacity, CycleCount, Temperature, ManufactureDate, FirstUseDate, HealthStatus`; kalibrasyon `StartBatteryCalibration`, `OnAbortBatteryCalibrationPacket`.
[G] Disk: `QuickCleanup.Clean(BrowserCache|TemporaryFiles|RecycleBin)`, `CleanDisk.Search/Delete(ForceDelete)`, `SHEmptyRecycleBinW/SHQueryRecycleBinW`, NVMe SMART (`NL_IOCTL_GET_LOG_PAGE`).
[G] IPC zarfı `{PacketType:3, Version:1, Session:GUID, Command, Data}`, 13 komut: `CheckMemory, CheckStorage, BatteryStatus, QuickCleanup, CleanDisk, BatteryHealthy, BatteryCalibration, CheckBattery, BatteryAdaptiveCharging, BatteryBoost, BatteryInformation, BatteryBoundary, ModeLimit`; ayrıca JUCE named-pipe katmanı.
[G] Registry: `SOFTWARE\OEM\AcerCCAgent\LogLevel`, `BatteryBoundary_Upper/_Lower, BatteryHealthy, SleepAfter, CriticalAction, ReserveLevel, BIOSVersion`; SMBIOS `GetSystemFirmwareTable` + Fn tuş eşlemesi (`GetAllButtons/GetDisplayButtons/GetCommunicationButtons/GetMediaButtons/GetOtherButtons`).
[G] Dış URL yok (tüm `http(s)://` stringleri gömülü CRL/OCSP) → dışarı veri gönderdiğine dair statik kanıt **yok** (sınırlı negatif).

### 2.7 `AcerDIAgent.exe` — `AcerDIAgentSvis` (Device Info)

| | |
|---|---|
| Sürüm / tarih | 1.5.10, 2024-10-13; native, 17 import, export yok |
| Veri kaynağı | **WMI** (`WMIWin32ComputerSystem/BaseBoard/OperatingSystem/SystemEnclosure`, `Win32_VideoController/Processor/ComputerSystem`); `GetSystemFirmwareTable` **import edilmiyor** → SMBIOS WMI üzerinden türetiliyor |
| Topladığı veri | `machine{product, manufacturer, enclosureType, skuNumber, isConsent, SMBIOS{baseboard, BIOS}}`, `devices[]{className, hardwareIDs, manufacturer, driverVersion}`, `storage[]{availableSpare, currentPendingSectorCount, reallocatedSectorsCount, mediaAndDataIntegrityErrors, vendorName, modelName}`, `network{MACAddress, IPv4/IPv6Address}`, `battery{designedCapacity, fullChargedCapacity, cycleCount}`, `memory{RAMSize, RAMType}`, `CPU{name, modelName}`, `SNID`, `CHID`, `graphicsDeviceName`, `audioDeviceName`, `regionISO2`, `buildNumber` |
| **Hedef** | `POST /device-info` → `https://device-info-prd-imub2p4wyq-uc.a.run.app` (prod), `...-uat-ycrmvsk7ia-uc.a.run.app` (UAT) — Google Cloud Run |
| Zamanlama | `CreateTimerQueueTimer`, eşik **2 days** (`StartDataUploadTimer`→`OnDataUploadTimerArrived`→`SendDIDataToServer`); rıza `isConsent` + `PrivacyPolicy` şeması + `SendPrivacyPolicyChangedPayload4ToServer` |
| Servis | `ServiceMain/ServiceCtrlHandler/Run/OnStart/OnStop`, `OnUserLogon/Logoff/Unlock/SessionChange`, CLI `--install/--uninstall/--console`, kendi WS sunucusu (`ADIAgentSvis::StartWebSocketServer`) |
| Registry | `SOFTWARE\Acer\XSense\sku`, `SOFTWARE\OEM\AcerDIAgent\LogLevel`, `System\BIOS\SystemManufacturer/_SystemProductName` |

[?] Rıza bayrağı `false` iken yüklemenin gerçekten atlandığı kod düzeyinde kanıtlanamadı (decompile gerekir).

### 2.8 `AcerQAAgent.exe` — `AcerQAAgentSvis` (Quick Access)

| | |
|---|---|
| Sürüm / tarih | 1.5.24, 2025-04-30; 19 import; drogon + jsoncpp + brotli + uWebSockets |
| Kısayollar | `RegisterHotKey` **değil** — firmware WMI olayı: `OnWMIHotKeyEvent(enum HotKeyEventID, unsigned short)` ← `AcerWMIEvent::ProcessHotKeyEvent` / `ProcessGamingHotKeyEvent`; `HandleSystemUsageKey{,_HID,_2025HID,_Vero}` |
| Modlar | 0=Silent, 1=Normal, 2=Performance, 3=Turbo, 4=Eco, 5=Quiet, 6=Eco+; kısıt stringleri `"battery level less than 30%"`, `"when in DC mode"` |
| OSD | ayrı süreç: `SimulateSendOSDIPCToUserProcess(HotKeyEventID,bool)`, `OnSetSystemUsageOSDPacket` |
| İzlediği süreçler | `AQAUserPS.exe, ACCUserPS.exe, AcerCCAgent.exe, AcerDIAgent.exe, Launcher.exe, SGProfileConsole.exe, SetGraphicCpp.exe, WWAHost.exe, Explorer.exe, schtasks.exe, taskkill.exe` — **oyun/Discord/Steam adı yok** |
| İşlev yüzeyi | `On*Packet`: DarkMode, BlueLightShield, HDR, ScreenSaver(+Timeout), TaskbarAutoHide, TransparentEffect, AdaptiveBrightness, ColorProfile(+Switch), DisplayModeSwitch, DustDefender, Whisper, USBCharge, SIMControl, VeroEcoPlus; `ApplyNVOverclocking`, `ReapplyBIOSSettings` |
| WS güvenliği | CC'den farklı olarak `OnWebSocketAuthPacketReceived` / `OnWebSocketRequestPacketReceived` var |

### 2.9 `AcerDeviceInfoAgentService.exe` — TPM + AWS IoT

[G] `HTTPAPI!HttpInitialize + HttpAddUrlToUrlGroup` → **http.sys tabanlı yerel HTTP sunucu**; `WINHTTP` dış istemci; `ncrypt`+`bcrypt` (`BCryptImportKeyPair/SignHash/VerifySignature`) → mTLS + imzalı istek; `RegSetValueExW` yetkisi (CC/DI/QA'da yok).
[G] Yerel API: `/api/v1/device-info/{category}`, `/api/v1/kill-switch`, `/api/v1/test-connect` (`127.0.0.1`). AWS CRT gömülü, log `C:\Windows\Temp\AcerAwsIotCoreSDK.log`; sertifika temini (API Gateway, ap-southeast-1): `https://mcjmaofihh.../prd/issue-cert`, `https://fuhcgq4f9h.../uat/issue-cert`, `https://9rtkjst0ed.../dev/issue-cert`.
[G] Toplama: `ConfigManager<SystemDataTPM, Computer, Baseboard, SystemID, BIOS, OS, Processor, vector<Memory/Storage/Graphics/Audio/NetworkAdapter/Battery/Device>>`, `Iot::TPMCollector`; namespace `ROOT\CIMV2`, **`ROOT\CIMV2\Security\MicrosoftTpm`**, `Root\Microsoft\Windows\Storage`; `ASSOCIATORS OF {Win32_DiskDrive...}`. Configs: `AwsBrokerConfig` (656 B, opak), `ProvisionConfig` (320 B, opak), `ServiceConfig` (`{"logLevel":"Debug","logPath":"C:\\Windows\\Temp\\AcerDeviceInfoAgentService%Y%m%d.log"}` — **Debug açık bırakılmış**).

### 2.10 `ADESv2Svc.exe` — `AcerDeviceEnablingServiceV2` ("Acer Device Enabling Sevice V2" — yazım hatası ürünün kendisinde)

| | |
|---|---|
| Boyut / sürüm | 664.880 B, PE32+ amd64, 1.0.0.3020; imza **Acer Incorporated** (EV), export yok |
| Import | 6 DLL / 190 fonksiyon: `KERNEL32(137)`, `USER32(4)`, `ADVAPI32(24)`, `SHLWAPI(1)`, `POWRPROF(1)`, `WS2_32(23)`; **ole32/wbem yok → WMI yok** |
| Soket | `SocketServerLoop`, `Socket server start on 127.0.0.1:` + **51779, 51780, 51781, 51782** |
| Protokol | `ADESSocket`, `len : %d`, `Parse Magic value NOT ACER.`, `command_id : NOTIFIACTION`; karşı taraf (NitroSense `main.js` ~82539 `sendRequest`): `i.write("ACER")` + `Buffer.from(new Uint32Array([e]).buffer)` + `JSON.stringify(t)` ⇒ **4 bayt `ACER` magic + uint32 LE command_id + JSON** (+ opsiyonel stream cipher) |
| Pipe | `CreateNamedPipeW/ConnectNamedPipeW/WaitNamedPipeW`, `\\.\pipe\`, `treadstone::TsClientCommandProcessor::WaitAndProcessLoop`, `::ADESv2BW_notify_event`, `SendDeviceRequest`; SDDL `D:(D;OICI;GA;;;BG)(D;OICI;GA;;;AN)(A;OICI;GRGWGX;;;AU)(A;OICI;GA;;;BA)` → Authenticated Users **GRGWGX** |
| Registry | `Software\OEM\ADESV2` (FUB, Time, Country, Consensus), `Software\OEM\ADES`, `Software\OEM\Metadata`→`AcerBoxTicked`, `Setup\State`→`ImageState`; log `%PROGRAMDATA%\OEM\Acer Device Enabling Service V2\Log\...` |
| Süreç yüzeyi | `LaunchADESv2BW`, `CreateProcess - ServiceBW.exe`, `FUB.exe`, `DataUpdate.exe`, `NeedLaunchFUB`, `30 days`, `Cross 1 Month`; `OnPowerEvent` (PBT_APMSUSPEND/RESUME, GUID_MONITOR_POWER_ON), `OnSessionChange` (WTS_*) |
| Durum | `LocalSystem`, Type `0x10`, ErrorControl 1, **Start=4 (Disabled)**; self-install `-install`/`-remove` |

[?] Cipher algoritması/anahtarı ADES string'lerinde yok; pipe adı runtime'da üretiliyor.

### 2.11 `AcerEZService.exe` — `AcerEZSvc` (Go içerik/portal servisi)

| | |
|---|---|
| Boyut / imza | 13.039.552 B, sertifika **ULIC TEK INC.**, import yalnız `kernel32.dll(46)` → Go runtime, export yok |
| Go build | `go1.23.3`, module `service (devel)`, `-ldflags "-s -w -X main.Version=0.483.0"`, `DefaultGODEBUG=...tls3des=1,tlskyber=0` (offset 12.300.800) |
| Bağımlılıklar | `gin v1.9.1`, `gorilla/websocket v1.5.1`, `dgrijalva/jwt-go v3.2.0+incompatible`, `StackExchange/wmi v1.2.1` (+`go-ole`), `hashicorp/go-version`, `google/uuid`, `mimetype`, `go-paniclog`, `x/{crypto,net,sys,text}` |
| Roller | yerel **HTTPS** `localhost:19443`; **WebSocket istemcisi** `wss://127.0.0.1:5141/` (SenseHome); **içerik paketi dağıtıcısı** |
| İçerik | `C:\ProgramData\OEM\EZService\content\main-0.483.0-92-prd.zip` (önceki `main-0.465.0-91-prd.zip`); rotalar `/exzone/content`, `/exzone/main.zip`, `/sdk/checkAlive`, `v2Auth` |
| URL'ler | indirme `https://app.acer.com/xsense-content-prd2/<uuid>`; API `https://backend-prd-imub2p4wyq-uc.a.run.app/xsense/api/queryContent4`; 3 ortam: `backend-prd-imub2p4wyq`, `backend-uat-ycrmvsk7ia`, `backend-dev-gohxob7h2q` (`-uc.a.run.app`); şablon `%s/api/appcontents/%d/downloadUrl`; JSON tag'leri `PacketType, BiosProductName, downloadUrl, sha256, version` |
| Zip işleme | `zip.OpenReader`, `open content zip: %w`, `dataSet.json not found in %s`, `sensehome_patch.zip`, `SenseHomePatch: open entry %s` |
| Sertifika | `server.crt` CN=localhost self-signed (2024-04-12 → 2044-04-12), `server.key`, `localhost.pfx` INF ile **`%13%` = System32'ye** kopyalanıyor; `certutil -importPFX` ile store'a ekleniyor |
| Registry | `SOFTWARE\Acer\XSense`, `SOFTWARE\OEM\GCMReadiness\IM`, `ProcessorNameString`, `getSystemProductName`, `delayToAccessNetwork`, `OverwolfLauncher.exe`, `StartUWP`, `rundll32` |

[?] İndirilen zip için kriptografik imza doğrulaması (WinVerifyTrust/CertVerify) string düzeyinde **görülmedi**; `sha256` alanının kullanımı kanıtlanamadı.
[G] `Helper.dll` (16 export): `CheckKeyboardVID, GetCameraId, GetNVidiaAdapter, GetUserRegion, SupportsFacialLogin, FindPurifiedVoicePFN, IsUWPInstalled, IsCurrentUserUWPInstalled, StartUWP, ShellExecuteFromExplorer, _ShellExecute` (+CHelper ctor); import `SETUPAPI`, `SHELL32!ShellExecuteW`, `ole32!CoCreateInstance`, WinRT `RoInitialize`.

### 2.12 `AcerServiceWrapper.exe` — `AcerServiceSvc` (WinSW 2.12 kabuğu)

[G] 678.848 B, PE32 **x86**, .NET (`mscoree!_CorExeMain`), module `WinSW.NET461.exe`, assembly `WinSW.NET461 2.12.0.0`, .NET Framework 4.6.1, imza ULIC TEK INC.
[G] `AcerServiceWrapper.xml`: `<id>AcerService</id>`, `<executable>%BASE%\AcerService.exe</executable>`, `<logpath>C:\ProgramData\OEM\AcerService</logpath>`, `<log mode="none"/>`. WinSW logu: `Starting WinSW in service mode` → `Started process 9404` → `Stopping AcerService` / `ProcessKill 9404`.
[G] `AcerService.exe` (43 MB): Node.js runtime izleri (`process.env.NODE_V8_COVERAGE`, `node_modules` 545 hit, "Detect Electron renderer process"), uygulama izleri `[acerservice driver.ts]`, `C:/ProgramData/OEM/AcerService/downloads`, `AcerServiceMonitor.log`; canlı kanıt `downloads\1.41.289.0\...` ve `1775818211835.cmd` → `CALL "...\Audio Console_Realtek_1.41.289.0_W11x64\Install_UWP.cmd"` ⇒ **indirilen paketler `.cmd` ile çalıştırılıyor** [G]/[Ç].

### 2.13 `sysmonitorservice` üçlüsü — `ASMSvc`

| Dosya | Sürüm | PE zaman damgası (UTC) | Import | Rol |
|---|---|---|---|---|
| `AcerSystemCentralService.exe` (ASMSvc) | 1.0.1019.0 | 2026-02-10 09:02:57 | 6 | süpervizör: `CServiceInstance::HardwareServiceLauncher/AgentServiceLauncher/TriggermonitorProcess/isProcessRunOnSessionID`, `WTSQueryUserToken`+`CreateProcessAsUserW` |
| `AcerSysHardwareService.exe` | 1.0.1019.0 | 2026-02-10 09:03:05 | 22 | donanım: HID+SetupAPI, `ROOT\WMI`/`AcerGamingFunction`, NVAPI/ADLX/D3DKMT, `DPS.ini` okuyucu, pipe **sunucu** |
| `AcerSysMonitorService.exe` | 1.0.1019.0 | 2026-02-10 09:04:17 | 43 | telemetri: PDH sayaçları, IPHLPAPI/WS2_32, **WebSocket sunucu**, pipe **istemci** |
| `LaunchUWPApp.exe` | 1.0.1019.1 | 2026-02-10 09:02:57 | 30 | WinRT `Windows.System.Launcher` ile AUMID/URI açar; gömülü AUMID `AcerIncorporated.AcerCareCenterS_48frkmn4z8aw4!AcerCareCenter.LightMode` |

[G] Dördü de `DllCharacteristics=0x8160` (CFG kapalı), imzalı, PDB `D:\project\acersystemmonitor\SystemMonitorService\x64\Release\<ad>.pdb`; çift imza: WHQL dış + Acer Incorporated iç (EV, GlobalSign GCC R45).
[G] Sensör adları (`AcerSysMonitorService`): `CPU_FANSPEED, CPU_TEMPERATURE, GPU1_FANSPEED, GPU1_TEMPERATURE, GPU1_FREQUENCY/USAGE/MAX_FREQUENCY/IDLE_STATUS, GPU2_FANSPEED, SYS1_FANSPEED, SYS1_TEMPERATURE, SYS2_FANSPEED, GPU_Name`; `GetSensor` literali yok, ölçümler `Get_<SENSOR>` ve `PSSocket::Get_*`.
[G] `DPS.ini` (49 bayt, tam içerik): `[Predator]\r\n4C83AB41 = 0\r\n[Aspire] \r\n4C83B641 = 0` — yalnız `AcerSysHardwareService` okur (`GetPrivateProfileIntW` + `DPS_INI_FILE_PATH`); yanındaki kod izleri `OperatingAction::displayPowerSaver`, `Display_Power_Saver_Ex`, `::nvidia_set_dynamic_ros` ⇒ **Display Power Saver** [Ç].
[G] EC→HID: `acer::KYD100::EcHID::GetHIDDeviceHandle` (VID, PID, UsagePage, Usage), mutex `Global\ECHIDFeatureVID_%04X&PID_%04X`; köprü `systemmonitoring_hardware_service_` + `namedpipe_hardware_service_function::HIDGetSystemHealthInformation/GpuGetUsage`.
[G] Dinamik GPU: `nvapi64.dll` (`NvAPI_Initialize/EnumPhysicalGPUs/GPU_GetThermalSettings/GetAllClockFrequencies/GetDynamicPstatesInfoEx/GetPstates20`), `nvldumd(x).dll`, `amdadlx64.dll`, `D3DKMTEnumAdapters2/3`, `D3DKMTQueryAdapterInfo`.
[G] **Kesin negatif:** `inpoutx64`, `\\.\ACPI`, `\\.\ACPIDriver`, `libusb`, `WinRing0`, `DeviceIoControl` importu hiçbirinde yok; `NtDeviceIoControlFile` yalnız wepoll katmanında (`\Device\Afd\Wepoll`).
[G] UI protokolü: `StreamSocketListener`, `Sec-WebSocket-Accept:`, `Upgrade: websocket`, `127.0.0.1`, CryptoPP SHA-1/Rijndael; `PSSocket::Process_socket/Get_updated_data`; yetenek bayrakları `SUPPORT_GPU_INFO, SUPPORT_DISPLAY_POWER_SAVER, SUPPORT_PANEL_DFR_MODE`.

### 2.14 Aydınlatma denetleyici DLL'leri (export düzeyi) [G]

| DLL | Export | Not |
|---|---|---|
| `AcerECKeyboardController.dll` | 7 | `CheckDeviceStatus`, `CreateAcerECGlobalControllerClassInstance`, `CreateAcerECKeyboardControllerClassInstance`, `CreateAcerHIDKeyboardControllerClassInstance`, `CreateRGBController_AcerECGlobalClassInstance`, `CreateRGBController_AcerECKeyboardClassInstance`, `CreateRGBController_AcerHIDKeyboardClassInstance` |
| `AcerECLightbarController.dll` | 31 | EC: Front/Left/Rear/Right/LogoLED (5 adres); HID: Front/Left/Lightbar/Rear/Right/BaseLogo/CoverLogo/Logo/ModeKey/TurboKey; `CreateRGBController_*` **alias** (3 adrese çöküyor) |
| `AcerUSBController.dll` | 7 | `CheckDeviceStatus`, Global/Keyboard/LightBar + `CreateRGBController_*` |
| `DarfonUSBController.dll` | 9 | export dizini adı **`MyDevController.dll`** (uyumsuz); sınıflar `AcerUSBInfiniteRing`, `AcerUSBLogo` |
| `SunrexUSBKeyboard.dll` | 3 | export dizini adı **`AcerUSBController.dll`** (uyumsuz); 18 `MAG_*` efekti |

[G] EC DLL'leri: `HidD_SetFeature/GetFeature`, `HidP_GetCaps`, `HidP_GetValueCaps`, `SetupDiGetClassDevsW`, `CreateFileW`, `ole32!CoCreateInstance`; USB DLL'leri `hidapi.dll`'den yalnız `hid_close, hid_write, hid_send_feature_report, hid_get_feature_report, hid_get_serial_number_string` import eder (`hid_open` **etmez** → handle dışarıdan). VID/PID hardcode değil: `USB\VID_%04X&PID_%04X`, `vid: %04X pid: %04X usage: %04X:%04X`; LED sayısı `LED count = %d` ile cihazdan okunur. Hepsi WHQL imzalı.

---

## 3. Kanal ve protokol kataloğu (tüm yerel yüzeyler)

| Kanal | Sahibi | Adres | Protokol | Kanıt |
|---|---|---|---|---|
| `PSSocket` | `AcerAgentService.exe` | `127.0.0.1:46933` | JSON-over-TCP, `{`/`}` çerçeve sayacı; `PacketID` 0/10/20/30/40/100/120 | [G] canlı LISTEN + string |
| ADES | `ADESv2Svc.exe` | `127.0.0.1:51779` (+51780-51782) | 4 B `ACER` magic + `uint32 LE` command_id + JSON (+opsiyonel cipher) | [G] her iki tarafta eşleşen string |
| OpenRGB | `OpenRGB.exe` (LightingService başlatır) | **`0.0.0.0:6742`** | OpenRGB SDK (TCP) | [G] canlı LISTEN + `"Acer OpenRGB Client"` |
| EZService | `AcerEZService.exe` | `localhost:19443` HTTPS | REST (`/exzone/content`, `/exzone/main.zip`, `/sdk/checkAlive`, `v2Auth`) | [G] log + string |
| SenseHome | `AcerEZService.exe` | `wss://127.0.0.1:5141/` | WebSocket istemci | [G] string + log |
| Named pipe | Agent | `\\.\pipe\predatorsense_agent_service_` | ikili komut çerçevesi (`kSvcCmd*`) | [G] string |
| Named pipe | Hardware | `\\.\pipe\predatorsense_hardware_service_` | `treadstone::TsClientCommandProcessor` 35 komut | [G] string |
| Named pipe | Lighting | `\\.\pipe\AcerLightingService_NamedPipe` | 35 komut (WMI/HID köprüsü) | [G] string |
| ADES pipe | ADESv2Svc | adı runtime'da üretiliyor | SDDL: Authenticated Users GRGWGX | [G] string / [?] ad |
| CC/DI WS | `AcerCCAgent` / `AcerDIAgent` | `127.0.0.1` (port stringde yok) | TLS WebSocket, zarf `{PacketType,Version,Session,Command,Data}` | [G] string / [?] port |
| DeviceInfo HTTP | `AcerDeviceInfoAgentService` | `127.0.0.1` + http.sys | `/api/v1/device-info/{category}`, `/api/v1/kill-switch`, `/api/v1/test-connect` | [G] string |
| sysmonitor WS | `AcerSysMonitorService` | `127.0.0.1` (port yok) | WebSocket + CryptoPP SHA-1/Rijndael, `SUPPORT_*` bayrakları | [G] string |
| Uygulama MQTT | NitroSense (`main.js`) | `wss://localhost:${port}/mqtt` | MQTT topic şeması `call_/reply_/broadcast_` | [G] önceki rapor + string |
| Uygulama debug | NitroSense | `--remote-debugging-port 9993`, `--no-sandbox`, `--ignore-certificate-errors` | CDP | [G] `main.js` ~128.803 |

---

## 4. WMI sözleşme kataloğu — `root\WMI` (bu makinede canlı okundu)

**Sağlayıcı [G]:** `ACPI\PNP0C14\APGE` (FriendlyName "Microsoft Windows Management Interface for ACPI", Status OK). `root\WMI` içindeki `__Win32Provider` kayıtlarında Acer/Predator/Lighting/Hardware adı **yok**; hiçbir Acer ikilisinde `IWbemProviderInit`/`__Win32Provider` yok. ⇒ sınıfları **Microsoft ACPI-WMI mapper** sağlıyor, Acer yalnız tüketici. Bu, "Acer sürücüsü WMI sağlıyor" varsayımını çürütür; buna karşılık **ACPI tabloları (DSDT/SSDT) sözleşmenin gerçek kaynağıdır** [?] — bu turda ACPI tabloları çözülmedi.

### 4.1 `AcerGamingFunction` — 25 metot, 2 özellik (`Active:Boolean`, `InstanceName:String`)

| Metot | İmza |
|---|---|
| `SetGamingProfile` | `(gmInput:UInt64, gmOutput:UInt32)` |
| `SetGamingLED` | `(gmInput:UInt8Array, gmOutput:UInt32)` |
| `GetGamingProfile` | `(gmInput:UInt32, gmOutput:UInt64)` |
| `GetGamingLED` | `(gmInput:UInt32, gmOutput:UInt8Array, gmReturn:UInt8)` |
| `GetGamingSysInfo` | `(gmInput:UInt32, gmOutput:UInt64)` |
| `SetGamingRgbKb` / `GetGamingRgbKb` | `(UInt64, UInt32)` / `(UInt32, UInt64)` |
| `SetGamingProfileSetting` / `GetGamingProfileSetting` | `(UInt64, UInt32)` / `(UInt32, UInt64)` |
| `SetGamingLEDBehavior` / `GetGamingLEDBehavior` | `(UInt64, UInt32)` / `(UInt32, UInt64)` |
| `SetGamingLEDColor` / `GetGamingLEDColor` | `(UInt64, UInt32)` / `(UInt32, UInt64)` |
| `SetGamingFanBehavior` / `GetGamingFanBehavior` | `(UInt64, UInt32)` / `(UInt32, UInt64)` |
| `SetGamingFanSpeed` / `GetGamingFanSpeed` | `(UInt64, UInt32)` / `(UInt32, UInt64)` |
| `SetGamingFanTable` / `GetGamingFanTable` | `(UInt64, UInt32)` / **`(gmOutput:UInt64)`** — tek çıktı |
| `SetGamingKBBacklight` / `GetGamingKBBacklight` | `(UInt8Array, UInt32)` / `(UInt32, UInt8Array, UInt8)` |
| `SetGamingMiscSetting` / `GetGamingMiscSetting` | `(UInt64, UInt32)` / `(UInt32, UInt64)` |
| `SetCPUOverclockingProfile` | `(OCProfile:UInt8, OCStructure:UInt8Array, Reserved:UInt8Array, ReturnCode:UInt8)` |
| `GetCPUOverclockingProfile` | `(Reserved:UInt8Array, OCStructure:UInt8Array, ReturnCode:UInt8, ReturnOCProfile:UInt8)` |

**Yorum [Ç]:** `gmInput:UInt64` tek paket — alt/üst 32 bit ayrı argüman değil; kanal (fan, LED, profil, misc) **64-bit komut kimliği** ile ayrılıyor. `TsHID`/`treadstone` log formatları `WMI SetGamingFanTableFunction input: 0x%I64X output: 0x%I32X` bunu doğruluyor. Fan tablosu **tek 64-bit paket**; `SetGamingKBBacklight` tek `UInt8Array` (EC DLL'indeki 10 baytlık `%02X,%02X,...` loguyla örtüşüyor).

### 4.2 Diğer sınıflar (bu makinede canlı)

| Sınıf | Metot | İmza |
|---|---|---|
| `AcerGenericMethod` | `SetFunction` | `(uiInput:UInt64, uiOutput:UInt32)` |
| | `GetFunction` | `(uiInput:UInt32, uiOutput:UInt64)` |
| | `GetStorageInformation` | `(Reserved:UInt16, StorageID:UInt16, ModelName:UInt16Array, ReturnCode:UInt32, SerialNumber:UInt16Array, StorageSizeinGB:UInt32, StringLengthforModelName:UInt16, StringLengthforSerialNumber:UInt16)` |
| `AcerBiosConfigurationTool` | `SetBiosOptions` | `(Data:UInt8Array, Password:UInt8Array, PasswordLen:UInt16, ReturnCode:UInt32)` |
| | `GetBiosOptions` | `(Password:UInt8Array, PasswordLen:UInt16, Data:UInt8Array, ReturnCode:UInt32)` |
| | `SetBiosDefaultOptions` / `GetBiosDefaultOptions` | aynı şekil |
| | `GetUSBDeviceFilterStatus` | `(ReturnCode:UInt32, UDFStatus:UInt8)` |
| `APGeAction` | `SetFunction` / `GetFunction` | `(UInt64, UInt32)` / `(UInt32, UInt64)` |
| `AcerGenericEvent`, `APGeEvent` | — | özellikler: `SECURITY_DESCRIPTOR:UInt8Array`, `TIME_CREATED:UInt64`, `Active:Boolean`, `EventDetail:UInt8Array`, `InstanceName:String` |

**Güvenlik notu [G]/[Ç]:** `AcerBiosConfigurationTool` **parola alan** BIOS yapılandırma metotları sunuyor; `GetBiosOptions` çağrısı parola dizisi istiyor. Bu sınıf `root\WMI`'da **herhangi bir yerel kullanıcıya** açık mı, ACL'i ne, bu turda **ölçülmedi** — NitroLite gibi bir uygulamanın bunu kullanması **yetki/izin** sorusunu doğurur. Ayrıca `SetBiosDefaultOptions`/`SetBiosOptions` yanlış kullanımda cihazı **boot edilemez** hale getirebilir; bu projede **çağrılmamalı** (salt okuma politikası).

### 4.3 Tüketici matrisi (hangi Acer ikilisi hangi sınıfı kullanıyor) [G]

| İkili | `AcerGamingFunction` | `APGeAction` | `APGeEvent` | `AcerGenericMethod` | `AcerBiosConfigurationTool` | `root\CIMV2` |
|---|---|---|---|---|---|---|
| `AcerCentralService` | — | — | — | — | — | — |
| `AcerAgentService` | — | — | — | — | — | `Win32_Processor/ComputerSystem/PhysicalMemory` |
| `AcerHardwareService` | ✓ (10 metot literali) | ✓ | ✓ (sink) | — | — | `Win32_ComputerSystem/Volume`, `CIM_VideoControllerResolution`, `MSSMBios_RawSMBiosTables` |
| `AcerLightingService` | ✓ (`GetGamingKBBacklight`) | — | — | — | — | `Win32_ComputerSystem.Model`, `MSSMBios_RawSMBiosTables` |
| `AcerSysHardwareService` | ✓ (`SELECT *`, 6 metot) | ✓ | `APGeEvent` | — | — | `Win32_ComputerSystem`, `Win32_PnPEntity` |
| `AcerCCAgent` | — | — | ✓ (`SELECT EventDetail`) | — | — | 10+ sınıf |
| `AcerQAAgent` | — | — | hotkey olayları | — | — | — |
| NitroSense (`main.js`) | ✓ | — | — | — | — | — |

---

## 5. Platform sınıflandırması — beş ayrı katman

NitroSense/Acer yığını bir laptopu **tek** bir anahtarla değil, beş bağımsız katmanla sınıflandırıyor. NitroLite'ın "tüm uyumlu laptoplar" hedefi için bu beşinin **hepsi** gerekir.

### 5.1 Katman A — sürücü paketi HWID'i (platform × ürün hattı)

`sysmonitorservice.inf` bu makinede **8 HWID satırı** taşıyor [G]:

| HWID | Anlam [Ç] |
|---|---|
| `SWC\VEN_1025&DEV_165F&SWComp_AcerSysMonitorServiceDriver` | x64 genel SoftwareComponent |
| `...&SUBSYS_11` | **Intel** platform |
| `...&SUBSYS_13` | **AMD** platform |
| `SWC\VEN_1025&DEV_165F&...&Gaming` | **Predator/Gaming** hattı (x64) |
| `...&Gaming_11` / `...&Gaming_13` | Gaming + Intel / Gaming + AMD |
| ARM64: taban + `&SUBSYS_12` | **Qualcomm** platform |

`VEN_1025` = Acer, `DEV_165F` = yazılım bileşeni; `SWC\` = SoftwareComponent aygıt sınıfı. **`ExeCopy_Intel/_AMD/_Qcom` bölümleri tamamen boş** → HWID yalnız **etiket**; her varyantta aynı ikililer kuruluyor [G].
Bu makinede `HKLM\SYSTEM\CurrentControlSet\Enum\SWC` **boş**, `Win32_PnPEntity`/`Get-PnpDevice` Acer filtresi **boş** ⇒ paketler *staged*, SWC cihazları enumere değil [G]. **Sonuç:** SWC HWID'ine dayalı bir özellik tespiti bu makinede çalışmaz; NitroLite PnP yerine **`.ini` + WMI + SMBIOS** üçlüsünü kullanmalı.

### 5.2 Katman B — model `.ini` dosyası (42 model)

`predatorservice.inf_amd64_c634eb8e856fb962` kökünde **42 model `.ini`** + `RGBDevice.ini` [G]. Şema (tüm modellerde ortak):
`[OC_GPU] Count/GPUName%d` · GPU başına `[PCI\VEN_10DE&DEV_xxxx&SUBSYS_yyyy1025]` → `Quiet/Default/Extreme/Turbo` + `RAM_*` (ekran kartı çekirdek/bellek offsetleri, MHz) · 5 modelde ek `[OC_CPU]`, `[PL_CPU]`, `[Intel(R) Core(TM) ... CPU @ x.xxGHz] Path` · 3 modelde `[SpecialHotkey]`, `[APPCenterDefault]` (15 uygulama yolu), `[HotkeyDefaultSettingGroup1..3]` (`type1..7`, `option1..7`, `userDefineName1..7`).

**Örnek — bu makine (`Nitro AN16-41.ini`)** [G]:

```ini
[OC_GPU]
Count=4
GPUName1=PCI\VEN_10DE&DEV_2860&SUBSYS_16791025
GPUName2=PCI\VEN_10DE&DEV_28E0&SUBSYS_16791025
GPUName3=PCI\VEN_10DE&DEV_28E1&SUBSYS_16791025
GPUName4=PCI\VEN_10DE&DEV_28A1&SUBSYS_168B1025

[PCI\VEN_10DE&DEV_2860&SUBSYS_16791025]
Quiet=0 / Default=0 / Extreme=50 / Turbo=100
RAM_Quiet=0 / RAM_Default=0 / RAM_Extreme=0 / RAM_Turbo=0
```

Yani: **model → GPU SKU listesi → profil başına offset**. `AcerHardwareService` bunu `[OC_GPU] Count, GPUName%d` olarak okur (§2.4) [G].

**42 modelin tamamı** (script ile `.ini` dosyalarından üretildi):

| Model (.ini) | OC_GPU Count | PCI bölüm | GPU DEV kimlikleri | Ek bölümler | kök anahtar |
|---|---|---|---|---|---|
| Nitro AN14-41 | 3 | 3 | 28E0 28E1 25AC | - | 0 |
| Nitro AN16-41 | 4 | 4 | 2860 28E0 28E1 28A1 | - | 0 |
| Nitro AN16-42 | 4 | 4 | 2860 28E0 28E1 25AC | - | 0 |
| Nitro AN16-43 | 3 | 3 | 28E0 28E1 25AC | - | 0 |
| Nitro AN16-51 | 4 | 4 | 28A1 25AC 28E0 28E1 | - | 0 |
| Nitro AN16-71 | 3 | 3 | 28E0 28A1 25AC | - | 0 |
| Nitro AN16-72 | 3 | 3 | 28E1 25AC 28E0 | - | 0 |
| Nitro AN16-73 | 3 | 3 | 28E1 25AC 28E0 | - | 0 |
| Nitro AN17-41 | 4 | 4 | 2860 28E0 28E1 28A1 | - | 0 |
| Nitro AN17-42 | 4 | 4 | 2860 28E0 28E1 25AC | - | 0 |
| Nitro AN17-51 | 4 | 4 | 28E0 28E1 28A1 25AC | - | 0 |
| Nitro AN17-71 | 3 | 3 | 28E0 28E1 28A1 | - | 0 |
| Nitro AN17-72 | 3 | 3 | 28E0 25AC 28E1 | - | 0 |
| Nitro AN515-58 | 10 | 10 | 1F9D 25A2 25A0 2520 24A0 249D 2560 25AD 28A1 28A0 | OC_CPU+PL_CPU | 0 |
| Nitro AN517-55 | 9 | 9 | 1F9D 25A2 25A0 2520 249D 24A0 25AD 28A1 28A0 | OC_CPU+PL_CPU | 0 |
| Nitro ANV14-61 | 3 | 3 | 28A1 25AC 25AD | - | 0 |
| Nitro ANV15-41 | 4 | 4 | 28A0 28A1 25AC 25AD | - | 0 |
| Nitro ANV15-42 | 2 | 2 | 28A1 25AC | - | 0 |
| Nitro ANV15-51 | 3 | 3 | 25AC 25AD 28A1 | - | 0 |
| Nitro ANV15-52 | 3 | 3 | 25AC 25AD 28A1 | - | 0 |
| Nitro ANV16-41 | 4 | 4 | 28A0 28A1 25AC 25AD | - | 0 |
| Nitro ANV16-42 | 2 | 2 | 25AC 28A1 | - | 0 |
| Nitro ANV16-61 | 2 | 2 | 25AC 28A1 | - | 0 |
| Nitro ANV16-71 | 4 | 4 | 28A0 28A1 25AC 25AD | - | 0 |
| Nitro ANV17-41 | 2 | 2 | 25AC 28A1 | - | 0 |
| Nitro ANV17-61 | 2 | 2 | 25AC 28A1 | - | 0 |
| Predator PH16-71 | 6 | 6 | 27E0 2860 28E0 | - | 0 |
| Predator PH16-72 | 3 | 3 | 2757 27E0 2860 | - | 0 |
| Predator PH18-71 | 6 | 6 | 27E0 2860 28E0 | - | 0 |
| Predator PH18-72 | 3 | 3 | 2757 27E0 2860 | - | 0 |
| Predator PH315-55 | 8 | 8 | 2520 24A0 2560 24E0 249D 24DD 249C 24DC | OC_CPU+PL_CPU+Hotkey+APPCenter | 0 |
| Predator PH315-55s | 8 | 8 | 2520 24A0 2560 24E0 249D 24DD 249C 24DC | OC_CPU+PL_CPU+Hotkey+APPCenter | 0 |
| Predator PH3D15-71 | 2 | 2 | 27A0 24A0 | OC_CPU+PL_CPU+Hotkey+APPCenter | 0 |
| Predator PHN14-51 | 3 | 3 | 2860 28E0 28E1 | - | 0 |
| Predator PHN16-71 | 5 | 5 | 28E1 28A1 28E0 28A0 2860 | - | 0 |
| Predator PHN16-72 | 3 | 3 | 2860 28E0 28E1 | - | 0 |
| Predator PHN18-71 | 3 | 3 | 2860 28E0 28E1 | - | 0 |
| Predator PT14-51 | 3 | 3 | 2860 28E0 28E1 | - | 0 |
| Predator PT16-51 | 4 | 4 | 2860 28E0 28E1 | - | 0 |
| Predator PTN16-51 | 3 | 3 | 2860 28E0 28E1 | - | 0 |
| Predator PTX17-71 | 1 | 1 | 2757 | - | 0 |
| T7001 | 3 | 3 | 2860 28E0 28E1 | - | 0 |

**Evren [G]:** 159 GPU bölümü, **21 farklı `DEV_`**: `1F9D 249C 249D 24A0 24DC 24DD 24E0 2520 2560 25A0 25A2 25AC 25AD 2757 27A0 27E0 2860 28A0 28A1 28E0 28E1` (Turing/Ampere/Ada mobil), **55 farklı `SUBSYS_`**. `.ini`'lerde `_` ile bozulmuş 5 anahtar var (`DEV_25AD_`, `DEV_28A0_`, `DEV_28A1_`) — ürünün kendi veri hatası [G].

### 5.3 Katman C — aydınlatma donanımı (`RGBDevice.ini`, 40 cihaz)

[G] `Count=40`; gruplar: **Sunrex 30** (`USB\VID_05AF&PID_666x/667x/766x/767x/866x/867x`), **Darfon 5** (`VID_0D62&PID_BA51/A00A/A01A/A20A/A21A`), **AcerUSB 3** (`VID_04F2&PID_0117/0119/011A`), **EC 2** (`EC\ACPI1` → `AcerECKeyboardController`, `EC\ACPI2` → `AcerECLightbarController`). Her bölüm `DeviceName=<denetleyici DLL'i>` + `UsagePage=FF02` (Darfon `FF01`). `EC\ACPI1/ACPI2` ikililerde literal olarak **yok** → sentetik anahtar [Ç]. LED sayısı sabit değil (`LED count = %d`, cihazdan okunur) [G].
**Efekt adları iki farklı sözlükte:** servis tarafı 38 ad (§2.3) · `SunrexUSBKeyboard.dll` 18 `MAG_*` · canlı `LightingProfile.ini` 9 mod (`Direct, STATIC, BREATHING, NEON, WAVE, SHIFTING, ZOOM, METEOR, TWINKLING`) [G]. Üç liste **birebir örtüşmüyor** — arayüz adı ile sürücü adı eşlemesi NitroLite'ta ayrı bir tablo gerektirir [Ç].

### 5.4 Katman D — `DPS.ini` ve klavye tipi (SMBIOS)

- `DPS.ini` (49 B): `[Predator] 4C83AB41 = 0` / `[Aspire] 4C83B641 = 0`; yalnız `AcerSysHardwareService` okur ⇒ **Display Power Saver** anahtarı [G]/[Ç].
- Klavye tipi: **SMBIOS OEM Type 172 (0xAC)** `pfunNum1` → PerKey / N-area / RGB / Single Color [G].
- Batarya bandı: `UpperBound {95,90,75}`, `LowerBound {50,55,60}` (**%80 sabit sınırı yok**) [G].

### 5.5 Katman E — sürücü paketi envanteri (38 paket, `DriverStore\FileRepository`)

| Paket | DriverVer | Servis(ler) |
|---|---|---|
| `predatorservice.inf_amd64_c634eb8e856fb962` | 08/13/2025, **1.2.108.3** | `PredatorService`, `AASSvc`, `AcerLightingService` |
| `predatorservice.inf_amd64_269fd3cb3a95f72c` (eski) | 07/20/2023, 1.1.0.54 | `PredatorService` (kernel, Type=1), `AASSvc`, `AcerLightingService` |
| `predatorserviceextension.inf_amd64_6f630c8f90b6964a` | 06/16/2025, 1.2.108.0 | — (extension) |
| `sysmonitorservice.inf_amd64_9a721f842c75068a` | 02/10/2026, **1.0.19.0** | `SysMonitorService`, **`ASMSvc`** |
| `sysmonitorserviceextension.inf_amd64_fbc109e115dd9cb5` | 06/15/2026, 1.0.20.2 | — |
| `acerdeviceenablingservicecomponent.inf_amd64_0a9a6f50fc73b215` | 10/01/2025, 1.0.0.3020 | `AcerDeviceEnablingServiceV2` |
| `acerdeviceenablingserviceextension.inf_amd64_0c3dad3dd4637503` | 03/30/2026, 1.0.0.3016 | — |
| `ezservicecomponent.inf_amd64_0956e84e8c72d1ab` | 06/11/2026, **0.483.0.0** | `AcerEZSvc` |
| `ezservicecomponent.inf_amd64_848c03a31f4ad157` (eski) | 02/06/2026, 0.464.0.0 | `AcerEZSvc` |
| `ezserviceextension.inf_amd64_8ca167cbd0aea22c` | 04/30/2025, 0.433.0.0 | — |
| `acerservicecomponent.inf_amd64_c9ec0382fd426cdf` | 03/18/2026, **1.0.275.0** | `AcerServiceSvc` |
| `acerservicecomponent.inf_amd64_dc983e19363ee831` (eski) | 08/12/2024, 1.0.266.0 | `AcerServiceSvc` |
| `acerserviceextension.inf_amd64_6aae91f92cbdd58c` | 08/12/2024, 1.0.266.0 | — |
| `acercc_sw.inf_amd64_bfcafd4113bbf305` | 03/31/2025, 1.5.21.1018 | `AcerCCAgentSvis` |
| `acercc_ext.inf_amd64_894a673335eb3be4` | 06/06/2024, 1.1.11.1008 | — |
| `acerdi_sw.inf_amd64_6a8ceb3c41fbb272` | 08/31/2024, 1.5.10.1011 | `AcerDIAgentSvis` |
| `acerdi_ext.inf_amd64_4ef8bdb7afb20f23` | 06/06/2024, 1.1.7.1008 | — |
| `acerqa_sw.inf_amd64_baeb99695752e368` | 04/30/2025, 1.5.24.1022 | `AcerQAAgentSvis` |
| `acerqa_ext.inf_amd64_6d8182cb7b5d6ea7` | 06/06/2024, 1.1.13.1010 | — |
| `acerdeviceinfoagentcomponent.inf_amd64_c0705efec42adb4a` | 06/12/2023, 1.0.23.324 | `AcerDeviceInfoAgentService` |
| `acerdeviceinfoagentextension.inf_amd64_b8acdc15ba47f253` | 06/13/2023, 1.0.23.613 | — |
| `acerairplanemodecontroller.inf_amd64_36869d4d52526b5b` | 06/02/2024, 1.0.0.12 | `AcerAirplaneModeController`, `mshidkmdf` |
| `acerapplicationbasedriver.inf_amd64_87fcd9ece24eed34` | 10/22/2025, 1.0.0.6 | `AcerApplicationBaseDriver_Device` |
| `acerpurifiedvoicehsa.inf_amd64_da83881eaea3f3d4` | 11/02/2022, 11.0.6000.1 | — |
| `dtsapo4ultraacerextensionpkg.inf_amd64_0a3751519c14594f` | 09/06/2023, 1.12.4.0 | — (DTS ses) |
| `hdx_acerext_apot_2-66…`, `hdx_acerext_apot_ad98_down0_c…`, `hdx_acerext_xperi4_rtk_gen4…` | 10/24/2023, 6.0.9593.1 | — (Realtek ses extension) |
| `hdxacpacer…`, `hdxsstacernb…` | 2023, 6.0.9570-9579 | `IntcAzAudAddService` (Intel SST) |
| `amddmicext_acer…`, `amddmicextt_acer_10251653…` | 10/19/2023, 1.0.0.225 | — (AMD DMI) |
| `intcdmicext_acer…`, `intcdmicextt_acer_10251664…` | 09/19/2023, 09.21.3690.567 | — (Intel DMI) |
| `netpacer.inf_amd64_d1164ea50f381889` | 06/21/2006, 10.0.26100.8115 | — (Acer NIC branding) |

**Kritik mimari değişim [G]/[Ç]:** 2023 paketinde gerçek **kernel sürücüsü** (`PredatorServiceSoftwareComponent.sys`, Type=1, Start=3) varken 2025 paketinde `PredatorService` yalnız ad olarak kalıyor; EC/RGB denetimi **user-mode HID feature report** + `OpenRGB.exe`'ye taşınmış. `sysmonitorservice`'te `.sys` satırları **yorum**, `SysCopy` boş → kernel bileşeni yok.

---

## 6. "Tüm uyumlu laptoplar için tam işlev" — boşluk analizi

Hedef: NitroLite, NitroSense'in yaptığını **Acer servislerine bağımlı olmadan veya onlarla birlikte** yapabilsin. Aşağıdaki tablo, kanıtlanmış her mekanizmayı ve NitroLite'ın uygulaması gereken katmanı gösterir.

| # | Yetenek | Acer'ın mekanizması | Kanıt | NitroLite için gereken | Risk / bilinmeyen |
|---|---|---|---|---|---|
| 1 | Sıcaklık/fan okuma | `AcerAgentService` 46933 PSSocket (`GET_MONITOR_DATA`, `GET_UPDATED_DATA`) | [G] canlı soket + komut enum | TCP istemci + `PacketID` çerçevesi + JSON şema eşlemesi; servis yoksa **ACPI-WMI** yedeği | 46933 yoksa hiç çalışmaz; çerçeve bit düzeyi doğrulanmadı (yalnız string) |
| 2 | Fan eğrisi / fan modu | `SetGamingFanTable(gmInput:UInt64)` / `GetGamingFanTable(gmOutput:UInt64)` | [G] canlı WMI imzası | 64-bit paket yerleşimini çözmek (ACPI DSDT veya deneysel) | **Paket yerleşimi bilinmiyor** — en büyük teknik boşluk |
| 3 | Performans modu (Silent…Turbo) | `SetGamingProfile` / `PSSocket OPERATING_MODE` + `AcerQAAgent` mod enum (0-6) | [G] 3 çelişkili enum (önceki rapor §4.1) | tek iç enum + arayüz eşlemesi | Arayüz adları iç adlarla uyuşmuyor |
| 4 | GPU overclock | `[OC_GPU] GPUName%d` → `[PCI\...SUBSYS_...]` offsetleri → `SetGamingProfileSetting`/NVAPI `SetPstates20` | [G] `.ini` şeması + 159 bölüm | `.ini` tüketimi (42 model) + GPU SUBSYS eşleme + NVAPI | `.ini`'de `_` bozuk 5 anahtar; SUBSYS eşleşmezse sessizce varsayılan |
| 5 | CPU overclock | `[OC_CPU]`/`[PL_CPU]` + `SetCPUOverclockingProfile(OCProfile, OCStructure, Reserved, ReturnCode)` | [G] 5 modelde var, imza canlı | yalnız 5 modelde destek; `OCStructure` yerleşimi [?] | Çoğu modelde **destek yok** (Count=0) |
| 6 | Klavye RGB (efekt/renk) | `SetGamingRgbKb` / `SetGamingLEDBehavior` / `SetGamingLEDColor` + `RGBDevice.ini` 40 cihaz + denetleyici DLL'leri | [G] WMI imzaları + DLL export'ları | HID feature report yolu **veya** OpenRGB SDK istemcisi (6742) | EC register düzeni yok; efekt sözlükleri 3 farklı |
| 7 | Lightbar / logo LED | `AcerECLightbarController.dll` 31 export (Front/Left/Rear/Right/Logo, BaseLogo/CoverLogo) | [G] export tablosu | cihaz bazlı kanal seçimi | HID alias'ları (3 adres) belirsiz |
| 8 | Şarj limiti | `AcerCCAgent` `BatteryBoundary` bant modeli (`UpperBound {95,90,75}`, `LowerBound {50,55,60}`) + HID şablonu `160,00,160,03,11,01,03,{status},{upper},{lower}` | [G] gömülü manifest + şablon | doğrudan HID yazma (CCAgent kapalıysa da çalışır) | HID rapor kimliği/VID-PID runtime'da; yanlış yazma **batarya kontrolünü** bozabilir |
| 9 | Batarya sağlığı/kalibrasyon | IOCTL batarya + `StartBatteryCalibration` | [G] import + string | `IOCTL_BATTERY_*` ile sağlık; kalibrasyon **Acer'a özgü** | Kalibrasyon güç ayarlarını geçici değiştiriyor |
| 10 | Ekran/panel | `DPS.ini` (Display Power Saver), `SUPPORT_PANEL_DFR_MODE`, `LCD_OVERDRIVE` | [G] canlı ini + string | `DPS.ini` okuma + PSSocket `LCD_OVERDRIVE` | `4C83AB41/4C83B641` anlamı [?] |
| 11 | Klavye tipi tespiti | SMBIOS OEM Type 172 `pfunNum1` | [G] string + okuma yolu | `GetSystemFirmwareTable('RSMB')` ile OEM tip 172 ayrıştırma | Tip 172 bazı BIOS'larda yok |
| 12 | Kısayol tuşları | `APGeEvent.EventDetail` / `AcerGenericEvent.EventDetail` (WMI olay) | [G] olay sınıfları canlı | WMI olay aboneliği (`ManagementEventWatcher`) | `EventDetail` bayt düzeni [?] |
| 13 | Aydınlatma senkronu | `LIGHTING_SYNC`, `AcerLightingService` + OpenRGB | [G] string | OpenRGB SDK istemcisi (birden çok marka) | OpenRGB `0.0.0.0:6742` açık — **güvenlik** |
| 14 | Sistem bilgisi | `AcerGenericMethod.GetStorageInformation`, `GetGamingSysInfo`, `MSSMBios_RawSMBiosTables` | [G] imzalar | WMI + SMBIOS okuma | — |
| 15 | Model algılama | `.ini` adı = SMBIOS `SystemProductName` eşlemesi + `checkModel()` kapısı | [G] önceki rapor §3 | aynı normalizasyon (boşluk/ayırıcı) | 42 model dışı laptop → **desteklenmiyor** (Acer'ın kendi kapısı da kapatıyor) |
| 16 | BIOS yapılandırma | `AcerBiosConfigurationTool` (parola alan `Get/SetBiosOptions`) | [G] canlı imza | **uygulanmamalı** (blast radius) | Yanlış kullanım cihazı boot edilemez yapar |

### 6.1 Uygulama sırası (kanıta dayalı öneri)

1. **ACPI-WMI birinci sınıf yol:** `root\WMI` sınıfları servis gerektirmeden mevcut (§4, bu makinede canlı). Fan tablosu/profil/LED için `GetGaming*` metotları **salt okuma** ile doğrulanabilir; yazma için `SetGaming*` yalnız kanıtlanmış yerleşimle.
2. **46933 istemcisi (opsiyonel hızlandırıcı):** servis ayaktaysa zengin telemetri (`ETHERNET_UPLOAD`, `WIFI_DOWNLOAD`, `GPU1_*`, `BATTERY_BOOST`) buradan; servis yoksa WMI'a düş.
3. **HID/EC katmanı:** batarya bandı (8), klavye backlight (6/7) için **tek** yol; VID/PID runtime'da bulunmalı (`Global\ECHIDFeatureVID_%04X&PID_%04X` deseni).
4. **`.ini` tüketimi:** 42 model + 159 GPU bölümü; eşleşme yoksa **varsayılana düş ve kullanıcıya "desteklenmiyor"** de (sessiz varsayım Acer'da da var, ama dürüstlük NitroLite'ın farkı olmalı).
5. **OpenRGB:** aydınlatma senkronu için en taşınabilir yol; ancak **kendi SDK bağlantımızı `127.0.0.1`'e kilitlemeli**, 6742'yi dışa açmamalıyız.

### 6.2 NitroLite'ın Acer'a **bağımlı kalmadan** yapamayacağı şeyler (dürüst sınır)

- **Fan tablosu yazma** (64-bit paket yerleşimi bilinmiyor) — en kritik boşluk.
- **EC register düzeyinde** ince kontrol (parlaklık/renk başına) — yalnız HID rapor şablonları biliniyor.
- **Kalibrasyon** ve **şarj bandı** dışındaki batarya özellikleri (Acer firmware'ine bağlı).
- **BIOS parola/ayar** işlemleri — güvenlik nedeniyle kapsam dışı.
- **ACPI tabloları (DSDT/SSDT)** çözülmedi ⇒ komut kimliklerinin (64-bit `gmInput`) **anlamı** hâlâ [?]. Bir sonraki turun en yüksek getirili işi: `acpidump`/`iasl` ile `APGE` aygıtının `_DSM`/WMB metodunu çıkarmak.

---

## 7. Güvenlik ve kalite bulguları (bu makinede gözlenen)

| # | Bulgu | Kanıt | Etki |
|---|---|---|---|
| S1 | `C:\Program Files\AcerCCAgent\server_key.pem` — **RSA özel anahtarı**, ACL `BUILTIN\Users:(RX)`, `ALL APPLICATION PACKAGES:(RX)` | [G] `icacls` + dosya başlığı | Standart kullanıcı servisin TLS anahtarını okur; MITM/impersonation |
| S2 | `localhost.pfx`, `server.crt`, `server.key` **System32'ye** kopyalanıyor (EZService INF) | [G] INF `%13%` | Makine genelinde okunabilir özel anahtar |
| S3 | `OpenRGB.exe` **`0.0.0.0:6742`** dinliyor | [G] canlı `Get-NetTCPConnection` | LAN'dan RGB kontrolü; `netsh` güvenlik duvarı kuralı ekliyor |
| S4 | NitroSense `--no-sandbox --ignore-certificate-errors --remote-debugging-port 9993` | [G] `main.js` ~128.803 | Renderer sandbox yok + CDP portu; yerel saldırı yüzeyi |
| S5 | AES anahtarı ikili içinde sabit: `9vApxLk5G3PAsJrM` | [G] `main.js` ~77.758 | Yerel trafik şifrelemesi anahtarı herkeste aynı |
| S6 | ADES pipe SDDL `Authenticated Users: GRGWGX` | [G] string | Her oturum açmış kullanıcı servis pipe'ına yazabilir |
| S7 | `AcerDeviceInfoAgentService` **Debug** log seviyesi dağıtımda açık; TPM/seri no/MAC topluyor, AWS IoT'a gönderiyor | [G] `ServiceConfig` + `TPMCollector` | Aşırı veri toplama + disk üzerinde hassas log |
| S8 | `AcerDIAgent` cihaz envanterini (SNID, seri no, MAC) rıza kapısı kanıtlanmamış biçimde Cloud Run'a gönderiyor | [G] endpoint + şema / [?] rıza | KVKK/GDPR riski |
| S9 | 7 servis `Disabled` ama uygulama bunlara bağımlı | [G] canlı SCM | Sessiz işlev kaybı (ADES onayı, batarya, kısayol) |
| S10 | `SetBiosOptions` parola alan WMI metodu `root\WMI`'da açık | [G] canlı imza / [?] ACL | Yetkisiz BIOS değişikliği riski (ölçülmedi) |

---

## 8. Bilinmeyenler (dürüst boşluklar)

1. `ACPI\PNP0C14\APGE` `_DSM`/WMB komut kimlikleri ve `gmInput:UInt64` bit yerleşimi — ACPI tabloları çözülmedi.
2. `SetGamingFanTable` 64-bit paketinin iç alanları (fan eğrisi noktaları, PWM/duty).
3. EC HID VID/PID'leri, rapor kimlikleri, feature rapor baytları (runtime).
4. `AcerGamingFunction` örnek adı (`Get-CimInstance` boş döndü; yalnız sınıf şeması okunabildi).
5. `APGeEvent.EventDetail` bayt düzeni ve hotkey kod eşlemesi.
6. ADES stream cipher algoritması/anahtarı; named pipe adı; `AESkey/SupportAES` ile şifrelenen veri.
7. `EZService`'in indirdiği zip'i kriptografik doğrulayıp doğrulamadığı.
8. `CC/DI` WebSocket portu ve TLS anahtarının o sokette kullanımı; `AwsBrokerConfig`/`ProvisionConfig` içerikleri, AWS IoT topic'leri.
9. `AcerService.exe`'nin kesin runtime kimliği (Node SEA / Electron ayrımı).
10. 46933/6742 sabitlerinin kod içi konumu; PSSocket "magic value".
11. `4C83AB41`/`4C83B641` (DPS.ini) anahtarlarının anlamı.
12. Eski paket (2023, 1.1.0.54) ile davranış farkı — yalnız INF/mimari düzeyinde karşılaştırıldı.

---

## 9. Yeniden üretim ve kanıt dizini

```bash
# 1) Uygulama analizi (bundle üretimi)
rea analyze-javascript-application "<asar>" --detail summary \
  --evidence_output "<bundle>.json" --integrity-policy record-and-continue --json

# 2) Bundle'dan view projeksiyonu (heap gerekir)
NODE_OPTIONS=--max-old-space-size=20480 rea inspect-analysis-view q.json --json
#    q.json: {"source":{"kind":"evidence-file","path":"<bundle>","evidence_id":"ev_da65..."},
#             "view":{"kind":"javascript-facts","where":{"kinds":["ipc-channel"]},
#                     "property_keys":[],"include_available_property_keys":true}}

# 3) İkili künyesi
rea inspect-pe-imports <exe> --json ; rea inspect-native-exports <exe> --json
rea inspect-pe-certificates <exe> --json ; rea inspect-binary-hardening <exe> --json

# 4) Canlı yüzeyler (salt okuma)
Get-CimInstance Win32_Service -Filter "Name='AASSvc' or Name='ASMSvc'" ...
Get-NetTCPConnection -State Listen -LocalPort 46933,6742,51779,19443,5141
Get-CimClass -Namespace root/WMI -ClassName AcerGamingFunction

# 5) .ini şeması (42 model + 159 GPU bölümü)
node -e '<ini ayrıştırıcı>'   # %TEMP%\rea-ns\ini.js → ini-parsed.json
```

| Kanıt | Yol |
|---|---|
| REA özeti / bundle | `%TEMP%\rea-ns\summary.json`, `evidence.json` (419.718.026 B) |
| View çıktıları | `%TEMP%\rea-ns\out\{ipc,ipc2,ep,ep2,ep3,nat,nat2,mods,mods2,jmods,pkg}.json` |
| `.ini` ayrıştırma | `%TEMP%\rea-ns\ini-parsed.json`, `model-table.md` |
| Servis notları | `predator-core\notlar-predator-core.md` (28 KB), `ades-analyst\notlar-ades-ezservice-wrapper.md`, `aceragents\notes.md` (30 KB), `lightbar-ec-hid\NOTLAR.md`, `svc-sysmon\NOTLAR.md` |
| PE ham JSON'ları | `%TEMP%\rea-ns\svc-sysmon\imports_*.json`, `certificates_*.json`, `exports_*.json`, `hardening_*.json`, `resources_*.json` |
| Canlı çıktılar | `pipes.ps1` (başarısız — .NET pipe yolu hatası), `wmi.ps1`, `pkgs.ps1` |
