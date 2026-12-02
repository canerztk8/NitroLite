# NitroSense 5.0.1327 — tersine mühendislik raporu

Acer NitroSense'in bu makinedeki kurulumunun (Nitro AN16-41, Windows 11) **salt okuma** statik incelemesi.
Hiçbir Acer bileşeni çalıştırılmadı, servis durdurulmadı, WMI'a yazılmadı, repo dışında hiçbir yere kurulum yapılmadı.
Tek istisna, `NitroSenseConfig.msi` içeriğinin `msiexec /a` (yönetim amaçlı çıkarma) ile `%TEMP%` altına açılmasıdır;
bu işlem sisteme ürün kaydı yazmaz, yalnız dosya kopyalar.

Tarih: 2026-11-25 · Kapsam: NitroSense paketi, ASAR içeriği, paketlenmiş MSI, Acer servis paketi, bu makinenin canlı WMI/registry durumu.

Her iddia **[G]** gözlem, **[Ç]** çıkarım veya **[?]** bilinmeyen olarak işaretlenmiştir. Decompile yapılmadı
(makinede Ghidra/IDA/JADX yok); native taraf string, import, xref ve PE yapısı düzeyinde incelendi.

---

## 0. Özet — tek paragrafta "nasıl sınıflandırıyor, nasıl yönetiyor"

NitroSense bir Electron kabuğudur: Angular arayüzü yerel HTTPS üzerinden `wss://localhost:15150/mqtt` ile ana sürece,
ana süreç ise `AcerAgentService.exe`'nin `127.0.0.1:46933` soketine **JSON tabanlı, süslü parantez sayımıyla ayrıştırılan** bir protokolle bağlanır; asıl
donanım yazımı `root\WMI` altındaki **`AcerGamingFunction`** sınıfı ve EC üzerinden `AcerHardwareService.exe` tarafından
yapılır. Cihaz sınıflandırması dört ayrı katmanda, birbirinden bağımsız olarak gerçekleşir:

| Katman | Neyi belirler | Veri kaynağı | Eşleştirme anahtarı |
|---|---|---|---|
| 1. Uygulama kapısı | Uygulama açılsın mı | `assets/SupportedModel.txt` (16 model) | `SystemProductName` **alt-dize** eşleşmesi |
| 2. OEM ayarları | Arayüz/klavye/DP yetenekleri | `C:\ProgramData\OEM\NitroSense\Models\<Model>\Settings.json` | tam klasör adı, yoksa `Default` |
| 3. Servis profili | GPU OC, CPU OC/PL, fan sayısı, hotkey | `predatorservice.inf_*\<Model>.ini` (42 model) | `Win32_ComputerSystem.Model` + `".ini"` |
| 4. Aydınlatma donanımı | Hangi klavye denetleyicisi | `RGBDevice.ini` (40 cihaz) | USB VID/PID veya EC ACPI yolu |

Aynı laptop bu dört katmanda **ayrı ayrı** eşleştirilir; katmanlar birbirini doğrulamaz. Bir modelin 3. katmanda
profili olup 1. katmanda olmaması (ör. `Predator PH3D15-71`, `PH315-55`, `PTX17-71`) uygulamanın o modelde **hiç
açılmaması** anlamına gelir — servis profili yine de diskte durur.

---

## 1. Artefakt envanteri

| Bileşen | Yol | Künye |
|---|---|---|
| Uygulama (MSIX) | `C:\Program Files\WindowsApps\ULICTekInc.NitroSenseforNotebook_5.0.1327.0_x64__nt9dgb7efx6bt\app` | Electron; `NitroSense.exe` FileVersion `5.0.1327`, CompanyName `ULIC Tek`, 157.811.040 B |
| Kabuk SHA-256 | `…\app\NitroSense.exe` | `8fdae2da5c3dda78731f9ffed1853477a9dcc525b619d4126648a94fda51652f` |
| Uygulama paketi | `…\app\resources\app.asar` (129.867.471 B) | SHA-256 `f64d9e04455d12586ff266cd173b744a106bb2b77c2222a6325595f40b53b312` |
| ASAR üst verisi | `…\app\resources\app.asar` başlığı | 8.016 girdi; 6.684 dosya (≥4 MB hariç) çıkarıldı |
| Native eklenti | `…\app.asar.unpacked\node_modules\xsense_native\build\Release\xsense_native.node` | 562.528 B, PE32+ x64, TimeDateStamp `2024-04-08`, imza: ULIC TEK INC. (TW) / GlobalSign EV |
| Yapılandırma MSI'si | `…\app\win32\NitroSenseConfig.msi` (≈132 MB) | MSI ProductVersion `5.0.1327`, Manufacturer `ULIC Tek Inc.` |
| Oyun listesi | `…\app\win32\Settings.json` | ~80 `.exe` (dota2, csgo, VALORANT-Win64-Shipping, …) |
| Model allowlist | `…\app\resources\src\assets\SupportedModel.txt` | 242 B, 16 satır, CRLF |
| OEM ayarları (kurulu) | `C:\ProgramData\OEM\NitroSense\` | `Common/Settings.json`, `Models/<17 klasör>`, `ProfilePool/config.json` (12 KB) |
| Servis paketi (aktif) | `C:\Windows\System32\DriverStore\FileRepository\predatorservice.inf_amd64_c634eb8e856fb962` | DriverVer `08/13/2025, 1.2.108.3`; 42 model `.ini`, `RGBDevice.ini` (4.347 B) |
| Servis paketi (eski, atıl) | `…\predatorservice.inf_amd64_269fd3cb3a95f72c` | DriverVer `07/21/2023`; 18 model `.ini`, `RGBDevice.ini` (1.018 B) |

**Çalışan süreçler [G]:** `AASSvc` = `…c634eb8e856fb962\AcerCentralService.exe`, `AcerLightingService` (aynı klasör),
`AcerAgentService` (PID 4920, `127.0.0.1:46933` dinliyor), `NitroSense` (PID 21348, `0.0.0.0:15150` dinliyor).
`AcerDeviceEnablingServiceV2` (ADESv2) **durmuş**; `51779` portu kapalı.

**Sürüm tutarsızlığı [G]:** uygulama 5.0.1327 (2025-09 paket), native eklenti 2024-04-08 damgalı, aktif servis paketi
2025-08-13, eski servis paketi 2023-07-21. Üç bileşen üç ayrı kuşaktan.

---

## 2. Mimari

```text
Angular renderer (asar içinde dist/widgets/main/main.d3f3d715308855c4.js)
  │  wss://localhost:15150/mqtt   (MQTT 3.1.1; aedes broker, websocket-stream yol "/mqtt")
  │  konular: call_<kat> / reply_<kat> / broadcast_<kat>;  kat = XSenseApp|XSenseService|OSDWidgetHost|PWARuntime
  ▼
