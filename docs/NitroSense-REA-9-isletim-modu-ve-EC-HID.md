# REA-9: İşletim modu Acer servislerinde nasıl uygulanıyor (statik analiz)

> **Düzeltme (2026-12-24):** Bu belgedeki "EC HID'e mod yazan çerçeve yok" sonucu geçersiz; çerçeve `AcerQAAgent.exe` içinde
> bulundu. Bkz. REA-12, "Düzeltme" bölümü.

Tarih: 2026-12-01. Yöntem: yalnız diskteki dosyalar okundu. Servis, pipe, WMI ve HID'e hiçbir çağrı yapılmadı.
Araç: Ghidra 12.2 headless (`C:\tools\ghidra_12.2_PUBLIC`). REA MCP'nin Ghidra sağlayıcısı bu oturumda ayarlı değildi (`GHIDRA_INSTALL_DIR` yoktu), bu yüzden Ghidra doğrudan, ayrı bir ayar klasörüyle çalıştırıldı.
Çıktılar: `scratchpad/re/out/AcerHardwareService.exe.c`, `AcerAgentService.exe.c`, `*.strings.txt` (tam decompile ve string→xref listesi).
NitroSense ön yüzü: `app.asar` içinden okundu (çıkarılmadı), `dist/main/main.js` ve `dist/widgets/main/main.d3f3d715308855c4.js`.

## 1. Kurulu binary'ler [Kesin]

