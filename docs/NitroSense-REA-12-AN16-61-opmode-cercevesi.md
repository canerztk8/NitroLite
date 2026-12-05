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
