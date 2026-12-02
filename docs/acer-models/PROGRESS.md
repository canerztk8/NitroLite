# REA-11 ilerleme notu — TAMAMLANDI

Son güncelleme: 2026-12-01

## Durum: bitti
| Aşama | Durum | Çıktı |
|---|---|---|
| 1. Model listesi | tamam | 126 oyun modeli (`sitemap_usen.xml`), 4.973 indirme satırı |
| 1b. Metadata indeksi | tamam | `docs/acer-models/index.json` (126 model, 38 benzersiz ilgili paket, 9,10 GB) |
| 2. Tekilleştirilmiş indirme | tamam | 34/34 paket, 4,11 GB, SHA-256; atlanan: SpatialLabs EC ×2, QuickPanel 2.0.189/2.0.199 |
| 3. Çıkarma + envanter | tamam | 33 paket, 4 `app.asar`, 478 ikili (FileVersion + SHA-256) |
| 3b. Model verisi | tamam | 43 modern INI ×2 paket (diff 0), 69 `Feature.ini`, 63 `HW_Support.ini` |
| 4. Decompile | tamam | `AcerHardwareService 1.2.2111.4`, `AcerSysHardwareService 1.0.1020.0`; 1.2.2108.1 / 2111.5 / 2111.3 / 1020.4 REA-10'dan |
| 5. Rapor | tamam | `docs/NitroSense-REA-11-tum-modeller.md` |
| 5b. Aday veri | tamam | `docs/acer-models/candidates.json` (126 model, `verified:false`) |

## Ana bulgular (özet)
1. Kontrol mimarisi üç nesle ayrılıyor: legacy 3.x (servis yok, `Plugs/` veri), modern 5.x (Agent/Hardware/Lighting/SysMonitor servisleri + iki pipe + WMI + EC HID), 2026 `AcerSense` (açılmadı).
2. `predatorsense_hardware_service_` tablosu **36 kod**, 2111.4 ve 2111.5'te birebir aynı: `0x13` yetenek, `0x14` oku, `0x15` yaz, `0x11/0x12` fan tablosu, `0x40…0x42` HID sağlık/KB.
3. `systemmonitoring_hardware_service_` tablosu 11 kod; **0x43/0x44 panel DFR** ilk kez belgelendi (EC HID cihaz indeksi 3).
4. EC HID indeksleri: **2 = klavye arka ışığı**, **3 = panel DFR**. Mod/fan yazan EC komutu **yok** (REA-10 doğrulandı, indeks 3 eklendi).
5. AN16-61 dahil 30 modern modelin `<Model>.ini`'si yok → GPU OC tablosu ve INI fan sayısı yok.
6. Aynı sürüm numarası farklı ikili: `AcerAgentService 1.2.2111.3` iki pakette farklı SHA-256.

## Düzeltme (2026-12-01)
`candidates.json`'da `ecHid` (ve `chargeLimit`, `modeSwitchKey`) paket varlığından türetilmişti; yanlıştı. `ecHid.value` artık `null` (yalnız AN16-41 `false` — REA-9 §1, AN16-61 `null` + `strong-inference`); paket yeteneği `ecHid.packageCanDetect` / `packageCapabilities.{ecHidDetection,chargeLimitWmi,panelDfr}` altında. Ayrıntı: rapor §13. 125 modelin `ecHid` değeri değişti; `chargeLimit` 64 → 126 `null`; `modeSwitchKey` 12 → 126 `null`. `verified` her yerde `false`.

## Çalışma alanı (depo dışı)
`%TEMP%\rea-acer-all\` — `web/models/*.json`, `dl/` (34 zip), `full/` (33 paket), `pkg/{appx,asar}` (4 asar), `dec/{hw21114,syshw10200}`.
Yardımcı scriptler: `fetch-models.mjs`, `gen-index.mjs`, `dl.mjs`, `extract.sh`, `asar.mjs`, `verinfo.ps1`, `inventory.mjs`, `ini-db.mjs`, `feat-db.mjs`, `table-map.mjs`, `path-scan.mjs`, `gen-candidates.mjs`.

## Kalan bilinmeyenler (raporda §10)
`AcerSense 1.2.2002.0` (Inno, açılmadı) · `AcerLightingService` decompile edilmedi · şarj limitinin WMI sınıf adı · `AcerECKeyboardController.dll` per-key yolu · ARM64 varyantları.

## Kısıtlar (uyuldu)
Hiçbir servise/pipe'a/WMI'a/HID'e bağlanılmadı; yükleyici çalıştırılmadı; `NitroLite.*`, `profiles.json`, `profile-flags.json` değişmedi; commit/push yok; ikili/paket depoya konmadı.