Etkin sürüm, `sc qc AASSvc` ile bulunan klasördekidir: `...\FileRepository\predatorservice.inf_amd64_c634eb8e856fb962\`

| Dosya | FileVersion | Boyut | SHA-256 |
|---|---|---|---|
| AcerHardwareService.exe | 1.2.2108.1 | 283.944 | b8b7d609…74b0b4 |
| AcerAgentService.exe | 1.2.2108.1 | 758.576 | — |
| AcerCentralService.exe (AASSvc) | 1.2.2108.0 | 327.472 | — |
| AcerLightingService.exe | 1.0.1050.7 | 261.936 | — |

Diskte eski bir paket de duruyor (`..._269fd3cb3a95f72c`, 1.1.0.2054, 2023). Etkin değil.
NitroSense: MSIX `ULICTekInc.NitroSenseforNotebook_5.0.1327.0`.
Kayıt değerleri (`HKLM\SOFTWARE\OEM\AcerAgentService`): `Model_Name_1st = Nitro AN16-41` (AN16-61 değil), `Operation_Mode_Support=1`, `EC_HID_Support=0`, `LightSetting\KeyBoardArea=4`, `Overclock\GPU_OC_Support=1`. Servis logları kapalı (`ProgramData\OEM\AcerAgentService\Log` yok).

## 2. Hardware service, `set_operation_mode` (FUN_14000dd90) [Kesin]

Komut tablosu (FUN_… satır 3100–3170): `0x13 → GetOperationModeCapbility (14000da90)`, `0x14 → GetOperationMode (14000dc10)`, `0x15 → SetOperationMode (14000dd90)`, `0x18 → WMISetGamingProfileConfiguration`, `0x1A/0x1B → WMISet/GetGamingMiscSetting` (genel).

```c
if (*(uint*)(payload + off - 4) < 5) mode = *(uint*)(payload + off);   // uzunluk ≤4 ise değeri al, yoksa 0
uVar6 = (ulonglong)mode << 8 | 0xb;
FUN_140022390(uVar6, &out);   // ROOT\WMI AcerGamingFunction.SetGamingMiscSetting(gmInput = uVar6), sonra Sleep(30)
// out = WMI'nin döndürdüğü uint32; WMI çağrısı başarısızsa 0xFFFFFFFF
oc = (mode==0||mode==6) ? 0 : mode==4 ? 2 : mode==5 ? 3 : 1;
FUN_14000e010(oc);            // gpu_set_oc_level → NVAPI GPU OC (yalnız GPU_OC_Support ve NVIDIA GPU varsa)
reply(1 alan, 4 bayt = out)
```

- Değer doğrudan firmware'e gidiyor: `SetGamingMiscSetting`, alt fonksiyon 0x0B, mod 8. bitten başlayarak.
- Servis değeri **doğrulamıyor**: her değer firmware'e iletiliyor. Kabul ya da red kararını firmware, `out` değeriyle veriyor.
- Tek yan etki GPU overclock seviyesi. Model ini'sine göre (AN16-41.ini: Extreme=+50, Turbo=+100 MHz) Performance ve Turbo'da GPU OC açılıyor. NitroLite aynı işleyiciden geçtiği için bunu zaten alıyor.
- `NV_WhisperMode20_Support` okunuyor ama sonuç kullanılmıyor.

Çerçeve biçimi (agent FUN_14005a1c0): `u16 komut | u8 alan_sayısı | {u32 uzunluk | veri}…`. NitroLite'ın `15 00 01 04 00 00 00 <int32 LE>` çerçevesi agent'ınkiyle **bayt bayt aynı** [Kesin].

## 3. `get_operation_mode` (FUN_14000dc10) neyi okuyor [Kesin]

`FUN_140022550(0xb, &out)` = `GetGamingMiscSetting(0x0B)` → 8 baytlık ham değer döndürülüyor. Bellekte ya da kayıt defterinde önbellek yok. Değer firmware'den okunuyor. Agent'ın GET'i de (FUN_140019cc0 → pipe 0x14) aynı yere gidiyor, o da önbellek tutmuyor.
**H1 çürütüldü:** set değeri firmware'e yazıyor, get firmware'den okuyor. Set sonrası okunan değerin yeni mod olması, firmware'in değeri kabul ettiğini gösteriyor.

## 4. AcerAgentService'te "OPERATING_MODE" set isteği (FUN_14002b290, ~satır 30386–30740) [Kesin]

Sıra:
1. JSON'dan `mode` tamsayısı okunuyor. Dönüşüm yok: `convertModeValue` (FUN_14003f080) yalnız aydınlatma **efekt adlarını** sayıya çeviriyor, işletim modlarıyla ilgisi yok.
2. `KeyBoardArea == 0` ise (per-key klavye): AcerLightingService'e `SetDeviceLightingMode(0, effect "OPERATING_MODE", renk[mode], 0, hız 0x32, 0)` gönderiliyor, ardından `Sleep(30)`.
3. `EC_HID_Support == 1` ise: KeyBoardHID'e göre aynı flaş yapılıp istek bitiriliyor. Bu dalda **pipe'a set gönderilmiyor**.
4. Değilse `Set_Operating_Mode` → pipe komutu 0x15 (FUN_140019aa0). Başka bir şey yok: `WMISetGamingProfileConfiguration` ya da fan tablosu gönderilmiyor.

Renk tablosu (mode indeksli, satır 30465–30495): `0 #FFFFFF, 1 #00AEC7, 2 #00AEC7, 3 #00AEC7, 4 #2E09C7, 5 #C700FF, 6 #10DC00`. BGR okunursa: beyaz, turuncu (C7,AE,00), turuncu, turuncu, kırmızı (C7,09,2E), mor (FF,00,C7), yeşil. Bu, kullanıcının gözlemiyle birebir aynı [Güçlü çıkarım: kodlama BGR].
NitroSense mod enum'u (main.js): `QUIET=0, DEFAULT=1, EXTREME=4, TURBO=5, ECO=6`. NitroLite'ınkiyle aynı. **H2 çürütüldü.**

## 5. Klavye flaşı ve renk

