# REA-12 — AN16-61 (EC HID) işletim modu: NitroSense'in gönderdiği gerçek çerçeve

**Tarih:** 2026-12-05 · **Kaynak:** NitroSense 5.2.84 (AN16-61 paketi), Ghidra 12.2 decompile
**Önceki:** [REA-10](NitroSense-REA-10-AN16-61-EC-HID-mod.md) ("mod yazan yol yok" sonucu bu raporla **düzeltildi**)

## Tetikleyici
#3 kullanıcısının `nvidia-smi -q -d POWER` ölçümü (2026-12-05): Balanced 85 W; Turbo tuşla 115 W, NitroSense ile 115 W,
NitroLite ile 85 W. Yani AN16-61'de modu değiştiren bir yazılım yolu var ve NitroLite onu kullanmıyor.

## Zincir (statik olarak adım adım doğrulandı)
1. **AcerAgentService 5.2.84**, `SET OPERATING_MODE`, `EC_HID_Support==1` ve `KeyBoardHID==1`:
   `FUN_14001c700(devId 0, effect 0x22, color, speed 0, brightness 100, direction 0)` → `AcerLightingService_NamedPipe`.
   Renk tablosu moda göre indekslenir: 0 `#FFFFFF`, 1–3 `#00AEC7`, 4 `#2E09C7`, 5 `#C700FF`, 6 `#10DC00`.
   Renk dizgesi `"#%02hhX…"` ile bayt bayt okunur: `#00AEC7` → bellek `00 AE C7 00`. (out4, satır ~30620–30830)
2. **AcerLightingService 5.2.84** pipe işleyicisi (`FUN_14001aad0`): rengi aynen geçirir (bayt yeniden birleştirme
   kimlik dönüşümü), `OpenRGBSetMode(dev 0, value 0x22, color, speed, brightness, direction)` (`FUN_140015650`) ve
   0x22 için diğer AcerHID/AcerUSB cihazlarına `OpenRGBSetOperatingMode` (`FUN_140016270`).
   Mod yapısı OpenRGB `mode`: hız/parlaklık modun min/max aralığına kırpılır; AcerHID için yön 0 → 0.
3. **AcerECKeyboardController.dll 5.2.84**, `Acer HID Keyboard Device` denetleyicisi (`FUN_18000c970`):
   `OPMODE` modu `value 0x22, flags 0x40 (yalnız mod rengi), colors 1..1, color_mode 2`, hız/parlaklık aralığı 0 →
   gönderilen hız 0, parlaklık 0. Mod yalnız cihaz yeteneği bit 0x20 bildirirse listelenir.
   `UpdateMode` (`FUN_18000df90`): `mode = MapEffect(0x22) = 6` (`FUN_1800081a0`), `dir = MapDirection(0) = 2`
   (`FUN_180008260`), `zone = (1<<bölgeSayısı)-1` (4 bölge → 0x0F), `r,g,b = colors[0]` bayt 0,1,2.
   `SetLightingDeviceUpdateReport` (`FUN_180012c70`): rapor 0xA4, alan sırası
   `[cihaz baytı][0x41 mod][0x43 parlaklık][0x42 hız][0x44 yön][0x45 R][0x46 G][0x47 B][0x48 bölge 2 B]`
   = NitroLite'ın doğrulanmış ENE KB5130 çerçevesiyle aynı düzen (`A4 21 mode bright speed dir R G B mask 00`).

## Sonuç: NitroSense'in AN16-61'e gönderdiği çerçeve
`A4 21 06 00 00 02 RR GG BB 0F 00`