Electron ana süreç (main.js; express + aedes + mqtt)
  │  RPC yüzeyi: admin, info, util, scenario, appCenter, logIt, pssdk, overlay
  │
  ├──► 127.0.0.1:46933  "PA" JSON/TCP  ──► AcerAgentService.exe  (cihaz verisi)
  │      PacketID: 0=INITIALIZATION 10=GET_MONITOR_DATA 20=GET_UPDATED_DATA
  │                30=GET_CONNECTED_DEVICE 40=GET_LIGHTING_EFFECT_CAPABILITY
  │                100=SET_DEVICE_DATA 120=NOTIFIACTION
  │      Ayrıştırma: PSSdkStreamReader — { } sayacı, her dengeli nesne bir yanıt
  │
  ├──► 127.0.0.1:51779  ADES (eski kanal; bu makinede kapalı)  ──► AASSvc
  │
  └──► xsense_native.node  (N-API, 38 export)  → registry, parlaklık (\\.\LCD), NvAPI WhisperMode, kabuk/mesaj kutusu
              │
              ▼
AcerHardwareService.exe  ──►  root\WMI : AcerGamingFunction (27 metot)  ──►  EC / SMBIOS / GPU
AcerLightingService.exe  ──►  SetGamingRgbKb / SetGamingKBBacklight / SetGamingLEDBehavior
AcerECKeyboardController.dll · AcerUSBController.dll · SunrexUSBKeyboard.dll · DarfonUSBController.dll
```

**Anahtar gözlem:** JS katmanı fan, sıcaklık, güç limiti **hesaplamaz**. Sıcaklık/fan değerleri `GET_MONITOR_DATA` ile
soketten okunur ve `UPDATE_MONITOR_DATA` olarak arayüze yayınlanır; alan adları (`CPU_TEMPERATURE`, `CPU_FANSPEED`,
`GPU1_TEMPERATURE`, `SYS1_FANSPEED`, …) servis tarafında tanımlıdır. Dolayısıyla "nasıl yönetiyor" sorusunun donanım
yarısı `AcerAgentService.exe` + `AcerHardwareService.exe` içinde, JS'in erişemediği katmandadır.

---

## 3. Sınıflandırma zinciri (ayrıntı)

### 3.1 Katman 1 — uygulama kapısı: `checkModel()`

`main.js` içinde `checkModel()` (byte offset ≈131.103, minified; kaynak haritada `src/mainApp.ts`):

```js
checkModel(){
  if (this.envConfig.devMode) return !0;
  if (this.envConfig.skipCheck) return !0;
  var e = "";
  try {
    let t = c.join(__dirname, "/assets/SupportedModel.txt");
    e = f.readFileSync(t, "utf8");
  } catch (e) {}
  return e.indexOf(this.info.getSystemProductName()) >= 0;
}
```

- Eşleşme **alt-dize** (`indexOf`), satır bazlı değil [G]. `AN16-4` gibi bir önek de eşleşir.
- `devMode` = `process.argv` içinde `--dev`; `skipCheck` = `HKCU\SOFTWARE\Acer\XSense\skipCheck` değerinin `"1"` olması [G].
- `getSystemProductName()` (≈134.52) önce `HKCU\SOFTWARE\Acer\XSense\FAKE_MODEL` override'ına bakar, sonra
  `HKLM\HARDWARE\DESCRIPTION\System\BIOS\SystemProductName` okur [G]. WMI/PowerShell kullanılmaz.
- Başarısızlık davranışı (≈135.06): `messageBox("This device model is not supported.", "NitroSense")` → `init()` `false`
  döner → `main.ts` `app.quit()` çağırır [G]. Kısıtlı mod yok; pencere, MQTT, servis adaptörü hiç kurulmaz.
- Dosya okunamazsa `catch{}` + boş string → `indexOf` `-1` → **fail-closed** [G].

`SupportedModel.txt` içeriği (16 satır) [G]:
`AN16-41, AN16-51, AN17-41, AN17-51, AN17-71, ANV15-51, AN14-41, AN16-42, AN16-43, AN16-72, AN16-73, AN17-42, AN17-72, ANV14-61, ANV15-41, ANV16-41`.

İkinci kapı `checkMSIVersion()` (≈131.585): `HKLM\SOFTWARE\Acer\NitroSense\Guid` → `Uninstall\<Guid>\DisplayVersion`
karşılaştırması; kurulu sürüm düşükse `resources\elevate.exe` + `win32\NitroSenseConfig.msi` `%TEMP%`e kopyalanıp
`elevate.exe msiexec.exe /i … /q /L*V …` ile kurulur, ardından 30 kez registry Guid kontrolü yapılır [G].
**Bu, `C:\ProgramData\OEM\NitroSense` ağacının nasıl oluştuğunu açıklar.**

### 3.2 Katman 2 — modele özel OEM ayarları: `readOEMSettings()`

`main.js` ≈11.718 (`src/sdk/host/info.ts`):

```js
readOEMSettings(){
  const e = join(oemFolder, "Models/Default"),
        t = join(oemFolder, "Models", this.getSystemProductName()),
        r = join(fs.existsSync(t) ? t : e, "Settings.json"),     // model ya da Default
        i = join(oemFolder, "Common", "Settings.json"),
        o = join(<win32 klasörü>, "Settings.json");               // oyun listesi
  try { s = JSON.parse(read(i)) } catch {}
  try { a = JSON.parse(read(r)) } catch {}
  try { l = JSON.parse(read(o)) } catch {}
  this.oemSettings = Object.assign({}, s, a, l);                   // Common ← Model ← win32
  ...
}
```

`oemFolder = "C:/ProgramData/OEM/NitroSense"` (≈23.617) [G]. Birleştirme sırası **Common → Model → win32/Settings.json**;
son yazan kazanır [G].

**Kurulu 17 klasörün karşılaştırması [G]** (yalnız 4 alan farklılaşıyor):

| Model | `ACDCModeSet` | `ModeSwitchKey` | `DisplayPort` | `Lighting.keyboard` | `ModeSwitchKeyUI` |
|---|---|---|---|---|---|
| Default + AN14/16/17 ailesi + ANV14-61 + ANV16-41 | true | true | `"full"` | **true** (ANV16-41: **false**) | – |
| ANV15-41, ANV15-51 | true | **false** | `"full"` | **false** | **false** |
| ANV16-41 | true | true | `"full"` | **false** | – |

Diğer alanlar tüm modellerde aynı: `PreloadList` (11 exe: XSplit, CareCenter, Killer*, Tobii, GeForce Experience, PDR,
DTS X Ultra, DTS Sound Unbound, SpatialLabs), `boot_animation_sound:false`, `windowsMenuKey:false`, `TrueHarmony:true`,
`Lighting.lightbar/logo/lightbar_rear:false`. `Lighting_Default_Config` (kodda) 9 anahtar tanımlar
(`keyboard, keyboard_device, eclogo, lightbar, logo, lightbar_rear, lightbar_rear_device, mculogo, interactive`) —
JSON'da eksik olanlar `checkValue` ile tipe göre doldurulur [G].

**Sonuç [Ç]:** bu katman "donanım sınıflandırması" değil, **pazarlama/SKU sınıflandırması**dır: hangi modelde klavye
aydınlatması var, mod-değiştirme tuşu var mı, USB-C DisplayPort kaç lane. ANV15 serisi burada "klavye ışığı yok,
mod tuşu yok" olarak ayrışıyor.

### 3.3 Katman 3 — servis profili: modelden `.ini`'ye

`AcerHardwareService.exe` stringleri [G]: `SELECT * FROM Win32_ComputerSystem`, `Model`, `.ini`,
`treadstone::TsClientCommandProcessor::GetModelName`, `search_cpu_gpu_oc_support`, `OC_GPU Count`, `GPUName%d`, `RAM_Turbo`.
Yani servis `Win32_ComputerSystem.Model` değerini alıp `<Model>.ini` dosyasını yükler. Bu makinede
`Model = "Nitro AN16-41"` → `Nitro AN16-41.ini` [G].

`PredatorService.inf` içinde **model eşlemesi yoktur** [G]: tek donanım kimliği
`SWC\VEN_1025&DEV_165F&SWComp_AcerAgentServiceDriver`; `.ini` dosyaları yalnız `[ExeCopy]` ve `[SourceDisksFiles]`
listelerinde geçer. Sınıflandırma tamamen **çalışma zamanında** yapılır.

**Şema kuşakları [G]** (42 dosya):

| Kuşak | Mod anahtarları | Dosya sayısı | Örnek |
|---|---|---|---|
| 2022–2023 | `Quiet / Default / Extreme / Turbo` | 17 | AN16-41, AN17-71, PH16-71 |
| 2023 (eski isim) | `Quiet / Default / Performance` | 2 | AN515-58, AN517-55 |
| 2024–2025 | `Quiet / Balanced / Performance / Turbo` | 23 | AN14-41, ANV16-41, PHN16-72, T7001 |

`Performance` ile `Balanced` aynı dosyada **birlikte** bulunmaz; `ANV15-51/52, ANV15-41/42` yalnız 3 mod tanımlar
(`Turbo` yok). `AcerHardwareService.exe` stringlerinde `Balanced` **geçmiyor** [G] — yeni anahtarın hangi bileşen
tarafından okunduğu **bilinmiyor [?]**.

### 3.3.1 Kırk iki modelin tamamı — `.ini` dosyalarından üretilmiş tablo

Aşağıdaki tablo, `predatorservice.inf_amd64_c634eb8e856fb962` klasöründeki 42 `.ini` dosyasının **doğrudan
ayrıştırılmasıyla** üretildi (bölüm taraması + `GPUName%d` sayımı + mod anahtarı toplama). Değerler MHz cinsinden
çekirdek offset'leridir; `-` ilgili anahtarın o dosyada **hiç bulunmadığını** gösterir. `0/200` gibi bir hücre, aynı
dosyadaki farklı GPU bloklarının farklı değer taşıdığını gösterir.

| Model | .ini | OC_GPU Count/blok | Mod anahtarları | Extreme(veya Performance) | Turbo | RAM_E/P | RAM_Turbo | FanSupport | Ek bölümler |
|---|---|---|---|---|---|---|---|---|---|
| Nitro AN14-41 | Nitro AN14-41.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 0 | - | - |
| Nitro AN16-41 | Nitro AN16-41.ini | 4/4 | Quiet,Default,Extreme,Turbo | 50 | 100 | 0 | 0 | - | - |
| Nitro AN16-42 | Nitro AN16-42.ini | 4/4 | Quiet,Balanced,Performance,Turbo | 50 | 100 | 0 | 0 | - | - |
| Nitro AN16-43 | Nitro AN16-43.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 50 | 100 | 0 | 0 | - | - |
| Nitro AN16-51 | Nitro AN16-51.ini | 4/4 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 200 | - | - |
| Nitro AN16-71 | Nitro AN16-71.ini | 3/3 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 200 | - | - |
| Nitro AN16-72 | Nitro AN16-72.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 0/200 | - | - |
| Nitro AN16-73 | Nitro AN16-73.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 0 | - | - |
| Nitro AN17-41 | Nitro AN17-41.ini | 4/4 | Quiet,Default,Extreme,Turbo | 50 | 100 | 0 | 0 | - | - |
| Nitro AN17-42 | Nitro AN17-42.ini | 4/4 | Quiet,Balanced,Performance,Turbo | 50 | 100 | 0 | 0 | - | - |
| Nitro AN17-51 | Nitro AN17-51.ini | 4/4 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 200 | - | - |
| Nitro AN17-71 | Nitro AN17-71.ini | 3/3 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 200 | - | - |
| Nitro AN17-72 | Nitro AN17-72.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 0/200 | - | - |
| Nitro AN515-58 | Nitro AN515-58.ini | 10/10 | Quiet,Default,Performance | 100 | - | 200 | - | - | OC_CPU,PL_CPU |
| Nitro AN517-55 | Nitro AN517-55.ini | 9/9 | Quiet,Default,Performance | 100 | - | 200 | - | - | OC_CPU,PL_CPU |
| Nitro ANV14-61 | Nitro ANV14-61.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 0 | - | - |
| Nitro ANV15-41 | Nitro ANV15-41.ini | 4/4 | Quiet,Balanced,Performance | 100 | - | 200/0 | - | - | - |
| Nitro ANV15-42 | Nitro ANV15-42.ini | 2/2 | Quiet,Balanced,Performance | 100 | - | 0 | - | - | - |
| Nitro ANV15-51 | Nitro ANV15-51.ini | 3/3 | Quiet,Default,Extreme | 100 | - | 0/200 | - | - | - |
| Nitro ANV15-52 | Nitro ANV15-52.ini | 3/3 | Quiet,Default,Extreme | 100 | - | 0/200 | - | - | - |
| Nitro ANV16-41 | Nitro ANV16-41.ini | 4/4 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200/0 | - | - |
| Nitro ANV16-42 | Nitro ANV16-42.ini | 2/2 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200 | - | - |
| Nitro ANV16-61 | Nitro ANV16-61.ini | 2/2 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200 | - | - |
| Nitro ANV16-71 | Nitro ANV16-71.ini | 4/4 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200/0 | - | - |
| Nitro ANV17-41 | Nitro ANV17-41.ini | 2/2 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200 | - | - |
| Nitro ANV17-61 | Nitro ANV17-61.ini | 2/2 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200 | - | - |
| Predator PH16-71 | Predator PH16-71.ini | 6/6 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 200 | - | - |
| Predator PH16-72 | Predator PH16-72.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200/0 | - | - |
| Predator PH18-71 | Predator PH18-71.ini | 6/6 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 200 | - | - |
| Predator PH18-72 | Predator PH18-72.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200/0 | - | - |
| Predator PH315-55 | Predator PH315-55.ini | 8/8 | Quiet,Default,Extreme,Turbo | 100 | 100 | 200 | 200 | - | OC_CPU,PL_CPU,SpecialHotkey,APPCenterDefault,HotkeyDefaultSettingGroup1,HotkeyDefaultSettingGroup2,HotkeyDefaultSettingGroup3 |
| Predator PH315-55s | Predator PH315-55s.ini | 8/8 | Quiet,Default,Extreme,Turbo | 100 | 100 | 200 | 200 | - | OC_CPU,PL_CPU,SpecialHotkey,APPCenterDefault,HotkeyDefaultSettingGroup1,HotkeyDefaultSettingGroup2,HotkeyDefaultSettingGroup3 |
| Predator PH3D15-71 | Predator PH3D15-71.ini | 2/2 | Quiet,Default,Extreme,Turbo | 100 | 100 | 200 | 200 | - | OC_CPU,PL_CPU,SpecialHotkey,APPCenterDefault,HotkeyDefaultSettingGroup1,HotkeyDefaultSettingGroup2,HotkeyDefaultSettingGroup3 |
| Predator PHN14-51 | Predator PHN14-51.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 0 | - | - |
| Predator PHN16-71 | Predator PHN16-71.ini | 5/5 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 200 | - | - |
| Predator PHN16-72 | Predator PHN16-72.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200 | - | - |
| Predator PHN18-71 | Predator PHN18-71.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 200 | - | - |
| Predator PT14-51 | Predator PT14-51.ini | 3/3 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 0 | - | - |
| Predator PT16-51 | Predator PT16-51.ini | 4/4 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 0 | - | - |
| Predator PTN16-51 | Predator PTN16-51.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 0 | - | - |
| Predator PTX17-71 | Predator PTX17-71.ini | 1/1 | Quiet,Default,Extreme,Turbo | 0 | 100 | 0 | 0 | CPU=1,GPU=2,SYS=0 | FanSupport |
| T7001 | T7001.ini | 3/3 | Quiet,Balanced,Performance,Turbo | 0 | 100 | 0 | 0 | - | - |

Tablonun okunuşu:

- `Quiet` ve `Default` her dosyada 0. Üst mod (`Extreme`/`Performance`) 28 dosyada 0, 5 dosyada **50**
  (`AN16-41/42/43`, `AN17-41/42`), 9 dosyada 100. `Turbo` 36 dosyada var ve hepsinde 100; **6 dosyada hiç yok**
  (`AN515-58`, `AN517-55`, `ANV15-41/42`, `ANV15-51/52`).
- `RAM_Extreme/RAM_Turbo` çoğu modelde 0, `PH315-55` ailesinde 200/200.
- `[OC_CPU]`, `[PL_CPU]`, `[FanSupport]`, `[Hotkey*]`, `[APPCenterDefault]` bölümleri yalnız 5 dosyada var:
  `AN515-58`, `AN517-55`, `PH315-55`, `PH315-55s`, `PH3D15-71` (+ `PTX17-71` sadece `[FanSupport]`).
- Model ayrımı yeni kuşakta **tamamen `SUBSYS` kimliği** üzerinden: aynı GPU üçlüsü (`DEV_2860/28E0/28E1`) 7 farklı
  modelde yalnız `SUBSYS_????1025` ile ayrışıyor [G].

**Doğrulama [G]:** bu makinenin dGPU'su `PCI\VEN_10DE&DEV_2860&SUBSYS_16791025`, `Nitro AN16-41.ini:3` ile birebir
eşleşiyor; etkin offset `Extreme=50, Turbo=100`, `RAM_*=0` (satır 19–26).

### 3.4 Katman 4 — aydınlatma donanımı: `RGBDevice.ini`

Aktif pakette `[RGBDevice] Count=40`, 42 bölüm [G]:

| VID | Denetleyici DLL | UsagePage | PID aralığı |
|---|---|---|---|
| `04F2` (Chicony) | `AcerUSBController.dll` | `FF02` | `0117/0119/011A` (eski kuşak) |
| `05AF` (Sunrex) | `SunrexUSBKeyboard.dll` | `FF02` | `666A–666E, 866A–866E, 667A–667E, 867A–867E, 767A–767E` |
| `0D62` (Darfon) | `DarfonUSBController.dll` (yeni) | `FF01` | `BA51, A00A, A01A, A20A, A21A` |
| `EC\ACPI1` | `AcerECKeyboardController.dll` | – | EC klavye |
| `EC\ACPI2` | `AcerECLightbarController.dll` | – | EC lightbar |

Eski pakette 10 cihaz vardı, Darfon ve `FF01` yoktu [G].

**Kırk cihazın tamamı — `RGBDevice.ini` satır numaralarıyla** (`RGBDevice.ini:1` `[RGBDevice]`, `:2` `Count=40`):

| HWID | DeviceName | UsagePage | Satır |
|---|---|---|---|
| `USB\VID_04F2&PID_0117` | AcerUSBController | FF02 | 3 |
| `USB\VID_04F2&PID_011A` | AcerUSBController | FF02 | 4 |
| `USB\VID_04F2&PID_0119` | AcerUSBController | FF02 | 5 |
| `EC\ACPI1` | AcerECKeyboardController | - | 6 |
| `EC\ACPI2` | AcerECLightbarController | - | 7 |
| `USB\VID_05AF&PID_766D` | SunrexUSBKeyboard | FF02 | 9 |
| `USB\VID_05AF&PID_766A` | SunrexUSBKeyboard | FF02 | 10 |
| `USB\VID_05AF&PID_766B` | SunrexUSBKeyboard | FF02 | 11 |
| `USB\VID_05AF&PID_766C` | SunrexUSBKeyboard | FF02 | 12 |
| `USB\VID_05AF&PID_766E` | SunrexUSBKeyboard | FF02 | 13 |
| `USB\VID_05AF&PID_666A` | SunrexUSBKeyboard | FF02 | 15 |
| `USB\VID_05AF&PID_666B` | SunrexUSBKeyboard | FF02 | 16 |
| `USB\VID_05AF&PID_666C` | SunrexUSBKeyboard | FF02 | 17 |
| `USB\VID_05AF&PID_666D` | SunrexUSBKeyboard | FF02 | 18 |
| `USB\VID_05AF&PID_666E` | SunrexUSBKeyboard | FF02 | 19 |
| `USB\VID_05AF&PID_866A` | SunrexUSBKeyboard | FF02 | 20 |
| `USB\VID_05AF&PID_866B` | SunrexUSBKeyboard | FF02 | 21 |
| `USB\VID_05AF&PID_866C` | SunrexUSBKeyboard | FF02 | 22 |
| `USB\VID_05AF&PID_866D` | SunrexUSBKeyboard | FF02 | 23 |
| `USB\VID_05AF&PID_866E` | SunrexUSBKeyboard | FF02 | 24 |
| `USB\VID_05AF&PID_667A` | SunrexUSBKeyboard | FF02 | 26 |
| `USB\VID_05AF&PID_667B` | SunrexUSBKeyboard | FF02 | 27 |
| `USB\VID_05AF&PID_667C` | SunrexUSBKeyboard | FF02 | 28 |
| `USB\VID_05AF&PID_667D` | SunrexUSBKeyboard | FF02 | 29 |
| `USB\VID_05AF&PID_667E` | SunrexUSBKeyboard | FF02 | 30 |
| `USB\VID_05AF&PID_867A` | SunrexUSBKeyboard | FF02 | 31 |
| `USB\VID_05AF&PID_867B` | SunrexUSBKeyboard | FF02 | 32 |
| `USB\VID_05AF&PID_867C` | SunrexUSBKeyboard | FF02 | 33 |
| `USB\VID_05AF&PID_867D` | SunrexUSBKeyboard | FF02 | 34 |
| `USB\VID_05AF&PID_867E` | SunrexUSBKeyboard | FF02 | 35 |
| `USB\VID_05AF&PID_767A` | SunrexUSBKeyboard | FF02 | 36 |
| `USB\VID_05AF&PID_767B` | SunrexUSBKeyboard | FF02 | 37 |
| `USB\VID_05AF&PID_767C` | SunrexUSBKeyboard | FF02 | 38 |
| `USB\VID_05AF&PID_767D` | SunrexUSBKeyboard | FF02 | 39 |
| `USB\VID_05AF&PID_767E` | SunrexUSBKeyboard | FF02 | 40 |
| `USB\VID_0D62&PID_BA51` | DarfonUSBController | FF01 | 42 |
| `USB\VID_0D62&PID_A00A` | DarfonUSBController | FF01 | 44 |
| `USB\VID_0D62&PID_A01A` | DarfonUSBController | FF01 | 45 |
| `USB\VID_0D62&PID_A20A` | DarfonUSBController | FF01 | 46 |
| `USB\VID_0D62&PID_A21A` | DarfonUSBController | FF01 | 47 | Uygulama tarafında `getKeyboard_PID_VID` (native,
`SELECT * FROM Win32_Keyboard` + `DeviceID`) hangi klavye olduğunu belirler; `IsXSense5_0_KbDevice()` bu bilgiyi
`Lighting.keyboard_device` ile karşılaştırır (`Helios_*`, `Triton_*` sabitleri) [G].

### 3.5 Bu makine: uçtan uca örnek

| Katman | Girdi | Sonuç |
|---|---|---|
| 1 | `SystemProductName = "Nitro AN16-41"` | listede → uygulama açılır |
| 2 | `Models/Nitro AN16-41/Settings.json` | klavye ışığı açık, mod tuşu açık, DP full |
| 3 | `Model = "Nitro AN16-41"` → `Nitro AN16-41.ini` | 4 GPU SUBSYS, Extreme +50 / Turbo +100 MHz |
| 4 | `Win32_Keyboard.DeviceID` | klavye denetleyicisi (Chicony/Sunrex/Darfon/EC) |

`ProfilePool/config.json` içinde kullanıcının gerçek senaryoları [G]:
`Daily Use` (opMode 1 = DEFAULT), `Gaming` (opMode 4 = EXTREME, audioMode 5 = SHOOTER),
`Quiet Occasion` (opMode 0 = QUIET), `Oyun` (opMode 1); hepsinde `fanControl.mode = 0` (Auto),
`EnableEco = false`, `dcMode = 1`. Bu, senaryo profilinin **mod + fan + ses + aydınlatma** dörtlüsünü birlikte
sakladığını gösterir.

---

## 4. Mod ve profil semantiği

### 4.1 Üç çelişkili enum [G]

| Enum (main.js) | Değerler |
|---|---|
| `OPERATING_MODE` (≈30.203) | `QUIET=0, DEFAULT=1, EXTREME=4, TURBO=5, ECO=6` |
| `COVERT_SYSTEM_USAGE_MODE` (≈41.207) | `QUIET=5, DEFAULT=1, EXTREME=2, TURBO=3, ECO=6` |
| `SYSTEM_USAGE_MODE` (≈28.641) | `Silent=0, Normal=1, Performance=2, Turbo=3, ECO=4, Quite=5` (yazım hatası kodda) |
| `OVERCLOCKING_MODE` (≈30.368) | `Default=0, Extreme=1, Turbo=2` |
| `FAN_MODE` (≈30.499) | `Auto=0, Max=1, Custom=2` |
| `BATTERY_CHARGE_MODE` | `Optimized=0, Full=1, Adaptive=2` |
| `DTS_SOUND_MODE` | `MUSIC=0, MOVIE=1, VOICE=2, STRATEGY=3, RPG=4, SHOOTER=5, CUSTOM_AUDIO=6, AUTOMATIC=10` |

`OPERATING_MODE` içinde `2` ve `3` **boş**; `COVERT_SYSTEM_USAGE_MODE` aynı modlara farklı sayılar veriyor ve
`EXTREME/TURBO` yer değiştiriyor. Hangisinin donanıma gittiği **bilinmiyor [?]**. PA protokolünde gönderilen alan
`{"mode": <sayı>}` (≈107.197, `__packReq`) — hangi enum'dan beslendiği çağrı yoluna bağlı.

### 4.2 Arayüz adları iç adlarla uyuşmuyor [G]

`shared_assets/i18n/en.json`: `MUI_Operating_Mode_EXTREME` = **"Performance"**, `..._DEFAULT` = **"Balanced"**,
`..._QUIET` = "Quiet", `..._TURBO` = "Turbo", `..._ECO` = "Eco". Yani kullanıcı "Performance" görürken kodda
`EXTREME` çalışıyor. `en.json:758` mod döngüsünü veriyor: **AC takılı: Quiet > Balanced > Performance > Turbo**;
**pilde: Balanced > Eco**. Kilit koşulu `:883/:885` pil ≥ %40 (+AC) [G].

### 4.3 Fan kontrolü [G]

- Mod: `Auto / Max / Custom`. **Özel eğri (sıcaklık→RPM) yok**; `custom_fan_data[]` içinde fan başına tek yüzde
  (`fan_custom_speed`, varsayılan 30) + `fan_custom_min_speed` / `fan_custom_max_speed` sınırları var.
  `en.json` içinde "threshold" anahtarı **0 kez** geçiyor — sıcaklık eşiği kavramı bu sürümde yok.
- Fan adları `CPU`, `GPU`, `GPU2`; `CheckFan()` çift GPU yoksa `GPU2` kaydını eler.
- `PTX17-71` `[FanSupport] CPU=1, GPU=2, System=0` (42 dosyada tek fan bildirimi).
- CoolBoost yalnız Auto modda geçerli (`en.json:260`); DustDefender "3 saatte bir hava akışını ters çevirir" (`:49-51`),
  enum olarak tanımlı ama `main.js` içinde **hiç çağrılmıyor** — tetikleme renderer'da [G].
- `en.json:457/:456/:460`: "Quiet modda fan kontrolü devre dışı", "Eco modda …", "Quiet & Turbo modda …" — üç metin
  birbiriyle çelişiyor (sürüm artığı) [G].

### 4.4 Profil uygulama akışı [G]

`ApplyProfile()` (≈73.574) yalnız `webContents.send("DESKTOP_MSG","APPLY_PROFILE")` yapar — **ana süreç donanıma
dokunmaz**. Gerçek yazma zinciri: `PSSdk.setDeviceData` (≈91.333) → `setData` (≈95.029) → `adapter.setDeviceData`
(≈96.107) → PA soketi `SET_DEVICE_DATA(100)`.

`__packReq` (≈107.197) alan eşlemesi: `OPERATING_MODE|GPU_MODE → {mode:t}`, `SOUND_MODE → {mode, function:"DTS"}`,
boolean alanlar → `{status:t}`. Yetenek sorguları `INITIALIZATION{Function:"SUPPORT_*"}` → dönen `1` ise etkin.

---

## 5. Donanım katmanı

### 5.1 `root\WMI : AcerGamingFunction` — bu makinede 27 metot [G]

| Metot | Parametreler (yön) |
|---|---|
| `SetGamingProfile` / `GetGamingProfile` | `gmInput:UInt64` (in) / `gmOutput:UInt32`, dönüş `gmInput` |
| `SetGamingProfileSetting` / `Get…` | aynı desen |
| `SetGamingFanBehavior` / `GetGamingFanBehavior` | aynı desen |
| `SetGamingFanSpeed` / `GetGamingFanSpeed` | aynı desen |
| `SetGamingFanTable` / `GetGamingFanTable` | `gmInput:UInt64` / `gmOutput:UInt64` |
| `SetGamingMiscSetting` / `GetGamingMiscSetting` | aynı desen |
| `SetGamingLEDBehavior` / `Get…`, `SetGamingLEDColor` / `Get…`, `SetGamingLED` / `Get…` | `UInt64` ya da `UInt8Array` |
| `SetGamingRgbKb` / `GetGamingRgbKb` | `UInt64` |
| `SetGamingKBBacklight` / `GetGamingKBBacklight` | `UInt8Array` + `gmReturn:UInt8` |
| `SetCPUOverclockingProfile(OCProfile:UInt8, OCStructure:UInt8Array, Reserved:UInt8Array, ReturnCode:UInt8)` | tek parametrik imza |
| `GetCPUOverclockingProfile(Reserved, OCStructure, ReturnCode, ReturnOCProfile)` | aynı |

Tüm "gaming" metotları **tek bir `UInt64` paketlenmiş girdi** ve `UInt32` çıktı kullanır. Bu paketin bit düzeni
`AcerHardwareService.exe` içinde kurulur; decompile olmadığı için **bilinmiyor [?]**. Servis binary'sinde ikinci
kuşak metotlar da var (`Get/SetGamingFanGroupBehavior`, `…FanGroupSpeed`, `Get/SetGamingProfileConfiguration`,
`GetGamingSystemInformation`, `Get/SetGamingMiscSettingBehavior`, `SetGamingLEDBehavior`) ve
`class TsWmiEventSink@treadstone` — "treadstone" platform kod adı [G]. Bunlar **bu makinenin WMI sınıfında yok** [G].

### 5.2 Servis içi mod mantığı (string kanıtı) [G]

`AcerHardwareService.exe`:
`Current OP mode = %d, Enabled = %d, Turbo key = %d` · `Extreme` · `Turbo` · `Quiet` ·
`RAM_Extreme` / `RAM_Quiet` / `RAM_Turbo` · `GPU Normal/Faster/Extreme overclock frequency: %f` ·
`Overclock level flag: %d` · `Need shift overclock freqency: %d kHz` · `Turn_on_off_Turbo_button_LED` ·
`Turbo_Key Triggered.` · `SOFTWARE\OEM\AcerAgentService\Overclock` · `SOFTWARE\OEM\AcerAgentService\FanControl`.
Sızdırılmış PDB yolu:
`C:\Users\Per key\Desktop\AcerAgentService4.1_SourceCode\1.01.2054\predatorsense-v4.1\PredatorSense Service\PredatorSenseService\x64\Release\AcerHardwareService.pdb`.

`AcerAgentService.exe` (PA soketinin sahibi) [G]:
`SUPPORT_OPERATING_MODE(_CAPABILITY)`, `SUPPORT_FAN_CONTROL`, `SUPPORT_GPU_MODE(_CAPABILITY)`, `SUPPORT_LCD_OVERDRIVE`,
`SUPPORT_EC_HID_INFO`, `SUPPORT_AUDIO_MODE`, `SUPPORT_KEYBOARD_INFO`, `SUPPORT_CPU_INFO`, `SUPPORT_GPU_INFO`,
`SUPPORT_CUSTOM_BOOT_LOGO`, `SUPPORT_ADAPTOR_TYPE`, `SUPPORT_OEM_DEFAULT_LIGHTING_EFFECT`,
`GET_MONITOR_DATA`, `GET_CONNECTED_DEVICE`, `SET_DEVICE_DATA`, `OPERATING_MODE`, `FAN_CONTROL`, `GPU_MODE`,
`LIGHTING`, `LIGHTING_SYNC`, `SOUND_MODE`, `BATTERY_BOOST`, `LCD_OVERDRIVE`, `OVERCLOCKING`, `AC_STATUS`,
`PRESS_TURBO_BUTTON`, `KEYBOARD_BACKLIGHT_30_SEC_EVENT`, `PSSocket::Get_Fan_Amount/Get_Fan_Mode/Get_CPU_FanSpeed`,
`INI FAN CPU:%d GPU: %d SYS: %d ini:%d`, `CurrentFanMode`, `SupportGPUFan2`, `EC_HID_OC_Capability`, `EC_HID_Version`.
`INI FAN … ini:%d` string'i, fan sayısının `.ini` dosyasından geldiğinin doğrudan kanıtıdır [G].

### 5.3 Native eklenti (`xsense_native.node`)

**38 N-API export'u** [G]: `initLogSystem, setLogEnable, setLogLevel, ndLog, getKeyPressed, getRegistryValue,
setRegistryValue, getRegistryUInt32, RegistryPathIsExist, shellExecuteFromExplorer, getActiveProcess, getAllProcess,
getAllInstalledApps, getUserFileInfo, getAppIconDataUri, getRunningApps, shellExecute, startWhisperMonitor,
setWhisperMode, messageBox, setupMainWindow, minimizeMainWindow, GetDisplayMaxResolution, GetBrightness, SetBrightness,
IsRpdbqDigitalMusicExist, IsLogoDigitalMusicExist, SetInteractiveLighting, SetInteractiveBrightness,
SetLogoDigitalMusic, SetLogoDigitalBrightness, getUserDefaultLCID, getCurrentLocation, getDisplayLanguage,
isMobilePlatform, getKeyboard_PID_VID, getForegrundWindow, getWMIValue`.

- **Fan/güç/RGB export'u yok** — bu işler servis katmanında [G]. Eklenti yalnız `getWMIValue` ile `ROOT\CIMV2`
  sorguları yapar (`SELECT * FROM %s`, `Win32_Keyboard` → `DeviceID`); `AcerGamingFunction` string'i **geçmiyor** [G].
- Parlaklık `\\.\LCD` aygıtına `GENERIC_READ|WRITE`, `OPEN_EXISTING` ile açılıp 3 IOCTL ile yapılıyor [G]:
  `0x00230494` (oku/yaz), `0x00230498` (oku), `0x0023049C` (3 baytlık yazma). IOCTL semantiği **bilinmiyor [?]**.
- NVIDIA WhisperMode 2.0: `nvapi64.dll` dinamik yüklenip `NvAPI_NvToppsJpacSetControl` ile mod (`Quiet`/`Balanced`/
  `Quieter`), `minFps`, `splLimit` ayarlanıyor; `startWhisperMonitor` / `setWhisperMode` [G].
- Klavye tuş durumu `GetAsyncKeyState` ile **anket** ediliyor; `SetWindowsHookEx` yok [G].
- Sertleştirme: ASLR/DEP/HighEntropy açık; **CFG linker beyanında işaretli ama loader'da etkisiz**
  (`guard_cf_function_count: 0`, `guard_flags.raw = 256`) [G]. Manifest `asInvoker`.

### 5.4 Klavye RGB modeli [G]

`keyboardLEDs.ts`: `CreateLEDs(n)` n adet LED üretir; renderer'da per-key boyama döngüsü **132** üzerinden gider
(`main.d3f3d715308855c4.js`, `onSetKeyColor`: `for(var s=0;s<132;s++)`). `KEYBOARD_3ZONES` = 3,
`4ZONES` = 4, `LIGHTBAR_3LEDs` = 3, varsayılan renk `#ffa000`.
`LIGHTING_DEVICE`: `GLOBAL, KEYBOARD, LIGHTBAR, LIGHTBAR_REAR, LOGO, KEYBOAR_LOGO, COVER_LOGO, MAG_KEY`.
`SupportedEffect` 39 efekt (`STATIC=0 … ZOOM_IN=27`, `MAG_*` 64–74) + 11 `sunrex_*` + 5 `darfon_*`.
`KEYBOARD_LED_TYPE`: `PERKEY/ONE_AREA/THREE_AREA/FOUR_AREA`; `KEYBOARD_BACKLIGHT_COLOR_CONTROL`: `NOT_SUPPORT/
SINGLE_COLOR/RGB`.