- Bu makinede `KeyBoardArea=4` ve `EC_HID_Support=0`. Bu yüzden agent'ın flaş dalları **çalışmıyor** [Kesin, koddan ve kayıt değerinden]. NitroSense ön yüzünde de flaş kodu yok (asar taraması: "Blink/flash/00AEC7" yalnız CSS'te geçiyor) [Güçlü çıkarım].
- Buradan çıkan sonuç: 4 bölgeli EC klavyede flaşı firmware ya da EC kendisi, `SetGamingMiscSetting(0x0B)` ile yapıyor [Tahmin].
- NitroLite ve NitroSense firmware'e aynı baytları gönderdiği halde NitroLite'ta flaşın hep turuncu olması statik olarak açıklanamadı [Tahmin]. Olası açıklamalar: (a) NitroLite'tan sonra mod 1 olarak bir kez daha yazılıyor (NitroSense'in senaryo mantığı ya da NitroLite'ın kendi akışı); (b) EC, flaş rengini ayrı bir durumdan alıyor. Çalışma zamanı gözlemi gerekiyor.
- **H3 çürütüldü:** EC HID yolu yalnız `EC_HID_Support=1` olan makinelerde kullanılıyor. Bu makinede değer 0.

## 6. NitroSense neden hâlâ Balanced gösteriyor [Kesin]

Widget kodu: `get currentMode(){ return IsDC ? CurrentProfile.dcMode : IsLockStauts ? dataModel.operatingMode.getData() : CurrentProfile.opMode }`.
AC'de ve kilit yokken UI **senaryo profilindeki** modu gösteriyor, firmware'i değil. `C:\ProgramData\OEM\NitroSense\ProfilePool\config.json`: `Scenario.active=0` ("Daily Use"), `opMode=1`.
Hardware service mod değişince yalnız firmware APGeEvent tip 7 (Turbo/mod tuşu) için agent'a `kAgtTurboKeyPressed` → `PRESS_TURBO_BUTTON` bildirimi gönderiyor. WMI ile yapılan değişiklik için bildirim yok.
Risk: NitroSense, AC/DC değişimi ve kilitlerde (`ACLock`/`LockMode(..., CurrentProfile.opMode)`) profil modunu yeniden uygulayabilir ve NitroLite'ın modunu ezebilir [Güçlü çıkarım].

## 7. NitroLite için yol

- Pipe 0x15 zaten agent'ın kendi yaptığıyla aynı: mod tam uygulanıyor (firmware ve GPU OC). Taklit edilecek ek bir komut dizisi yok [Kesin].
- Şifreli agent kanalına gerek yok. Agent yolu bu makinede pipe'a fazladan hiçbir şey eklemiyor.
- NitroSense UI'yi senkron tutmanın tek statik yolu `ProfilePool\config.json` içindeki aktif profilin `opMode`/`LastOpMode` alanlarını yazmak. Bu, başka bir uygulamanın dosyasına yazmak demek ve önerilmez.

### Önerilen değişiklik
1. Çerçeve ve değerler aynen kalsın: set `15 00 01 04 00 00 00 <int32 mode>`, mode ∈ {0,1,4,5,6}; get `14 00 00` → `(raw>>8)&0xFF`. Başarı ölçütü: set yanıtındaki uint32 = 0 ve read-back = mode.
2. "Applied" mantığı doğru. Ek olarak: raw değerin düşük baytı (status) 0 değilse okuma geçersiz sayılmalı (hardware FUN_140015f90 da böyle yapıyor).
3. UI ve log metni: "NitroSense kendi profil modunu gösterir; firmware modu değişti" notu eklenebilir. NitroSense config.json'a yazılmasın.
4. Kalıcılık için: AC/DC değişiminden sonra modu yeniden okuyup gerekirse yeniden uygulamak (NitroSense'in ezmesine karşı).
Riskler: Performance/Turbo GPU OC'yi açar (hardware service'in bilinçli davranışı). NitroSense açıkken iki uygulama birbirini ezebilir. Turuncu flaşın kaynağı çözülmedi, gerçek donanımda gözlem gerekiyor (R3).

---