| Mod (int) | RR GG BB |
|---|---|
| 0 Quiet (UI'da "Eco", beyaz flaş) | `FF FF FF` |
| 1 Default / Balanced | `00 AE C7` |
| 4 Extreme / Performance | `2E 09 C7` |
| 5 Turbo | `C7 00 FF` |
| 6 Eco | `10 DC 00` |

- kbrgb PROTOCOL.md mod 0x06'yı "kısa flaş, sonra önceki efekte döner" diye tanımlıyor (PHN16S-71, ANV16S-41) —
  NitroLite bu baytı "belgesiz" diye engelliyordu.
- Kullanıcı Balanced'ta turuncu görüyor, telde `00 AE C7` (camgöbeği) gidiyor → EC flaşta kendi paletini gösteriyor;
  renk baytları büyük olasılıkla modu seçen kod.

## Kesin olan / çıkarım olan
- **Kesin (statik):** NitroSense 5.2.84'ün AN16-61'de mod seçiminde gönderdiği tek donanım yazısı bu çerçeve;
  pipe 0x15, WMI ve EC HID 0xA0 yazısı yok (REA-10 §4–§7 ile birlikte).
- **Cihazdan gelen:** ikinci bayt (`0x21`, cihaz kimliği — NitroLite'ın statik renk çerçevesi kullanıcının makinesinde
  çalışıyor) ve OPMODE yeteneği (bit 0x20).
- **Eleme ile çıkarım (donanımda denenmedi):** EC modu bu çerçeveden (renk baytlarından) değiştiriyor.
  Doğrulama yolu: çerçeveyi gönder → NVML/`nvidia-smi` GPU güç sınırı (85 W → 115 W Turbo'da).

---

## 2026-12-09 — donanım bu çıkarımı çürüttü, çerçeve doğru / adres yanlış

#3 kullanıcısı v1.4.1'de tam bu çerçeveyi (`A4 21 06 ...`, aynı renk tablosu) gönderdi: **klavye doğru renkte
yanıp söndü, mod tuşu rengi değişti, GPU güç sınırı 85 W'da kaldı** (`nvidia-smi` ile üç ölçüm). v1.4.2'nin
gözlemcisi de NitroSense'in Turbo'sunun 85 → 115 W yaptığını kaydetti. Yani §"Eleme ile çıkarım" yanlış:
renk baytları EC'ye mod yazmıyor; EC'nin gördüğü çerçeve **başka bir koleksiyona** gidiyor.

Aynı ikilinin (`AcerECKeyboardController.dll` 5.2.84) `FUN_180012c70` gövdesi bunu açıklıyor:

- `FUN_180016128(0x40)` → **64 baytlık** tampon, sıfırlanır; `pbVar12[0] = cihaz baytı`; alanlar `0x41` mod, `0x42` hız,
  `0x43` parlaklık, `0x44` yön, `0x45–0x47` RGB, `0x48` bölge olarak `FUN_180011660` ile yazılır.
- Gönderim: `FUN_18000f680(handle, 0xA4, pbVar12, 0x40)` → **rapor 0xA4, 64 baytlık yük**.
- `AcerECKeyboardController::SetMode`'un EС tarafı ise `A4` değil: 16 baytlık `input_data` (mode, speed, dir, brightness,
  r, g, b, 0, `0x03`, `0x01`, …) ve **WMI `AcerGamingFunction::SetGamingKBBacklight`** (SAFEARRAY, 16×u32). İki ayrı
  taşıyıcı var; AN16-61'de çalışan HID olanı.
- Cihaz seçimi sabit değil: `GetHIDDeviceHandle` + `SetupDiEnumDeviceInterfaces` + `HidD_GetAttributes`, filtre
  `GetLightingDeviceList`'in caps lambdaları; `RGBDevice.ini` klavye/lightbar denetleyicilerini `EC\ACPI1` / `EC\ACPI2`
  olarak listeliyor ve Acer'ın HID koleksiyonları `VID 0x1025 / PID 0x174B` (kullanıcı raporunda beş koleksiyon).
  Rapor, ana döngüde **listesindeki her** ışık cihazına gidiyor.

**NitroLite'ın hatası:** aynı baytları **10 bayt** olarak, **sabit** ENE `0x0CF2:0x5130`'a yazmak. Bu çip rengi/efekti
6 numaralı modda gösteriyor (kullanıcının gördüğü flaş), ama modu taşıyan koleksiyon `HidLightingControllers` içinde
hiç yoktu (0x1025 kayıtlı değildi) — o cihaza hiç yazılmadı.

**Düzeltme (v1.4.4'e):** `HidOperatingModeCarriers` kuralı — sayfa ≥ 0xFF00, tanınan Acer denetleyicisi ve rapor
tanımlayıcısında feature rapor `0xA4` varsa o koleksiyona da gönder; yük, cihazın bildirdiği feature rapor uzunluğuna
sıfırla doldurulur (Acer'ın 64 baytlık davranışı). Renk çerçeveleri yalnız belgelenmiş ENE denetleyicisine gider.
Doğrulama: AN16-61'de Turbo seç → `nvidia-smi -q -d POWER` **115 W** görmeli; log'da `OPMODE frame carriers` satırı
hangi koleksiyonların aldığını söyler.

## Düzeltme (2026-12-24): modu EC'ye yazan çerçeve bulundu

Önceki sonuç ("EC HID'e mod yazan yazılım yolu yok", REA-9/REA-10) **yanlıştı**: o taramada `AcerQAAgent.exe` yoktu.
NitroSense 5.2.84, EC-HID'li makinelerde modu `AcerQAAgentSvis` servisine veriyor; servis de EC'ye yazıyor
(`i3d::AcerHID2025::SetTargetSystemUsageMode`, `0x1402fe130`). OPMODE (`0xA4`) çerçevesi yalnızca tuş ışığı.

- Cihaz: `1025:174B`, sayfa `FF05`, kullanım `0001`, feature rapor `0xA0`, kimlik dahil 65 bayt, kalanı sıfır.
- Mod yaz: `A0 00 A0 01 00 01 0m`. Mod sor: `A0 00 A0 01 00 02 00`.
- Geçerli yanıt: `[1..2] = 00 E0`, `[3..4] = 01 00`; sorguda mod `[5]`.
- ~~`m`: 0 Normal, 2 Sessiz, 3 Performans, 4 Turbo, 5 Eco~~ **YANLIŞ**, aşağıdaki 2026-12-25 düzeltmesine bak.
- Modun ardından gelen `ApplyNVOverclocking` (`0x140372910`) yalnız NVAPI saat artışı; güç sınırı değil. NitroLite yapmıyor.
- NitroSense'in yerel WebSocket'i kimlik doğrulamalı; NitroLite onu kullanmaz, komutu donanıma kendisi yazar.

Uygulama: `AcerEcModeProtocol`, `AcerEcModeChannel`, `HybridHardwareController.EcModeWriter`; yalnız AN16-61 + BIOS 1.53.
**1.4.22 yanlış numaralarla denendi; düzeltilmiş tablo henüz denenmedi.** Beklenen: log'da `EC mode set`, `nvidia-smi -q -d POWER` 115 W.

## Düzeltme (2026-12-25): çerçevedeki `m`, Acer'ın iç mod numarası değil

- `Acer2025HIDChangeMode_Gaming` (`0x140372f30`) iç numarayı (0 Normal, 2 Sessiz, 3 Performans, 4 Turbo, 5 Eco) önce
  `this+0x420` tablosunda arıyor (`0x1403bbda0`), EC'ye oradaki değeri yazıyor. Önceki okuma bu adımı atlamıştı.
- Tablo (`0x1403b99f0`): desteklenen modlar eklenme sırasıyla gezilir, numara `sayı-1`den geriye verilir. Beş modlu
  kartta sıra (`0x1403bbc10`, yetenek 5) Eco, Sessiz, Normal, Performans, Turbo.
- **Doğru `m`: 0 Turbo, 1 Performans, 2 Normal, 3 Sessiz, 4 Eco.** Dört modlu kartta da ilk dördü aynıdır.
- Gerçek AN16-61 ölçümü (issue 3, 1.4.22): EC'de 4 varken pipe Default yazınca EC 2 diyor (iki kez); `m=0` yazınca
  sınır üç kez 115 W oldu. Pipe Turbo sonrası 0 okunması bununla uyumlu ama kanıt değil (EC'ye 0'ı önce NitroLite
  yazmıştı). 1, 3 ve 4'ün adı yalnız koddan geliyor; 4 yazınca sınır 78,8-85 W ölçüldü.