---

## 6. Diğer alt sistemler

| Özellik | Kod/veri kanıtı | Durum |
|---|---|---|
| Şarj limiti | `BATTERY_CHARGE_MODE {Optimized=0, Full=1, Adaptive=2}`; `en.json:891-892` Optimized → **%80**; `:64-65` Adaptive (AI) | [G] enum + metin; gerçek yüzde servis tarafında [?] |
| GPU/MUX modu | `UPDATED_DATA.GPU_MODE → {mode:N}`, `SUPPORT_GPU_MODE(_CAPABILITY)`; `en.json:493-496` Auto/**DDS**, Discrete only, **MSHybrid**; `Settings.json "DisplayPort":"full"` | [G] kanal + metin; sayısal değerler [?] |
| LCD Overdrive | `LCD_OVERDRIVE`, `SUPPORT_LCD_OVERDRIVE`, `LCD_Overdrive_support` (servis), `en.json:648` | [G] |
| DTS ses | `DTS_SOUND_MODE` + `SOUND_MODE {mode, function:"DTS"}`; Acer TrueHarmony | [G] |
| Parlaklık | `\\.\LCD` IOCTL + `dxva2` `Get/SetMonitorBrightness` | [G] |
| Sistem izleme | `GET_MONITOR_DATA` → `UPDATE_MONITOR_DATA`; alanlar `CPU_TEMPERATURE, CPU_FANSPEED, GPU1/2_*, SYS1_*, CPU_USAGE …` | [G] |
| Oyun algılama | `win32/Settings.json` (~80 exe) + `appUsageInfo.json` (`usageCount`, `lastUsed`, `invokeCount`); `ChangeProfile()` 3 sn'de bir aktif sürece bakar | [G] |
| Bulut | `https://backend-prd-imub2p4wyq-uc.a.run.app/xsense`; `app-update.yml` → `http://www.ulictek.com:8081/xsense/` | [G] |
| Ağ optimizasyonu | **yok** — QoS/Killer/öncelik anahtarı bulunamadı, sadece kısayol listesinde Killer Control Center | [G] negatif |

---

## 7. Bulgular — riskler, tutarsızlıklar, kalite

### 7.1 Güvenlik (bu makinede gözlenen yapılandırma)

1. **Koşulsuz zayıflatılmış Chromium** [G]: `main.ts` içinde `remote-debugging-port=9993`, `no-sandbox`,
   `ignore-certificate-errors` ve `NODE_TLS_REJECT_UNAUTHORIZED="0"`. Uygulama mağaza paketi olarak yayınlanıyor.
2. **Kimlik doğrulamasız yerel RPC** [G/Ç]: MQTT broker `wss://localhost:15150/mqtt` üzerinde `ddsc` yüzeyini
   (`admin, info, util, scenario, appCenter, logIt, pssdk, overlay`) yayınlıyor; `ipcMain.on("call"|"registAsyncCall")`
   prototipteki metotları beyaz liste olmadan çağrılabilir kılıyor. Broker'da kimlik doğrulama kodu görülmedi.
3. **Sabit AES anahtarı** [G]: `admin.ts` içinde `9vApxLk5G3PAsJrM` / IV `FnJL7EDzjqWjcaY9` (AES-128-CBC) —
   aynı yüzeyden `getEncode/getDecode` erişilebilir.
4. **Genel amaçlı native yüzey** [G]: `getRegistryValue/setRegistryValue` (herhangi anahtar), `shellExecute`,
   `shellExecuteFromExplorer`, `createProcess`, `messageBox` JS'ten çağrılabilir; girdi doğrulaması doğrulanmadı [?].
5. **`\\.\LCD` üzerinden 3 az belgelenmiş IOCTL** ve `GetAsyncKeyState` ile tuş anketi [G].

### 7.2 Veri tutarsızlıkları

- `PH315-55.ini` ile `PH315-55s.ini` **md5 birebir aynı**; `PTN16-51.ini` ile `T7001.ini` de öyle [G].
- `AN515-58.ini:69,76,83` ve `AN517-55.ini:61,68,75` bölüm adlarında fazladan `_` (`DEV_25AD_&SUBSYS`) → o GPU
  blokları `GPUName%d` ile eşleşmiyor [G]. Yeni pakette `PHN16-71` `Count=3 → 5` düzeltilmiş, diğerleri kalmış [G].
- `AN515-58` içinde bir GPU'nun SUBSYS'i (`16461025`) diğer dokuzundan farklı [G].
- `en.json:45` `MUI_AcerAdaptiveCharging_Intro` = **"Lorem ipsum dolor sit amet…"** — üretim sözlüğünde yer tutucu [G].
- `SYSTEM_USAGE_MODE.Quite` yazım hatası; aynı kavram için 3 farklı enum; `EXTREME`/`TURBO` iki enum'da yer değiştiriyor [G].
- Türkçe yerelleştirme **tam** (1.347/1.401 anahtar; 27 dil içinde en yükseklerden), 54 anahtar eksik [G].

### 7.3 Tasarım gözlemleri [Ç]

- Sınıflandırma dört katmanda tekrarlanıyor ve katmanlar arasında tutarlılık denetimi yok; allowlist'te olup
  servis profilinde olmayan model (eski pakette 10 model) veya tersi (12 model) sessizce yanlış davranışa yol açar.
- Model kapısı **alt-dize** eşleşmesi olduğu için `AN16-4` gibi eksik/hatalı SMBIOS değerleri de geçer.
- `--dev` ve `skipCheck` bayrakları bütün model ve MSI denetimini atlıyor — test için makul, ama tüketici ikilisinde
  de mevcut.
- Servis profillerinde OC/fan/PL bilgisi model başına **elle yazılmış `.ini`** dosyalarında; hiçbir doğrulama
  (şema, `Count` denetimi) yok.

---

## 8. Bilinmeyenler (doğrulanmamış)

1. `AcerGamingFunction` `gmInput:UInt64` paketinin **bit düzeni** ve `SetGamingFanTable` çerçevesi — decompile gerekir.
2. EC register ofsetleri ve `\\.\LCD` IOCTL'lerinin (`0x230494/498/49C`) sürücü tarafı semantiği.
3. PL1/PL2/TGP/watt değerlerinin nerede tutulduğu (JS'te yok; servis içinde).
4. `COVERT_SYSTEM_USAGE_MODE` ile `OPERATING_MODE` arasındaki farkın donanımdaki karşılığı.
5. `Balanced` anahtarının hangi bileşen tarafından okunduğu (servis stringlerinde yok).
6. GPU/MUX modunun sayısal değerleri ve `DDS`/`MSHybrid` eşlemesi.
7. ADES (`51779`) protokolünün ayrıntısı — bu makinede servis durmuş, gözlem yapılamadı.
8. PA çerçeve şifrelemesi/anahtar kaynağı (soket ikili protokol; alan şeması kısmen string'lerden).

Bu maddelerin hiçbiri bu raporda iddia olarak kullanılmadı; hepsi "bilinmeyen" olarak bırakıldı.

---

## 9. Kanıt dizini ve yeniden üretme

İnceleme sırasında üretilen çalışma dosyaları (repo dışında, `%TEMP%\rea-ns`):

| Yol | İçerik |
|---|---|
| `x\` | ASAR'dan çıkarılmış 6.684 dosya (`main.js`, `dist/widgets/main/*`, `assets/`) |
| `asar-listing.txt` | 8.015 ASAR girdisi (boyut + packed/unpacked) |
| `msi\OEM\NitroSense\Models\` | MSI'dan çıkan 17 model klasörü (`Settings.json`) |
| `hs.txt`, `agent.txt`, `nat.txt` | `AcerHardwareService.exe`, `AcerAgentService.exe`, `xsense_native.node` string dökümleri |
| `notlar-ns-5.0.1327.md`, `ns-5.0.1327-*.md`, `xsense_native-analiz-notlari.md` | Ayrıntılı çalışma notları |
| `gen-ini-table.mjs` | 42 `.ini`'yi ayrıştırıp §3.3.1 tablosunu üreten betik (rapor tablosu bu betiğin çıktısıdır) |

Yeniden üretme (salt okuma):

```bash
# ASAR başlığını oku ve seçili dosyaları çıkar (Node 22+; harici paket gerekmez)
node asarextract.mjs "<app>/resources/app.asar" ./x 4000000

# 42 modelin tablosunu yeniden üret
node gen-ini-table.mjs "C:/Windows/System32/DriverStore/FileRepository/predatorservice.inf_amd64_c634eb8e856fb962"

# MSI içeriğini sisteme kurmadan çıkar
powershell -NoProfile -Command "Start-Process msiexec.exe -ArgumentList '/a','\"<app>\win32\NitroSenseConfig.msi\"','/qn','TARGETDIR=%TEMP%\ns-msi' -Wait"

# WMI yüzeyi (yalnız sınıf tanımı okunur, metot çağrılmaz)
powershell -NoProfile -Command "Get-CimClass -Namespace root\WMI -ClassName AcerGamingFunction | % { $_.CimClassMethods.Name }"
```

---

## 10. NitroLite için sonuçlar (kapsam dışı, bilgi amaçlı)

Bu rapor NitroLite'ta hiçbir değişiklik yapmadı. Ancak bulgular mevcut varsayımları doğrudan etkiliyor:

1. **`docs/NitroSense-inventory-2026-11-25.md` eksik künyeli**: incelediği `predatorservice.inf_amd64_269fd3cb3a95f72c`
   paketi artık **atıl**; makinede çalışan servisler `…c634eb8e856fb962` (2025-08-13, **42 model**) paketinden.
   Yeni paket, allowlist'in **16/16** modelini kapsıyor — "16 modelin profili yok" tespiti geçersiz.
2. Yeni kuşakta mod anahtarı `Balanced`; eski dokümanda adı geçmiyor. Üç kuşak şema birlikte ele alınmalı.
3. Fan sayısı `[FanSupport]` yerine `AcerAgentService.exe` içindeki `INI FAN … ini:%d` yolundan da okunuyor;
   `PTX17-71` tek örnek değil, fan bilgisi `.ini`'de yalnız o modelde **açıkça** yazılı.
4. NitroLite'ın WMI üzerinden konuştuğu `AcerGamingFunction` **hâlâ geçerli**, ama NitroSense 5.x onu doğrudan
   değil `AcerAgentService` (`127.0.0.1:46933`) üzerinden kullanıyor; yeni kuşakta ikinci nesil metotlar da mevcut.