# REA-9 ek: EC HID mod yolu

Kapsam: ana rapordaki ikililer (predatorservice 1.2.2108.1), eski paket 1.1.0.2054 (`..._269fd3cb3a95f72c`), sysmonitorservice 1.0.1019.0 (`AcerSysHardwareService`, `AcerSysMonitorService`), `AcerLightingService` 1.0.1050.7 ve `AcerECKeyboardController.dll`.
Hepsi Ghidra 12.2 headless ile decompile edildi (`scratchpad/re/out/`, `scratchpad/re/out2/`). Yalnız statik okuma yapıldı.
**Önemli sınır:** Bunlar AN16-41'deki dosyalar. AN16-61'de kurulu servis sürümü bilinmiyor. Aşağıdaki "AN16-61" çıkarımları, o makinede aynı sürümün kurulu olduğu varsayımına dayanıyor.

## E1. Agent'ta `EC_HID_Support==1` dalı (FUN_14002b290, satır ~30530–30700) [Kesin]

1. `HKLM\...\LightSetting\KeyBoardHID` okunuyor. Değer yoksa lighting servisinden cihaz listesi isteniyor; `deviceName` içinde "AcerHID" geçiyorsa `KeyBoardHID=1` yazılıyor.
2. `KeyBoardHID==1` ise aynı renk tablosuyla (`renk[mode]`) lighting servisine `SetDeviceLightingMode(0, effect "OPERATING_MODE"(0x22), renk, 0, hız 100, 0)` gönderiliyor (FUN_14001c5f0).
3. Yanıt `result 0`, ardından `return`. **Pipe 0x15, WMI ve EC HID'e mod yazılmıyor.** Bu dalda ne agent ne başka bir servis modu ayarlıyor.

Aynı bayrakla diğer istekler de kısa devre yapıyor: `SUPPORT_OPERATING_MODE`, `SUPPORT_OPERATING_MODE_CAPABILITY`, GET `OPERATING_MODE` ve `OVERCLOCKING` hepsi `result "5"` döndürüyor (DAT_14008af00 = "5"). NitroSense'in RETURN_CODE enum'unda 5 yok; anlamı "desteklenmiyor" [Güçlü çıkarım].
Mod değeri dönüştürülmüyor. Değer yalnız renk tablosunda indeks olarak kullanılıyor [Kesin].

### "Flaş" aslında mod komutu mu? Hayır [Güçlü çıkarım]
Zincir şöyle: lighting servisi `AcerLightingSvc_set_devicemode` (FUN_14001a300) → cihaz 0 ve efekt 0x22 için `OpenRGBClient::OpenRGBSetOperatingMode` (FUN_140015980) → "AcerUSB"/"AcerHID" adlı OpenRGB cihazları → `AcerHIDKeyboardController::SetMode` (DLL FUN_180008370) → `LightingHID` alan tabanlı klavye ışık raporu (FUN_180012900: alanlar 0xA4/0x41 mod, 0x43, 0x42 …).
Bu bir ışık efekti. EC HID koleksiyonuna (0x174B, report 0xA0) gitmiyor. Fonksiyondaki "OperatingMode" adı efekt 0x22'nin adı.

## E2. Bu ikililerde EC HID ile mod yazan kod yok [Kesin, kapsanan dosyalar için]

`EcHID::SetDeviceStatus` çağrıları:
- AcerHardwareService FUN_14001d8f0: tek çağıran `kSvcCmdHIDSetKBBLoff30sControl` (FUN_140010d40), yani klavye ışığının 30 saniyede kapanması.
- AcerLightingService FUN_140021cb0: tek kullanım "Update keyboard backlight 30s counter".
- AcerSysHardwareService FUN_14001b670: tek çağıran `kSvcCmdHIDSetDFRMode` (değer 1/2).
- `SetOCProfile` ya da benzeri bir fonksiyon hiçbir ikilide yok. `kSvcCmdSetOperationMode` (0x15) işleyicisi `EC_HID_Support` değerine bakmıyor; her durumda `SetGamingMiscSetting((mode<<8)|0x0B)` çağırıyor.

### EC HID çerçeveleri (AcerHardwareService) [Kesin]
Gönderim (`TsHID::SetHIDFeature`, FUN_14001adc0): `buf[0] = 0xA0` (report ID), `buf[1..] = 63 bayt payload`. Ardından `HidD_SetFeature`, ~20 ms bekleme ve `HidD_GetFeature(0xA0)`.

| İşlem | Payload (0'dan) | Yanıt kontrolü |
|---|---|---|
| GetDataVersion (FUN_14001c2c0) | `00 A0 00 00 00 …` | [0..1]=`00 E0`, [2..3]=0; sürüm = u16 [4..5]; u16 [6..7] 0xFFFF değilse ve [4]==0 ise sürüm [6..7]'den alınıyor |
| GetOCProfile (FUN_14001cd20) | `00 A0 02 00 02 00 00 00` | [0..1]=`00 E0`, [2..3]=2; [5]=bayt, [6..7], [8..15] u16'lar, [16..] baytlar |
| GetDeviceStatus (FUN_14001d290) | `00 A0 0A 00 02 02 00 00` | [0..1]=`00 E0`, [2..3]=10, [5]=2; değerler [6..7] ve [8..9] |
| SetDeviceStatus (FUN_14001d8f0) | `00 A0 0A 00 01 02 01 00 <u16 a> <u16 b>` | [0..1]=`00 E0`, [2..3]=10, [5]=2 |

- Komut kodu [2..3] u16: 0 = sürüm, 2 = OC profili, 10 = cihaz durumu.
- [4]: 1 = set, 2 = get.
- [5]: cihaz indeksi. Kodda yalnız **2** (klavye arka ışığı) var.
- Set için [6..7] = 1, a = parlaklık, b = süre (varsayılanlar 100 ve 30).

## E3. Mutex, sürüm el sıkışması ve cihaz bulma [Kesin]

- Cihaz (FUN_14001b9f0): lambda_1 `VID==0x1025 && PID==0x174B` (PID ikilide sabit). lambda_2 (FUN_14001dff0) `caps.UsagePage==0xFF05 && caps.Usage==0x0001`.
  **Düzeltme:** REA-4'teki "UsagePage 0x0001 / Usage 0xFF05" ifadesi ters. Doğrusu UsagePage 0xFF05, Usage 0x0001.
- Mutex (FUN_14001bdb0): `Global\ECHIDFeatureVID_%04X&PID_%04X`, NULL DACL ile oluşturuluyor. Kilit (FUN_14001c120) `WaitForSingleObject(…, 1000 ms)`. Set→Get turunun tamamında tutuluyor ve sonra `ReleaseMutex`.
- Sürüm: her EC işleminden önce `_DAT_14003e210 == 0xFFFF` ise GetDataVersion çalışıyor. Başarısız olursa işlem yapılmıyor.

## E4. EC HID makinesinde mod okuma

- Agent GET `OPERATING_MODE` → `result 5`, yani mod okunmuyor [Kesin].
- Pipe 0x14 hâlâ `GetGamingMiscSetting(0x0B)` okuyor [Kesin]. Firmware bu değeri yalnız saklayıp yankılıyor olabilir; bu, "kabul edildi ama yok sayıldı" gözlemiyle uyumlu [Tahmin].
- EC tarafında modu gösterebilecek tek okuma GetOCProfile (cmd 2), muhtemelen bayt [5] [Tahmin]. Hiçbir ikili bunu mod olarak kullanmıyor; yalnız destek tespiti için çağrılıyor.

## E5. `EC_HID_Support` kaynağı [Kesin]

AcerHardwareService `check_EC_HID_support` (FUN_140011900):
- GetDataVersion → `EC_HID_Version`
- GetSystemStatus(4) → `EC_HID_OC_Capability`
- GetOCProfile başarılıysa → `EC_HID_Support=1`, değilse 0

Hepsi `HKLM\SOFTWARE\OEM\AcerAgentService` altına yazılıyor. Kaynak SMBIOS değil, canlı EC HID yoklaması.

NitroLite'ın salt okuma tespiti:
- (a) Bu kayıt değerini okumak. HID G/Ç gerektirmez.
- (b) SetupAPI ile VID 0x1025, PID 0x174B, UsagePage 0xFF05, Usage 0x0001 olan koleksiyonu listelemek (yalnız attributes/caps, feature raporu göndermeden).

EC HID makinesinde hardware service "EC HID transition mode ignore sense key action" diyerek mod tuşu ham girdisini yok sayıyor (FUN_1400172a0). Bu, mod tuşunun EC tarafından doğrudan işlendiğini düşündürüyor [Güçlü çıkarım].

## E6. Diğer sürümler

- 1.1.0.2054 agent ve hardware: EC HID kodu hiç yok. Mod yolu yalnız `KeyBoardArea` flaşı + pipe 0x15 → `SetGamingMiscSetting((mode<<8)|0xB)` [Kesin].
- AcerSysHardwareService 1.0.1019.0: mod set yok, EC HID'den yalnız DFR, sağlık ve AC/PD okumaları [Kesin].
- AN16-61'deki gerçek sürüm bilinmiyor. Daha yeni bir paket EC HID ile mod set ekliyor olabilir [Tahmin, doğrulanamadı].

## E7. NitroLite için öneri ve risk değerlendirmesi

1. **EC HID ile mod yazma uygulanmasın.** Diskteki hiçbir Acer ikilisinde EC HID'e mod yazan bir çerçeve yok. Tek bilinen set çerçevesi cihaz 2'ye (klavye ışığı) gidiyor. Komut kodu ya da cihaz indeksi tahmin etmek EC'de tanımsız davranışa yol açabilir: fan/güç durumu, klavye kilitlenmesi, EC donması, en kötü durumda kalıcı EC ayarı. Kabul edilemez risk.
2. Tespit: `EC_HID_Support==1` (kayıt değeri; yoksa HID listeleme) ise pipe 0x15 set sonrası okunan değer "uygulandı" kanıtı **sayılmasın**. NitroLite durumu "yazıldı, firmware etkisi doğrulanamadı" diye raporlasın ve UI bunu açıkça göstersin.
3. AN16-61 kullanıcısından istenecek salt okuma veriler: `sc qc AASSvc`, o klasördeki AcerAgentService/AcerHardwareService FileVersion, `HKLM\SOFTWARE\OEM\AcerAgentService` değerleri (`EC_HID_Support`, `EC_HID_Version`, `EC_HID_OC_Capability`, `LightSetting\KeyBoardHID`). Sürüm 1.2.2108.1 ise NitroSense'in de bu makinede firmware modunu değiştirmediği (yalnız flaş ve profil gösterimi yaptığı) neredeyse kesinleşir. Bu, "26 WMI seçicinin hiçbiri değişmedi" gözlemiyle uyumlu.
4. Sürüm daha yeniyse o ikililer kullanıcıdan alınıp aynı yöntemle incelenmeli. Ancak ondan sonra bir EC çerçevesi düşünülebilir.
5. İsteğe bağlı, düşük riskli okuma (yalnız kullanıcı onayı ve R3 süreciyle): mutex `Global\ECHIDFeatureVID_1025&PID_174B` altında GetDataVersion `A0 | 00 A0 00 00 …` ve GetOCProfile `A0 | 00 A0 02 00 02 00 00 00`. NitroSense ile mod değiştirmeden önce ve sonra [5] baytı karşılaştırılır. Bu bile feature raporu göndermek demek; Acer servisleri çalışırken mutex'siz yapılmamalı.
