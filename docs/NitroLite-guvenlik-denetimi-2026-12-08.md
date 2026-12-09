# NitroLite güvenlik ve sağlamlık denetimi — 2026-12-08

| | |
|---|---|
| Sürüm | 1.4.3 · `main` @ `a4dc7df` (v1.4.3 yayınıyla aynı kaynak) |
| Süreç | `.vibe/skills/security-leak-hunter/SKILL.md` |
| Önceki denetim | `docs/NitroLite-guvenlik-denetimi-2026-11-26.md` (91 bulgu) |
| Kapsam | `NitroLite.Core/`, `NitroLite.Desktop/`, `NitroLite.Windows/`, `NitroLite.Linux/`, `NitroLite.Tests/`, `scripts/`, `tools/`, `packaging/`, `.github/` şablonları ve iş akışları, tüm `.csproj` |

**Bu denetimde uygulama kodunda hiçbir değişiklik yapılmadı.** Hiçbir düzeltme uygulanmadı; hiçbir bulgu "düzeltildi" sayılmadı. Denetim sırasında depoya yazılan tek dosya bu rapordur. Düzeltmeler yalnız öneri olarak, bölüm 5'teki yol haritasında duruyor.

**Yöntem.** 22 salt-okunur denetçi çalıştı: 19'si birer risk sınıfını ya da katmanı üstlendi ve dosyalarını ilk satırdan son satıra okudu; üçü önceki denetimin 91 bulgusunu bugünkü kaynakla satır satır karşılaştırdı. Yüksek ve orta şiddetli yeni bulguların ve geliştirici betiklerine ait bulguların kaynak satırlarını editör ikinci kez okudu; bu bulguların altında "Düzenleyici doğrulaması" notu var. Metinler denetçilerin yazdığı biçimde aktarıldı; kimlikler yeniden numaralandı, aynı bulguyu veren denetçiler birleştirildi, geçici kimlikler kalıcı kimliklerle değiştirildi. Editörün metne dokunduğu yerler notla işaretli: iki betik bulgusunda yanlış satır numaraları düzeltildi (BUG-13, BUG-19); SEC-44 için denetçinin koşulu depo görünürlüğü okunarak sağlandı ve durum satırı ŞÜPHELİ'den DOĞRULANDI'ya çevrildi.

**Durum etiketi.** `DOĞRULANDI`: kod yolu satır satır izlendi. `ŞÜPHELİ`: kod yolu var, ama sonuç bu denetimde çalıştırılamayan bir çalışma zamanı koşuluna bağlı; koşul her bulgunun içinde yazılı, doğrulama adımları bölüm 6'da.

**Kimlikler.** Önceki denetimin numaralandırması sürdürülüyor (SEC-29'dan, HW-28'den, DATA-21'den, LEAK-11'den, RACE-18'den, POLL-09'dan, TEST-13'ten, BUILD-04'ten sonra). Önceki denetimde kayıtlı ve bu denetimde yeniden bulunan bulgular eski kimliğini korur. `BUG` öneki sürecin kendi öneklerinden değil; depodaki `BUG_AUDIT.md` dosyasının kullandığı kimliği sürdürür (BUG-01…03 orada kayıtlı ve düzeltilmiş).

## 1. Özet

| Önek | KRİTİK | YÜKSEK | ORTA | DÜŞÜK | Yeni bulgu |
|---|---|---|---|---|---|
| SEC | 0 | 2 | 4 | 10 | 16 |
| HW | 0 | 0 | 3 | 2 | 5 |
| DATA | 0 | 0 | 2 | 2 | 4 |
| LEAK | 0 | 0 | 0 | 3 | 3 |
| RACE | 0 | 0 | 0 | 2 | 2 |
| POLL | 0 | 0 | 0 | 8 | 8 |
| BUG | 0 | 0 | 2 | 17 | 19 |
| TEST | 0 | 0 | 5 | 11 | 16 |
| BUILD | 0 | 0 | 0 | 1 | 1 |
| **Toplam** | 0 | 2 | 16 | 56 | **74** |

- **Yeni bulgu: 74.** KRİTİK bulgu yok. En yüksek şiddetli bulgular: SEC-29 (YÜKSEK, şüpheli) — Yükseltilmiş onarım betikleri sürücü deposu kökünü `$env:windir`'den alıyor; SYSTEM servis ImagePath değeri kullanıcı yazabilir klasöre yöneltilebilir; SEC-30 (YÜKSEK) — Yönetici yetkili otomatik başlatma görevi, aynı kullanıcının medium-IL sürecinin değiştirebildiği bir dosyayı UAC'siz yükseltilmiş çalıştırıyor.
- **Eski bulgulardan 8'i bu denetimde bağımsız olarak yeniden bulundu** (eski kimlikleri korundu, kanıt bölüm 3'te).
- **Önceki denetimin 91 bulgusundan 21 kapanmış, 51 sürüyor, 19 kısmen kapanmış.** Kanıt satırları bölüm 4'te.
- **Şüpheli yeni bulgu: 13.** Bu bulguların kod yolu kesin, sonucu ölçmek gerekliyor; ölçmeden düzeltmeye başlamak yanlış yere emek harcayabilir.

**Önce çıkması gerekenler**

1. **SEC-29 (YÜKSEK, şüpheli)** — onarım betikleri SYSTEM servisinin `ImagePath` değerini `$env:windir`'den türeyen klasörden seçiyor.
2. **SEC-30 (YÜKSEK)** — "Yönetici olarak otomatik başlat" görevi, aynı kullanıcının normal sürecinin değiştirebildiği dosyayı UAC istemeden yükseltiyor.
3. **SEC-31 (ORTA, şüpheli)** — Program Files'a kurulan tek dosyalık paket yerel kitaplıkları kullanıcı geçici dizininden yüklüyor; klasör güveni kontrolü o dizine bakmıyor.
4. **HW-28 ve HW-29 (ORTA)** — fanlar: çökme ya da zorla sonlandırmada sabit hız Auto'ya bırakılmıyor; Auto geri bırakmasının hemen ardından bir kaydırıcı yazması sabit hız yazabiliyor.
5. **DATA-21 ve DATA-22 (ORTA)** — pencere açıkken `--uninstall-cleanup` okul modu bayrağını geri yazıyor; yönetici olarak başlatılan uygulama ayar dosyasını normal başlatmanın yazamayacağı duruma getirebilir (şüpheli).
6. **BUG-04 ve BUG-05 (ORTA)** — yedek geri yükleme aktif oyun oturumu kurtarma kaydını geri getiriyor; el ile eklenen oyun profili bir sonraki açılışta sessizce siliniyor.
7. **SEC-32 (ORTA)** — uzak profil tablosu ölçülmemiş bir model için `verified` bayrağını koruyabiliyor.
8. **SEC-34 (ORTA)** — tek örnek mutex'un önceden oluşturularak uygulama başlatılamaz ya da donanım yazmaları kapalı moda sokulabilir.
9. **HW-30 (ORTA, şüpheli)** — ilk okumada iki fan da 0 RPM gelirse sensör düzeni oturum boyunca doğrulanmamış kalıyor.

Test tarafında iki eski boşluk sürüyor: yükseltilmiş işçiyle pencere arasındaki pipe'ın DACL ve Medium etiketini (eski TEST-03) ve fan geri vermesinin çökme/süreç çıkışı bağlantısını (eski TEST-02, bu denetimde KISMEN'e çekildi) davranış olarak sınayan test yok.

Geliştirici betikleri, araştırma notları ve paket tanımlarından çıkan 16 bulgunun hepsi DÜŞÜK; uygulama kodunu etkileyen bulgu bu alandan çıkmadı. En çabuk kapatılanları: BUILD-04 (Scoop manifesti 1.2.8'de, winget şablonu 1.2.6'da, uygulama 1.4.3'te), SEC-43 (FPS raporundaki bellek bütünlüğünü kapatma ve bütün bir diski Defender'dan çıkarma önerileri) ve SEC-44 (herkese açık depodaki araştırma raporlarının kişisel makine envanteri taşıması).

## 2. Yeni bulgular

### SEC — Güvenlik: ayrıcalık, enjeksiyon, yol kaçışı, bilgi açığa vurma

#### SEC-29 [YÜKSEK] — Yükseltilmiş onarım betikleri sürücü deposu kökünü `$env:windir`'den alıyor; SYSTEM servis ImagePath değeri kullanıcı yazabilir klasöre yöneltilebilir
- Konum: NitroLite.Windows/Core/SystemToolsService.cs:32, :41-46, :64 (FixKeyboardLightingAsync); :104, :113, :138-145, :172-174, :180-182 (FixAcerServicesAsync); :710 (BuildOptimizeScript, Temp temizliği); :1277-1286 (RunElevatedScriptAsync, `runas`); karşı örnek: :452-454 (BuildUndoRepairScript)
- Durum: ŞÜPHELİ
- Mekanizma: Betikler `runas` ile yükseltilmiş PowerShell'de çalışıyor (`UseShellExecute = true`, `Verb = "runas"`). Kök ortam değişkeninden: `$repo = Join-Path $env:windir 'System32\DriverStore\FileRepository'` (:32 ve :104); `$dirs = Get-ChildItem -Path $repo -Filter 'predatorservice.inf_amd64_*' -Directory ...` (:41 / :113); `$c = Join-Path $d.FullName 'AcerLightingService.exe'` (:44); `Set-ItemProperty -LiteralPath $svcKey -Name 'ImagePath' -Value $lightingExe -Force` (:64); :172 ve :174 aynı (agentKey, lightingKey). Seçilen klasörün gerçek sürücü deposunda olduğu hiçbir yerde doğrulanmıyor; tek koşul `Test-AcerSigned`. Aynı dosyadaki geri alma betiği tehditi tanıyor: "# The roots come from the known-folder API, not from $env: — a user's HKCU\Environment can redefine those variables for an elevated process, and the roots are what keeps the record from naming any other executable." (:452-453) `$trustedRoots = @((Join-Path ([Environment]::GetFolderPath('Windows')) 'System32\DriverStore\FileRepository'), ...` (:454). Senaryo: yükseltilmemiş süreç `HKCU\Environment\windir` değerini kendi klasörüne ayarlar; kullanıcı "klavye aydınlatmayı onar" / "Acer servislerini onar" düğmesine basar (MainViewModel.Phase3.cs:1049-1050; CLI `--fix-lighting`, `--fix-services`, CliTaskRunner.cs:40-41). Saldırgan önceden `<klasör>\System32\DriverStore\FileRepository\predatorservice.inf_amd64_x\` altına gerçek depodan kopyaladığı imzalı exe'leri koyar; imza geçerli çıkar ve `AcerLightingService` / `AASSvc` servislerinin `ImagePath` değeri saldırganın yazabildiği klasöre yazılır. :710 `Join-Path $env:windir 'Temp'` de aynı kök (etkisi yalnız o Temp içindeki dosyaları silmekle sınırlı).
- Etki: Saldırgan SYSTEM servisinin çalıştırılabilir dosyasının klasörünü kontrol eder; yanına DLL/`.config` koyması servisin bir sonraki açılışında SYSTEM ayrıcalığıyla kod çalıştırır. Doğrulanamayan çalışma zamanı olguları: (1) yükseltilmiş PowerShell'in `windir` değerinde HKCU\Environment geçersiz kılmasının görülmesi (sahibin :452-453 yorumuna dayanıyor); (2) servis hesaplarının LocalSystem olduğu; (3) gerçek depodaki Acer dosyalarının standart kullanıcı tarafından okunabilir olduğu.
- Düzeltme: Kökü BuildUndoRepairScript'teki gibi bilinen klasör API'sinden hesaplayın ya da yükseltilmemiş uygulamada `Environment.GetFolderPath(SpecialFolder.Windows)` ile hesaplayıp `Loc.PsQuote` ile betiğe sabit metin geçirin. Seçilen exe'yi `ImagePath`'e yazmadan önce `Resolve-TrustedImage` ölçütüne tabi tutun ve yazarken tırnak içine alın. :710 için aynı değişiklik.

**Aynı bulguyu ikinci denetçi de bağımsız olarak buldu** (yeri: `winsvc.md`, başlık: Servis onarım betikleri SYSTEM servis ImagePath'ini `$env:windir`'den türeyen klasörden seçiyor). Ek satırlar:

  - Konum: NitroLite.Windows/Core/SystemToolsService.cs:32, :41-47, :64, :68 (FixKeyboardLightingAsync); :104, :141-145, :172-174, :180-182 (FixAcerServicesAsync); :1279-1283 (runas başlatıcı); :452-454 (aynı dosyadaki doğru kalıp); NitroLite.Windows/Core/WindowsPaths.cs:19-20
  - Durum: ŞÜPHELİ (iki çalışma zamanı olgusu doğrulanamadı: yükseltilmiş PowerShell'in çağıran süreçten ortam değişkenlerini alması ve kopyalanan Acer imzalı exe'in yanına konan dosyaları yüklemesi)
  - Mekanizma: Her iki onarım betiği yükseltilmiş PowerShell içinde çalışıyor ve güvenilir kökü ortam değişkeninden alıyor: `$repo = Join-Path $env:windir 'System32\DriverStore\FileRepository'`, ardından `$dirs = Get-ChildItem -Path $repo -Filter 'predatorservice.inf_amd64_*' ...` ve `if ((Test-Path -LiteralPath $c -PathType Leaf) -and (Test-AcerSigned $c)) { $lightingExe = $c; break }`. Bulunan yol doğrudan servis kaydına yazılıyor ve servis başlatılıyor: `Set-ItemProperty -LiteralPath $svcKey -Name 'ImagePath' -Value $lightingExe -Force` / `Start-Service -Name 'AcerLightingService'`. `Test-AcerSigned` yalnız exe imzasını doğrular (`$sig.SignerCertificate.Subject -match 'Acer'`), klasörün kim tarafından yazılabilir olduğunu değil. Betik `UseShellExecute = true, Verb = "runas"` ile medium integrity NitroLite tarafından başlatılıyor. Aynı dosyada geri alma betiği bunu düzeltmiş: "# The roots come from the known-folder API, not from $env: — a user's HKCU\Environment can redefine those variables for an elevated process" ve `[Environment]::GetFolderPath('Windows')` (:452-454); iki onarım betiğine uygulanmamış. HKCU\Environment'ı yazabilen her medium-IL süreç `windir`'i kendi klasörüne yönlendirebilir; gerçek Acer imzalı `AcerLightingService.exe`/`AcerCentralService.exe` her kullanıcı tarafından okunabilir, kopyalanabilir.
  - Etki: Kullanıcı "Klavye aydınlatmayı onar" ya da "Acer servislerini onar" aracını çalıştırıp UAC'ı onayladığında SYSTEM servisinin görüntü yolu kullanıcı yazılabilir klasöre dönüşür ve servis oradan başlatılır. İmza kontrolü geçer (exe gerçektir); yanına konan `.exe.config`, DLL ya da yönlendirme dosyası SYSTEM ayrıcalığıyla yüklenir. Şiddet seyrek kullanılan iki onarıma bağlı olduğu için ORTA. Ayrıca :710 `Join-Path $env:windir 'Temp'` temizliği aynı değişkene dayanıyor (yönlendirme durumunda etkisiz).
  - Düzeltme: Her iki betikte `$repo`'yu `[Environment]::GetFolderPath('Windows')` üzerinden türet (satır 454'teki gibi) ya da kökü C# tarafında `Environment.GetFolderPath(Environment.SpecialFolder.System)` ile hesaplayıp sabit metin olarak betiğe göm. Seçilen yolun bu kökle başladığını denetle (Resolve-TrustedImage gibi) ve `ImagePath` değerini tırnak içine al.
- Düzenleyici notu: İki denetçi bulguyu bağımsız buldu ve farklı şiddet verdi (YÜKSEK / ORTA); şiddet YÜKSEK bırakıldı, çünkü sonuç bir SYSTEM servisinin çalıştırılabilir yolu ve `SystemToolsService.cs:452-453`'teki yorum aynı tehdidi (`HKCU\Environment`) zaten kabul edip başka bir betikte düzeltmiş. "ŞÜPHELİ" etiketi duruyor: iki çalışma zamanı olgusu (yükseltilmiş PowerShell'in `windir` değerini kullanıcının `HKCU\Environment` kaydından alması; kopyalanan imzalı exe'in yanına konan DLL ya da `.exe.config` dosyasını yüklemesi) bu denetimde çalıştırılarak sınanmadı. Doğrulama adımı bölüm 6'da.

#### SEC-30 [YÜKSEK] — Yönetici yetkili otomatik başlatma görevi, aynı kullanıcının medium-IL sürecinin değiştirebildiği bir dosyayı UAC'siz yükseltilmiş çalıştırıyor
- Konum: NitroLite.Windows/Core/ElevatedStartupService.cs:389-412, :219-222, :247, :296-297, :445; NitroLite.Windows/Core/DirectoryTrust.cs:142, :253-266, :278-284
- Durum: DOĞRULANDI (kod yolu izlendi; "profile yazma medium IL'den yapılabilir" varsayımı stok Windows ACL'idir, bu makinede ölçülmedi)
- Mekanizma: `EnableAsync` görevi kaydederken yalnız iki kapı uygular: `if (IsUnsafeAutostartLocation(exePath))` (:389; temp ve Downloads reddedilir) ve `if (!DirectoryTrust.IsExecutableTrusted(exePath))` (:407). `IsExecutableTrusted` profildeki her yolu ACL okumadan kabul eder: `if (IsUnderUserProfile(executablePath)) return true;` (DirectoryTrust.cs:142); kökler UserProfile, LocalApplicationData, ApplicationData, Path.GetTempPath() (:280-283). Kontrol yalnız *başka* hesapların yazamadığını doğrular ("Such a path is writable by the user and by nothing else", :249-251). Oysa kaydedilen görev `principal.RunLevel = 1;  // TASK_RUNLEVEL_HIGHEST` / `<RunLevel>HighestAvailable</RunLevel>` (:222, :297) ve `action.Path = executablePath` (:247) ile yolda ne varsa onu her oturum açılışında yönetici token'ıyla çalıştırır. `Program.Main` yükseltilmiş başlangıçta yol/ACL/imza doğrulaması yapmaz (Program.cs:154'ten sonra yalnız `UpdateService.RecordStartupAttempt()`). Kayıt anında `elevate: !_isElevated()` (:445) ile bir kez UAC sorulur; sonraki her çalıştırma istemsiz. Aynı hesabın medium IL'de çalışan herhangi bir süreci `NitroLite.exe`'yi ya da yanındaki derlemeleri değiştirebilir; `UpdateService` de aynı klasörde `NitroLite.exe.old` yedeğiyle bu dosyaları rutin olarak değiştirir. Kontrol tek seferliktir: kayıttan sonra ACL değişse görev etkilenmez.
- Etki: Özellik açıkken ve uygulama profilde çalışırken (ör. `C:\Users\<user>\Documents\NitroLite\`) medium IL'deki bir süreç bir sonraki oturum açılışında hiçbir istem olmadan yüksek ayrıcalıklı kod çalıştırır; uygulamanın kendi WMI worker'ında nonce/PID/komut beyaz listesiyle savunduğu medium→high sınırı (WorkerPipe.cs, WmiWorkerServer.cs:124-150) bu noktada savunulmaz. Program Files'a kurulduğunda bulgu geçerli değil.
- Düzeltme: Yükseltilmiş görev için "profil = güvenilir" kısayolunu kullanmayın: EnableAsync, yükleme klasörünün mevcut kullanıcı için medium IL'de yazılabilir olmadığını da doğrulamalı ya da kayıt sırasında yürütülebilir dosyanın bir kopyasını kaydı yapan yükseltilmiş sürecin oluşturduğu, yalnız Administrators/SYSTEM'ın yazabildiği ayrı bir konuma (ör. `%ProgramData%\NitroLite\elevated\`) kopyalayıp görevi o kopyaya yönlendirmeli. Alternatif: yükseltilmiş tarafı ayrı, korumalı konumda duran küçük bir broker'a indirgemek.
- Düzenleyici notu: Düzenleyici doğrulaması: `DirectoryTrust.cs:142` kullanıcı profili altındaki yolu ACL okumadan güvenilir sayıyor; `ElevatedStartupService.cs:222` `principal.RunLevel = 1;` ve `:297` `<RunLevel>HighestAvailable</RunLevel>` görevi `exePath` için kaydediyor. Yolda yalnız geçici dizin ve İndirilenler reddi var.

#### SEC-31 [ORTA] — Tek dosyalık paketin yerel kitaplıkları, klasör güven kontrolünün kapsamadığı kullanıcı geçici dizininden yükleniyor
- Konum: scripts/publish-release.ps1:78-80; NitroLite.Windows/Core/Hardware/Wmi/WmiWorkerLauncher.cs:193, :196-197, :212-220; NitroLite.Windows/Core/ElevatedStartupService.cs:297, :407, :443-445; NitroLite.Windows/Core/DirectoryTrust.cs:134-142
- Durum: ŞÜPHELİ
- Mekanizma: Windows yayını `-r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true` ile derleniyor (publish-release.ps1:78-79). Bu modda yerel kitaplıklar (coreclr.dll/clrjit.dll gibi çalışma zamanı bileşenleri ve libSkiaSharp.dll, libHarfBuzzSharp.dll) ilk çalıştırmada paketten çıkarılır ve sonraki başlatmalarda o dizinden yüklenir. Depoda `DOTNET_BUNDLE_EXTRACT_BASE_DIR` ayarı yok (git grep yalnız yayın betiğindeki bayrağı buluyor). Konak varsayılan konumu, oturum sahibi kullanıcının %TEMP%'ini kullanır. Yükseltme güven kontrolü ise yalnız yürütülebilir dosyanın klasörüne bakıyor: `if (needsPrompt && (_locationRefused || !_isTrustedLocation(_executablePath)))` (WmiWorkerLauncher.cs:193) ve `if (!DirectoryTrust.IsExecutableTrusted(exePath))` (ElevatedStartupService.cs:407). İki yükseltilmiş yol da aynı paketi başlatıyor: `new ProcessStartInfo(_executablePath, ...)` + `startInfo.Verb = "runas"` (WmiWorkerLauncher.cs:212-220) ve `<RunLevel>HighestAvailable</RunLevel>` oturum görevi (ElevatedStartupService.cs:297). Doğrulanamayan: çıkarma dizininin tam adı ve konağın önceden çıkarılmış dosyaları yeniden doğrulayıp doğrulamadığı (büyüklük karşılaştırmasından fazlasını yapmadığına inanılıyor).
- Etki: Kullanıcı hesabında çalışan medium-IL süreç, o kullanıcının yazabildiği geçici dizindeki dosyaları değiştirebilir. Bir sonraki yükseltilmiş başlatmada (WMI işçisi için UAC onayı ya da oturum açma görevi) yönetici belirteciyle yüklenecek bir DLL yerleştirebilir. Kullanıcı profili altına çıkarılan taşınabilir kurulumda bu, tasarımın zaten kabul ettiği "aynı kullanıcı" sınırıdır. Fark, uygulamanın güvenli saydığı Program Files gibi korumalı bir klasöre kurulmasıyla ortaya çıkar: orada yürütülebilir dosyayı değiştiremeyen saldırgan, yüklenen yerel kitaplıkları değiştirebilir. Linux etkilenmiyor (yardımcı biriminde PrivateTmp=yes ve HOME=/run/nitrolite-helper; Linux yayını kendinden çıkarma paketlemiyor).
- Düzeltme: Yerel kodun yüklendiği konumu klasör güven kontrolüyle aynı yerde tutmak: tek dosyalık yayını bırakıp yerel kitaplıkları kurulum klasöründe bırakmak; ya da çıkarma taban dizinini yalnız Administrators/SYSTEM'ün yazabildiği bir klasöre bağlamak (kullanıcı düzeyi ortam değişkeni aynı saldırganın yazabildiği HKCU'da olduğundan yeterli değil, kurulum sırasında makine düzeyinde ayarlanmalı).
- Düzenleyici notu: Düzenleyici doğrulaması: `scripts/publish-release.ps1:79` `-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`; depoda `DOTNET_BUNDLE_EXTRACT_BASE_DIR` hiçbir yerde geçmiyor. "ŞÜPHELİ": yükseltilmiş işçinin yerel kitaplıkları bu dizinden yüklediği çalışma zamanında gözlenmedi. Uygulamanın kendi mesajı Program Files'ı "güvenli" yer olarak öneriyor (`WmiWorkerLauncher.cs:197`); bu bulgu o önerinin boş kalma yolunu gösterir.

#### SEC-32 [ORTA] — Uzak tablo, ölçülmemiş modeller için `verified` bayrağını koruyabiliyor
- Konum: NitroLite.Core/Hardware/ProfileCatalog.cs:398-411, :281-289, :649-650 (karşıt: :659-671); NitroLite.Windows/Core/Hardware/Wmi/WmiHardwareController.cs:349-359, :436-441; NitroLite.Desktop/ViewModels/MainViewModel.cs:8142, :9245
- Durum: DOĞRULANDI
- Mekanizma: `DowngradeUnconfirmed`, gömülü olmayan bir kaydın `verified` iddiasını iki şarta bakarak korur (:407-408): `var reference = embedded.FirstOrDefault(e => e.Id == profile.Id && e.Sensors.Verified); if (reference != null && SameSensorIds(reference.Sensors, profile.Sensors)) return profile;`. Yorum (:399-401): "Anything else (unknown id, changed ids) is data an attacker or a bad edit can change, and loses the flag." Kaydın `modelCodes` listesi karşılaştırılmaz. Uzak tablo gömülü tablodan önce eklenir (:286, :289) ve model kodu eşleşmesi kaydı olduğu gibi döndürür (:649-650): `var byCode = _profiles.FirstOrDefault(p => !p.AnyAcer && p.MatchesModelCode(identity)); if (byCode != null) return byCode with { MatchBasis = "exact model" };`. Board/family eşleşmelerinde bayrak bilerek atılır (:659-671); model kodu eşleşmesinde atılmaz.
- Etki: Yayınlanan tabloda gömülü doğrulanmış bir kaydın `id` ve `sensors` değerleri korunup `modelCodes` listesine bir model eklenirse o model ölçülmüş sayılır. Canlı sensör yoklaması atlanır (:349 `if (!layout.Verified && !_sensorProbeDone)`). `IsTemperatureMeasured` ilk örnekten itibaren true olur (:441, :8142). Fan eğrisi bu okumaya bakar (:9245). Sensör id'leri o modelde başka bir değere yanıt veriyorsa kodun :439-440'da tarif ettiği durum oluşur: "a machine whose id 1 answers the 55 °C system sensor instead of the die would ask for a third of full speed at 95 °C, and the 95 °C floor would never fire". Tabloyu değiştiren kişi id'leri seçemez (gömülü kayıtla aynı kalmak zorunda); belirleyebildiği bu id'lerin hangi modellere uygulandığı. Donanımın kendi termal koruması bu denetimde kontrol edilemedi.
- Düzeltme: `DowngradeUnconfirmed` içinde eşleşme kurallarını da karşılaştırın: gömülü kaydın `modelCodes` kümesiyle birebir aynı olmayan ya da gömülü kayıtta bulunmayan `boardPatterns`, `familyPatterns`, `anyAcer` taşıyan kayıt `verified` kaybeder. Daha basit: `Match` içinde model kodu eşleşmesinde bayrağı, gömülü doğrulanmış kaydın o model kodunu listeliyor olmasına bağlamak. "Gömülü doğrulanmış kayıt + bir fazla model kodu" testi ekleyin.
- Düzenleyici notu: Düzenleyici doğrulaması: `ProfileCatalog.cs:407-408` yalnız `Id` ve sensör id'lerini karşılaştırıyor, `:649-650` model kodu eşleşince profili olduğu gibi döndürüyor, `WmiHardwareController.cs:349` `layout.Verified` iken probu atlıyor. Eski SEC-07'nin düzeltmesinin kapsamadığı yol; SEC-07 bölüm 4'te KISMEN'e çekildi.

#### SEC-33 [ORTA] — Bellek temizleyicinin "yalıtılmış" klasörü `$env:SystemRoot\Temp` altında; kök yöneltilirse korumalı klasör yeniden adlandırılıp yerine DLL yerleştirilmiş kopya konabilir
- Konum: NitroLite.Windows/Core/MemoryCleanerService.cs:351, :360-361, :363-364, :368, :374 (BuildIsolatedLaunchScript); :432-440 (runas); dayanılan varsayım :339-342
- Durum: ŞÜPHELİ
- Mekanizma: `$dir = Join-Path (Join-Path $env:SystemRoot 'Temp') ('nitrolite-wmc-' + [guid]::NewGuid().ToString('N'))` (:351); `[void][System.IO.Directory]::CreateDirectory($dir, $acl)` (:361); `[System.IO.File]::Copy($src, $dst, $false)` (:363); `$hash = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash.ToLowerInvariant()` (:364); `$p = Start-Process -FilePath $dst ... -WorkingDirectory $dir ... -Wait` (:368). Rem'deki varsayım (:340-342) yalnız gerçek `%SystemRoot%\Temp` için geçerli. `$env:SystemRoot` saldırganın klasörüne yöneltilirse saldırgan üst klasördeki `FILE_DELETE_CHILD` hakkıyla korumalı alt klasörü yeniden adlandırabilir ve aynı adla kendi klasörünü koyabilir; özet geçerli kopya üzerinden alınır, Start-Process saldırganın klasöründen çalışır.
- Etki: "Bellek temizle" düğmesi yönetici onayıyla saldırganın klasöründen kod çalıştırır. SEC-29'den zayıf: :361–:368 arasındaki milisaniye ölçekli pencere; her düğme basışında yinelenebilir.
- Düzeltme: Yalıtım kökünü `[Environment]::GetFolderPath('Windows')` ile hesaplayın ya da uygulamada `Environment.SystemDirectory`'den türetilmiş yolu sabit metin geçirin. CreateDirectory sonrasında tam yolun güvenilir kökle başladığını denetleyin; başlamıyorsa araç çalıştırılmadan farklı çıkış koduyla çıkın.

**Aynı bulguyu ikinci denetçi de bağımsız olarak buldu** (yeri: `winsvc.md`, başlık: Bellek temizleyicinin izole klasörü `$env:SystemRoot`'a bağlı; üst klasör kullanıcıya ait olursa yarış kazanılabilir). Ek satırlar:

  - Konum: NitroLite.Windows/Core/MemoryCleanerService.cs:334-342 (varsayım), :351, :355-361, :363-364, :368
  - Durum: ŞÜPHELİ (ortam değişkeni aktarımı SEC-29 ile aynı; NTFS FILE_DELETE_CHILD davranışı çalışma zamanında test edilmedi)
  - Mekanizma: `$dir = Join-Path (Join-Path $env:SystemRoot 'Temp') ('nitrolite-wmc-' + [guid]::NewGuid().ToString('N'))`; güvenlik "C:\Windows\Temp lets users create entries but not delete or rename other users' entries" varsayımına bağlı. `SystemRoot` kullanıcı tarafından yeniden tanımlanırsa üst klasör kullanıcıya ait olur; kullanıcı `FILE_DELETE_CHILD` ile `[System.IO.Directory]::CreateDirectory($dir, $acl)` ile `[System.IO.File]::Copy($src, $dst, $false)` arasındaki boş klasörü silebilir, yerine junction koyabilir; kopya kullanıcının klasörüne düşer, `Get-FileHash` yine geçer, `Start-Process -FilePath $dst -WorkingDirectory $dir` kullanıcı yazılabilir klasörden çalışır.
  - Etki: "RAM temizle" tıklanınca ve ortam değişkeni önceden yönlendirilmişse dar bir yarış sonucu yönetici ayrıcalıklı işlemin çalışma klasörü kullanıcı yazılabilir olur. Diğer korumalar (sabit SHA-256, sınırlı DACL) durduğu için düşük; SEC-29 ile aynı kök neden.
  - Düzeltme: Üst klasörü `[Environment]::GetFolderPath('Windows')` üzerinden türet. Ek: CreateDirectory'den sonra klasöre tanıtıcı açıp `GetFinalPathNameByHandle` ile son yolun `...\Windows\Temp\nitrolite-wmc-*` altında olduğunu ve reparse noktası olmadığını doğrulayıp tanıtıcıyı işlem bitene kadar açık tut.
- Düzenleyici notu: İki denetçi bulguyu bağımsız buldu (ORTA / DÜŞÜK); ORTA bırakıldı. Kök neden SEC-29 ile aynı: yükseltilmiş betik güvenilir bir kökü ortam değişkeninden alıyor. Aynı iki çalışma zamanı olgusuna bağlı; "ŞÜPHELİ" etiketi duruyor.

#### SEC-34 [ORTA] — Tek örnek mutex'u başka bir süreç tarafından önceden oluşturularak uygulama başlatılamaz ya da donanım yazmaları kapalı moda sokulabilir
- Konum: NitroLite.Desktop/SingleInstanceGuard.cs:26, :29, :151-192, :283-291, :503; NitroLite.Desktop/Program.cs:145-149; NitroLite.Desktop/App.axaml.cs:101
- Durum: DOĞRULANDI (kod yolu izlendi; ön koşul: standart yerel kullanıcının `Global\` ad alanında mutex oluşturabilmesi — SeCreateGlobalPrivilege yalnız section nesneleri için gerekir)
- Mekanizma: `MutexName = @"Global\NitroLite_SingleInstance_Mutex_AN16"` sabittir ve `Acquire()` sahibin kim olduğunu hiç doğrulamaz. `CreateMutex` önce `if (MutexAcl.TryOpenExisting(name, UserMutexRights, out var existing))` dener (:283). (a) Saldırgan mutex'u kurbanın SID'ine (veya Everyone'a) `Synchronize|Modify` veren DACL'le oluşturup tuttuğunda açma başarılı olur, `createdNew = false` yazılır ve :162-164 `return new SingleInstanceGuard(null, null, isFirst: false);` döner; `Program.Main` bunu `SingleInstanceGuard.SignalExistingInstance(); return 0;` ile karşılar (Program.cs:145-149): NitroLite her başlatmada sessizce kapanır. (b) DACL kurbanı reddederse `UnauthorizedAccessException` yakalanır (:166) ve `IsAnotherCopyInThisSession()` yalnız bu oturumdaki `NitroLite.exe` süreçlerine bakar; saldırganın süreci başka adlıysa `refusedByAnotherSession = true` (:180) olur, `Local\` adı oluşturulur ve `OwnsMachineWideFor(name, true)` (:503) `false` döner; `App.axaml.cs:101` bunu `HardwareWritesAllowed = false` yapar. (c) Doğrulanmayan varyant: aynı adla başka nesne türü oluşturulursa :182-185 genel `catch (Exception ex)` yutar ve :191 `isFirst: !refusedByAnotherSession` ile kopyayı *sahip* sayar; tek örnek güvencesi kalkar.
- Etki: Başka bir yerel kullanıcı (aynı hesabın medium-IL süreci de) düşük maliyetli ve kalıcı bir hizmet reddi sağlar: NitroLite ya hiç açılmaz ya da fan/mod ayarlarının değiştirilemediği "ikinci oturum" modunda açılır; kullanıcı nedenini göremez.
- Düzeltme: "İkinci örnek" kararını nesnenin varlığından çıkarsamayın: TryOpenExisting başarılı olsa bile çalışan örneği pozitif doğrulayın — tek örnek pipe'ına meydan okuma gönderin ve `GetNamedPipeServerProcessId` ile sunucunun bu oturumdaki bir NitroLite.exe süreci olduğunu doğrulayın; doğrulama başarısızsa mutex'un "squatter" olduğu kabul edilip `Local\` adı sahiplenilsin (`ownsMachineWide: true`). `Global\` adının reddedilmesini "başka oturum" saymak yerine mutex sahibinin sürecini kontrol edin.
- Düzenleyici notu: Düzenleyici doğrulaması: `SingleInstanceGuard` mutex'un sahibini hiç doğrulamıyor; açma başarılı olursa `IsFirstInstance=false` ile sessiz çıkış, ret gelirse `OwnsMachineWide=false`, `App.axaml.cs:101` üzerinden `HardwareWritesAllowed=false`. İlgili eski bulgu: SEC-25 (KISMEN; kaza kaynaklı aynı sessizlik).

#### SEC-35 [DÜŞÜK] — `DirectoryTrust` dört iyi bilinen SID'in reddi listesidir; başka bir hesaba ya da gruba verilen yazma hakkı "güvenilir" sayılır
- Konum: NitroLite.Windows/Core/DirectoryTrust.cs:21-30, :68-73, :162, :203; NitroLite.Windows/Core/Hardware/Wmi/WmiWorkerLauncher.cs:149-156, :193; NitroLite.Windows/Core/ElevatedStartupService.cs:407
- Durum: DOĞRULANDI
- Mekanizma: `GrantsRights` yalnız `return sid.Value is UsersSid or EveryoneSid or AuthenticatedUsersSid or InteractiveSid;` (:73) ile döner; dosya ve her üst klasörün ACE'leri bu maskeyle taranır (:162, :203). Belirli bir kullanıcıya (`S-1-5-21-…-1005`), etki alanı grubuna, özel yerel gruba ya da servis hesabına verilen Modify/Write ACE'si hiçbir dalı tetiklemez ve `IsExecutableTrusted` `true` döner. ACL okunamadığında da `return true;` (:152, :187, :226). Bu yanıt iki yerde yönetici token'ı dağıtır: WmiWorkerLauncher.cs:193 (`runas` ile worker başlatma) ve ElevatedStartupService.cs:407 (görev kaydı). `IsTrustedHelperLocation` aynı şekilde fail-open (WmiWorkerLauncher.cs:153-155). Profildeki klasörlerde hiç ACL okunmadığı için (:142) kullanıcının kendi profile başka hesaplara verdiği paylaşımlar da görünmez.
- Etki: Yalnız alışılmadık bir yapılandırmada tetiklenir: uygulama klasörü `Users`/`Authenticated Users` yerine belirli bir hesaba ya da etki alanı grubuna paylaşılmışsa o hesap NitroLite.exe'yi değiştirip yükseltilmiş kod çalıştırabilir. Varsayılan ACL'lerde kontrol doğru çalışır.
- Düzeltme: Kredi mantığını tersine çevirin: dosya ve her üst klasörde değiştirme hakkı içeren her izin ACE'si, kimliği geçerli kullanıcı, SYSTEM, BUILTIN\Administrators değilse güvenilmez sayılsın; ACL okunamadığında yükseltilmiş başlatma reddedilsin (ya da kullanıcıya sorulsun). Profil altındaki yollar için de aynı okuma yapılsın.

**Aynı bulguyu ikinci denetçi de bağımsız olarak buldu** (yeri: `build.md`, başlık: DirectoryTrust yalnız dört iyi bilinen SID'i tarıyor ve profil altını ACL okumadan güvenli sayıyor). Ek satırlar:

  - Konum: NitroLite.Windows/Core/DirectoryTrust.cs:68-74, :142, :160, :198; çağıranlar WmiWorkerLauncher.cs:151, :193; ElevatedStartupService.cs:407
  - Durum: DOĞRULANDI
  - Mekanizma: `GrantsRights` yalnız `UsersSid or EveryoneSid or AuthenticatedUsersSid or InteractiveSid` için true (:73). Başka yerel hesaba ya da özel gruba verilmiş Allow ACE'si GetAccessRules döngülerinde (:160, :198) görünmüyor. `if (IsUnderUserProfile(executablePath)) return true;` (:142) profildeki her klasörü ACL okunmadan güvenli sayıyor. Yalnız DACL okunuyor (AccessControlSections.Access); sahibi başka kullanıcı olan klasörde sahibin örtük WRITE_DAC hakkı hesaba katılmıyor.
  - Etki: NitroLite başka hesapların yazabildiği bir klasöre kurulursa kontrol "güvenli" diyor; o hesap NitroLite.exe'yi değiştirebilir ve bir sonraki yükseltilmiş başlatma onu yönetici olarak çalıştırır. Tetikleyici nadir.
  - Düzeltme: Deny-listeyi allow-listeye çevirmek (geçerli kullanıcı, SYSTEM, Administrators dışındaki SID'e verilmiş değiştirme hakkı reddedilsin); profil kısayolu kaldırılsın ya da profil altında da ACL okunsun; klasör sahibi denetlensin.
- Düzenleyici notu: İki denetçi bulguyu bağımsız buldu; birleştirildi. Eski SEC-15'in (SÜRÜYOR) devamı; "profil altı ACL okunmadan güvenilir sayılıyor" kısmı eski bulgularda kayıtlı değildi. SEC-30 bu güvenin yükseltilmiş görev üzerindeki sonucudur.

#### SEC-36 [DÜŞÜK] — Worker'ın bağlantı reddi satırı hesap adlarını ham yazar
- Konum: NitroLite.Windows/Core/Hardware/Wmi/WmiWorkerServer.cs:155-162, NitroLite.Core/Redaction.cs:221-229
- Durum: DOĞRULANDI
- Mekanizma: Worker, istemci hesabını beklenen hesapla karşılaştırıp ikisini log satırına koyuyor: AppLog.Warn("--wmi-worker connection refused", $"client account '{clientUser}', expected '{identity.Name}'"). Yazıcıdaki temizlik (Redaction.ScrubUserName) yalnızca çalışmakta olan sürecin kendi Environment.UserName değerine eşleşen kelimeyi değiştirir (Redaction.cs:229). Satırı yazan süreç worker'dır; clientUser ile worker hesabı aynı değilse istemcinin adı aynen kalır.
- Etki: Dar: borunun DACL'si (WorkerPipe.cs:76) yalnızca worker'ın kendi hesabına erişim veriyor; başka hesap bu satıra ulaşmadan reddedilir. Ulaştığında reddedilen hesabın adı log dosyasına yazılır.
- Düzeltme: Satırda hesap adlarını yazmayın; eşitsizliği bir bayrakla bildirin.
- Düzenleyici notu: Eski SEC-27 (DÜZELTİLDİ) genel redaksiyonu kapatmıştı; bu satır onun kapsamına girmemiş.

#### SEC-37 [DÜŞÜK] — Log dosyasının ACL'si Windows'ta hiç ayarlanmıyor
- Konum: NitroLite.Core/AppLog.cs:216-226, NitroLite.Core/AppPaths.cs:88-91, NitroLite.Core/AppLog.cs:56
- Durum: ŞÜPHELİ
- Mekanizma: Log dosyası OpenForAppend ile açılıyor, Windows için izin ayarı yok (`if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UserRead | UserWrite;`). AppPaths.RestrictDirectoryPermissions Windows'ta hemen dönüyor (%LOCALAPPDATA% ACL'si kalıtılır). Dosyayı iki süreç yaratıyor: kullanıcı adına çalışan pencere ve runas ile yükseltilmiş worker; veri klasörü worker sürecinde Environment.GetFolderPath(LocalApplicationData) ile çözülüyor.
- Etki: Pencere dosyayı yarattığında klasörün ACL'si kalıtılır (başka yerel kullanıcılar okuyamaz). Worker'ın yarattığı durumda sahibi ve etiketi UAC ile hangi hesabın kimlik bilgileri verildiğine bağlı (ölçülmedi). Worker başka bir hesabın profiline yazarsa iki süreç farklı dosyaları kilitler ve worker'ın satırları kullanıcının paketine girmez.
- Düzeltme: Log dosyası ilk yaratıldığında Windows'ta da açık bir DACL uygulayın; worker'a veri klasörünün yolu komut satırı yerine başka yolla verilsin.

#### SEC-38 [DÜŞÜK] — Güncelleme bütünlüğü dosyayla aynı sunucudan gelen SHA-256'ya dayanıyor; imza yok
- Konum: NitroLite.Core/UpdateService.cs:68-70, :448-459, :598-611; NitroLite.Windows/WindowsUpdateService.cs:69-71, :82-86; NitroLite.Linux/LinuxUpdateService.cs:197-209; NitroLite.Core/Hardware/RemoteProfiles.cs:47-48
- Durum: DOĞRULANDI
- Mekanizma: Beklenen özet, indirme adresinin de geldiğı aynı api.github.com yanıtından okunur (:451-456): `asset.TryGetProperty("digest", out var d)` ve `sha = digest[prefix.Length..].Trim().ToLowerInvariant()`. İndirilen dosya bu özetle karşılaştırılır (:604-605: `var actual = Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant(); if (!string.Equals(actual, expectedSha256.Trim().ToLowerInvariant(), StringComparison.Ordinal)) return false;`), sonra açılır ve kurulur. İmza ya da açık anahtar yok; kod kendisi yazar (:68-70): "Trust rests on HTTPS to api.github.com plus the digest: NitroLite is unsigned, so a compromised GitHub account could publish a malicious build and this check would accept it."
- Etki: Özet bozuk indirmeye ve yalnız indirme yolunu ele geçirene karşı korur. Depoyu, hesabı ya da API yanıtını denetleyen biri dosyayı ve özetini birlikte belirler. Linux'ta paket `pkexec` ile root kurulur (LinuxUpdateService.cs:209). Bilinen sınırlama. Uzak profil tablosu da aynı güven kökünü paylaşır ve sürümsüz `main` dalından okunur (RemoteProfiles.cs:47-48).
- Düzeltme: Sürüm, dosya adı ve sha256 içeren küçük bir manifesti GitHub dışında tutulan anahtarla imzalayın (Ed25519/minisign), açık anahtarı uygulamaya gömün, DownloadAsync öncesinde doğrulayın. Windows alternatifi: Authenticode imzası ve InstallFromStaging öncesi doğrulama. Uzak tabloyu da imzalayın ya da etiketlenmiş kaynaktan okuyun.

#### SEC-39 [DÜŞÜK] — Paket indirmesinin gövdesi için son teslim ve iptal yok; yarı kalan dosya temizlenmiyor
- Konum: NitroLite.Core/UpdateService.cs:192, :259-263, :271-272, :502, :516-529, :534-538, :615; NitroLite.Windows/WindowsUpdateService.cs:62, :77, :96-101; NitroLite.Desktop/ViewModels/MainViewModel.Phase3.cs:1622, :1698-1705
- Durum: DOĞRULANDI
- Mekanizma: Paylaşılan istemci `Timeout = TimeSpan.FromSeconds(30)` (:192). Kod, ResponseHeadersRead ile bu sürenin üstbilgide bittiğini belirtir (:259-261), bu yüzden yalnız metadata okumasına ayrı gövde süresi ekler (:271-272). Paket gövdesini kopyalayan döngüde eşdeğeri yok (:522: `while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)`). Tek belirteç çağıranın, arayüz iletmez (:1705: `var result = await _updates.InstallAsync(pending, progress).ConfigureAwait(true);`). Geçici dosya %TEMP% altında (:502: `NitroLite-update-{Guid.NewGuid():N}.zip`), yalnız tamamlanan çağrının catch bloğunda (:534-538) ya da InstallAsync'ın finally'inde (:96-101) silinir; `NitroLite-stage-` klasörü de öyle (:615). Başlangıçta %TEMP%'i tarayan kod yok; tek süpürme `SweepLeftovers` yükleme klasörüne bakar (:1001, :1095).
- Etki: Bağlantı gövde sırasında sessizce durursa (uyku/uyanma, ağ değişimi, VPN kopması) indirme belirsiz süre bekler; `_updateBusy` true kaldığı için kart "indiriliyor" görünümünde takılır ve başka bir güncelleme denemesi hemen döner (:1622, :1698). Kullanıcının iptal yolu yok. Uygulama indirme ya da açma sırasında kapatılırsa %TEMP%'te 1 GiB'a kadar dosya kalır. ("Zaman aşımı üstbilgide biter" kodun kendi yorumuna dayanıyor; çalıştırılarak doğrulanmadı.)
- Düzeltme: DownloadAsync içinde gövde kopyasına bağlı iptal kaynağı ile donma süresi (ör. 60 s boyunca bayt gelmezse iptal) ve genel üst sınır. InstallAsync'a görünüm modelinden gerçek iptal belirteci, karta iptal komutu. Uygulama başlangıcında %TEMP% altındaki `NitroLite-update-*` ve `NitroLite-stage-*` öğelerini silin.

#### SEC-40 [DÜŞÜK] — Ayrıcalıksız yerel süreç, soket seliyle yardımcıyı meşru istemciye kapatabilir
- Konum: packaging/linux/nitrolite-helper.socket:13-14; NitroLite.Linux/LinuxHelperServer.cs:140, :250-253, :305, :356-365, :380-384, :78
- Durum: DOĞRULANDI
- Mekanizma: Soket herkese açık: `ListenStream=/run/nitrolite/helper.sock` / `SocketMode=0666` (socket:13-14). Kabul döngüsü her bağlantıyı yetkilendirmeden önce yuvaya sayar: `if (Volatile.Read(ref _active) >= MaxConnections) { client.Dispose(); continue; }` (:250-253), `public const int MaxConnections = 8;` (:140). Her yeni bağlantı bir `pkcheck` süreci başlatır (`_runner.Run(pkcheck, new[] { "--action-id", Action, "--process", subject }, TimeSpan.FromSeconds(10))`, :78; `Task.Run(() => _authorizer.IsAuthorized(client), ...)`, :384); reddedilen bağlantı en fazla 1 saniye yuva tutacak şekilde boşaltılır: `client.Shutdown(SocketShutdown.Send); limit.CancelAfter(TimeSpan.FromSeconds(1));` (:360-362), `while (await client.ReceiveAsync(sink, ...) > 0) {}` (:364).
- Etki: Aynı makinedeki başka bir kullanıcının süreci 8 yuvayı sürekli doldurup NitroLite'ın yeniden bağlanmasını engelleyebilir (yardımcı 60 s boşta kalınca bağlantıyı kapatır, :317). Fanlar tehlikede değil: yardımcı sahip bağlantısı kapandığında fanları otomatiğe iade eder (ReleaseManualAsync/HandBackFansAsync, :403-436), mevcut bağlantısı kopmayan istemci etkilenmez. Sonuç: saldırı sürdüğü sürece fan/güç ayarlarının değiştirilememesi (işlevsel yerel DoS).
- Düzeltme: pkcheck başlatmadan önce SO_PEERCRED ile alınan uid'yi logind'in etkin oturum kullanıcısıyla karşılaştırıp eşleşmeyeni hemen kapatmak (polkit kararı nihai denetim olarak kalır) ve/veya uid başına reddedilen bağlantı oranı sınırı; LingerAsync'teki 1 s beklemeyi yalnız gerçekten okuyan karşı taraf için uygulamak.

**Aynı bulguyu ikinci denetçi de bağımsız olarak buldu** (yeri: `build.md`, başlık: Linux yardımcısında yetkisiz bağlantılar da yetkili bağlantılarla aynı 8 yuvayı tutuyor). Ek satırlar:

  - Konum: NitroLite.Linux/LinuxHelperServer.cs:140, :250-253, :293-309, :343-345, :356-362, :148
  - Durum: DOĞRULANDI
  - Mekanizma: `if (Volatile.Read(ref _active) >= MaxConnections) { client.Dispose(); continue; }` (:250-253, MaxConnections = 8). Yuva ServeAsync girişinde `Interlocked.Increment(ref _active)` (:295) ile alınıyor ve yetkilendirme sırasında da tutuluyor; yetki başarısız olursa yanıt yazılıp LingerAsync ile 1 s bekleniyor (:307-308). Sayaç `finally` içinde azalıyor (:345). Yetkilendirme `DefaultAuthorizationTimeout = 15 s` (:148), pkcheck 10 s (:78).
  - Etki: `/run/nitrolite/helper.sock` herkese açık (nitrolite-helper.socket:14, SocketMode=0666). Oturumu etkin olmayan ya da başka hesaptan gelen süreç 8 bağlantıyı açık tutup yuvaları 10-16 s doldurabilir ve tekrarlayabilir; NitroLite'ın bağlantısı yetki denetimine girmeden kapatılıyor (:252). Sıcaklık riski yok (yardımcı bağlantı kopunca fanları iade ediyor).
  - Düzeltme: Yuva yetkilendirme sonrasında sayılsın; yetki bekleyen bağlantılar için ayrı küçük havuz.

#### SEC-41 [DÜŞÜK] — Helper systemd birimi /proc/sys ve /dev'yi açık bırakıyor; boş CapabilityBoundingSet gerçek bir sınır değil
- Konum: packaging/linux/nitrolite-helper.service.in:25-34 (özellikle :26, :27-28, :34)
- Durum: DOĞRULANDI
- Mekanizma: Birim "Everything else the helper does not need is taken away" (:26) diyor ama uygulanan küme: `ProtectSystem=strict` (:27), `ReadWritePaths=/sys` (:28), `ProtectHome=yes` (:29), `PrivateTmp=yes` (:30), `PrivateNetwork=yes` (:31), `RestrictAddressFamilies=AF_UNIX` (:32), `NoNewPrivileges=yes` (:33), `CapabilityBoundingSet=` (:34). systemd'ın ProtectSystem=strict kuralı /dev, /proc ve /sys API dizinlerini bilerek dışarır; bunlar ancak `PrivateDevices=`, `ProtectKernelTunables=`/`ProtectKernelLogs=` ve `ProcSubset=` ile kapatılır, üçü de birimde yok (:26-43). Sonuç: root uid'li yardımcı, sıfır yetenekle de `/proc/sys/kernel/core_pattern` ve `/proc/sys/kernel/modprobe` dosyalarını (DAC: fsuid 0 == inode sahibi 0) yazabilir; bunlar çekirdek tarafından tam yetkili kullanıcı-uzayı süreci başlatmak için kullanılır. PrivateDevices olmadan ana makinenin /dev'i görünür; root sahiplikli düğümler (`/dev/nvme0n1`, `/dev/sda`, `/dev/mapper/*` — `root:disk 0660`) uid 0 için sahibin rw bitiyle açılabilir (CAP_SYS_RAWIO gerektiren /dev/mem hariç).
- Etki: Doğrudan istismar yolu yok (yazma listesi istemci girdisiyle genişletilemez, LinuxHelperPolicy.cs:52-57). Bulgu, yardımcıdaki bir ayrıştırma/bellek hatasından *sonra* içindir: "yeteneksiz" root süreç /proc/sys ya da /sys/kernel/uevent_helper üzerinden tam yetkiyi geri alabilir ya da ham diski okuyabilir.
- Düzeltme: Birime `PrivateDevices=yes`, `ProtectKernelLogs=yes`, `ProcSubset=pid` (ProtectProc=invisible kullanılamaz, çağıranın pid'i görünmez olur), `SystemCallFilter=@system-service`, `MemoryDenyWriteExecute=yes` (.NET ile denenmeli), `UMask=0077` eklenmeli. `ProtectKernelTunables=yes` denenmeli, yalnız yazılan sysfs alt ağaçları (`/sys/devices`, `/sys/firmware/acpi`) `ReadWritePaths=` ile yeniden açılmalı. Birim dosyası nfpm.yaml/install.sh tarafından aynı kaynaktan üretildiği için tek yerde düzelir.

**Aynı bulguyu ikinci denetçi de bağımsız olarak buldu** (yeri: `build.md`, başlık: Linux yardımcı biriminde standart sertleştirme yönergeleri eksik). Ek satırlar:

  - Konum: packaging/linux/nitrolite-helper.service.in:27-43
  - Durum: DOĞRULANDI
  - Mekanizma: Birimde zaten var: CapabilityBoundingSet= (boş), NoNewPrivileges=yes, ProtectSystem=strict, ReadWritePaths=/sys, ProtectHome=yes, PrivateTmp=yes, PrivateNetwork=yes, RestrictAddressFamilies=AF_UNIX, RestrictSUIDSGID=yes, RestrictRealtime=yes, RestrictNamespaces=yes, LockPersonality=yes, ProtectControlGroups=yes, ProtectKernelModules=yes, ProtectClock=yes, ProtectHostname=yes, SystemCallArchitectures=native. Eksik: SystemCallFilter, ProtectKernelLogs, ProcSubset, PrivateDevices/DevicePolicy, MemoryDenyWriteExecute, UMask.
  - Etki: Kök olarak çalışan ve herkese açık unix yuvasında din yapan süreçte savunma derinliği eksikliği.
  - Düzeltme: `SystemCallFilter=@system-service`, `ProtectKernelLogs=yes`, `PrivateDevices=yes`, `ProcSubset=pid`, `MemoryDenyWriteExecute=yes`, `UMask=0077` (.NET ve pkcheck'in /proc/<pid>/stat okumasıyla sınanmalı).

#### SEC-42 [DÜŞÜK] — Yakalama betiği aygıt adlarını (`N: Name=`) kaydediyor; kişiselleştirilmiş Bluetooth adı sızabilir
- Konum: tools/linux-capture/nitrolite-capture.sh:189 (iddia :11-12); tools/linux-capture/samples/an16-41-ubuntu-26.04.txt:1026; .github/ISSUE_TEMPLATE/hardware-pilot.yml:23
- Durum: ŞÜPHELİ (koşul: bağlı bir Bluetooth aygıtının adı kullanıcı tarafından yeniden adlandırılmışsa; bu ad çekirdek tarafından aygıtın `N: Name=` değeri olur). Filtrenin yalnızca iki satırı attığı DOĞRULANDI.
- Mekanizma: `grep -v -E '^(U: Uniq=|P: Phys=)' /proc/bus/input/devices | sed 's/^/| /' >>"$TMP"` (189). `N: Name=` satırı aynen kalır; örnekte `| N: Name="SteelSeries Arctis Nova 7"` (1026) kaydedilmiş. README:14 ve betik :11-12 kullanıcı adının kaydedilmediğini söyler; hardware-pilot.yml:23 kullanıcıdan "Linux info capture" eklemesini ister.
- Etki: "Caner'in kulaklığı" gibi bir aygıt adı yakalamayı paylaşan kullanıcının adını taşır. Duyarlılık düşük.
- Düzeltme: `Bus=0005` (Bluetooth) ve USB aygıtlarının `N: Name=` satırını düş ya da anonimleştir; README'ye yaz.

#### SEC-43 [DÜŞÜK] — FPS raporu güvenlik zayıflatan öneriler içeriyor (HVCI kapatma, Defender'dan tüm D:\ hariç tutma)
- Konum: scripts/research/fps_analysis_report.md:271, :284, :493, :506-507, :513
- Durum: DOĞRULANDI.
- Mekanizma: `#### Recommendation 5: Disable Virtualization-Based Security / Memory Integrity (HVCI) for Competitive Esports Gaming` (271), `3. Switch the toggle from **On** to **Off**.` (284). Öneri 12'de: `5. Add your primary game library paths:` (506), `` - `D:\\` (if Drive D: is dedicated exclusively to games) or specific folders: `` (507). Raporun kendi notu bununla çelişir: `*Risk*: Files inside excluded directories are not scanned in real time by Defender. Safe as long as exclusions are limited strictly to official game installation directories.` (513).
- Etki: Genel depoda duran raporu izleyen kullanıcı bellek bütünlüğünü kapatır ve yalnızca oyun klasörlerini değil bir diskin tamamını gerçek zamanlı taramadan çıkarır; bu tür dışlamalar kötü amaçlı yazılım bırakma için tipik hedeftir.
- Düzeltme: İki öneriyi çıkarın ya da "sahibin kişisel makinesi, öneri değildir" diye işaretleyin; dışlamayı belirli oyun klasörleriyle sınırlayın, sürüm geneli seçeneği kaldırın.
- Düzenleyici notu: Düzenleyici doğrulaması: `scripts/research/fps_analysis_report.md:271`, `:284`, `:506-507` ve `:513` okundu. Rapor `scripts/research/` altında, kullanıcı belgesi değil; şiddet bu yüzden DÜŞÜK bırakıldı.

#### SEC-44 [DÜŞÜK] — Raporlar geliştiricinin kişisel makine envanterini (oyunlar, monitör, disk, zaman damgaları, PID'ler) yayımlıyor
- Konum: scripts/research/fps_analysis_report.md:19, :40-46, :76, :365-382; scripts/research/nitro_sense_analysis.md:153-180; scripts/research/mux_analysis_report.md:3-6
- Durum: DOĞRULANDI (veri dosyada). "Sızıntı" niteliği de doğrulandı (editör, 2026-12-08): depo herkese açık (`gh repo view canerztk8/NitroLite --json visibility` → `"visibility":"PUBLIC"`) ve yayımcı adı `packaging/winget/manifests/c/canerztk8/NitroLite/1.2.6/canerztk8.NitroLite.locale.en-US.yaml:5,8`'de `Caner Öztürk` olarak geçiyor; kişi teşhis edilebilir.
- Mekanizma: `| **DirectX User GPU Preferences Left Unassigned** | Registry `HKCU:\Software\Microsoft\DirectX\UserGpuPreferences`: `cs2.exe` is `GpuPreference=2;`, but `EscapeFromTarkovArena.exe`, ...` (fps:76); `| **Primary Display** | **Lenovo R27q-30** (`LEN67B4`, 27" Fast IPS) | ...` (fps:44); `| **14900** | `NitroSense.exe` | **166.73** | 93.86 | 612 | 28 | 1 (User) | 9956 (`sihost.exe`) | `C:\\Program Files\\WindowsApps\\...` (nitro_sense:159).
- Etki: Yüklü oyun listesi (Tarkov Arena, BF1/BFV, R6, FC24/26, OBS), özel profil adı "Oyun" (fps:19), monitör/disk/RAM envanteri, belirli tarih/saatlerde kapanma ve şarj olayları, PID'ler ve sürücü paket yolları açıkta. Ad, e-posta, seri numarası, MAC, kullanıcı adı, kullanıcı yolu bulunmadı (kanıt aşağıda); duyarsızlığı düşük ama kişinin kararlı bir parmak izidir.
- Düzeltme: Raporları depodan çıkarın ya da oyun listesini, zaman damgalarını ve süreç tablosunu ayıklayın; mimari analizi koruyun.
- Düzenleyici notu: Düzenleyici doğrulaması: depo görünürlüğü `gh repo view` ile okundu (`PUBLIC`); `canerztk8.NitroLite.locale.en-US.yaml:5` ve `:8` `Caner Öztürk`. Denetçinin yazdığı koşul böylece sağlandı; durum satırı ŞÜPHELİ'den DOĞRULANDI'ya çevrildi (yukarıda). Verilerin sahibi yayını bilerek yapıyor olabilir; bulgu bir hatırlatma.

### HW — Donanım ve termal güvenlik

#### HW-28 [ORTA] — Anormal sonlanmada sabit fan hızı Auto'ya bırakılmıyor (Acer servisi yolu ve Linux doğrudan sysfs yolu)
- Konum: NitroLite.Windows/Core/Hardware/Wmi/HybridHardwareController.cs:186-212; NitroLite.Windows/Core/Hardware/AgentHardwareController.cs:347-356; NitroLite.Windows/Core/AcerAgentClient.cs:1498-1522; NitroLite.Linux/LinuxHelperClient.cs:641-645; NitroLite.Linux/LinuxSysfsHardwareController.cs:517-578, :1180-1189; NitroLite.Desktop/App.axaml.cs:193, :202-203, :383-413; NitroLite.Desktop/ViewModels/MainViewModel.cs:10930-10934
- Durum: DOĞRULANDI (kod yolu). İki yan koşul çalışma zamanı bilgisi: .NET'in SIGTERM'de ProcessExit çalıştırmaması ve Acer servisinin istemci koptuğunda fan modunu kendiliğinden sıfırlayıp sıfırlamadığı. Uygulamada ikisine de dayanan mekanizma yok.
- Mekanizma: Fanları sabit hızda bırakmayan iki süreç-dışı koruma vardır ve ikisi de bu yollarda devre dışı kalır. (1) Windows'ta Acer servisi sağlıklıysa arka uç servistir, WMI işçisi hiç açılmaz: HybridHardwareController.cs:198-201 `if (await _serviceHealthy().ConfigureAwait(false)) { SetActive(false); return _agent; }` (varsayılan Models.cs:680 `UseDirectWmiBackend = true` ile servis önce denenir). Bu yolun Dispose'u sadece soketi kapatır: AgentHardwareController.cs:355 `_agent.Dispose();`, AcerAgentClient.cs:1513 `Disconnect();`. Servise "istemci gitti, fanları bırak" diyen istek, oturum, kalp atışı ya da bekçi süreci yok (AcerAgentClient durum bilgisi olmayan TCP istek/yanıt; fan yazması `PacketSetDeviceData, "FAN_CONTROL"`). (2) Linux'ta udev kuralı kuruluysa (kullanıcı arayüzünün önerdiği kurulum, IPlatformSetup.cs:51) yazmalar yardımcı sürece hiç uğramaz: LinuxHelperClient.cs:644-645 `var direct = _inner.WriteAllText(path, value); if (!direct.NeedsUdevRule) return direct;`. Yardımcının bağlantı kopunca fanları geri bırakan koruması (LinuxHelperServer.cs:404-414 ReleaseManualAsync → HandBackFansAsync) tetiklenmez. Denetleyicinin Dispose'u fanlara hiçbir şey yazmaz (LinuxSysfsHardwareController.cs:1180-1189), oysa Custom yazması çekirdeği elle Mod'a almıştır: SetKernelFanModeAsync :531 `_ => "1"` (pwmN_enable=1) ve :565-569 pwmN. Uygulama içi geri bırakma yalnız App.axaml.cs:193 `desktop.ShutdownRequested`, :202 `ProcessExit += OnProcessExit`, :203 `UnhandledException += OnUnhandledException` ile HandBackFansBestEffort (:397-413) üzerinden koşar; zorla sonlandırma, OOM kill ve kayıtlı olmayan sinyal bu yolları atlar. Uygulama `PosixSignalRegistration` kaydetmez (yalnız LinuxHelperHost.cs:50-51). Çökmüş bir oturum için "fanlar bizde kaldı" işareti taşınmaz; sonraki açılış kartı donanımın bildirdiği moda göre doldurur (ReadStateAsync :8819-8820) ve önce Auto yazmaz. Karşıt örnek: WMI işçisinde bu koruma var (WmiWorkerHost.cs:282-284 "when the window dies with one in place (killed, crashed, out of memory) the worker writes Auto once"; WmiWorkerServer.cs:488-513 ReleaseManualFans).
- Etki: Özel eğri ya da kaydırıcı etkinken uygulama öldürülürse/çökerse fanlar son yazılan sabit hızda (40 °C'de eğri 30-35 % yazmış olabilir) ve pwm_enable=1 ile kalır; 85/90/95 °C tabanlarını uygulayan hiçbir şey kalmaz. Kullanıcı uygulamayı yeniden başlatmadıkça ya da makine yeniden başlamadıkça oyun/yük sırasında CPU ve GPU kendi kısmasına ve en kötü durumda termal kapanmaya kadar ısınır. Windows'ta yalnız Acer servisi yolunda; Linux'ta udev kuralı kurulu her makinede (oturum kapatma sırasında SIGTERM ile de).
- Düzeltme: (a) GameSessionRecoveryState örneğindeki gibi kalıcı "sabit fan hızı bizde" işareti: ilk Custom/eğri yazmasından önce set, onaylanan Auto'dan sonra temizle; açılışta işaret duruyorsa fan modu ne olursa olsun önce bir kez `SetFanModeAsync(FanMode.Auto)` yazıp ardından kartı donanımdan oku. (b) Linux'ta uygulamada `PosixSignalRegistration.Create(PosixSignal.SIGTERM/SIGINT, ...)` ile RestoreFansToAutoBlocking çağır. (c) Acer servisi yolunda kısa süreli bekçi ya da belgelenmiş sınırlama.
- Düzenleyici notu: Düzenleyici doğrulaması: `HybridHardwareController.cs:198-201` servis sağlıklıysa WMI işçisi hiç açılmıyor; `AgentHardwareController.cs:355` Dispose yalnız `_agent.Dispose();` (soket kapanır); `LinuxHelperClient.cs:644-645` doğrudan yazma önce deneniyor; `LinuxSysfsHardwareController.cs:1180-1189` Dispose fanlara hiçbir şey yazmıyor.

#### HW-29 [ORTA] — Kaydırıcı ve eğri düzenleyicisi yazmaları yazma kapısı içinde yeniden denetlenmiyor; Auto geri bırakmasının ardından sabit hız yazılabiliyor
- Konum: NitroLite.Desktop/ViewModels/MainViewModel.cs:3041-3061, :9222-9253, :8516-8529, :8558-8570, :10858-10860, :11054-11062 (korumalı yollar: :8757, :9186-9191)
- Durum: DOĞRULANDI
- Mekanizma: Fan döngüsünün okuma kaybı/red hakkındaki geri bırakması önce kapıyı tutup Auto yazar, kapıyı bırakır ve ancak sonra kartı Auto'ya çeker: :8516 `if (!await _writeGate.WaitAsync(FanHandbackGateTimeout)...)`, :8525 `ok = await _hardware!.SetFanModeAsync(FanMode.Auto).ConfigureAwait(false);`, :8529 `_writeGate.Release();`, ardından :8558 `_handBackPending = true;` ve :8559-8563 `RunOnUi(() => { ... SelectedFanMode = ... FanMode.Auto ... })`. Kapı tutulurken kart hâlâ Custom'dır ve kaydırıcılar görünürdür. `ApplyCustomFanAsync` denetimleri kapının dışında yapar (:3048-3049 `if (_hardware == null || GameActive || FanWritesBlocked) return;` / `if (SelectedFanMode?.Mode != FanMode.Custom) return;`) ve kapı içinde koşul eklemez: :3059-3061 `bool ok = await RunWriteAsync(() => _hardware.SetFanModeAsync(FanMode.Custom, cpuPercent, gpuPercent), Labels.FanMode).ConfigureAwait(true);`. Aynı biçimde `ApplyCurveToHardwareAsync` :9234'te kartı kendisi Custom yapar ve :9251-9253'te `RunWriteAsync(() => hardware.SetFanModeAsync(FanMode.Custom, cpu, gpu), Labels.FanCurve)` yazar. `RunWriteAsync` yalnız ikinci oturum denetimi yapar (:11057), sonra :11059-11062 `await _writeGate.WaitAsync()` / `bool ok = await write()` — `_disposed`, `_handingBackFans`, `_handBackPending` ya da kart durumu bakılmaz. Buna karşılık diğer iki sabit hız yolu bunu kapı içinde denetler: :8757 `if (_disposed || _handingBackFans || FanWritesBlocked || SelectedFanMode?.Mode != FanMode.Custom) return;` ve :9186-9191 `if (choice.Mode == FanMode.Custom && (_handBackPending || SelectedFanMode?.Mode != FanMode.Custom)) { handedBack = true; return Task.FromResult(true); }`. Sıralama: 400 ms gecikmeli kaydırıcı/eğri yazması (:798-799 `_customFanDebounce`/`_curveDebounce`) dış denetimlerden geçerken kapı geri bırakma tarafından tutuluyorsa, Auto bitince kapıyı alır ve son donanım yazması `Custom, cpu, gpu` olur; hemen ardından UI yazması kartı Auto'ya çeker ve SyncFanLoop (:2986-2987) döngüyü durdurur. Aynı pencere temiz çıkışta da var (CleanExitAsync → RestoreFansToAutoAsync :10898-10914); Debouncer.Dispose (:11615-11621) yalnız henüz başlamamış eylemi iptal eder.
- Etki: Fanlar sabit hızda (taban, sayfa sıcaklığından hesaplanır; okuma yoksa FanActingTemperature() 0 döner ve EffectiveCustomPercents() ham kaydırıcı değerini verir), kart Auto gösterir, döngü kapalıdır ve hiçbir taban uygulanmaz. Eğri silahlı değilse çıkışta `FansNeedHandBack` (:10858-10860: `SelectedFanMode?.Mode == FanMode.Custom || CurveEnabled`) yanlış döner, "The fans were left as they are on exit" (:10881) loglanır ve çıkış geri bırakması atlanır; HW-28'deki yollarda hız yeniden başlatmaya kadar kalır. Pencere dar (Auto yazmasının sürdüğü ~0,3 sn – birkaç sn) → ORTA.
- Düzeltme: Her iki yöntemde lambda içine, ApplyFanModeAsync'teki gibi kapı içi denetim: `_disposed || _handingBackFans || _handBackPending || FanWritesBlocked || GameActive || SelectedFanMode?.Mode != FanMode.Custom` doğruysa yazmayı atlayın ve durumu "Auto" bildirin. ApplyCurveToHardwareAsync kartı `_handBackPending`/`_handingBackFans` iken Custom'a çevirmesin. UI kaynaklı sıcaklık için okuma yaşı (IsFanReadingStale) dikkate alınsın.
- Düzenleyici notu: Düzenleyici doğrulaması: `MainViewModel.cs:3048-3049` denetimleri kapının dışında yapıyor, `:3059-3061` kapı içindeki yazmaya koşul eklemiyor; `RunWriteAsync` (`:11057-11062`) yalnız ikinci oturumu denetliyor. Karşıt örnek: `:8757` ve `:9186-9191` aynı koşulu kapı içinde arıyor.

#### HW-30 [ORTA] — İlk telemetry örneğinde iki fan da 0 RPM ise sensör düzeni oturum sonuna kadar "doğrulanmamış" kalır
- Konum: NitroLite.Core/Hardware/Wmi/SensorDiscovery.cs:49-51; çağıran: NitroLite.Windows/Core/Hardware/Wmi/WmiHardwareController.cs:349-359, 434-449
- Durum: ŞÜPHELİ (fan dururken firmware'ın 0 RPM mi yoksa başka değer mi döndüğü çalışma zamanı bilgisi; RuntimeSensorVerification.cs:26 "a parked fan reporting 0" olasılığını kabul eder)
- Mekanizma: `Resolve` iki takometreyi de varlık kanıtı olarak ister: `bool cpuFan = TryGet(answered, CpuFanRpm, out var cpuRpm) && SensorPlausibility.IsPresentFanRpm(cpuRpm); bool gpuFan = ...; if (!cpuFan && !gpuFan) return null;` (IsPresentFanRpm 1 RPM altını kabul etmez). "Fanlar park halinde" yanıtı "bu id'ler yok" yanıtıyla aynı sonucu üretir. Çağıran probe'ü bir kez çalıştırır: `if (answered) { _discoveredSensors = discovered; _sensorProbeDone = true; }` ve `tachometerConfirmed = layout.Verified || _discoveredSensors != null` oturum boyunca false kalır → `IsTemperatureMeasured = false`, `IsFanRpmMeasured = false`. profiles.json içinde yalnız AN16-41 `verified: true` taşır.
- Etki: Oturum soğuk bir makinede başlarsa ve ilk yanıtlayan örnekte iki fan da duruyorsa, fanlar sonra dönmeye başlasa bile ölçülen RPM, fan durma gözcüsü ve özel fan eğrisi (`followCurve = ... (_temperatureConfirmed || _sensorTrust.RuntimeVerified)`, MainViewModel.cs:9245) rescan yapılıncaya kadar kapalı kalır.
- Düzeltme: `Resolve` üç durum döndürmeli (doğrulandı / çürütüldü / fanlar duruyor — belirsiz); belirsiz durumda `_sensorProbeDone` true yapılmamalı, sonraki örneklerde probe yinelenmeli.

#### HW-31 [DÜŞÜK] — Linux'ta eksik takometre "ölçülmüş 0 RPM" olarak raporlanıyor; fan-durması bekçisi yanlış arıza verebilir ve makineyi Eco/Quiet'a alabilir
- Konum: NitroLite.Linux/LinuxSysfsHardwareController.cs:311-325; NitroLite.Linux/LinuxHwmon.cs:30, :107-108, :131-136, :169-173; NitroLite.Core/FanStallWatchdog.cs:113-120; NitroLite.Desktop/ViewModels/MainViewModel.cs:8254-8264, :8276-8289
- Durum: DOĞRULANDI (kod yolu). Tetikleyici ortam koşulu: `acer` hwmon aygıtının tek `fan*_input` sunması ya da bir fan okumasının başarısız olması.
- Mekanizma: LinuxSysfsHardwareController.cs:311 `var measured = sample.HasMeasuredFanRpm;` ve LinuxHwmon.cs:30 `public bool HasMeasuredFanRpm => CpuFanRpm.HasValue || GpuFanRpm.HasValue;` — tek fan yanıtladığında ölçüm bayrağı ikisi için de doğru; eksik fan `?? 0` ile sıfıra çevrilir: :319-325 `CpuFanSpeed = measured ? sample.CpuFanRpm ?? 0 : DeriveRpm(...)`, `GpuFanSpeed = measured ? sample.GpuFanRpm ?? 0 : DeriveRpm(...)`, `IsFanRpmMeasured = measured`. Eksik girdi PlausibleFan ile null olur (:133), "takometre yok" bilgisi "fan durdu"ya dönüşür. `ReadIndexed` listeyi sıkıştırır (:169-173): yalnız `fan2_input` yanıtlıyorsa değeri `FanRpms[0]` olur ve CPU fanı olarak gösterilir. Windows bu durumu ikisi birden yanıtlayana kadar ölçülmemiş sayar (WmiHardwareController.cs:331 "true only when both tachometers answered", AcerAgentClient.cs:806). Bekçi ölçülen değeri yargılar: FanStallWatchdog.cs:117-118 `if (temperatureC < HotTemperatureC) return null; if (fanRpm >= StallRpm) return null;` (88 °C, 400 RPM, 10 sn). `ObserveFanStall` :8254'te yalnız `IsFanRpmMeasured` olmadığında resetler, sonra :8263-8264 `_fanStall.Observe(data.CpuTemperature, data.GpuTemperature, data.CpuFanSpeed, data.GpuFanSpeed, ...)`; hükümle `FanProtectionOn` açıkken :8286-8289 `SelectedMode = protective` (Eco ya da Quiet) ve `ApplyModeAsync(protective.Mode, remember: false)`.
- Etki: Tek takometreli (ya da bir fan okuması başarısız) `acer` hwmon aygıtında CPU ya da amdgpu sıcaklığı 10 sn boyunca ≥ 88 °C kalırsa (oyunda olağan) uygulama "The fan appears to be stopped" yazar, durumu FanStallDetected yapar ve fan koruması açıksa makineyi oturumda bir kez Eco/Quiet'a çeker: yanlış arıza iletisi ve istenmeyen güç düşüşü. Termal olarak güvenli yön → DÜŞÜK.
- Düzeltme: `LinuxSensorSample` fanları dizinle taşısın (fan1→CPU, fan2→GPU, yoksa null) ve MonitorData fan başına ölçüm bayrağı ya da null değere izin versin; bekçiye yalnız kendi takometresi yanıtlayan fan verilsin.

#### HW-32 [DÜŞÜK] — Reddedilen Auto geri bırakması her fan adımında yeniden deneniyor ve loglanıyor; sabit hız yazmalarındaki sınırlama burada yok
- Konum: NitroLite.Desktop/ViewModels/MainViewModel.cs:8317-8322, :8381-8389, :8490-8492, :8538-8543; NitroLite.Core/Hardware/Wmi/ReadBackPolicy.cs:316-326, :510-525; NitroLite.Core/AppLog.cs:30
- Durum: DOĞRULANDI
- Mekanizma: Sabit hız yazmaları için sınır var (`FanWriteRefusalLimit = 3`, :8638; :8317'de hand-back'e geçilir). Auto yazması reddedildiğinde HandBackOnLostTemperatureAsync bayrağı set etmeden döner: :8538-8543 `if (!ok) { // Not remembered as done: the next step tries again ... AppLog.Warn("The fans could not be set to automatic", "the hardware write was refused"); return; }` ve StepFanAsync her adımda (1,5 sn, FanCurveLoop.cs:24) yeniden çağırır: :8387-8388 `_handedBackOnLostTemperature = false; await HandBackOnLostTemperatureAsync()`. İlk "okuma kaybı" uyarısı tek seferlik (`_warnedLostTemperature`, :8500-8505), red uyarıları (:8518, :8534, :8541) her adımda yazılır. Her çağrı ReadBackPolicy.ApplyAsync içinde en fazla üç yazma dener: :316 `for (int attempt = 1; attempt <= MaxAttempts; attempt++)`, :320-326 `if (!accepted && !readBackAfterRefusal) { ... continue; }` (denemeler arasında bekleme yok). Yetenek bu oturumda daha önce doğrulandıysa kapatılmaz ve her çağrı üç denemeyi yine yapar: :510-525 `if (_confirmedThisSession.Contains(capability)) { ... "it worked earlier this session, so it stays on" ... }`.
- Etki: Donanım Auto yazmasını sürekli reddederse (ör. NitroSense aynı kaydı sahiplenince, ReadBackPolicy.cs:129-131 "because a service owns the register"; ya da Linux'ta yardımcı yok ve udev kuralı yokken) kalan oturum boyunca 1,5 saniyede bir Auto denemesi (WMI yolunda oturum içinde doğrulanmışsa adım başına 3 çağrı) ve adım başına 1-2 uyarı satırı. 1 MB'lık log (AppLog.cs:30 `MaxLogBytes = 1024 * 1024`) birkaç saat içinde döner ve olayın nedenini anlatan başlangıç/algılama satırları kaybolur. DÜŞÜK.
- Düzeltme: Auto geri bırakması için geri çekilme/üst sınır (denemeler arası süreyi 1,5 sn'den 30-60 sn'ye çıkar, N başarısızlıktan sonra kartı Auto yapıp döngüyü durdur) ve red uyarılarını tek seferlik bayrakla loglama.

### DATA — Veri bütünlüğü: kayıp güncelleme, bozuk dosya, yarı kalan durum

#### DATA-21 [ORTA] — Açık pencere ile `--cli uninstall-cleanup` aynı ayar dosyasını ayrı kopyalardan yazar; pencere, silinmiş okul modu kaydının üstüne `SchoolModeEnabled: true` yazar
- Konum: NitroLite.Desktop/Program.cs:203-216, :224, :238; NitroLite.Desktop/CliTaskRunner.cs:388-389, :418-424; NitroLite.Core/SchoolModeService.cs:410-412, :449-474, :832; NitroLite.Desktop/ViewModels/MainViewModel.cs:11453-11475, :1378, :2086-2090, :7867, :10787-10800
- Durum: DOĞRULANDI
- Mekanizma: `retry-mode-route` dışındaki her `--cli` komutu başka örnek çalışırken yalnız uyarı basar ve devam eder (Program.cs:210-214: "The settings file is last-writer-wins between a running window and this process, and the window owns the hardware" … `Console.Error.WriteLine(Loc.T("NitroLite açık; çalışan pencere bu ayarı bir sonraki döngüsünde değiştirebilir."));`). Komut kendi sürecinde dosyayı baştan okur (:224 `AppHost.CreateServices(oneShot: true)`), `uninstall-cleanup` okul modunu geri alır (CliTaskRunner.cs:422 `await school.DisableAsync()`), geri alma kaydı silinir (SchoolModeService.cs:461 `if (!HasPending(backup)) DeleteBackup();` → :832 `File.Delete(path)`), `settings.FanCurveEnabled = false; settings.SchoolModeEnabled = false;` yazar (:388-389) ve kaydeder (Program.cs:238). Açık pencerenin belleğindeki `_settings` nesnesinde `SchoolModeEnabled` hâlâ `true`; pencerenin ilk kaydı (herhangi bir ayar, oyun oturumu, yenileme hızı otomasyonu, çıkıştaki fan iadesi MainViewModel.cs:10934) nesnenin tamamını yazar (:11470) ve `true` geri gelir. Pencere dosya değişince yeniden okumaz; `_settingsSavesBlocked` (:11457) yalnız uygulama içi yedek geri yüklemesini kapsar. Sonraki açılışta `_schoolModeOn = settings.SchoolModeEnabled;` (:1378) anahtarı açık gösterir, `RecoverOrphanedBackupAsync()` (:7867) SchoolModeService.cs:412 `if (_settings.SchoolModeEnabled) return false;` ile hiçbir şey yapmaz.
- Etki: Belgelenen komut (`NitroLite.exe --uninstall-cleanup --yes`) pencere açıkken çalıştırılırsa kayıt silinmiş ama bayrak açık kalır. Sonraki açılışta makine kullanıcı değerlerinde olduğu hâlde uygulama okul modunu açık sanır: klavye aydınlatması her açılışta karanlığa zorlanır (:10796-10800 `if (_settings.IsBacklightOff || SchoolModeKeepsKeysDark)` → `await _hardware.TurnOffLightingAsync()`), pil tarafındaki CPU boost yazması reddedilir (:2086-2090 `Status = Labels.BoostHeldBySchoolMode;`), anahtar kapatıldığında geri yüklenecek kayıt yoktur (:456). `FanCurveEnabled = false` kararı da pencere tarafından geri yazılır.
- Düzeltme: Ayar ya da kayıt değiştiren her `--cli` komutunu (en azından `uninstall-cleanup`) başka örnek çalışırken reddetmek (retry-mode-route gibi, Program.cs:203-208); ya da temizliği tek örnek kanalı üzerinden açık pencereye devretmek; ya da pencereyi kayıttan önce dosyanın diskte değişip değişmediğini kontrol edip yeniden okumaya zorlamak.

**Aynı bulguyu ikinci denetçi de bağımsız olarak buldu** (yeri: `race.md`, başlık: Tek seferlik CLI komutu ile çalışan pencere aynı settings.json dosyasını oku-değiştir-yaz yapıyor; kayıp güncelleme). Ek satırlar:

  - Konum: NitroLite.Desktop/Program.cs:210-215, :229-238; CliTaskRunner.cs:299, :310, :388-389; AppHost.cs:376; MainViewModel.cs:11470
  - Durum: DOĞRULANDI
  - Mekanizma: CLI ayarları bir kez okur (AppHost.cs:376 `SettingsManager.LoadSettings(...)`), kendi kopyasında değiştirir (`if (current is OperatingMode previous) settings.LastOperatingMode = previous;` CliTaskRunner.cs:299; `settings.FanCurveEnabled = false; settings.SchoolModeEnabled = false;` 388-389) ve bütün dosyayı yazar (Program.cs:238 `SettingsManager.SaveSettingsAtomic(services.SettingsPath, services.Settings)`). Pencere `_settings` kopyasını bellekte tutar, yeniden yüklemez, her değişiklikte bütün dosyayı yazar (MainViewModel.cs:11470). Koruma: `retry-mode-route` pencere çalışırken reddedilir (Program.cs:203-208); diğer komutlar için yalnız stderr uyarısı ("The settings file is last-writer-wins between a running window and this process", 210-215).
  - Etki: Pencere açıkken `--cli optimize` çalıştırılırsa CLI'in yazdığı `LastOperatingMode`, pencerenin bir sonraki `SaveSettings()` çağrısıyla silinir; sonraki `restore-optimize` gerçek önceki mod yerine `settings.LastOperatingMode ?? OperatingMode.Default` (CliTaskRunner.cs:310) ile Default'a döner. Tersi yönde `uninstall-cleanup`'ın kapattığı `FanCurveEnabled`/`SchoolModeEnabled` pencere tarafından yeniden açılabilir.
  - Düzeltme: `retry-mode-route` reddini ayar dosyasına dokunan diğer komutlara genişletmek (pencere çalışırken `optimize`/`restore-optimize`/`uninstall-cleanup` 1 ile bitsin) ya da komutu çalışan pencereye iletip pencere yazsın; en azından CLI yalnız kendi alanlarını yeniden okunan dosya üzerine birleştirsin.
- Düzenleyici notu: İki denetçi bulguyu bağımsız buldu (ORTA / DÜŞÜK); birleştirildi ve ORTA bırakıldı. Eski DATA-11'in (SÜRÜYOR) somut sonucu; DATA-11 bölüm 4'te açık kalır.

#### DATA-22 [ORTA] — Yönetici olarak çalışan NitroLite'nin oluşturduğu veri dosyaları Yüksek bütünlük etiketi taşır; sonraki normal çalıştırma ayar kaydedemez, log yazamaz ve hata da göstermez
- Konum: NitroLite.Windows/Core/ElevatedStartupService.cs:34-38, :222, :297; NitroLite.Windows/Core/Hardware/Wmi/WmiWorkerLauncher.cs:197; NitroLite.Desktop/Program.cs:478; NitroLite.Core/AppPaths.cs:65, :84; NitroLite.Core/AtomicFile.cs:51-54, :60-64, :68, :70-76; NitroLite.Core/AppLog.cs:118-121, :145, :168-172, :188-196, :231-232; NitroLite.Desktop/ViewModels/MainViewModel.cs:11470-11475; NitroLite.Core/SchoolModeService.cs:832; NitroLite.Windows/Core/SystemToolsService.cs:1267-1270
- Durum: ŞÜPHELİ (Yüksek bütünlüklü sürecin oluşturduğu *dosyaların* da Yüksek etiket alması Windows davranışıdır; burada sınanamadı)
- Mekanizma: "Yönetici olarak otomatik başlatma" seçeneği uygulamanın tamamını yükseltilmiş çalıştırır (ElevatedStartupService.cs:36-37 "A scheduled task with <c>RunLevel HighestAvailable</c> starts NitroLite with the elevated token once, at logon"; `principal.RunLevel = 1;` :222, `<RunLevel>HighestAvailable</RunLevel>` :297). Uygulama kendi iletilerinde de yönetici olarak başlatmayı önerir (WmiWorkerLauncher.cs:197 "start NitroLite as administrator, or move it under your own profile or into Program Files"; Program.cs:478 "Start NitroLite as administrator and run the command again."). Veri klasörünü ve dosyalarını hangi bütünlük düzeyi yazarsa o oluşturur (AppPaths.cs:65 `Directory.CreateDirectory(dir);`); kodda Windows tarafında etiket işlemi yok (AppPaths.cs:84 "Windows needs nothing here: %LOCALAPPDATA% is already per-user and its ACL is inherited"). Depo, işletim sistemi kuralını kanal için kaydetmektedir: WorkerPipe.cs:12-13 "An elevated process creates objects with a High mandatory integrity label, and a medium-integrity client cannot write to a High object however generous its DACL is". Aynı kural dosyalar için geçerliyse, yükseltilmiş örneğin oluşturduğu/yerine koyduğu `settings.json`, `nitrolite.log`, `nitrolite.log.lock`, `school_mode_backup.json` Yüksek etiketli olur. Normal (Medium) örnek kaydederken AtomicFile.cs:60 `File.Move(path, backupPath, overwrite: true);` reddedilir (yalnız :64'te loglanır), :68 `File.Move(tmp, path, overwrite: true);` `UnauthorizedAccessException` fırlatır, :70-76 geçici dosyayı silip istisnayı yükseltir; pencerede yalnız `AppLog.Warn("The settings could not be saved", ex.Message); return false;` (MainViewModel.cs:11474-11475) olur ve çağıranların çoğu sonucu yok sayar. Log da susar: AppLog.cs:231 `new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)` için yalnız `catch (IOException)` (:232) denenecektir; erişim reddi :168-172 üzerinden `Write`'ın boş catch'ine (:118-121) düşer ve satır kaybolur. Yan etki: yükseltilmiş PowerShell'in yazdığı `%TEMP%\nl_*_err_<guid>.log` (SystemToolsService.cs:1267-1270) normal süreç tarafından silinemez.
- Etki: Kullanıcı yönetici otomatik başlatmayı bir kez açıp sonra kapatır ya da iletilere uyarak bir kez yönetici olarak çalıştırıp sonra normal başlatırsa, o andan sonra her ayar değişikliği pencerede kabul edilir, çıkışta kaybolur; log yazılmadığı için sorunun izi kalmaz; okul modu geri alma kaydı silinemez; `--cli` komutları kaydedemediğini söylemez. Kullanıcıya hiçbir hata gösterilmez.
- Düzeltme: Yükseltilmiş örneğin kullanıcı verisi dosyalarına sahip olmasını engellemek: pencereyi `asInvoker` tutup yalnız yardımcıyı yükseltmek (mevcut UAC yolu), ya da uygulama kendini yükseltilmiş görünce veri klasörünü ve dosyalarını açık bir Medium etiketiyle oluşturmak (WorkerPipe'ın kanal için yaptığı düzeltmenin dosya karşılığı: `SetSecurityInfo` + `LABEL_SECURITY_INFORMATION` ya da `icacls /setintegritylevel M`). Ek: kaydetme ve log açma başarısızlıklarında `UnauthorizedAccessException` durumunu kullanıcıya görünür durum satırıyla bildirmek; CLI'da başarısız kaydı konsola yazmak.
- Düzenleyici notu: "ŞÜPHELİ": dosyaların yükseltilmiş süreçten Yüksek bütünlük etiketi alması beklenen Windows davranışıdır, burada sınanmadı. Depoda bütünlük etiketi ayarlayan kod yok (`setintegritylevel`, `LABEL_SECURITY_INFORMATION`, `IntegrityLabel` aramaları sıfır eşleşme). Doğrulama adımı bölüm 6'da.

#### DATA-23 [DÜŞÜK] — Sert kapanma (güç kesintisi, süreç sonlandırma) sonrası geçici dosyaları temizleyen bir süpürme yok
- Konum: NitroLite.Core/AtomicFile.cs:51, :54, :68, :70-76; NitroLite.Core/UpdateService.cs:181, :502, :517, :534-537, :615-616, :627, :1095, :1217-1229
- Durum: DOĞRULANDI
- Mekanizma: Geçici dosya `var tmp = path + ".tmp." + Guid.NewGuid().ToString("N");` (AtomicFile.cs:51), :54 `WriteTemporary(tmp, contents);`, :68'de taşınır; silinmesi yalnız istisna yolunda (:70-76). :54 ile :68 arasında süreç öldürülürse `<dosya>.tmp.<guid>` veri klasöründe kalır; başlangıçta bu klasörü süpüren kod yok (tek süpürücü UpdateService.cs:1095 `CleanUpPreviousVersion() => SweepLeftovers(AppContext.BaseDirectory);` yalnız kurulum klasörüne bakar). Güncelleyicide `NitroLite-update-{Guid}.zip` (:502) ve `NitroLite-stage-<guid>` (:615-616) yalnız yakalanan istisnada (:534-537, :627) ve çağıranın finally'inde (WindowsUpdateService.cs:100, LinuxUpdateService.cs:232) silinir. Zip üst sınırı `MaxDownloadBytes = 1 GiB` (:181).
- Etki: Her sert kapanmada veri klasöründe küçük bir kopya, kesilen her güncellemede %TEMP%'te paket boyutuna kadar zip ve klasör birikir. İşlevsel bozukluk yok; yalnız disk kullanımı.
- Düzeltme: Başlangıçta (tek örnek kilidi alındıktan sonra) veri klasöründeki `*.tmp.*` dosyalarını ve %TEMP%'teki bir günden eski `NitroLite-update-*.zip` / `NitroLite-stage-*` girdilerini silmek; `SweepLeftovers` bu iki konumu da kapsasın.

#### DATA-24 [DÜŞÜK] — Disk dolu ya da dosya kilitliyken kaybedilen satırlar iz bırakmıyor
- Konum: NitroLite.Core/AppLog.cs:134-172, :186-208
- Durum: DOĞRULANDI
- Mekanizma: Kilit alınamadığında satır _pending kuyruğuna alınıyor, sınır aşılırsa _dropped sayılıyor ve sonraki başarılı yazımda "Log lines were dropped" çıkıyor. Yazmanın kendisi başarısız olursa (AppendToFile özel durumu: disk dolu, dosya başka süreçte kilitli) _pending.Clear() çağrılmaz, _dropped artmaz; _retryAfter yalnızca kilit alınamadığında ayarlanır, bu yüzden her log çağrısı yeniden disk yazısı dener.
- Etki: Disk dolduğunda ya da virüsten koruma dosyayı kilitlediğinde kaybedilen satırların sayısı ve olduğu hiçbir yere yazılmaz; kullanıcı logda arıza anına ait satırları görmeyebilir.
- Düzeltme: AppendToFile özel durumunda satırları kuyrukta tutun, ayrı bir sayaçla işaretleyin, ardışık başarısızlıklarda geri çekilme süresi uygulayın.
- Düzenleyici notu: Günlüğün bütünlüğüyle ilgili olduğu için veri bütünlüğü öneki altında numaralandı.

### LEAK — Kaynak sızıntısı: yönetilmeyen nesne, tampon

#### LEAK-11 [DÜŞÜK] — ScreenBrightnessService.SetBrightness: InvokeMethod dönüş nesnesi dispose edilmiyor
- Konum: NitroLite.Windows/Core/ScreenBrightnessService.cs:44 (blok 37-47)
- Durum: DOĞRULANDI
- Mekanizma: Giriş parametre nesnesi `using var` ile kapatılıyor, dönüş nesnesi kapatılmıyor:
  `using var inParams = row.GetMethodParameters("WmiSetBrightness");` (:41) … `row.InvokeMethod("WmiSetBrightness", inParams, null);` (:44)
  ManagementObject.InvokeMethod(string, ManagementBaseObject, InvokeMethodOptions) bir IWbemClassObject sarmalayıcısı olan ManagementBaseObject döndürür. Depodaki diğer dokuz InvokeMethod çağrısı bunu kapatıyor (AcerWmiExecutor.cs:1143-1145, AcerWmiProbe.cs:183-184).
- Etki: Her çağrıda bir COM sarmalayıcı çöp toplanana kadar açık kalıyor. Kalıcı sızıntı değil. Çağrı yalnızca Okul Modu geçişlerinde yapılıyor (SchoolModeService.cs:590 ve :734); telemetri tikinden gelmiyor.
- Düzeltme: `using var outParams = row.InvokeMethod(...)`; isteğe bağlı `outParams?["ReturnValue"]` kontrolü.

#### LEAK-12 [DÜŞÜK] — IPC okuma tamponu iptal ve Dispose yollarında havuza iade edilmiyor
- Konum: NitroLite.Windows/Core/Hardware/Wmi/WmiWorkerProtocol.cs:370-386; aynı dosyada :277-293 ve :303-317
- Durum: DOĞRULANDI
- Mekanizma: `var payload = ArrayPool<byte>.Shared.Rent(length);` sonrasında okuma yalnız iki istisnayı yakalar ve yalnız bu iki yolda iade yapar: `catch (EndOfStreamException) { ArrayPool<byte>.Shared.Return(payload); return null; } catch (IOException) { ArrayPool<byte>.Shared.Return(payload); return null; } return (payload, length);` — `OperationCanceledException` ve `ObjectDisposedException` yakalanmaz, `finally` yok. Çağıranlar (`ReadRequestAsync`, `ReadResponseAsync`) tamponu yalnız başarılı kareden sonra kendi finally bloklarında iade eder. Tetikleyici yollar: istemci tarafı komut zaman aşımı (WmiWorkerClient.cs:201-204: timeoutCts iptali okumayı keser, istemci Dispose çağırıp TimeoutException fırlatır); sunucu tarafı ebeveyn gittiğinde (WmiWorkerServer.cs:242-244, iptal WmiWorkerHost.cs:215 `cts.Cancel()`).
- Etki: Kalıcı sızıntı değil; dizi GC tarafından toplanır, havuz yeni dizi kiralar. Her zaman aşımı/iptalde kare uzunluğunda bir dizi yeniden kullanılmaz; üst sınır MaxFrameBytes (1 MB).
- Düzeltme: ReadFrameAsync içinde iadeyi tek finally'e bağlamak: `var handedOff = false; try { ...; handedOff = true; return (payload, length); } finally { if (!handedOff) ArrayPool<byte>.Shared.Return(payload); }`

#### LEAK-13 [DÜŞÜK] — Ekran görüntüsü betiği hata durumunda uygulamayı ve geçici veri klasörünü geride bırakıyor
- Konum: scripts/screenshot.ps1:256 (başlatma), :262, :275, :292, :305, :312 (başlatmadan sonra `throw`), :473-478 (temizlik yalnızca normal yolda)
- Durum: DOĞRULANDI (try/finally yok; `try` yalnızca 354, 358, 368, 373, 383, 476 satırlarındaki yerel çağrılarda).
- Mekanizma: Uygulama gerçek donanıma karşı başlatılır; sonrasında hata veren her satır betiği temizlik bloğundan önce sonlandırır:
  `$proc = Start-Process -FilePath $Exe -PassThru` (256)
  `if (-not $win) { throw 'The window is not reachable through UI Automation.' }` (305)
  `try { if (-not $proc.HasExited) { $proc.Kill() } } catch { }` (476)
  `Remove-Item $dataDir -Recurse -Force -ErrorAction SilentlyContinue` (478)
- Etki: Başarısız bir çalışma `NitroLite.Desktop.exe`'yi `NITROLITE_ALLOW_SECOND_INSTANCE=1` ile çalışır halde bırakır (`-FanCurveFlat` verilmişse düz fan eğrisi uygulamaya devam eder) ve `%TEMP%\nl-shot-<guid>` klasörünü, `-Seed` ile kopyalanmış ayar/oyun profilleriyle birlikte bırakır. Her hata bir klasör daha biriktirir; eski klasörleri temizleyen hiçbir kod yoktur.
- Düzeltme: Başlatma-yakalama bölümünü `try { } finally { }` içine al, temizliği `finally`'ye koy; hata durumunda veri klasörünün yolunu yazdır.
- Düzenleyici notu: Düzenleyici doğrulaması: `scripts/screenshot.ps1:177` ve `:180` (adla sonlandırma), `:254-256` (ortam değişkenleri ve başlatma), `:305` (`throw`), `:473-478` (temizlik yalnız normal yolda) okundu. BUG-17 ve BUG-18 aynı dosyada.

### RACE — Eşzamanlılık

#### RACE-18 [DÜŞÜK] — Başlangıçtaki oyun-kurtarma yazması `_writeGate` almıyor; tepsideki mod tıklaması onunla yarışabiliyor
- Konum: NitroLite.Desktop/ViewModels/MainViewModel.cs:6896-6901, :7053-7056, :7924, :8009, :10340-10353, :9136; TrayIconHost.cs:90-91, :158-159; App.axaml.cs:155, :176
- Durum: DOĞRULANDI
- Mekanizma: `RecoverGameSessionAsync(retry)` yalnızca retry yolunda kapıyı alır; başlangıçtaki çağrı (`await RecoverGameSessionAsync().ConfigureAwait(true);` 7924 ve 8005) kapısızdır: `bool gated = false; if (retry) { if (!_writeGate.Wait(0)) return; gated = true; }`. Kurtarma modu doğrudan yazar: `hardware => hardware.SetOperatingModeAsync(recovery.SavedMode)` (7056). `_suppressWrite = false;` ancak 8009'da yapılır. Tek canlı yazma yolu tepsidir: `_viewModel.ApplyModeFromTrayAsync(mode)` (TrayIconHost.cs:91) `_suppressWrite`/`IsHardwareReady`/`HardwareWritesAllowed` denetimi yapmadan `await ApplyModeAsync(mode)` (10353) çalıştırır; satır yalnız pil kuralına göre etkin (`TrayMenuPolicy.EnableMode(allowed)`). Tepsi, InitializeAsync başlatıldıktan hemen sonra oluşturulur (App.axaml.cs:155 → 176). Kullanıcının yazması kapıdan geçer (9126), kayıt parçası yazma bitince silinir (`if (applied) ForgetKeptRecoveryPart(mode: true);` 9136). Sıralama: tray tıklaması → Turbo yazımı uçuşta → init 7053'te `recovery.RestoreMode` hâlâ true → SavedMode Turbo'dan sonra yazılır → 7059 `_settings.LastOperatingMode = recovery.SavedMode`. Aynı yarış CPU boost'u için de geçerli (7026 `GameProfileService.RestoreBoostAsync` vs `ApplyCpuBoostFromTrayAsync` 10360). Sahibin yorumu (6894-6895) retry yolunu tam bu nedenle kapıya bağlamıştır.
- Etki: Açılış sırasında tepside seçilen mod sessizce eski kayıt moduyla ezilir; durum satırı "Turbo uygulandı" der, makine Default/Quiet'te kalır. Kalıcı tutarsızlık yok. Yalnız bozuk oturum kaydı varsa ve açılışın ilk saniyelerinde tepsiye tıklanırsa oluşur.
- Düzeltme: Başlangıç yolunu da kapıya bağlamak (okul modu kurtarması 7864'te zaten `_writeGate.WaitAsync()` ile sarılı) ve/veya `ApplyModeFromTrayAsync`/`ApplyCpuBoostFromTrayAsync` içinde `_suppressWrite` iken yazmayı reddedip `TrayIconHost.SyncCheckedState` içinde mod satırlarını `ControlsReady` olana kadar devre dışı bırakmak.

#### RACE-19 [DÜŞÜK] — Tak-çıkar sırasında pil kartı tazelenmesi kayboluyor (`_lastBatteryOnAc` okuma başlamadan işaretleniyor)
- Konum: NitroLite.Desktop/ViewModels/MainViewModel.Phase3.cs:1119-1124, :1131
- Durum: DOĞRULANDI
- Mekanizma: `if (_lastBatteryOnAc != OnAcPower) { _lastBatteryOnAc = OnAcPower; await RefreshBatteryHealthAsync().ConfigureAwait(true); return; }` — `RefreshBatteryHealthAsync` meşgulse hemen çıkar: `if (_batteryHealth == null || _batteryBusy) return;` (1131). Yavaş pil okuması uçuştayken adaptör takılıp çıkarılırsa bayrak yeni değere çekilir ama tazeleme yapılmaz; sonraki tiklerde dal bir daha çalışmaz.
- Etki: Tak/çıkar sonrası pil kartının durum cümlesi ve kalan süre satırı bir sonraki periyodik okumaya kadar (en fazla `BatteryHealthPeriodMs`, bir dakika) eski kaynak durumunu gösterir. Isı/fan etkisi yok.
- Düzeltme: `_lastBatteryOnAc` atamasını okuma gerçekten başladığında yapmak (RefreshBatteryHealthAsync bool döndürsün) ya da meşgul durumda tazelemeyi "bekliyor" işaretleyip finally içinde çalıştırmak.

### POLL — Sorgulama maliyeti

#### POLL-09 [DÜŞÜK] — NitroSenseWatcher ön plan sürecini her 400 ms'de yeniden açar; süreç adı önbelleğe alınmaz
- Konum: NitroLite.Windows/NitroSenseWatcher.cs:254-261, :195, :218, :114, :377-383, :536-545, :553-557, :563-587, :633-644; NitroLite.Desktop/AppHost.cs:463; App.axaml.cs:447-452
- Durum: DOĞRULANDI
- Mekanizma: `Poll()` içinde `var kind = Classify(window, _isNitroSense(window.ProcessId));` (:256) ilk argüman her zaman değerlendirilir; sonuç None ise `_lastProcessId = 0;` (:257-261), bu yüzden bir sonraki yoklamadaki `if (window.ProcessId == _lastProcessId) return;` (:254) NitroSense olmayan pencere için tutmaz. `_isNitroSense`, üretimde `IsNitroSense` (:195), gövdesi `using var process = Process.GetProcessById(processId); return IsNitroSenseName(process.ProcessName);` (:381-382). Üretimde `nitroSense = new NitroSenseWatcher();` (AppHost.cs:463). `PollMilliseconds = 400` (:114), sayaç tüm oturum boyunca çalışır. İkinci konum: `NeedsReRead` (:553-557) `#32770` sınıflı iletişim kutusu ya da ApplicationFrameHost penceresi "None" sayıldığı sürece true; `CachedForegroundWindow` (:536-545) her yoklamada `read(handle)` yapar: sınıf adı, başlık, `EnumChildWindows` (en çok 24), `ReadProcessName` için ikinci `Process.GetProcessById` (:637); ardından Poll bir kez daha `_isNitroSense` çağırır.
- Etki: Ön plandaki her sıradan pencere için saniyede 2,5 kez süreç tanıtıcısı açılır/kapatılır; iletişim kutusu ya da paketli uygulama ön plandayken iki kez. Mutlak bedel mikrosaniyeler düzeyinde; ancak App.axaml.cs:443-445 yorumu "a timer that wakes the CPU two and a half times a second to decide that is the kind of idle cost this app exists to avoid" der; Poll bu iddianın dışında dakikada 150 tanıtıcı açar.
- Düzeltme: Poll içinde önbellekteki adı kullanın (`IsNitroSenseName(window.ProcessName)`) ya da pencere önbelleğinin yanında `pid → bool` sonucu saklayın. NeedsReRead yolunda süreç adı önbellekten gelsin.

#### POLL-10 [DÜŞÜK] — Oyun algılama 5 saniyede bir tam süreç tablosu okur; sonuç önbelleğe alınmaz
- Konum: NitroLite.Windows/WindowsProcessScanner.cs:133-175 (:148, :157-159); NitroLite.Core/GameProfileService.cs:272-317 (:290), :440-449, :495-512, :522-534; MainViewModel.cs:8202-8203, :1145; NitroLite.Linux/LinuxProcessScanner.cs:40-70; NitroLite.Core/IProcessScanner.cs:83-88
- Durum: DOĞRULANDI
- Mekanizma: `processes = Process.GetProcesses();` (:148) tüm tabloyu okur, her süreç için `process.ProcessName` ile WindowsProcessEntry oluşturur; Scan bunları bir kez daha sarar (:116-129). `GameProfileService.PollAsync` iki durumda da tam tarama: oturum yokken `FindRunningGameAsync` (:495-512), oturum varken `IsStillRunningAsync` (:440-449). Sonuç saklanmaz. `GamePollPeriodMs = 5_000` (:1145). Linux'ta `LinuxProcessScanner.Scan()` her pid için `comm` ve `cmdline` açar (:61-62), `ExecutablesOfInterest` ipucunu kullanmaz.
- Etki: En az bir AutoApply profili varken 5 saniyede bir tam süreç numaralaması; oyun sürerken tek bir adı bulmak için yinelenir. Tarama başına birkaç ms ve birkaç yüz KB çöp (tahmin, ölçülmedi).
- Düzeltme: (a) Oturum sırasında önce eşleşen pid sorgulansın; tam tablo her N yoklamada bir. (b) Windows'ta `CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)` ile tek gezinti. (c) Linux tarayıcısı önce `comm` okusun, `cmdline` yalnız gerekirse.

#### POLL-11 [DÜŞÜK] — GPU Engine PDH joker sayacı her tikte tüm örnekleri dizgiye çevirerek toplar
- Konum: NitroLite.Windows/Core/WindowsTelemetryFallbacks.cs:42, :426, :442-475, :505-545 (:511, :521, :528), :240-259, :186-227 (:225); HardwareMonitorService.cs:432-440; NitroLite.Windows/WindowsHardwareMonitor.cs:119-121
- Durum: DOĞRULANDI
- Mekanizma: Sayaç yolu `@"\GPU Engine(*)\Utilization Percentage"` (:42). `WindowsHardwareMonitor.Enrich` her tikte `monitor.SampleGpuEngines()` (:119); yalnız `MinCollectInterval` = 500 ms ile sınırlı (:426, :447); OSD açıkken her tikte. Her toplama `PdhCollectQueryData` (:456), iki `PdhGetFormattedCounterArrayW` (:508, :514), `Marshal.AllocHGlobal((int)size)` (:511); her örnek için `Marshal.PtrToStructure<PdhCounterValueItem>` ve `Marshal.PtrToStringUni(item.Name)` (:528), `new List<KeyValuePair<string, double>>(items)` (:521), `AggregateGpuEngineUsage` (:240-259) içinde `name[(typeAt + TypeTag.Length)..]` (:225) alt dizi ve iki sözlük (:242, :252).
- Etki: Tüm (süreç × motor) örnekleri (tarayıcı + DWM + oyun ile 100-300 örnek) GPU kullanımı gösterilmese de her tikte dizgiye çevrilir; tik başına örnek başına yaklaşık dört ayırma (tahmin).
- Düzeltme: Tampon yerinde `ReadOnlySpan<char>` ile ayrıştırılsın, yalnız adaptör başına toplamlar tutulsun; pencere gizliyken ve OSD kapalıyken son okuma yeniden kullanılsın.

#### POLL-12 [DÜŞÜK] — `QueryDesignCapacityFromSystem` yalnız başarılı sonucu önbelleğe alır
- Konum: NitroLite.Windows/Core/BatteryWatchdogService.cs:464-508 (:471-472, :477-487, :495-499), :361-366, :470; NitroLite.Windows/WindowsBatteryHealthService.cs:52-54; MainViewModel.Phase3.cs:1112-1127
- Durum: DOĞRULANDI
- Mekanizma: `var cached = _cachedDesignCapacityMWh; if (cached > 0) return cached;` (:471-472) sonrası `powercfg.exe /batteryreport /xml /output "<temp>"` (:477-485), `proc.WaitForExit(5000)` (:487). `_cachedDesignCapacityMWh = cap;` (:497) yalnız eşleşme ve cap > 0 iken. Çağrı yolu: BatteryStaticData WMI sorgusu sonuç vermezse (:361-366) → her fiş değişiminde ve her 300 s'de bir.
- Etki: Pili olmayan masaüstü, ilkeyle engellenen powercfg ya da zaman aşımı durumunda `powercfg` süreci ve geçici dosya her 5 dakikada bir ve her fiş değişiminde yeniden çalışır; :470 yorumu "run powercfg once per process" der.
- Düzeltme: Başarısız deneme de anılsın (oturum başına bir kez ya da uzun geri çekilme).

#### POLL-13 [DÜŞÜK] — `CloseFor` süpürmesi her turda üç tam süreç numaralaması yapar
- Konum: NitroLite.Windows/NitroSenseWatcher.cs:404-453 (:428, :443), :456-467, :93, :121; App.axaml.cs:47, :240-245
- Durum: DOĞRULANDI
- Mekanizma: `CloseFor` döngüsü `CloseCore(log: false)` (:428) ve `Thread.Sleep(SweepMilliseconds)` (:443) arasında döner; CloseCore içinde `foreach (var name in ProcessNames) { processes = Process.GetProcessesByName(name); ...` (:93, :466-467) — üç ad ayrı ayrı; GetProcessesByName tüm tabloyu okuyup süzer.
- Etki: Nitro tuşuna her basışta yaklaşık 4 s boyunca her 55-60 ms'de üç tam numaralama (yaklaşık 200; tahmin). Olay temelli, sürekli bedel yok.
- Düzeltme: Süpürme başına tek numaralama (`Process.GetProcesses()` bir kez, üç ad bellekte) ya da tek CreateToolhelp32Snapshot.

#### POLL-14 [DÜŞÜK] — Linux Nitro tuşu dinleyicisi boştayken saniyede dört kez uyanır
- Konum: NitroLite.Linux/LinuxNitroKeyListener.cs:35, :105, :232-263 (:244, :250); NitroLite.Linux/Evdev.cs:273-282, :288-306
- Durum: DOĞRULANDI
- Mekanizma: `ReadSlice = TimeSpan.FromMilliseconds(250)` (:35). `read = device.Read(buffer, ReadSlice);` (:244), `if (read < 0) continue;` (:250). `RealEvdevDevice.Read` içinde `var ready = Poll(ref fds, 1, ms); ... if (ready == 0) return -1;`. Aygıt başına ayrı havuz iş parçacığı (:105), NitroKeyEnabled açık kaldıkça sürer.
- Etki: Aygıt başına saniyede 4 sistem çağrısı ve 4 uyanma; Linux uygulamasındaki en hızlı boşta zamanlayıcı.
- Düzeltme: `poll()` iki tanıtıcıyla (aygıt + eventfd/pipe) zaman aşımı olmadan beklesin; Stop en çok 1 s beklediği için (:159) uyandırma tanıtıcısı gerekir.

#### POLL-15 [DÜŞÜK] — `IsGameSessionActive` hiçbir yerde ayarlanmaz; pil watchdog'ının oyun iyileştirmesi ölü kod
- Konum: NitroLite.Windows/Core/BatteryWatchdogService.cs:46, :187-191, :40, :224-241; NitroLite.Desktop/AppHost.cs:123
- Durum: DOĞRULANDI
- Mekanizma: `public bool IsGameSessionActive { get; set; } = false;` (:46) ve `if (IsGameSessionActive)` (:189) dalı "GAMING OPTIMIZATION: the WMI query below costs ~235 ms. On AC during a game session it is skipped entirely" yorumunu taşır (:187-191). `git grep IsGameSessionActive` yalnız :46 ve :189; ne üretim ne test ayarlar. `wmiDue` (:224-227) her 30 s'de bir (`WmiQueryInterval`, :40) `root\WMI BatteryStatus` sorgusu (:238-241) çalıştırır.
- Etki: Watchdog döngüsü (AppHost.cs:123) oyun sırasında adaptör takılıyken ve tepsideyken de 30 s'de bir WMI sorgusu sürer; kodun belirttiği bedel sorgu başına "~235 ms" (:37, ölçülmedi). Yorumun vaat ettiği iyileştirme gerçekleşmez.
- Düzeltme: Bayrak oyun oturumundan beslensin ya da dal ve alan kaldırılsın; 30 s'lik WMI okuması bir tüketiciye bağlanabilir.

#### POLL-16 [DÜŞÜK] — Linux'ta dGPU uyanıkken her 2 saniyede bir `nvidia-smi` süreci başlatılır; koruma tek yönlüdür
- Konum: NitroLite.Linux/LinuxNvidiaGpu.cs:38, :71-75, :80-101 (:92, :96), :104-109, :25-30; NitroLite.Linux/LinuxHardwareMonitor.cs:58, :81; NitroLite.Linux/LinuxCommand.cs:73
- Durum: ŞÜPHELİ
- Mekanizma: `LinuxHardwareMonitor.Enrich` her tikte `_nvidia?.Latest()` (:81). `Latest()` önce `power/runtime_status` okur (:71-75); "suspended" değilse ve 2 s geçtiyse (:38/:92) `Task.Run(Refresh)` (:96) → `QueryNow()` → `_runner.Run(_smi!, QueryArguments, TimeSpan.FromSeconds(4))` (:107) → `Process.Start` (LinuxCommand.cs:73).
- Etki: dGPU uyanıkken ve pencere görünürken ya da OSD açıkken uygulama açık kaldığı sürece her 2 s'de yeni bir süreç yüklenip başlatılır. Doğrulanamayan ikinci nokta: :25-30 yorumu uyuyan kartın sorulmadığını söyler; koruma tek yönlüdür — "active" kart 2 s'de bir açılır ve bu sorguların kartın runtime suspend'e geçmesini engelleyip engellemediği sürücüye bağlı. Doğrulama: NitroLite kapalıyken/açıkken `/sys/bus/pci/devices/<gpu>/power/runtime_status` izlenmeli.
- Düzeltme: Windows tarafında NVML süreç içinde çağrıldığı gibi Linux'ta da `libnvidia-ml.so.1` P/Invoke (nvmlInit2, nvmlDeviceGetHandleByPciBusId, nvmlDeviceGetUtilizationRates, ...); kütüphane yoksa nvidia-smi geri dönüş. ORTA notu doğrulanmamış pil etkisine dayanır; yaln süreç başlatma bedeli DÜŞÜK.
- Düzenleyici notu: Düzenleyici şiddeti ORTA'dan DÜŞÜK'e indirdi: ORTA gerekçesi doğrulanmamış pil etkisine dayanıyordu; eldeki kesin olgular iki saniyede bir süreç başlatılması ve korumanın tek yönlü olması.

### BUG — İşlevsel mantık hataları

#### BUG-04 [ORTA] — Yedek geri yükleme, yedeğe gömülü aktif oyun-oturumu kurtarma kaydını temizlemeden ayarlara yazıyor
- Konum: NitroLite.Core/BackupService.cs:113, :229-242, :271; NitroLite.Core/Models.cs:555, :878-893; NitroLite.Desktop/ViewModels/MainViewModel.cs:7190-7211, :6875-6887, :7056-7059
- Durum: DOĞRULANDI
- Mekanizma: `BackupService.Create` canlı ayar nesnesini olduğu gibi alır: `Settings = JsonSerializer.SerializeToElement(settings)` (BackupService.cs:113). Oyun başlarken Desktop `_settings.GameSessionRecovery = new GameSessionRecoveryState { IsActive = true, ... SavedMode = _settings.LastOperatingMode ?? OperatingMode.Default, ... }` yazıp `if (SaveSettings()) return;` ile diske döker (MainViewModel.cs:7195-7211); kayıt oyun temiz çıkana kadar (EndGameSessionRecovery, :7218-7222) ayarlarda kalır. `AppSettings.GameSessionRecovery` `[JsonIgnore]` değildir (Models.cs:554-555). `BackupService.Restore` ise `restored.Normalize()` sonrası yalnız pencere dikdörtgenini ve `restored.SchoolModeEnabled = false;` (BackupService.cs:242) sıfırlar; `Normalize` yalnız enum aralıklarını düzeltir, `IsActive`'e dokunmaz (Models.cs:883-893). Ardından `SettingsManager.SaveSettingsAtomic(settingsPath, restored)` (:271) kaydı ayar dosyasına yazar. Sınıf açıklaması (BackupService.cs:61) geri alma kayıtlarının yedeğe bilerek alınmadığını söyler, ama bu kayıt hariç tutulmamış. Bir sonraki açılışta `RecoverGameSessionAsync` `if (recovery is not { IsActive: true })` ile kaydı bulur ve "No age limit" (MainViewModel.cs:6887) ile yeniden oynatır: boost değerleri, `hardware.SetOperatingModeAsync(recovery.SavedMode)` (:7056), `_settings.LastOperatingMode = recovery.SavedMode;` (:7059).
- Etki: Oyun profili aktifken alınan bir yedek daha sonra geri yüklenirse uygulama bir sonraki açılışta hiçbir oyun çalışmıyorken modu, fanı, güç planı boost değerlerini ve fare profilini yedek anındaki oyundan önceki değerlerle değiştirir ve "kesilen oyun oturumu geri alındı" bildirimi gösterir. Kullanıcının gerçek seçimi üzerine yazılır; donanım yazması beklenmedik bir anda gerçekleşir.
- Düzeltme: `Restore` içinde `restored.GameSessionRecovery = null;` eklemek (SchoolModeEnabled sıfırlamasının yanına). `RefreshRateBeforeBattery` gibi makineye özgü çalışma zamanı alanlarının da sıfırlanması değerlendirilmeli.
- Düzenleyici notu: Düzenleyici doğrulaması: `BackupService.cs:229-242` geri yükleme yalnız `Window*` alanlarını ve `SchoolModeEnabled`'ı sıfırlıyor; dosyada `GameSessionRecovery` kaydını temizleyen satır yok.

#### BUG-05 [ORTA] — El ile eklenen oyun profili, anahtar kelime filtresi nedeniyle bir sonraki açılışta sessizce siliniyor
- Konum: NitroLite.Core/GameLibraryRules.cs:33-48, :65-77, :105-116, :235-250; NitroLite.Desktop/ViewModels/MainViewModel.cs:1397-1399, :6057, :6078-6090
- Durum: DOĞRULANDI (mekanizma kodda uçtan uca; hangi oyun adlarının eşleştiği çalışma zamanı bilgisi)
- Mekanizma: `IsJunkOrHelperExecutable`, `JunkKeywords` alt dizelerini (`"vanguard"` :35, `"crash"` :38, `"console"`, `"editor"` :43, `"trial"` :47, ayrıca `"server"`, `"helper"`, `"browser"`, `"overlay"`, `"ace-"` vb.) hem dosya adında hem tam yolda arar: `if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true; if (path.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;` (:74-75). El ile ekleme yolundaki tek denetim `ValidateCustomExecutable` bu filtreyi uygulamaz; yalnız `if (IsNonGameExecutable(name))` (:114) ve Windows klasörüne bakar. `AddGameFromFileAsync` profili kaydeder (MainViewModel.cs:6082-6090). Bir sonraki açılışta MainViewModel kurucusu `if (GameLibraryRules.SanitizeProfiles(settings.GameProfiles) > 0)` (MainViewModel.cs:1397) çağırır; `SanitizeProfiles` her profili `if (profile == null || IsJunkOrHelperExecutable(profile.ExeName, profile.InstallPath))` ile yoklayıp `profiles.RemoveAt(i)` yapar (:246-249). Sonraki her SaveSettings silmeyi kalıcılaştırır. Yöntemin kendi açıklaması (:235-236) bunu önlemek ister: "would silently delete a profile the user added by hand for a game whose name happens to contain "server" or "console"".
- Etki: Adı ya da yolu anahtar kelime içeren oyunlar (örn. "Crash Bandicoot", "Crashlands", "Trials Fusion/Rising", "Call of Duty: Vanguard") tarama tarafından da elendiği için (`IsGameCandidate` aynı filtre, :283) kullanıcı bunları yalnız el ile ekleyebilir. "Oyun eklendi" mesajı görünür, sonra uygulama bir sonraki açılışta profili sessizce siler; oyun artık oyun modunu tetiklemez. Kullanıcıya açıklama yok, günlükte "Game profiles were cleaned up".
- Düzeltme: `GameProfile`'a "el ile eklendi" işareti ekleyip `SanitizeProfiles`'un bu profilleri anahtar kelime filtresinden muaf tutması; ya da `ValidateCustomExecutable`'ın aynı filtreyi uygulayıp reddetme nedenini göstermesi. Alternatif: anahtar kelime eşleşmesini yalnız dosya adıyla ve kelime sınırıyla sınırlamak.
- Düzenleyici notu: Düzenleyici doğrulaması: `GameLibraryRules.cs:246-249` ve `MainViewModel.cs:1397` yüklerken anahtar kelime filtresine takılan profilleri siliyor; el ile ekleme yolundaki `ValidateCustomExecutable` aynı filtreyi uygulamıyor.

#### BUG-06 [DÜŞÜK] — Yalnızca görev içeren debloat yedeği geri yüklenemez; NitroSenseLauncher görevi devre dışı kalır
- Konum: NitroLite.Windows/Core/DebloatService.cs:1115, :1121-1128 (yedek yazımı); :299-303 (HasRestorableBackup); :1207-1208 (RestoreTier1ServicesAsync); :806 (GenerateRestoreScript görevi destekliyor); :1307-1314 (PruneBackupToFailures); :736 (fabrika geri yükleme görevi atlıyor); NitroLite.Windows/WindowsDebloatService.cs:70-73; NitroLite.Desktop/CliTaskRunner.cs:431
- Durum: DOĞRULANDI
- Mekanizma: ApplyTier1DebloatAsync, altı Tier 1 servisinin hiçbiri kurlu değilken bile görev etkinse yedeği yalnız görevle yazar: `bool anyService = Tier1Services.Any(...)`, `bool taskToDisable = ...`, `if (!anyService && !taskToDisable) { ... return false; }` → `existingBackup["Task:NitroSenseLauncher"] = taskState;` kaydedilir ve yükseltilmiş betik `Disable-ScheduledTask -TaskName 'NitroSenseLauncher'` çalıştırır. Geri yükleme aynı koşulu kabul etmiyor: `return backup.Count > 0 && Tier1Services.Any(s => backup.ContainsKey(s) && IsValidStartupType(backup[s]));` ve `if (... || !Tier1Services.Any(s => backup.ContainsKey(s) && IsValidStartupType(backup[s]))) { LastError = NoBackupMessage; return false; }`. GenerateRestoreScript :806'da görev tek başına olsa da `Enable-ScheduledTask` dalını üretiyor ama betik hiç çalıştırılmıyor: RestoreServicesAsync yedek yok sayıp RestoreFactoryDefaultsAsync'a gidiyor, o da "The NitroSenseLauncher task is left alone" diyor. PruneBackupToFailures servisler geri gelip yalnız görev başarısız kaldığında aynı durumu üretir. `--cli uninstall-cleanup` aynı kapıyı kullanıyor (CliTaskRunner.cs:431).
- Etki: NitroSense kuruluyken Acer servisleri kurulu olmayan bir makinede debloat uygulanırsa zamanlanmış görev kapatılır ve uygulamadaki geri yükleme ya da kaldırma temizliği onu yeniden etkinleştiremez.
- Düzeltme: `HasRestorableBackup` ve `RestoreTier1ServicesAsync` reddetme koşuluna GenerateRestoreScript :806'daki görev dalını ekle (geçerli `Task:NitroSenseLauncher` kaydı tek başına da geri yüklenebilir olsun).

#### BUG-07 [DÜŞÜK] — SaveCustomPreset: disk yazımı başarısız olsa da preset bellekteki listede kalıyor
- Konum: NitroLite.Core/RgbProfileService.cs:107, :122-125, :131-143; NitroLite.Desktop/ViewModels/MainViewModel.cs:9959-9975
- Durum: DOĞRULANDI
- Mekanizma: `SaveCustomPreset` yeni preset'i `_presets.Add(preset);` (:107) ile ekler, alanlarını yazar, `preset.Sanitize()` çağırır ve `if (!Persist()) { throw new IOException(Loc.T("Profil dosyası diske yazılamadı.")); }` (:122-125) fırlatır; listede geri alma yok. Var olan preset güncelleniyorsa eski alanlar da kaybolur. Buna karşılık `DeletePreset` başarısız yazımda `_presets.Insert(index, item);` (:142) ile geri alır. Desktop `catch (Exception ex) { RgbProfileStatus = ex.Message; }` (MainViewModel.cs:9973-9975).
- Etki: "Profil dosyası diske yazılamadı." mesajına rağmen preset listede görünür, uygulanabilir. Başka bir preset işlemi başarılı olduğunda `Persist()` tüm listeyi yazdığı için "kaydedilmedi" denilen preset diske girer; uygulama kapanırsa `SelectedRgbPreset` var olmayan bir adı gösterir.
- Düzeltme: `Persist()` başarısız olduğunda yeni preset'i listeden çıkarmak, var olan için eski alanları geri yüklemek (DeletePreset yaklaşımı).

#### BUG-08 [DÜŞÜK] — LoadPresets: tek bir null dizi elemanı tüm özel preset'lerin atlanmasına yol açıyor
- Konum: NitroLite.Core/RgbProfileService.cs:288-292, :303-307; NitroLite.Core/JsonDefaults.cs:16
- Durum: DOĞRULANDI
- Mekanizma: `foreach (var c in custom.Where(x => !x.IsBuiltIn))` (:288) `x` üzerinde null denetimi yapmaz. System.Text.Json `[null]` elemanını `List<RgbPreset>` içine `null` olarak okur (RespectNullableAnnotations açılmaz). `x.IsBuiltIn` NullReferenceException fırlatır; `catch (Exception ex)` (:303) yakalar, `LoadError` içine ham NRE metnini koyar ve `QuarantineCorruptFile();` (:307) ile dosyayı `.bad-<utc>` adına taşır. Alt satırdaki `if (string.IsNullOrWhiteSpace(c.Name)) continue;` (:292) null iken hiç çalışmaz.
- Etki: Elle düzenlenmiş `rgb_presets.json` içindeki tek `null` elemanı geçerli tüm özel preset'lerin bu oturumda yüklenmemesine yol açar; kullanıcı "RGB profil dosyası okunamadı (Object reference not set...)" görür ve sonraki preset kaydetme işlemi fabrika listesiyle başlayan dosyayı yazar. Dosya `.bad-` kopyasında korunduğu için kalıcı kayıp yok.
- Düzeltme: `custom.Where(x => x is { IsBuiltIn: false })`.

#### BUG-09 [DÜŞÜK] — ENE KB5130 (0x0CF2) denetleyicisi snapshot filtresinde ve satıcı tablosunda eksik
- Konum: NitroLite.Core/Hardware/Snapshot/HidSnapshotFilter.cs:58; NitroLite.Core/Hardware/UsbHidDevice.cs:55-73; karşıt kanıt: NitroLite.Core/Hardware/Lighting/HidLightingControllers.cs:49-57
- Durum: DOĞRULANDI
- Mekanizma: Snapshot filtresi yalnız üç satıcıyı kabul eder: `return vendorId is 0x048D or 0x0C45 or 0x04F2;`. `UsbHidDevice.VendorName` anahtarında `0x0CF2` kolu yoktur (`_ => "unnamed vendor"`). Oysa `HidLightingControllers.All` içinde yazılabilir tek denetleyici `VendorId: 0x0CF2, ProductId: 0x5130, Name: "ENE KB5130", Writable: true` ve ACER_COMPATIBILITY.md:188 bu denetleyiciyi AN16-61 için adlandırır. Windows snapshot kaynağı `HidSnapshotFilter.IsEligible(...)` false ise `return null` ile arayüzü atlar (NitroLite.Windows/Core/Hardware/Snapshot/HidSnapshotSource.cs:124); donanım raporu da cihazı "unnamed vendor" yazar (NitroLite.Windows/Core/Hardware/UsbHidInventory.cs:186).
- Etki: Klavyesi ENE KB5130 üzerinden sürülen modellerde (AN16-61, ANV16S-41) "NitroSense snapshot diff" aracı klavyenin feature report'unu hiç okuyamaz, `hid.0CF2:5130/...` satırı oluşmaz. Donanıma etki yok, tanı aracı eksikliği.
- Düzeltme: `IsEligible` satıcı listesine `0x0CF2`, `VendorName` anahtarına `0x0CF2 => "ENE"`; daha sağlamı: satır kümesini `HidLightingControllers.All` tablosundan türetmek ve bunu pinleyen test.

#### BUG-10 [DÜŞÜK] — `SetBatteryHealthControl` eşlemesi profil dosyalarından ulaşılamaz; profili bütünüyle düşürür
- Konum: NitroLite.Core/Hardware/UnsupportedMethodGate.cs:26; NitroLite.Core/Hardware/ProfileCatalog.cs:34-51, 581-585
- Durum: DOĞRULANDI
- Mekanizma: Gate tablosu `["SetBatteryHealthControl"] = nameof(HardwareCapabilities.BatteryChargeLimit)` tanımlar. Bir profilin `unsupportedMethods` dizisinde kabul edilen tek isim kümesi `ProfileCatalog.KnownMethods` whitelist'idir ve orada bu ad yok. `ParseProfile` bilinmeyen adı şöyle işler: `var unknownMethod = unsupported.FirstOrDefault(m => !KnownMethods.Contains(m)); if (unknownMethod != null) { rejections.Add($"... bilinmeyen WMI metodu '{unknownMethod}'"); return null; }` — profil kaydının tamamı atılır.
- Etki: Pil şarz sınırını yok sayan bir model için bu adı yazan maintainer tüm profili kaybeder: model aile/catch-all profile düşer, fan tavanları ve sensör düzeni kaybolur, kapatılmak istenen kontrol açık kalır. Bugün hiçbir tablo bu adı kullanmıyor (gizli kusur); mevcut test yalnız ters yönü (`evidence ⊆ gate`) denetler.
- Düzeltme: `KnownMethods` kümesine `SetBatteryHealthControl` (gerekiyorsa `GetBatteryHealthControl`) eklenmeli; `UnsupportedMethodGate.Methods` ve `RoutedElsewhere` anahtarlarının her birinin `KnownMethods` içinde olduğunu Assert eden test.

#### BUG-11 [DÜŞÜK] — OpenRGB geri okuması 4 LED'den az cihazda her zaman başarısız sayılır
- Konum: NitroLite.Core/Hardware/OpenRgb/OpenRgbClient.cs:292-294; çağıran: NitroLite.Linux/LinuxSysfsHardwareController.cs:896, 912
- Durum: ŞÜPHELİ (OpenRGB sunucusunun LED listesini nasıl sakladığı çalışma zamanı bilgisi)
- Mekanizma: Linux köprüsü renk listesini en az dört girdiye tamamlar: `var ledCount = Math.Max(controller.LedCount, LinuxKeyboardProtocol.ZoneCount);` ve `UpdateLedsAsync(0, colors)` ile gönderir. Geri okumada `Matches` cihazın tüm renk listesinin en az gönderilen kadar uzun olmasını ister: `if (observed.Count < expected.Count) return false;`. Cihaz 1–3 LED bildiriyorsa liste hiçbir zaman 4 girdiye ulaşamaz; üç deneme sonra sonuç `Failed` ve mesaj "Yazılan renkler cihazdan geri okunamadı; başka bir OpenRGB istemcisi üzerine yazıyor olabilir."
- Etki: Tek bölgeli aydınlatmalı klavye OpenRGB'de az LED ile görünüyorsa renk büyük olasılıkla uygulanmışken köprü her yazımı başarısız bildirir, kullanıcıya yanlış neden gösterilir.
- Düzeltme: `controller.LedCount >= 1` iken listeyi gerçek LED sayısına göre doldurmak ve `Matches`'i `Math.Min(observed.Count, expected.Count)` girdiyle karşılaştırmak.

#### BUG-12 [DÜŞÜK] — Temiz çıkışta pencere konumu ve boyutu kaydedilmiyor
- Konum: NitroLite.Desktop/Views/MainWindow.axaml.cs:669-683 (karar satırı :671; kayıt çağrıları :678 ve :683), NitroLite.Desktop/App.axaml.cs:346-350, NitroLite.Desktop/Views/MainWindow.axaml.cs:870-884
- Durum: DOĞRULANDI
- Mekanizma: `OnClosing`, ilk satırda `if (AllowClose) return;` ile çıkıyor. `SaveWindowPosition()` yalnız bu dönüşten sonra, yani `AllowClose == false` iken erişilebilen iki dalda çağrılıyor (OSShutdown/ApplicationShutdown dalı :678, tepsiye gizleme dalı :683). Temiz çıkışta `App.ExitAsync` şunu gönderiyor: `Dispatcher.UIThread.Post(() => { if (_window != null) _window.AllowClose = true; DisposeHost(); desktop.Shutdown(); });` (App.axaml.cs:348). `desktop.Shutdown()` pencereyi `AllowClose == true` ile kapattığı için `OnClosing` :671'den dönüyor ve hiçbir kayıt yapılmıyor. `SaveWindowPlacement`'in tek çağrıcısı MainWindow.axaml.cs:883 (`SaveWindowPosition` içi); `PositionChanged`/`SizeChanged` yalnız bellekteki `_normalPosition/_normalSize` alanlarını güncelliyor (:161-162, :818). Bunu denetleyen test yok (`AllowClose` testlerde geçmiyor).
- Etki: Kullanıcı pencereyi taşıyıp/yeniden boyutlandırıp tepsi menüsünden çıkarsa son yerleşim kaybolur; sonraki açılış bir önceki kayıtlı konumda gelir. Dil değişikliğine bağlı yeniden başlatma da aynı `ExitAsync` yolunu kullandığından (`RestartAsync`) aynı kayıp orada da oluşur. Kozmetik.
- Düzeltme: Kaydı `AllowClose` kontrolünden bağımsız yapın: `OnClosing` içinde `SaveWindowPosition()` çağrısını `if (AllowClose) return;` satırının üstüne taşıyın ya da `App.ExitAsync`'daki gönderimde `desktop.Shutdown()` çağrısından önce pencereye yerleşimi kaydettirin.

#### BUG-13 [DÜŞÜK] — Zamanlanmış görev yalnızca adıyla siliniyor; görev yolu ve eylemi doğrulanmıyor
- Konum: tools/Remove-Mux-Logon-Task.ps1:7, :8, :14
- Durum: DOĞRULANDI (kod yolu satır satır izlendi). "Yanlış görev silinir" sonucu ŞÜPHELİ (koşul: aynı adlı bir görev başka bir TaskPath'te ya da farklı eylemle kayıtlıysa).
- Mekanizma: Betik sabit bir ad arar ve adla siler; `-TaskPath` yok, görevin eylemi (`Actions`) ya da yazarı denetlenmez:
  `$taskName = "AcerNitroSenseMuxRestore"` (7)
  `$task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue` (8)
  `Unregister-ScheduledTask -TaskName $taskName -Confirm:$false` (14)
  Üst bilgi (1-4) yalnızca yorumdur; silinecek görevin eski `Fix-NitroSense-Service.ps1` / `Restore-Mux-Setting.ps1` betiğini çalıştırdığı hiçbir yerde doğrulanmaz.
- Etki: Adı eşleşen her görev (başka klasördekinin dahil) kaldırılır. Betik kayıt defterine dokunmaz: görevin her oturumda yeniden yazdığı `HKLM\SOFTWARE\OEM\AcerAgentService\AdvanceSettings\discrete_gpu_support` değeri son yazılan halinde kalır; AcerHardwareService onu sıfırlarsa (mux raporu 2.4'te anlatılan yol) geri yazan bir şey kalmaz. Bu son durum tasarım gereği olabilir ama betik bunu belirtmez.
- Düzeltme: `-TaskPath '\'` ver; silmeden önce `$task.Actions[0].Execute`/`Arguments` değerinin eski betik yoluyla eşleştiğini doğrula, eşleşmiyorsa dur ve yazdır; `#requires -RunAsAdministrator` ekle.
- Düzenleyici notu: Düzenleyici doğrulaması: `tools/Remove-Mux-Logon-Task.ps1:7-8` ve `:14` okundu; betikte `-TaskPath`, `Actions` denetimi ve `#requires` yok. Denetçinin raporunda `Unregister-ScheduledTask` satırı `:15` gösteriliyordu; doğru değer `:14`, metinde düzeltildi.

#### BUG-14 [DÜŞÜK] — Yakalama betiği ana makine/kullanıcı adını dosyanın tamamında global değiştiriyor; yol ve içerik bozulabilir
- Konum: tools/linux-capture/nitrolite-capture.sh:224, :227, :228, :229
- Durum: ŞÜPHELİ (koşul: ana makine ya da kullanıcı adı, yakalanan yol/içerik dizgilerinin alt dizesi ise; ör. `ubuntu`, `acer`, `nitro`). Kod yolu DOĞRULANDI.
- Mekanizma: Adlar regex metakarakterlerinden arındırılır ama eşleme sınırlandırılmaz ve tüm dosyaya uygulanır:
  `escape() { printf '%s' "$1" | sed 's/[][\.*^$/]/\\&/g'; }` (224)
  `[ ${#host} -ge 3 ] && script="${script}s/$(escape "$host")/<machine>/g;"` (227)
  `[ ${#user} -ge 3 ] && script="${script}s/$(escape "$user")/<user>/g;"` (228)
  `if [ -n "$script" ]; then sed "$script" "$TMP" >"$OUT"; else cp "$TMP" "$OUT"; fi` (229)
- Etki: Ana makine adı `ubuntu` ise `ID=ubuntu`, `ubuntu:GNOME`, `https://www.ubuntu.com/` gibi dizgiler `<machine>` olur; kullanıcı/ana makine adı `acer` ya da `nitro` ise `@@ file /sys/module/acer_wmi/...`, `/sys/devices/platform/acer-wmi`, `nitro_sense` gibi işaretçiler bozulur ve yürütmeye alan uygulama Acer modüllerini yok sayar. Aynı iki satır 1-2 karakterli adları hiç maskelemez. Kullanıcı "Capture written" iletisiyle (BUG-15) yanlış dosyayı paylaşır.
- Düzeltme: Değiştirmeyi yalnızca adın geçebileceği bilinen alanlarla sınırla ya da kelime sınırı kullan; çıktıda `@@ file`/`@@ dir` işaretçilerinin geçerli `/sys`, `/proc` yolları olduğunu doğrula; `host=ubuntu` ve `user=acer` için birim testi ekle.

#### BUG-15 [DÜŞÜK] — Yakalama betiği yazma hatasında da "Capture written" basıyor
- Konum: tools/linux-capture/nitrolite-capture.sh:229, :231, :232 (hata denetimi yok; 17. satırda yalnızca `set -u` var, `set -e` yok)
- Durum: DOĞRULANDI.
- Mekanizma: `sed`/`cp` çıkış durumu hiçbir yerde okunmaz; ileti koşulsuz basılır:
  `if [ -n "$script" ]; then sed "$script" "$TMP" >"$OUT"; else cp "$TMP" "$OUT"; fi` (229)
  `echo "Capture written to: $OUT"` (231)
  `echo "It contains no serial numbers, host name or user name. Send this file; nothing else is needed."` (232)
- Etki: `$OUT` yazılamayan bir klasördeyse ya da `sed` hata verirse (geçersiz regex, yeni satır içeren ana makine adı) hedef dosya oluşmaz ya da yarım kalır; `>"$OUT"` hedefi `sed` başlamadan boşaltır. Kullanıcı başarılı sanır ve eksik dosyayı paylaşır.
- Düzeltme: `sed ... >"$OUT" || exit 1`, `cp ... || exit 1`; `[ -s "$OUT" ] || exit 1`; hata durumunda ileti basma.

#### BUG-16 [DÜŞÜK] — README depoda olmayan bir örnek dosyayı ve yanlış niteliği tanıtıyor
- Konum: tools/linux-capture/README.md:35-36; tools/linux-capture/samples/ (tek dosya: `an16-41-ubuntu-26.04.txt`); samples/an16-41-ubuntu-26.04.txt:3
- Durum: DOĞRULANDI (`ls tools/linux-capture/samples` ile doğrulandı).
- Mekanizma: README:35: "`samples/an16-41-ubuntu-reconstructed.txt` is an AN16-41 on Ubuntu rebuilt by hand from a hardware report. Its notes say which parts were assumed rather than measured; replace it with a real capture when one is available." Depodaki dosyanın 3. satırı: "Real capture of an AN16-41 on Ubuntu 26.04.1, kernel 7.0.0-44, taken with nitrolite-capture.sh."
- Etki: Geliştirici aradığı yeniden kurulum örneğini bulamaz; gönderilen gerçek yakalamayı "varsayımla kurulmuş" sanır ya da tersini.
- Düzeltme: README'yi gerçek dosya adına ve niteliğine göre güncelle.

#### BUG-17 [DÜŞÜK] — Betik çağıran oturumun ortam değişkenlerini kalıcı olarak değiştiriyor
- Konum: scripts/screenshot.ps1:254, :255 (geri alan `Env:` satırı yok)
- Durum: DOĞRULANDI.
- Mekanizma: `$env:NITROLITE_DATA_DIR = $dataDir` (254) ve `$env:NITROLITE_ALLOW_SECOND_INSTANCE = '1'` (255) betiğin çalıştığı oturumda ayarlanır, hiçbir yerde eski değerine döndürülmez.
- Etki: Betik aynı pencerede `.\scripts\screenshot.ps1` ile çalıştırıldıysa, ardından aynı pencereden başlatılan `dotnet run --project NitroLite.Desktop` silinmiş geçici klasörü veri klasörü sanır (ayarlar boş görünür) ve tek örnek kilidinin dışında, yüklü kopyanın yanında ikinci bir denetleyici olarak donanıma yazabilir. Örneklerdeki `powershell -File` çağrısı (99, 102) alt süreç olduğundan sızmaz.
- Düzeltme: Eski değerleri sakla ve `finally`'de geri yükle, ya da değişkenleri yalnızca alt sürecin ortamına ver.

#### BUG-18 [DÜŞÜK] — Çalışan tüm NitroLite.Desktop örnekleri adla zorla sonlandırılıyor
- Konum: scripts/screenshot.ps1:175-176 (yorum), :177, :180
- Durum: DOĞRULANDI.
- Mekanizma: Yorum "Only a NitroLite.Desktop left over from an earlier run is stopped." der; kod adı eşleşen her süreci öldürür:
  `$running = Get-Process NitroLite.Desktop -ErrorAction SilentlyContinue` (177)
  `$running | Stop-Process -Force` (180)
- Etki: Hata ayıklayıcıdan başlatılan Debug derlemesi ya da geliştiricinin gerçek fan denetleyicisi olarak kullandığı derleme, kimin başlattığına bakılmaksızın zorla kapatılır; EC'ye yazma uygularken sonlanan denetleyici denetimsiz kalır.
- Düzeltme: Yalnızca önceki çalıştırmaların başlattığı PID'yi (veri klasörüne yazılan pid dosyası) sonlandır; başka örnek varsa kullanıcıya sor.

#### BUG-19 [DÜŞÜK] — Acer servisi doğrulamadan durdurulup yeniden başlatılıyor; geri alma garantisi yok
- Konum: scripts/research/test_ades_stop.ps1:2, :13, :24, :31-32
- Durum: DOĞRULANDI (durum doğrulaması ve try/finally yok). Bağımlı servislerin kapalı kalması ŞÜPHELİ (koşul: `AcerDeviceEnablingServiceV2`'nin bağımlı servisleri varsa; `-Force` onları durdururken `Start-Service` yalnızca ana servisi başlatır).
- Mekanizma: `$ErrorActionPreference = "Continue"` (2) altında
  `Stop-Service -Name "AcerDeviceEnablingServiceV2" -Force` (13)
  `Start-Service -Name "AcerDeviceEnablingServiceV2"` (24)
  Durum yalnızca yeniden başlatmadan sonra okunur: `$svcStatus = Get-Service -Name "AcerDeviceEnablingServiceV2"` (31).
- Etki: Yönetici değilken `Stop-Service` sessizce başarısız olur ama betik "Connection during ADESv2 stopped" bölümünü servisi durdurmuş gibi yazar; araştırma sonucu yanlış çıkar. Ctrl+C ya da 13/24. satırlar arasındaki bir sonlanma servisi kapalı bırakır; NitroSense'in 51779 bağlantısı (nitro_sense_analysis.md 4.2) kopuk kalır.
- Düzeltme: `#requires -RunAsAdministrator`; `try { } finally { Start-Service ... }`; durdurmadan sonra `(Get-Service ...).Status -eq 'Stopped'` doğrulaması, değilse deneyi bırak; bağımlı servisleri önceden listeyip sonra geri başlat.
- Düzenleyici notu: Düzenleyici doğrulaması: `scripts/research/test_ades_stop.ps1:2`, `:13` (`Stop-Service`), `:24` (`Start-Service`), `:31-32` okundu. Denetçinin raporunda `Stop-Service` `:14` ve `Start-Service` `:22` gösteriliyordu; doğru değerler `:13` ve `:24`, metinde düzeltildi.

#### BUG-20 [DÜŞÜK] — Pil raporu ayrıştırıcısı otomatik `$matches` değişkenini eziyor; sabit tarihle çalışıyor
- Konum: scripts/research/check_today_battery.ps1:4, :6, :7; scripts/research/check_battery_report.ps1:14; scripts/research/check_reboot_events.ps1:5, :8
- Durum: DOĞRULANDI.
- Mekanizma: `$html = Get-Content ".\battery-report.html" -Raw` (4) çalışma klasörüne bağlıdır ve `Continue` moddadır; dosya yoksa `$html` boştur. Ardından
  `$matches = [regex]::Matches($html, "2026-11-03.*?</tr>", [System.Text.RegularExpressions.RegexOptions]::Singleline)` (6)
  `Write-Host "Found $($matches.Count) matches for 2026-11-03:"` (7)
  `$matches` PowerShell'in `-match` için doldurduğu otomatik değişkendir; `[regex]::Matches` boş girdiyle hata verdiğinde `$matches` önceki `-match` kalıntısını ya da `$null` taşır ve `.Count` yanlış sayı (çoğunlukla 0) yazar.
- Etki: Rapor yokken betik "Found 0 matches" diyerek başarıyı taklit eder. Tarihler sabittir (`2026-11-03`; check_battery_report.ps1:14 `(2026-\d\d-\d\d \d\d:\d\d:\d\d)`; check_reboot_events.ps1:5 ve :8 `2026-11-03 13:20:00`), başka gün çalışınca sonuç üretmezler.
- Düzeltme: Değişkene `$rows` gibi bir ad ver; `Test-Path` denetimi; tarihi parametre yap.

#### BUG-21 [DÜŞÜK] — Debloat betiği altı Acer servisinin başlangıç türünü önceki değeri kaydetmeden Devre Dışı yapıyor; geri alma hepsini Automatic yapıyor
- Konum: scripts/research/nitro_sense_analysis.md:670, :672, :699, :766-767, :776
- Durum: DOĞRULANDI (önceki başlangıç türü kaydedilmiyor). "Fabrika varsayılanı Automatic değil" sonucu ŞÜPHELİ (koşul: servislerden biri fabrikadan Manual/Tetiklemeli geliyorsa).
- Mekanizma: "Önerilen" betik (6.2) her servis için
  `Stop-Service -Name $svcName -Force -ErrorAction Stop` (670)
  `Set-Service -Name $svcName -StartupType Disabled -ErrorAction Stop` (672)
  çalıştırır; 6.3 parçası `Disable-ScheduledTask -TaskName "NitroSenseLauncher" -ErrorAction SilentlyContinue` (699) der. "Fabrika geri alması" (7.1) kayıtlı bir değer okumadan
  `Set-Service -Name $svcName -StartupType Automatic -ErrorAction Stop` (766)
  `Start-Service -Name $svcName -ErrorAction Stop` (767)
  `Enable-ScheduledTask -TaskName "NitroSenseLauncher" -ErrorAction SilentlyContinue` (776)
  uygular. Raporun kendi listesinde bile `AcerQAAgentSvis Stopped Disabled` (616) görünür; her Acer servisi Automatic değildir.
- Etki: `AcerServiceSvc`, `ASMSvc`, `AcerDIAgentSvis`, `AcerEZSvc`, `AcerDeviceInfoAgentService`, `AcerDeviceEnablingServiceV2` ve oturum görevi kalıcı değişir; geri alma kullanıcı öncesi durumu değil "hepsi Automatic" durumunu üretir. `ASMSvc` ve `AcerDeviceEnablingServiceV2` için "donanıma sıfır etki" iddiası NitroLite'a karşı bu denetimde sınanmadı (uygulama kodu kapsam dışı).
- Düzeltme: Değiştirmeden önce `StartType` ve görev durumunu bir geri yükleme dosyasına yaz; 7.1 o dosyadan geri yüklesin; yönetici denetimini koruyun.

#### BUG-22 [DÜŞÜK] — MUX raporu HKLM kayıt defteri yazmayı ve AASSvc yeniden başlatmayı yedeksiz öneriyor
- Konum: scripts/research/mux_analysis_report.md:140, :143, :146
- Durum: DOĞRULANDI (önceki değer okunmaz, yedeği alınmaz).
- Mekanizma: `Set-ItemProperty -Path "HKLM:\SOFTWARE\OEM\AcerAgentService\AdvanceSettings" -Name "discrete_gpu_support" -Value 1 -Type DWord` (140)
  `Restart-Service -Name "AASSvc" -Force` (143)
  `Stop-Process -Name "NitroSense" -Force -ErrorAction SilentlyContinue` (146)
- Etki: Aynı rapor 2.4'te `AcerHardwareService.exe`'nin bu değeri başarısız WMI denetiminde 0'a yazdığını, nitro_sense_analysis.md 4.4'te `AASSvc`'nin "Critical / Do Not Touch" olduğunu söyler. Belgelenen adım değeri okumadan 1 yapar, kritik servisi `-Force` ile yeniden başlatır ve geri yüklenecek bir değer bırakmaz.
- Düzeltme: Önce `Get-ItemProperty` ile mevcut değeri yazdırıp kaydetmeyi, geri alma satırını ve `-Force`'suz yeniden başlatmayı belgeleyin.

### TEST — Test tasarımı

#### TEST-13 [ORTA] — Otomatik başlatma kaydında klasör güveni çağrısını doğrulayan test yok
- Konum: NitroLite.Windows/Core/ElevatedStartupService.cs:407-413; NitroLite.Tests/AutoStartRefusalTests.cs:49-64; NitroLite.Tests/SecurityHardeningTests.cs:106-196; NitroLite.Tests/RetireLegacyWpfTests.cs:558-566
- Durum: DOĞRULANDI
- Mekanizma: `ElevatedStartupService.cs:407` `if (!DirectoryTrust.IsExecutableTrusted(exePath))` reddeder, `:411` `LastRefusal = AutoStartRefusal.WritableFolder;`. `EnableAsync`'ı çalıştıran tek reddedici test `TheService_NamesTheDownloadFolderRefusal` yolu Downloads altında verir ve ad kontrolü (`:387-393`) onu `:407`'ye ulaşmadan reddeder. Diğer dört test `Assert.True(result.Applied)` bekler ve stok Windows'ta güvenilir yollar kullanır.
- Etki: `:407-413` silinirse hiç test kırılmaz; sonuç, herhangi bir yerel hesabın değiştirebildiği klasördeki çalıştırılabilir için `HighestAvailable` otomatik başlatma görevi. Kardeş kontrol (`WmiWorkerLauncher`) test edilmiş; aynı ayrıcalığı veren iki yol eşit korunmuyor.
- Düzeltme: Geçici ProgramData klasörüne Everyone ACE'si ekleyen bir test (`IsExecutableTrusted_RefusesAFileEveryoneCanOverwrite` gibi): `result.Outcome == Failed`, `LastRefusal == AutoStartRefusal.WritableFolder`, `registerTask` çağrılmadı.

#### TEST-14 [ORTA] — Windows kurulum hattının (`WindowsUpdateService.InstallAsync`) hiç testi yok
- Konum: NitroLite.Windows/WindowsUpdateService.cs:61-102; NitroLite.Tests/LeakAndIntegrityTests.cs:525-548, :552
- Durum: DOĞRULANDI
- Mekanizma: Kurulumun tamamı `InstallAsync` içinde: `:64` `if (!IsPackaged) return ...`, `:66-67` `!UpdateService.IsTrustedDownloadUrl(url)` reddi, `:69-71` boş özet reddi, `:82-83` `TryExtractVerifiedToStaging(package, result.Sha256, out var staged)`, `:86` `InstallFromStaging(staged, AppContext.BaseDirectory)`. Testlerde `InstallAsync` çağrısı yalnızca Linux hizmetinde var (`LinuxUpdateTests.cs:125, :145, :174, :189`). `UpdateService.IsPackaged` test konağında false.
- Etki: Yapı taşları tek tek sınanmış, dizelere bağlayan tek fonksiyon korunmuyor; `:69-71` ya da `:82` kaldırılırsa, `:86` özetsiz yüke çevrilirse test sonucu değişmez.
- Düzeltme: `internal static InstallCoreAsync(UpdateCheckResult, string installDirectory, Func<string, bool> isTrusted, ...)` çıkarın; yerel zip, suni indirme ve boş özetle `Fail` döndüğünü ve kurulum klasörünün değişmediğini doğrulayan testler.

#### TEST-15 [ORTA] — Çıkış ve çökme fan geri verme bağlantısı yalnızca kaynak metniyle sabitli
- Konum: NitroLite.Tests/ThermalSafetyAuditTests.cs:342-357; NitroLite.Tests/CleanupBTests.cs:1016-1028; NitroLite.Desktop/App.axaml.cs:202-203, :364-378, :399-416, :513-522; NitroLite.Windows/Core/Hardware/Wmi/WmiWorkerHost.cs:220-224
- Durum: DOĞRULANDI
- Mekanizma: `Desktop_HandsFansBackOnShutdownProcessExitAndUnhandledException` `App.axaml.cs` dosyasını metin olarak okuyup `Assert.Contains("AppDomain.CurrentDomain.ProcessExit += OnProcessExit;", source)` arar; davranış çalışmasa da metin durduğu sürece geçer. `Launcher_HoldsNoKillOnCloseJob_...` yalnızca `WmiWorkerLauncher.cs` içinde `CreateJobObject` arar; başka dosyaya eklenen iş nesnesini görmez. `WmiWorkerHost.cs:222` `await Task.Delay(OrphanExitDeadline)` → `Environment.Exit(ExitParentGone)` yolu ve `App.axaml.cs:513-522` `OnPowerModeChanged` bağlantısı için test yok.
- Etki: Fanlar sabit hızdayken çöken pencere fanları Auto'ya bırakmaz (ısıl risk); görünüm modeli ve işçi tarafı test edilmiş, kablonun bu yordamları çağırması korunmuyor.
- Düzeltme: `App.axaml.cs` işleyicilerini `internal` `AppLifecycle` sınıfına taşıyın; sahte `IHost` ile `OnProcessExit(null, EventArgs.Empty)` ve `OnUnhandledException` çağrılarının geri vermeyi tetiklediğini doğrulayın. İş nesnesi iddiası için başlatıcıyı sahte `start` ile gerçek `Process` üzerinde çalıştırıp (`ThermalSafetyAuditTests.cs:69` deseni) `cmd.exe`'yi sonlandıran test.
- Düzenleyici notu: Eski TEST-02 "DÜZELTİLDİ" sayılıyordu; onu kapatan test tam da burada eleştirilen kaynak metni araması. Bu yüzden TEST-02 bölüm 4'te KISMEN'e çekildi.

#### TEST-16 [ORTA] — Tanı arşivindeki redaksiyonu doğrulayan test yok; seri numarası iddiası bu makineye özel
- Konum: NitroLite.Windows/Core/DiagnosticsBundle.cs:87-92; NitroLite.Linux/LinuxDiagnosticsService.cs:70-81; NitroLite.Tests/CapabilityVisibilityTests.cs:161-197; NitroLite.Tests/HardwareIdentityTests.cs:180-189; NitroLite.Tests/AcerChannelEncryptionTests.cs:121-127
- Durum: DOĞRULANDI
- Mekanizma: Arşive giren içerik `Redaction.ScrubJson(ReadIfExists(settingsPath))` ve `Redaction.Scrub(ReadIfExists(logPath))` ile silinir. Tek arşiv testi `Create_WritesAZipWithTheEntriesInside` düz girdiler kullanır (`{"theme":"dark"}`, `INFO started`); kullanıcı adı, yol, makine adı yok. `HardwareReport_TextCarriesTheSectionsAndNoSerialNumber` gerçek makinenin raporunda `Assert.DoesNotContain("SerialNumber", text)` (alanın etiketi) ve `Assert.DoesNotContain("NBQLJ", text)` (bu dizüstünün seri öneki) arar; başka makinede ikinci iddia her zaman geçer. `Report_NeverPrintsTheAesKey` yalnızca `AESkey` etiketini arar, anahtarın değerini değil.
- Etki: `Redaction.Scrub` atlanırsa ya da bozulursa hata raporı ekine kullanıcı adı, profil yolları ve oyun yolları gider; test göremez.
- Düzeltme: Arşiv testine `C:\Users\<gerçek kullanıcı>\...` ve makine adı içeren günlük satırı ile kullanıcı yolu taşıyan ayar dosyası verin; zip girdilerinde `Environment.UserName`, kullanıcı profil yolu ve `Environment.MachineName` bulunmadığını doğrulayın. Aynı test `LinuxDiagnosticsService` için. Seri numarası testi sahte `DeviceIdentity` (`SerialNumber = "NBQLJTEST01"`) versin.

#### TEST-17 [ORTA] — Tek örnek kilidi: makinede NitroLite çalışıyorsa test boş geçiyor, pipe yolu hiç test edilmiyor
- Konum: NitroLite.Tests/SecurityHardeningTests.cs:566-575; NitroLite.Tests/Scenarios/CultureAndInstanceScenarios.cs:215-226; NitroLite.Desktop/SingleInstanceGuard.cs:26, :135, :518, :610, :684-686; NitroLite.Tests/CleanupBTests.cs:237-252
- Durum: DOĞRULANDI
- Mekanizma: Kilit sabit adlı mutex (`SingleInstanceGuard.cs:26` `Global\NitroLite_SingleInstance_Mutex_AN16`). Test aynı adı gerçek makinede alır: `using var first = SingleInstanceGuard.Acquire();` sonra `if (!first.IsFirstInstance) return;`. NitroLite çalışıyorsa `createdNew == false` olur ve test doğrulamadan geçer (üretim kodu bunu biliyor: `:684-686`). `ASingleInstanceMutex_IsHeldForTheLifetimeOfTheProcess` `Guid.NewGuid()` adlı .NET `Mutex`'unu sınar, `SingleInstanceGuard`'ı değil. `Listen()` (`:518`) ve `SignalExistingInstance()` (`:610`) için test yok; `AcquireWhenFree` yalnızca metinde geçiyor (`LanguageRestartAndSupportTests.cs:70`).
- Etki: İkinci kopyanın reddedilmesi EC'ye iki fan döngüsü yazmasını engelleyen temel koruma; NitroLite çalışırken bu korumayı doğrulayan hiçbir iddia çalışmaz. Pencereyi öne getiren pipe sinyali korunmuyor.
- Düzeltme: `internal Acquire(string mutexName)` yükü; testler `Local\NitroLiteTest_<guid>` ile iki koruma alıp ikincisinin `IsFirstInstance == false` olduğunu doğrulasın. Pipe yolu için `Listen()` + `SignalExistingInstance()` → `ActivationRequested` bir kez.

#### TEST-18 [DÜŞÜK] — Yönlendirme sırasında ana makinenin yeniden kontrolü test edilmiyor
- Konum: NitroLite.Core/UpdateService.cs:189, :211-247; NitroLite.Tests/UpdateServiceTests.cs:472-515, :539-540
- Durum: DOĞRULANDI
- Mekanizma: `SendAsync` yönlendirmeleri elle izler ve her adımda `if (!isTrusted(current)) throw ...` (`:216-220`), `:233-243` `Location` çözümlenir. Test sunucusu `TinyHttpServer` her zaman `HTTP/1.1 200 OK` döndürür ve çağrı `DownloadAsync(url, size, progress, _ => true, ...)` ile ana makine kontrolü kapalı. Yönlendirme dalı ve `AllowAutoRedirect = false` (`:189`) hiç çalışmıyor.
- Etki: `:189` varsayılan işleyiciye çevrilirse ya da döngüdeki kontrol kalkarsa `HttpClient` her ana makineye yönlendirmeyi izler; SHA-256 özeti koruduğu için DÜŞÜK.
- Düzeltme: `TinyHttpServer`'a `302` + `Location: http://127.0.0.2:<port>/...` seçeneği; ilk ana makineyi kabul eden, ikinciyi reddeden `isTrusted`; `InvalidOperationException` beklensin.

#### TEST-19 [DÜŞÜK] — Yol kaçışı testi kapsama kontrolüne hiç ulaşmıyor
- Konum: NitroLite.Tests/Scenarios/FilesystemUpdaterScenarios.cs:78-98; NitroLite.Core/UpdateService.cs:661-663, :668-670
- Durum: DOĞRULANDI
- Mekanizma: Test `NitroLite/../../Windows/System32/evil.dll` girdisi ekleyip `ExtractToStaging` istisnasını bekler. Çıkarma önce beyaz listeyi uygular (`:661-663` `Unexpected file in the package`); kapsama kontrolü (`:668-670` `!destination.StartsWith(stagingRoot, ...)`) sonra gelir ve hiç çalışmaz. Son iddia `Environment.GetFolderPath(Windows)\System32\evil.dll` yoluna bakar; kaçış olsaydı dosya `%TEMP%\..\..\Windows\System32` altına yazılırdı.
- Etki: Kapsama kontrolü kaldırıldığında hiç test kırılmaz; korumayı bugün beyaz liste sağlıyor, ikinci savunma hattı doğrulanmıyor.
- Düzeltme: Kapsama kontrolünü `internal` yordam olarak ayırıp doğrudan sınayın; mevcut testteki son iddia `Path.GetTempPath()` tabanlı doğru yola çevrilmeli.

#### TEST-20 [DÜŞÜK] — Fan tavanı testi var olmayan bir alan kullanıyor
- Konum: NitroLite.Tests/ChaosAndConcurrencyTests.cs:342-362; NitroLite.Core/Hardware/ProfileCatalog.cs:489-496, :572-576, :240-243
- Durum: DOĞRULANDI
- Mekanizma: `AUserProfileWithAnImpossibleFanCeilingIsRejected` profili `"maxCpuFanRpm": 999999` ile yazar (`:353`); gerçek alan `maxFanRpm: {cpu, gpu}` olduğundan red `:489-496` bilinmeyen alan kuralından gelir, tavan kontrolü çalışmaz. Gerçek tavanı `CapabilityProbeTests.UserProfileWithAnOutOfRangeFanCeilingIsRejected` (`:306-322`) sınıyor (`:572-576`). `DescribeImplausible` içindeki tavan dalı (`:240-243`) ulaşılmıyor.
- Etki: Koruma kapsanıyor; test yanıltıcı, adı `UserProfileWithAnUnknownFieldIsRejected` kopyası.
- Düzeltme: Testi `"maxFanRpm": { "cpu": 999999, "gpu": 6000 }` ile yeniden yazın ya da silin; tekrar eden tavan dalını kaldırın.

#### TEST-21 [DÜŞÜK] — Sorgulama yollarında WMI ve kayıt defteri nesnelerinin elden çıkarılmasını sınayan test yok
- Konum: NitroLite.Tests/HardwareIdentityTests.cs:169-177, :287-294; NitroLite.Tests/GpuWmiFailureScenarios.cs:80-106; NitroLite.Tests/AuditG2bTests.cs:143
- Durum: DOĞRULANDI
- Mekanizma: `ManagementObjectSearcher`, `ReleaseComObject` ya da `RegistryKey` referansı hiç testte yok; gerçek WMI yalnızca tek atımlık testte. Arka plan döngüleri `FakeExecutor : IWmiExecutor` ile; `BatteryWatchdogService` `attachSystemEvents: false` ile oluşturuluyor.
- Etki: Uzun oturumlarda saniyede bir çalışan WMI sorgularının COM/tanıtıcı sızdırması testte görünmez.
- Düzeltme: Sorgu başına kira sayacı sayan sahte arka yüzle 1000 adımlık döngüde açılan nesne sayısının sabit kaldığı test; canlı test olarak 60 sn döngü öncesi/sonrası `HandleCount`.

#### TEST-22 [DÜŞÜK] — Pencere kapanışında temizlik ve gizliyken sorgulama aralığı için hiç test yok
- Konum: NitroLite.Desktop/Views/MainWindow.axaml.cs:43, :49, :55, :165-180, :786-797; NitroLite.Tests/ProbeStressTests.cs:81-87
- Durum: DOĞRULANDI
- Mekanizma: `Closed += (_, _) => { _timer.Stop(); _toastTimer.Stop(); _railSaveTimer.Stop(); ... _viewModel.PropertyChanged -= OnViewModelPropertyChanged; ... _viewModel.OsdChanged -= OnOsdChanged; }` ve `UpdateTelemetryPollingRate` (`OsdInterval` 500 ms, `VisibleInterval` 1 s, `HiddenInterval` 5 s) hiç testte geçmiyor; `new MainWindow(` yok; `NitroLite.Tests.csproj:28-33` Avalonia headless paketi içermiyor.
- Etki: Kapanan pencerenin zamanlayıcıları/abonelikleri durmazsa görünüm modeli ve pencere ağacı bellekte kalir; gizli pencerede aralık 5 s'ye düşmezse yalnız gereksiz okuma.
- Düzeltme: Aralık seçimini `internal static TimeSpan PollingInterval(bool osd, bool onScreen)` yordamına çıkarıp tablo testi; yıkıcıyı `IDisposable` `MainWindowLifetime` sınıfına taşıyıp sahte görünüm modeliyle sınayın; uzun vadede `Avalonia.Headless`.

#### TEST-23 [DÜŞÜK] — WMI denetleyicisinde eşzamanlı yazım kilidini sınayan test yok
- Konum: NitroLite.Windows/Core/Hardware/Wmi/WmiHardwareController.cs:48, :599, :667, :1146, :1159; NitroLite.Tests/HardwareAbstractionTests.cs:209; NitroLite.Tests/HygieneBatchTests.cs:335
- Durum: DOĞRULANDI
- Mekanizma: `private readonly SemaphoreSlim _writeGate = new(1, 1);` iki yazım yolunda `await _writeGate.WaitAsync()` ile alınıyor. `Controller_SerialisesConcurrentWrites` yalnızca Agent denetleyicisi, `CoolBoostWrite_WaitsBehindAWriteThatHoldsTheGate` yalnızca Linux için var.
- Etki: Düşük; EC yazımları işçi tarafından sıraya alınıyor, kilit ikinci savunma hattı.
- Düzeltme: İlk yazımı engellenen sahte `IWmiExecutor` ile WMI denetleyicisinde `SetFanSpeedAsync` ve `SetOperatingModeAsync`'ı aynı anda başlatan, ikincisinin `SendAsync`'i beklemediğini doğrulayan test.

#### TEST-24 [DÜŞÜK] — Uygulama ve tek seferlik CLI'nin aynı anda ayar yazmasını sınayan test yok
- Konum: NitroLite.Desktop/Program.cs:212-215, :237-238; NitroLite.Tests/CliCommandsTests.cs
- Durum: DOĞRULANDI
- Mekanizma: Tek seferlik süreç kendi bellek kopyasını kaydeder: `SettingsManager.SaveSettingsAtomic(services.SettingsPath, services.Settings);` (`:238`). Üretim kodu yarışı kabul ediyor: `Console.Error.WriteLine(Loc.T("NitroLite açık; çalışan pencere bu ayarı bir sonraki döngüsünde değiştirebilir."));` (`:214`). `CliCommandsTests` yalnızca komut ayrıştırmasını sınıyor.
- Etki: Komutun değişikliği pencerenin bir sonraki kaydında geri alınabilir; belirli zamanlamada.
- Düzeltme: Aynı yola iki `SettingsManager` örneği ile: biri ayarı değiştirip kaydeder, diğeri bayrağı `FileShare.None` ile kısa süre tutar; ikinci kaydın atomik kaldığını ve pencerenin yeniden okumadan yazmadığını sınayan test.

#### TEST-25 [DÜŞÜK] — Makine durumuna bağlı, sessizce geçen ve paylaşılan gerçek yollara yazan testler
- Konum: NitroLite.Tests/SecurityHardeningTests.cs:350-433; NitroLite.Tests/AuditG3SecurityTests.cs:45-78; NitroLite.Tests/MemoryCleanerToolTests.cs:135; NitroLite.Tests/PerformanceAndHardeningTests.cs:244, :256; NitroLite.Tests/CleanupBTests.cs:1175; NitroLite.Tests/CleanupDLinuxTests.cs:652; NitroLite.Tests/UpdateServiceTests.cs:588-598
- Durum: DOĞRULANDI
- Mekanizma: Güven testleri `%ProgramData%` altında `NitroLiteTrustTest-<guid>` klasörü açıp dosyaya `WorldSid` + `FullControl` (`:364-368`) ya da `AuthenticatedUserSid` + `Modify` (`:419-423`) ACE'si ekler; `IsExecutableTrusted_AnExistingFileTheUserCreatedIsTrusted` stok ProgramData ACL'ine dayanır; temizlik `catch { }` ile yutulur. Sessiz geçişler: `if (MemoryCleanerService.FindTool() != null) return;` (`MemoryCleanerToolTests.cs:135`); `if (machine.Length < 3) return;` (`PerformanceAndHardeningTests.cs:244, :256`); `if (!File.Exists(dotnet)) return;` (`CleanupBTests.cs:1175`); `HelperHost_SocketPath_RecognisesARealSocket_OnLinux` `if (!OperatingSystem.IsLinux()) return;` ve CI yalnızca Windows. `CleanUpPreviousVersion_RemovesTheLeftoverExecutableAndNeverThrows` gerçek `UpdateService.CleanUpPreviousVersion()` ile test çıkış klasöründeki dosyaları siliyor.
- Etki: Stok ACL'li makinede doğru; farklı kalıtım/makinada yanlış sebeple kırılır. Süreç ortada sonlanırsa zayıf ACE'li `.exe` uzantılı dosya ProgramData'da kalır (iki bayt). Sessiz geçen testler korumayı doğrulamadan yeşil görünür.
- Düzeltme: ACE'li klasörleri `Path.GetTempPath()` altına açın; temizliği `IDisposable` ile yapın; sessiz `return` yerine açık `Skip`; geçici dosya temizliğini parametreli klasör yüküyle sınayın.

#### TEST-26 [DÜŞÜK] — Davranış yerine kaynak metni doğrulayan testler
- Konum: NitroLite.Tests/ThermalSafetyAuditTests.cs:194-205; AcerChannelEncryptionTests.cs:158-172; HalStep7Tests.cs:241-250; CleanupCUpdateTests.cs:144-153; CleanupDLinuxTests.cs:666-672; LanguageRestartAndSupportTests.cs:62-71, :135-146, :152-176; ReactiveSolidAndShellTests.cs:415; Wave3VisualAndShellParityTests.cs:432, :469; CleanupA3PowerTests.cs:644-654
- Durum: DOĞRULANDI
- Mekanizma: On test dosyası üretim `.cs` dosyasını `File.ReadAllText` ile okuyup dize arıyor; kritik olanlar TEST-15'te. Örnekler: `Assert.Matches(new Regex(@"AtomicFile\.WriteAllText\(PendingMarkerPath\(installDirectory\)"), source);` (`CleanupCUpdateTests.cs:152-153`), `Assert.Contains("if (serviceHealthy && !wantsZones)", source, StringComparison.Ordinal);` (`HalStep7Tests.cs:249`), `Assert.Contains("PosixSignalRegistration.Create(PosixSignal.SIGTERM", source);` (`CleanupDLinuxTests.cs:670`). `FanCurveTests.cs:54-55` `Assert.Equal(FanCurve.MinPercent, curve.PercentAt(40));` aynı sabiti kod ve beklenti olarak kullanıyor; 30 tabanı yalnızca `CliCommandsTests.cs:109` (`"29"` reddedilir) ve `WmiWorkerTests.cs:523` (`cpuPercent = 15` reddedilir) sabitliyor.
- Etki: Davranış bozulup metin kaldığında test geçer; yeniden adlandırmada davranış sağlam olsa da kırılır. Fan geri verme ve atomik işaret yazımı için yanlış güvence.
- Düzeltme: Kaynak metni okuyan her testi ilgili yordamın `internal` sürümünü sahte bağımlılıklarla çağıran davranış testiyle değiştirin; `FanCurveTests` beklentilerine sabit sayısal değerler (30, 100, 60) verin.

#### TEST-27 [DÜŞÜK] — Paylaşılan `%TEMP%` sayımı, ilgisiz dosyadaki paralellik anahtarı ve statik paylaşılan durum
- Konum: NitroLite.Tests/RemainingFindingsRegressionTests.cs:6; NitroLite.Tests/UpdateServiceTests.cs:567-570; NitroLite.Tests/Scenarios/FilesystemUpdaterScenarios.cs:70-73; NitroLite.Tests/AuditG3SecurityTests.cs:144-149; NitroLite.Tests/CleanupBTests.cs:639-641, :1041-1051, :243
- Durum: DOĞRULANDI
- Mekanizma: Üç test `Directory.GetDirectories(Path.GetTempPath(), "NitroLite-stage-*").Length` sayımını önce/sonra karşılaştırıyor. Paralelliği kapatan tek satır konuyla ilgisiz `RemainingFindingsRegressionTests.cs:6`'da. Testler süreç genelinde statik durum değiştiriyor: `SystemToolsService.ElevatedRunnerSeam = ...` (`CleanupBTests.cs:639`), `Environment.SetEnvironmentVariable(SingleInstanceGuard.AllowSecondInstanceVariable, "1");` (`:1041`), `Loc.Language` değişimi. `SingleInstance_AnActivationBeforeTheFirstSubscriber_IsRaisedOnSubscribe` `Thread.Sleep(2600);` ile bekliyor.
- Etki: Bugün hata yok. Altıncı satır silinirse ya da dosya yeniden adlandırılırsa paralellik açılır; sayımlar ve statik paylaşan testler flaky olur.
- Düzeltme: Paralellik özniteliğini `TestDataIsolation.cs` ya da adı bunu anlatan dosyaya taşıyın; sayım yapan testler yerine benzersiz alt klasör kullanın; `Thread.Sleep` yerine `TaskCompletionSource`.

#### TEST-28 [DÜŞÜK] — Üç "gate" betiği geçerli ağaçta ölü yolda; biri başarısızlıkta çıkış kodu vermez
- Konum: scripts/research/verify_empirical_gate_v2_2.ps1:5-6, :26, :39, :190; scripts/research/verify_gate_r2_v2_2_empirical.ps1:12, :19, :31, :219; scripts/research/verify_gate_r3_1_empirical.ps1:5-6, :18, :54, :71-75
- Durum: DOĞRULANDI (`git ls-files` ve `ls`: `NitroLite/MainWindow.xaml`, `.agents/...survey_integrity_report.md`, `scripts/research/NitroLite.sln`, `scripts/research/NitroLite/` yok; `NitroLite.sln` depo kökünde).
- Mekanizma: `$surveyLines = Get-Content $surveyPath` (verify_empirical_gate_v2_2.ps1:26) ve `$mainXaml = Get-Content $mainXamlPath -Raw` (verify_gate_r2_v2_2_empirical.ps1:19) `Stop` modunda yok olan dosyayı açar. Üçüncü betik kökü yanlış hesaplar:
  `$workspaceRoot = $PSScriptRoot` (5)
  `$buildOutput = dotnet build (Join-Path $workspaceRoot "NitroLite.sln")` (18)
  `$srcFiles = Get-ChildItem -Path (Join-Path $workspaceRoot "NitroLite") -Recurse -Filter "*.cs"` (54)
  Başarısızlık dalı yalnızca yazar, `exit 1` yok: `Write-Host "  CHALLENGER GATE R3_1 VERDICT: VERIFICATION FAILED (REQUEST_CHANGES)" -ForegroundColor Red` (74).
- Etki: İlk iki betik hiçbir test çalıştırmadan "Cannot find path" ile biter. Üçüncüsü var olmayan solution'ı derlemeye çalışır, 54. satırda sonlanır; verdict'e ulaşsaydı bile otomasyona başarı (çıkış kodu 0) bildirirdi. Çalışan iki betikte `$testOutputStr -match 'Total:\s*201'` (190; diğerinde 219) sabit test sayısı her regresyonu değil, sayı değişimini raporlar.
- Düzeltme: Betikleri silin ya da "emekli WPF gate" üst bilgisiyle arşiv klasörüne alın; kök için `Split-Path (Split-Path $PSScriptRoot -Parent) -Parent` kullanın; başarısızlık dalına `exit 1`; sabit 201'i kaldırın.
- Düzenleyici notu: Düzenleyici doğrulaması: `scripts/research/NitroLite.sln`, `scripts/research/NitroLite/` ve `NitroLite/MainWindow.xaml` depoda yok; `verify_gate_r3_1_empirical.ps1:5`, `:18`, `:54` ve `:74` okundu.

### BUILD — Derleme ve yayınlama

#### BUILD-04 [DÜŞÜK] — Paket tanımları ve şablonlar 1.4.3'ün gerisinde (kayıt)
- Konum: packaging/scoop/nitrolite.json:3, :14-15; packaging/winget/manifests/c/canerztk8/NitroLite/1.2.3/canerztk8.NitroLite.installer.yaml:3, :14-15 (aynı satırlar 1.2.4, 1.2.5, 1.2.5-f, 1.2.6 klasörlerindeki installer.yaml'da); packaging/README.md:43, :61-62; .github/ISSUE_TEMPLATE/bug_report.yml:50
- Durum: DOĞRULANDI (sürüm ve adres dosyada; adreslerin ve özetlerin doğruluğu çevrimdışı sınanamadı).
- Mekanizma: `"version": "1.2.8"` (nitrolite.json:3), `"url": "https://github.com/canerztk8/NitroLite/releases/download/v1.2.8/NitroLite-v1.2.8-win-x64.zip"` (14); `PackageVersion: 1.2.6` (installer.yaml:3), `InstallerUrl: https://github.com/canerztk8/NitroLite/releases/download/v1.2.6/NitroLite-v1.2.6-win-x64.zip` (14); `placeholder: v1.2.6` (bug_report.yml:50). Depo sürümü `NitroLite.Desktop/NitroLite.Desktop.csproj:13` `<Version>1.4.3</Version>`, etiket `v1.4.3`.
- Etki: Scoop manifesti 1.2.8'i (5 sürüm geride), winget şablonu en yeni 1.2.6'yı kurar; `1.2.5-f` klasörü tireli bir sürüm taşır (winget-pkgs'nin kabul edip etmeyeceği doğrulanamadı); hata şablonu v1.2.6 ile dolar. Tüm adresler HTTPS GitHub yayın adresi, tüm özetler 64 onaltılık karakter, betik çalıştıran `pre_install`/`post_install`/`installer` alanı yok.
- Düzeltme: Güncel sürüm için `publish-release.ps1` çıktısını işleyin, winget klasörünü ve yer tutucuyu yenileyin.
- Düzenleyici notu: Düzenleyici doğrulaması: `packaging/scoop/nitrolite.json:3` (`1.2.8`) ve `:14`; `1.2.6/canerztk8.NitroLite.installer.yaml:3` (`1.2.6`) ve `:14`; `NitroLite.Desktop/NitroLite.Desktop.csproj:13` (`1.4.3`); `.github/ISSUE_TEMPLATE/bug_report.yml:50` (`v1.2.6`). `scripts/publish-release.ps1:18` ve `:294-309` Scoop manifestini her yayında yeniden yazıyor; `main`'deki 1.2.8 değeri bu çıktının son yayımlarda depoya işlenmediğini gösteriyor. Winget şablonu elle gönderiliyor (`:19`).

## 3. Bu denetimde yeniden doğrulanan eski bulgular

Aşağıdaki bulgular önceki denetimde kayıtlıydı; bu denetimde başka bir denetçi aynı kod yoluna bağımsız olarak ulaştı. Yeni kimlik verilmedi; eski kimlik durumu bölüm 4'teki tabloda sürüyor. Kanıt, bulguları bulan denetçinin yazdığı biçimde:

### SEC

#### SEC-05 — Kimliği doğrulanmayan IPC'den gelen termal ölçüm ısıl karara giriyor · YÜKSEK · yeniden doğrulandı

- Konum: NitroLite.Windows/Core/AcerAgentClient.cs:287-294 (OpenSocketAsync), :521-537 (IsResponseFor), :795-816, :827 (ParseMonitorData); tüketici: Hardware/AgentHardwareController.cs:217, Hardware/Wmi/HybridHardwareController.cs:417, MainViewModel.cs:8363-8364
- Durum: ŞÜPHELİ (etkinin donanıma yansıma yolu kısmen izlendi; WMI yazma yolu bu kapsamda değil)
- Mekanizma: İstemci `client.ConnectAsync(_host, _port, ...)` ile `127.0.0.1:46933`'e bağlanıyor ve karşı tarafı hiçbir yerde doğrulamıyor. Protokol kimlik doğrulamasız ve düz metin. Servis dinlemiyorken portu başka bir yerel kullanıcının süreci bağlayabilir; `IsResponseFor` her `result` taşıyan yanıtı kabul eder; `ParseMonitorData` `ReadDouble(...) => ReadNumber(...) ?? 0` ile eksik alanları 0'a çevirir.
- Etki: Eksik/0 sıcaklık `if (temperature <= 0)` dalında fan kontrolünün firmvere iade edilmesine yol açar (Custom kipi Auto'ya döner; termal risk yaratan yazma izlenmedi). Makul görünen sahte sıcaklık eğri tarafından gerçek gibi izlenir. Etki düşük, saldırı koşulu (servisin yokluğu) her zaman sağlanmıyor. (Eski SEC-05 / SEC-11 ile aynı aile.)
- Düzeltme: Dinleyen uç noktanın sahibini doğrula (`GetExtendedTcpTable` ile owning PID, `QueryFullProcessImageName` ile görüntü yolu, servis oturumu). Doğrulanamayan kanaldan gelen sıcaklıklar fan kararı için "doğrulanmamış" sayılsın.

#### SEC-06 — "Telemetri yok" denirken donanım raporu üçüncü tarafa POST ediliyor · YÜKSEK · yeniden doğrulandı

- Konum: NitroLite.Core/Hardware/Diagnostics/HardwareDiagnosticClient.cs:58-59, :122-140, :180-189, :198-206; NitroLite.Desktop/AppHost.cs:781-796; NitroLite.Core/Hardware/Wmi/ReadBackPolicy.cs:543; NitroLite.Windows/Core/Hardware/Wmi/WmiHardwareController.cs:639; HybridHardwareController.cs:1269, :1297; README.md:42, :106
- Durum: DOĞRULANDI
- Mekanizma: İstemci Windows derlemesinde koşulsuz kurulur (AppHost.cs:785 `var diagnostics = new HardwareDiagnosticClient(`); yorum (:781-782): "no setting, no button, no notification and no log line". `AutoUpdateCheck`'e bağlı değil; bu anahtar yalnız iki yerde kullanılır (MainViewModel.Phase3.cs:1103, MainViewModel.cs:8029). Geri okuma uyuşmazlığında ya da ışık yedek zinciri tükendiğinde istek sessizce yollanır (:128 `_ = Task.Run(async () =>`, :133). Uç nokta (:58-59): `new("https://nitro-telemetry.canerozturk.workers.dev/report")`. Gövde (:180-189): Model, Board, BiosVersion, FailedControl, AttemptedTransport, AvailableWmiMethods (en çok 64 ad) ve TimestampUtc; sunucu kaynak IP'yi görür. README (:42): `No account, no ads, no telemetry`; (:106): `No telemetry. NitroLite only contacts GitHub to check for updates, and you can turn that off.`
- Etki: Desteklenmeyen ya da sorunlu donanımlı makinede, kullanıcıya sorulmadan ve günlüğe yazılmadan model, anakart, BIOS sürümü, WMI yöntem adları ve IP adresi kişisel bir Cloudflare Worker alanına gider. Veri hassasiyeti düşük; bulgu izin ve kapatma anahtarı eksikliği ile belgelenen vaade aykırılık. (Eski SEC-06 ile aynı.)
- Düzeltme: Tanılama gönderimini açık bir ayara bağlayın (varsayılan kapalı ya da ilk çalıştırmada onay) ya da en azından `AutoUpdateCheck` ile aynı anahtara tabi tutun. README'deki iki cümleyi uç nokta ve gönderilen alanları adlandıracak biçimde düzeltin.

### HW

#### HW-15 — `HIDD_ATTRIBUTES.Size` hiç yazılmıyor: HID probe ve HID snapshot bölümü her makinede ölü · YÜKSEK · yeniden doğrulandı

- Konum: HidLightingDevices.cs:269 (yapı :379-385, ithal :414-416); HidSnapshotSource.cs:101 (yapı :186-192, ithal :221-223); UsbHidInventory.cs:148 (yapı :227-233, ithal :264)
- Durum: ŞÜPHELİ
- Mekanizma: hidsdi.h'ye göre `HIDD_ATTRIBUTES.Size` çağıranın doldurduğu girdi alanıdır. Üç dosyada da çağrı `out var attributes` ile yapılıyor, sıfırlanmış yapı geçiyor: `if (HidD_GetAttributes(handle, out var attributes))`; depo genelinde Size ataması yok. hid.dll boyutu denetleyip denetlemediği bu ortamda çalıştırılamadı.
- Etki: Bellek güvenliği sorunu yok. İşlevsel: ReadIdentity (`if (vendorId == 0 || productId == 0) return null;`) hep null dönebilir; ProbeCore her arayüzü `if (identity == null) continue;` ile atlayabilir (:224-225), FindWriter() null kalır; tanı metni `no Acer vendor HID lighting controller is attached` (:251-253). HidSnapshotSource.Read null döner, anlık görüntünün `hid` bölümü boş kalır. UsbHidInventory yol ayrıştırma yedeğiyle çalışır (:153-158).
- Düzeltme: Üç çağrı noktasında yapıyı yerel değişken olarak tanımlayıp `Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>()` atamak.

#### HW-26 — `AtkMouseService`'te altı `HidD_*` importu `BOOLEAN` yerine 4 baytlık `BOOL` dönüşüyle bildirilmiş · DÜŞÜK · yeniden doğrulandı

- Konum: NitroLite.Windows/Core/AtkMouseService.cs:442-443, :445-446, :454-455, :457-458
- Durum: DOĞRULANDI
- Mekanizma: HidD_GetPreparsedData, HidD_FreePreparsedData, HidD_SetOutputReport, HidD_FlushQueue hidsdi.h'de `BOOLEAN` (1 bayt) döner. İthaller `[return: MarshalAs(UnmanagedType.U1)]` olmadan tanılı (örn. `private static extern bool HidD_SetOutputReport(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);`). Kardeş dosyalar özniteliği kullanıyor (HidLightingDevices.cs:414-416, HidSnapshotSource.cs, UsbHidInventory.cs, EneKb5130Writer.cs:129-130).
- Etki: X64 derleyicileri genelde yüksek bitleri sıfırladığı için pratikte fark etmez. Fark ettiğinde başarısızlık başarı sayılır: `bool txOk = HidD_SetOutputReport(handle, packet, packet.Length);` (:321). HidD_GetPreparsedData sonucu `preparsed == IntPtr.Zero` denetimiyle korunuyor (:399).
- Düzeltme: Dört ithale `[return: MarshalAs(UnmanagedType.U1)]`.

### DATA

#### DATA-20 — `hardware-report.txt`, üç rapor yüzeyinden redaksiyondan geçmeyen tek yüzey · DÜŞÜK · yeniden doğrulandı

- Konum: NitroLite.Windows/Core/DiagnosticsBundle.cs:51-53, NitroLite.Windows/Core/Hardware/HardwareReport.cs:155, :353
- Durum: DOĞRULANDI
- Mekanizma: Paketin üç girdisi (system.txt, hardware-report.txt, capabilities.json) toplanırken redaksiyon uygulanmıyor; yalnızca ayarlar ve log geçiyor:
  new("system.txt", BuildSystemText(snapshot, now)), new("hardware-report.txt", HardwareReport.BuildText(capabilities)), new("capabilities.json", BuildCapabilitiesJson(snapshot, capabilities))
  BuildMarkdown çıktısını son adımda temizliyor (HardwareReport.cs:353 `return Redaction.Scrub(sb.ToString());`) ama BuildText ham dizeyi döndürüyor (:155 `return sb.ToString();`). BuildText'in son satırı yine de "This file contains no serial number, user name, file path or log content." diyor.
- Etki: Bugünkü alanların hiçbiri kullanıcıya özgü değil; açık olan taahhüt ile uygulama arasındaki fark: rapora ileride eklenecek her dize BuildMarkdown'de otomatik temizlenir, paketteki metin raporunda temizlenmez. capabilities.json ve system.txt içindeki rejection ve capability.Summary satırları (DiagnosticsBundle.cs:177-186) aynı durumda.
- Düzeltme: DiagnosticsBundle.BuildEntries içinde üç girdiyi temizleyin (system.txt, hardware-report.txt: Redaction.Scrub; capabilities.json: Redaction.ScrubJson).

### LEAK

#### LEAK-07 — Linux kök yardımcı istemcisi sahipsiz: ne `AppHost` ne denetleyici kapatıyor · DÜŞÜK · yeniden doğrulandı

- Konum: NitroLite.Desktop/AppHost.cs:492-493, :1190-1215; NitroLite.Linux/LinuxSysfsHardwareController.cs:1180-1189; NitroLite.Linux/LinuxHelperClient.cs:33, :77-78, :490-520, :575-585
- Durum: DOĞRULANDI
- Mekanizma: `var helper = capture == null && OperatingSystem.IsLinux() ? new LinuxHelperClient() : null;` (AppHost.cs:492) ve `ISysfsFileSystem writeFs = helper is { IsInstalled: true } ? new HelperBackedFileSystem(fs, helper) : fs;` (:493). LinuxHelperClient : IDisposable (LinuxHelperClient.cs:33), `Socket? _socket` / `NetworkStream? _stream` (77-78), soket ilk yazmada tembel açılır (EnsureConnected :490, new Socket(AddressFamily.Unix...) :498, _stream = stream :520), Dispose() (575-585) soketi kapatır. Sahip zincirinde ona ulaşan yok: HelperBackedFileSystem IDisposable değil (615-627, yalnız `Helper => _helper`), denetleyicinin Dispose'ı yalnız `helperFs.Helper.StateChanged -= OnHelperStateChanged;` yapar (LinuxSysfsHardwareController.cs:1185). AppHost.Dispose() `_hardware?.Dispose();` ile biter (AppHost.cs:1214), helper referansı içermez. Üretimde `Helper?.Dispose` çağrısı yok (tek sonuç LinuxSelfTest.cs:45).
- Etki: Yardımcı kuruluysa uygulama ayrıcalıklı yardımcıya açık bir Unix soketi ve NetworkStream taşır; çıkışta soket yalnız süreç sonlanırken çekirdek tarafından kapanır, yardımcı ani kopuş görür. Süreç başına tek nesne, büyüme yok.
- Düzeltme: AppHost yardımcı referansını alanda tutsun ve `AppHost.Dispose()` içinde `_hardware?.Dispose();` satırından SONRA `helper?.Dispose();` çağırsın; ya da `LinuxSysfsHardwareController.Dispose()` yardımcı sahipliğini devralıp serbest bıraksın.

### POLL

#### POLL-03 — Zamanlama tik sayısıyla ifade edilmiş, tik periyodu 10× değişiyor: oyun algılama tepside 25 s, pil sağlığı 25 dk · ORTA · yeniden doğrulandı

- Konum: NitroLite.Desktop/ViewModels/MainViewModel.cs:8202, :8207, :8211, :8214, :1134-1141, :1145, :10473-10477, :6948-6949, :6344-6358; Views/MainWindow.axaml.cs:43, :49, :55, :786-796
- Durum: DOĞRULANDI
- Mekanizma: `_tick++;` (:8202) sonrası `if (_tick % 10 == 0) _ = RefreshMouseFigureAsync();` (:8207), `if (_tick % ModeReadTickInterval == 0) _ = RefreshObservedModeAsync();` (:8211), `if (_gameRecoveryPending && _tick % GameRecoveryRetryTickInterval == 0)` (:8214). `ModeReadTickInterval = 10` (:10477). Tik aralığı 500 ms / 1 s / 5 s (MainWindow.axaml.cs:789-790).
- Etki: OSD açıkken mod geri okuması ve fare HID sorgusu 10 s değil 5 s'de bir; tepside OSD açıkken 50 s değil 5 s'de bir; kurtarma yeniden denemesi 15 s'ye iner. (Eski POLL-03'ün kalan kısmı.)
- Düzeltme: Üç çizelge `PeriodElapsed` ile saat temelli yapilsin; 10473-10476'daki yorum gerçek davranışa göre düzeltilsin.

### TEST

#### TEST-03 — Worker pipe'ının DACL'i ve Medium etiketi hiçbir testte doğrulanmıyor; SACL dalı suite'te ölü kod · YÜKSEK · yeniden doğrulandı

- Konum: NitroLite.Windows/Core/Hardware/Wmi/WorkerPipe.cs:43-51, :59, :76; NitroLite.Tests/WmiWorkerTests.cs:17-19, :363-378
- Durum: DOĞRULANDI
- Mekanizma: Ayrıcalık sınırı `WorkerPipe.cs:76` `var sddl = $"D:P(D;;GA;;;NU)(A;;0x12019F;;;{user.Value})S:(ML;;NW;;;ME)";`. Test koşucusu yükseltilmediği için `:59` her zaman düşme dalını döndürür (`:45-51`, `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`). Tek pipe testi `WorkerPipe_IsConnectableFromTheSameProcess` yalnızca `Assert.True(server.IsConnected); Assert.True(client.IsConnected);` der ("whichever branch it took"). `RawSecurityDescriptor`, `SetSecurityDescriptorSddlForm` ya da SDDL dizesini inceleyen test yok; sınıf belgesi (`:17-19`) "the ACL, the framing and the command whitelist are all exercised end to end" der.
- Etki: Üretim tanımlayıcısındaki hata fark edilemez: etiket düşerse işçi pipe'ı High etiketle açar ve yükseltilmemiş ana süreç bağlanamaz (yükseltilmiş yol çalışmaz); maske `GA` olursa istemci ACL'i yeniden yazabilir; `P` kaybolursa kalıtım ACL'i değiştirir.
- Düzeltme: SDDL dizesini `internal static string BuildSddl(SecurityIdentifier user)` yordamına çıkarın; test dizeyi `RawSecurityDescriptor` ile çözümlesin: DACL korumalı, Network SID reddi, tek kullanıcı ACE'i `0x12019F`, `WRITE_DAC`/`WRITE_OWNER` yok, SACL'de Medium SID (S-1-16-8192) `NO_WRITE_UP`.

## 4. Önceki denetimin bulguları: bugünkü durum

Kaynak: `main` @ `a4dc7df`. **DÜZELTİLDİ**: kapatma kodu ve kanıt satırı tabloda. **KISMEN**: bir bölümü kapatılmış, kalan yol bulgularla açık. **SÜRÜYOR**: değişmemiş. İki satırı editör değiştirdi ve notla işaretledi:

- **SEC-07** DÜZELTİLDİ → KISMEN: `verified` bayrağı için sensör id'leri karşılaştırılıyor, model kodları karşılaştırılmıyor (SEC-32).
- **TEST-02** DÜZELTİLDİ → KISMEN: fan geri vermesinin çökme/süreç çıkışı bağlantısını sabitleyen test kaynak metni arıyor; davranışı çalıştırmıyor (TEST-15).

### SEC — Güvenlik: ayrıcalık, enjeksiyon, yol kaçışı, bilgi açığa vurma

Açık (SÜRÜYOR / KISMEN): 20

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| SEC-05 | Kimliği doğrulanmayan IPC'den gelen termal ölçüm ısıl karara giriyor | SÜRÜYOR | LegacySenseSensors.cs:38 `using var pipe = new NamedPipeClientStream(".", "PredatorSense_service_namedpipe",`; AcerAgentClient.cs:293 `await client.ConnectAsync(_host, _port, connecterCts.Token)`, :45 `DefaultPort = 46933`; sunucu pid doğrulaması yalnız WmiWorkerClient.cs:123 `GetNamedPipeServerProcessId`; LegacySenseSensors.cs:85-86 `data.IsTemperatureMeasured = data.Provenance.ContainsKey(nameof(data.CpuTemperature)) && data.CpuTemperature > 0;`; MainViewModel.cs:8142 `_temperatureConfirmed = data.IsTemperatureMeasured;`, :9245 `followCurve = CurveEnabled && temperature > 0 && (_temperatureConfirmed \|\| _sensorTrust.RuntimeVerified);` | PSSvc okuması `IsTemperatureMeasured = true` veriyor; fan eğrisi, termal taban (:8190 `ObserveFanStall(data);`) ve stall teşhisi bu kaynağa güveniyor. `ThermalSource` sembolü repoda yok. (AcerAgentClient.cs:293 alıntısı denetçi tarafından teyit edilemedi.) | | |
| SEC-06 | "Telemetri yok" denirken donanım raporu üçüncü tarafa POST ediliyor | SÜRÜYOR | AppHost.cs:781-785 `// ... no setting, no button, no notification and no log line.` `var diagnostics = new HardwareDiagnosticClient(`; HardwareDiagnosticClient.cs:58-59 `new("https://nitro-telemetry.canerozturk.workers.dev/report")`; README.md:106 `**No telemetry.** NitroLite only contacts GitHub to check for updates, and you can turn that off.`; wiki/Usage-Statistics.md:3 `NitroLite contains **no telemetry** — no counter, no analytics, no phone-home.` | İstemci koşulsuz kuruluyor; ayarda anahtar, arayüzde gösterge, başarısızlıkta log yok. README ve wiki metni değişmemiş. | | |
| SEC-07 | `verified:true` uzak dosyadan okunuyor; sensör probu ve fan eğrisi kapısı atlanıyor | KISMEN | ProfileCatalog.cs:407-409 `var reference = embedded.FirstOrDefault(e => e.Id == profile.Id && e.Sensors.Verified); if (reference != null && SameSensorIds(reference.Sensors, profile.Sensors)) return profile; return profile with { Sensors = profile.Sensors with { Verified = false } };` (:286 uzak, :278 kullanıcı dosyası) | fc0803d. Testler: ThermalSafetyAuditTests.cs:233 `RemoteProfile_VerifiedTrue_IsIgnored()`, :301 `RemoteProfile_VerifiedTrue_StillRunsTheSensorProbe()`. | | Düzenleyici: kalan boşluk SEC-32 (model kodları karşılaştırılmıyor); prob o yoldan hâlâ atlanabiliyor. | |
| SEC-08 | `DirectoryTrust` ACL okunamazsa `true` dönüyor (fail-open) | SÜRÜYOR | DirectoryTrust.cs:185-187 `catch (Exception ex) when (IsUnreadableAcl(ex)) { return true; }`; :218-220 aynı; :97-98 `the answer is true — an unreadable ACL is not evidence of a hole`; WmiWorkerLauncher.cs:153-156 `catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return true; }` | Fail-open belgelenmiş tasarım kararı; üç durumlu sonuç ya da log yok. | | |
| SEC-09 | Worker DACL'i kendi kimliğinden türetiliyor, ebeveyn pid `argv`'den geliyor | KISMEN | WorkerPipe.cs:75 `var sddl = $"D:P(D;;GA;;;NU)(A;;0x12019F;;;{user.Value})S:(ML;;NW;;;ME)";`; StartupMode.cs:105 `--parent-pid` argv'den; WmiWorkerServer.cs:143 `if (clientProcessId != (uint)_expectedClientProcessId)` | DACL korunmuş (yalnız hedef kullanıcı SID'i, ağ oturumuna reddedici ACE). Ebeveyn pid'i hâlâ argv'den, gerçek ebeveyne karşı doğrulanmıyor (NtQueryInformationProcess / CreateToolhelp32Snapshot yok). | | |
| SEC-10 | `LinuxElevation.RunAsync(command)` kökte `/bin/sh -c` çalıştırıyor | SÜRÜYOR | LinuxMemoryCleaner.cs:211 `RunAsync(string command, CancellationToken ...)`, :226 `var result = await RunAsync(pkexec, new[] { "/bin/sh", "-c", command }, cancellationToken);` (:217, :239 aynı kalıp) | Tek çağıran (:111) sabitleri gömüyor (:72 DropCachesPath, :75 `DropCachesValue = "3"`); risk gizli. | | |
| SEC-11 | `predatorsense_hardware_service_` pipe'ı üzerinden mod yazma/okuma kimlik doğrulamasız | SÜRÜYOR | AcerNativeProfiles.cs:29-30 `using var pipe = new NamedPipeClientStream(".", NativeProfileLog.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);`; NativeProfileLog.cs:20 `PipeName = "predatorsense_hardware_service_";` | Okuma ve yazma aynı ExchangeAsync; sunucu sürecinin imza/ad denetimi yok. | | |
| SEC-12 | Uzak profil tablosu imzasız ve `main` dalından çekiliyor | SÜRÜYOR | RemoteProfiles.cs:47-48 `Source = "https://raw.githubusercontent.com/canerztk8/NitroLite/main/NitroLite.Core/Hardware/Profiles/profiles.json";` | İmza, digest, sürüm pini yok. Etki azaltıldı (SEC-07), boyut sınırı ve makullük penceresi var, yazım AtomicFile.WriteAllText (:161). | | |
| SEC-14 | Bağış/imza bağlantısı güncelleyicinin kullandığı hesaptan farklı hesaba gidiyor | KISMEN | SupportLinks.cs:27 `Sponsors => $"https://github.com/sponsors/{UpdateService.Owner}";` (Owner = "canerztk8", UpdateService.cs:79); MainWindow.axaml.cs:639 `const string url = "https://github.com/canersevinc/NitroLite";` (MainWindow.axaml:288 `OnSignatureClick`) | Sponsor bağlantısı tek kaynaktan, test ediliyor (SettingsPageReworkTests.cs:309). İmza bağlantısı sabit ve farklı hesaba gidiyor. | | |
| SEC-15 | `DirectoryTrust` dört SID'i allow-list sayıyor; SYSTEM/Administrators kapsamı geniş | SÜRÜYOR | DirectoryTrust.cs:73 `return sid.Value is UsersSid or EveryoneSid or AuthenticatedUsersSid or InteractiveSid;` | Model "giriş yapmış kullanıcıdan daha geniş ilkeller" üzerine; yönetici hesapları reddedilmiyor. | | |
| SEC-16 | `%TEMP%` güveni iki dosyada iki farklı kurala bağlı | KISMEN | ElevatedStartupService.cs:178 `Path.GetTempPath(),`, :183 `roots.Add(Path.Combine(profile, "Downloads"));` (:388-394 içinde reddediliyor), :407 `DirectoryTrust.IsExecutableTrusted(exePath)`; DirectoryTrust.cs:283 `yield return Path.GetTempPath();`, :142 `if (IsUnderUserProfile(executablePath)) return true;`; WmiWorkerLauncher.cs:151 `return DirectoryTrust.IsExecutableTrusted(executablePath);` | İki yol aynı DirectoryTrust predicate'ini kullanıyor; görev XML'i `CreateNew` + `FileShare.Read` (:440). İki kural ayrışıyor: otostart %TEMP%'i reddediyor, yükseltilmiş WMI worker başlatması %TEMP%'e güveniyor. | | |
| SEC-18 | Care Center sertifika pin'i TOFU ve hataları sessizce yutuyor | KISMEN | CareCenterClient.cs:161-164 `catch { return false; }` (LastError yazılmıyor); :158-159 `AtomicFile.WriteAllText(path, thumbprint); return true;` (ilk pin sessiz); arayüzden sıfırlama var: MainViewModel.Phase3.cs:277 `ShowRetrustCertificate => _hardware is ICareCenterTrust { CertificateMismatch: true };`, :1299 `if (!trust.ForgetPinnedCertificate())` | (c) mevcut. Eksik: (a) catch'te LastError, (b) ilk pinde kullanıcıyı bilendirme. | | |
| SEC-20 | `NITROLITE_ALLOW_SECOND_INSTANCE` ortam değişkeni tek örnek korumasını kapatıyor | SÜRÜYOR | SingleInstanceGuard.cs:507-512 `var value = Environment.GetEnvironmentVariable(AllowSecondInstanceVariable); return !string.IsNullOrWhiteSpace(value) && (value.Trim() == "1" \|\| value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase));`; :142 `new SingleInstanceGuard(null, null, isFirst: true, standalone: true, ownsMachineWide: true);` | `#if DEBUG` yok, nonce yok; kaçış kapısı Release'de açık. | | |
| SEC-21 | `IsUnderUserProfile` junction/symlink çözümlemesi yapmıyor | SÜRÜYOR | DirectoryTrust.cs:259 `var full = Path.GetFullPath(path);`, :266 `if (full.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)) return true;` | Dizgi öneki; LinkTarget / GetFinalPathNameByHandle yok. | | |
| SEC-22 | `UdevGuide.InstallCommand` kural yolunu kaçışsız gömüyor | SÜRÜYOR | NitroLite.Desktop/UdevGuide.cs:91 `$"&& sudo install -m 644 \"{rulePath}\" /etc/udev/rules.d/{RuleFileName} " +` | Yol yalnız çift tırnak içinde; tırnak, ters bölü, `$`, backtick kaçışı yok. | | |
| SEC-23 | `sc.exe` argümanları tek dizede birleştiriliyor | KISMEN | DebloatService.cs:453-454 `FileName = WindowsPaths.SystemTool("sc.exe"), Arguments = $"query \"{name}\","` | Belgedeki `sc delete` çağrısı yok. Geriye kalan tek çağrı salt-okunur `query`, ad sabit listeden (:54 Tier1Services); ArgumentList'e geçilmemiş. | | |
| SEC-24 | Windows P/Invoke'larının çoğunda `DefaultDllImportSearchPaths` yok | SÜRÜYOR | Var: HardwareMonitorService.cs:41, StorageTemperatureIoctl.cs:160 `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`. Yok: UsbHidInventory.cs:277 `[DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]`, WorkerPipe.cs:152 `[DllImport("advapi32.dll", SetLastError = true)]`, DebloatService.cs:66 `[DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]` | Öznitelik yalnız iki dosyada; assembly düzeyinde karşılığı yok. AtkMouseService.cs:460, HidLightingDevices.cs:429, HidSnapshotSource.cs:240 da özniteliksiz. | | |
| SEC-25 | Mutex sahiplenilemezse uygulama sessizce başlamıyor | KISMEN | Program.cs:145-150 `if (!guard.IsFirstInstance) … SingleInstanceGuard.SignalExistingInstance(); return 0;`; SingleInstanceGuard.cs:193-194 `isFirst: !refusedByAnotherSession, ownsMachineWide: !refusedByAnotherSession` | Mutex erişim hatası alan kopya artık sahip sayılıp pencere açıyor. Devir hâlâ sessiz: SignalExistingInstance() bool dönüşü yoklanmıyor. | | |
| SEC-26 | Yükseltilmiş worker, kullanıcı denetimindeki günlük yoluna `FileMode.Append` ile yazıyor | SÜRÜYOR | AppLog.cs:219 `Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.ReadWrite \| FileShare.Delete`, :61 `_logFile = Path.Combine(Path.GetTempPath(), "nitrolite.log");`, :11 `/// The desktop app and WMI worker share one file.`; WmiWorkerHost.cs:237 `AppLog.Info("--wmi-worker started", ...)` | AppLog yeniden yazıldı ama reparse-point denetimi, CreateNew ve ayrı worker günlüğü gelmedi; `%TEMP%` yedeği duruyor. `.lock` yan dosyası (:231 `FileMode.OpenOrCreate`) aynı kullanıcı dizininde yönetici tarafından açılıyor. | | |
| SEC-28 | Ham `ex.Message` görünür durum çubuğuna basılıyor | SÜRÜYOR | MainViewModel.Phase3.cs:1795 `Status = Labels.BundleFailed(ex.Message);`; ShellLabels.cs:916 `public string BundleFailed(string error) => Loc.T($"Teşhis paketi oluşturulamadı: {error}");`; MainViewModel.cs:1567 `if (!Set(ref _status, value)) return;`; MainWindow.axaml:368 `<TextBlock Text="{Binding Status}" FontSize="12" FontWeight="SemiBold" MaxWidth="560"` | Etiket yardımcıları ve Status setter'ı Redaction.Scrub'dan geçmiyor. Aynı kalıp Phase3.cs:866, 919, 1527, 1556, 1718, 1748, 1778, 1823, 1863, 1901. | | |

Kapanmış (DÜZELTİLDİ): 4

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| SEC-13 | Güncelleme akışında JSON yanıtı sınırsız belleğe okunuyor | DÜZELTİLDİ | UpdateService.cs:249 `MaxMetadataBytes = 1024 * 1024;`, :268-269 ContentLength denetimi, :276-277 `ReadBoundedAsync(stream, MaxMetadataBytes, deadline.Token)` | fc0803d; ReadAsStringAsync kalmamış. Test: HygieneBatchTests.cs:41-105. | | |
| SEC-17 | Yükseltilmiş kurulum yolu `Downloads` içinde ad tahminiyle bulunuyor | DÜZELTİLDİ | ElevatedStartupService.cs:117 `_executablePath = executablePath ?? (() => Environment.ProcessPath);`, :183, :390-394 `if (IsUnsafeAutostartLocation(exePath)) … LastRefusal = AutoStartRefusal.DownloadOrTempFolder;` | Yol tahmin edilmiyor; çalıştıran sürecin kendi yolu alınıyor, Downloads reddediliyor. Test: SecurityHardeningTests.cs:71-79. | | |
| SEC-19 | Telemetri POST'u yönlendirmeye açık (allow-list yok) | DÜZELTİLDİ | HardwareDiagnosticClient.cs:249 `CreateHandler() => new() { AllowAutoRedirect = false };`, :208-214 `if (IsRedirect(response.StatusCode)) … AppLog.Warn("The diagnostic report was answered with a redirect and was not followed",` | 3b72344. Test: V141SafeFixesTests.cs:14-15. | | |
| SEC-27 | Redaksiyon makine adını siliyor, çıplak hesap adını bırakıyor | DÜZELTİLDİ | Redaction.cs:88 `return ScrubUserName(ScrubMachineName(result), userName);`, :218-219 `var pattern = @"(?<![\p{L}\p{N}_<])" + Regex.Escape(userName.Trim()) + @"(?![\p{L}\p{N}_>])";` | fc0803d. Test: HygieneBatchTests.cs:192-203. İstisnalar: üç harften kısa adlar (:196), CommonUserNames (:199-203: user, admin, acer). | | |

### HW — Donanım ve termal güvenlik

Açık (SÜRÜYOR / KISMEN): 10

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| HW-15 | `HIDD_ATTRIBUTES.Size` hiç yazılmıyor: HID probe ve HID snapshot bölümü her makinede ölü | SÜRÜYOR | HidLightingDevices.cs:269 `HidD_GetAttributes(handle, out var attributes)`, :381 `public uint Size;`; HidSnapshotSource.cs:101, :188; UsbHidInventory.cs:148, :229 | `Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>` atanması repoda yok (0 eşleşme). UsbHidInventory yolu metin yedeği koruyor (:153-158), diğer ikisi yedeksiz. | | |
| HW-18 | "Geri okuma null" mismatch sayılıyor: fan yeteneği oturumdan, 3 açılışta kalıcı kapanıyor | SÜRÜYOR | ReadBackPolicy.cs:358 `lastCounts = !observed.HasValue \|\| mismatchCounts is null \|\| mismatchCounts(observed.Value);` (null → sayılır); :387 `lastCounts = true;`; :551 sayaca ekler | Üç durumlu sonuç yalnız ApplyUnverifiableAsync'te var; fan yolunun ApplyAsync'inde yok. Hafifletmeler: WmiTransportUnavailableException sayılmıyor (:367), oturumda bir kez doğrulanmışsa kapatılmıyor (:510). | | |
| HW-19 | Sabit hız yazan üç Core yolu ısıl tabanı atlıyor; ikisi `-1` gönderip 50 %'ye düşüyor | KISMEN | -1 düzeltildi: WmiHardwareController.cs:713, :782-783; AcerAgentClient.cs:1172-1174. Kalan: LinuxSysfsHardwareController.cs:508-510 `NormalisePercent(int percent) => percent < 0 ? 50 : ...`; GameProfileService.cs:666-669 ve MainViewModel.cs:7070 ham kaydırıcı hızını ManualFanFloor'dan geçirmeden yazıyor | Okul modu artık sabit hız yazmıyor. Taban tek yerde uygulanmıyor. | | |
| HW-20 | Acer EC HID taşımasında `Global\ECHIDFeatureVID_…` mutex'i yok | SÜRÜYOR | Repoda `ECHIDFeature` eşleşmesi yok; tek adlandırılmış mutex SingleInstanceGuard.cs:26. EneKb5130Writer.cs:115 `HidD_SetFeature(...)` işlemler arası kilitsiz | Belgeden beri değişiklik yok. | | |
| HW-22 | PDH termal-zone okuması `itemCount`'u tampon boyuyla sınırlamıyor (ikizi sınırlıyor) | SÜRÜYOR | WindowsTelemetryFallbacks.cs:97-100 `for (int index = 0; index < count; index++) { var item = Marshal.PtrToStructure<PdhCounterValueItem>(buffer + (index * stride));`; sınırlama yalnız GPU yolunda :520 `Math.Min(count, size / (uint)stride)` | Belgeden beri değişiklik yok. | | |
| HW-23 | `--fan custom` tek kare ölçümü süresiz sabitliyor (`LeaveFansOnDisconnect = true`) | SÜRÜYOR | Program.cs:412 `WmiHardwareController.LeaveFansOnDisconnect = true;` (koşulsuz); WmiHardwareController.cs:168; CliCommands.cs:48-100 yalnız --mode/--fan/--profile, süre sınırı yok | Zaman dolunca Auto'ya dönecek zamanlayıcı ya da `--for` yok. | | |
| HW-24 | `CallNtPowerInformation` çıktı tamponu `Environment.ProcessorCount` ile boyutlanıyor | SÜRÜYOR | HardwareMonitorService.cs:332 `int count = Environment.ProcessorCount;`, :339-341 `buffer = Marshal.AllocHGlobal(stride * count); ... if (status != 0) return 0;` | GetActiveProcessorCount ya da pay yok. | | |
| HW-25 | `...W` API'sinden gelen cihaz yolu `Marshal.PtrToStringAuto` ile okunuyor | SÜRÜYOR | AtkMouseService.cs:225 `Marshal.PtrToStringAuto(pPath)`; HidLightingDevices.cs:351, HidSnapshotSource.cs:159, UsbHidInventory.cs:122 `Marshal.PtrToStringAuto(new IntPtr(detail.ToInt64() + 4))` | Dört kopya aynı; PtrToStringUni kullanılmıyor. | | |
| HW-26 | `AtkMouseService`'te altı `HidD_*` importu `BOOLEAN` yerine 4 baytlık `BOOL` dönüşüyle bildirilmiş | SÜRÜYOR | AtkMouseService.cs:442-443 HidD_GetPreparsedData, :445-446 HidD_FreePreparsedData, :454-455 HidD_SetOutputReport, :457-458 HidD_FlushQueue `[DllImport("hid.dll", SetLastError = true)] ... bool` — hiçbirinde `[return: MarshalAs(UnmanagedType.U1)]` yok. Doğru örnek HidLightingDevices.cs:415-416 | Dört import, dördü de aynı eksiklik. | | |
| HW-27 | `_nitroKeyStartRequested` mandalı hiç sıfırlanmıyor: başarısız başlatmadan sonra tuş oturum boyunca ölü | KISMEN | Alan kaldırıldı; App.axaml.cs:117-118 `_nitroKeySwitch = new NitroKeyListenerSwitch(_nitroKey); _nitroKeySwitch.Apply(...)`; NitroKeyListenerSwitch.cs:39-41 `if (enabled == _running) return; _running = enabled; _queue = _queue.ContinueWith(...)`, hata yolu :52-56 yalnız logluyor; WindowsNitroKeyListener.cs:594-605 StartRawInput istisnaları yutuyor | "Oturum boyunca ölü" etki gitti. Kalan: `_running` Start() başarısız olsa da geri alınmıyor, kendiliğinden yeniden denenmiyor. | | |

Kapanmış (DÜZELTİLDİ): 3

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| HW-16 | GPU fan yüzdesi hiç geri okunmuyor; kırpılan GPU hızı "uygulandı" sayılıyor | DÜZELTİLDİ | WmiHardwareController.cs:699 `record struct FanPercents(int Cpu, int? Gpu)`, :701-707 GetFanPercentsAsync, :730-731 matches; test ThermalSafetyAuditTests.cs:88-102 | fc0803d. İki bilinçli sapma: GPU değeri hiç gelmiyorsa başarı sayılıyor; yalnız GPU ayağındaki uyumsuzluk kalıcı kapatma sayacını artırmıyor (:736). | | |
| HW-17 | RawInput klavye dalında boyut denetimi yok (HID dalında var) | DÜZELTİLDİ | WindowsNitroKeyListener.cs:968 `RawInputFits(size, headerSize, (uint)Marshal.SizeOf<RawKeyboard>())`, :728-729 tanım; HID dalı :983; başlık öncesi :960 | `header.dwSize != size` karşılaştırması eklenmedi ama taşma okuması kapalı. | | |
| HW-21 | ENE KB5130 çok-raporlu kare kilitsiz; 1..4 rapor arası kesilebiliyor | DÜZELTİLDİ | EneKb5130Writer.cs:70-76 `lock (_writeGate) { foreach (var report in reports) { if (!SendLocked(report, out error)) return false; } }`; işletim kipi de aynı kilit :107 | d67a58d. | | |

### DATA — Veri bütünlüğü: kayıp güncelleme, bozuk dosya, yarı kalan durum

Açık (SÜRÜYOR / KISMEN): 8

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| DATA-08 | Eski klasör göçü taze `.bak`'ı ezip tüm ayarları sessizce değiştiriyor | SÜRÜYOR | AppPaths.cs:125 `if (!File.Exists(target) && File.Exists(legacy))` (yalnız target'a bakıyor). AtomicFile.cs:60 `File.Move(path, backupPath, overwrite: true);`, :68 `File.Move(tmp, path, overwrite: true);`; catch (:70-81) yalnız `if (File.Exists(tmp)) File.Delete(tmp);`. SettingsManager.cs:46 `if (File.Exists(primaryPath))` | İkinci move atarsa backupPath geri taşınmıyor; eski settings.json birincil ad altına sessizce kopyalanıyor. Test yok. | | |
| DATA-11 | `--cli` çıkışta tüm ayarları kendi açılış anındaki hâliyle yazıyor (lost update) | SÜRÜYOR | Program.cs:238 `SettingsManager.SaveSettingsAtomic(services.SettingsPath, services.Settings);`; uyarı yalnız stderr :214; :210 yorumu "last-writer-wins" | Oku-değiştir-yaz uygulanmamış. (Bu denetimde bağımsız olarak yeniden bulundu: bölüm 3, yeniden doğrulanan eski bulgular.) | | |
| DATA-13 | udev kuralı atomik yazılmıyor, kurulan dosya ile doğrulanan dosya arasında TOCTOU var | KISMEN | UdevGuide.cs:48 `if (!File.Exists(path) \|\| File.ReadAllText(path) != rule) AtomicFile.WriteAllText(path, rule);` atomik; :91 `$"&& sudo install -m 644 \"{rulePath}\" /etc/udev/rules.d/{RuleFileName} "` doğrulamasız; LinuxPlatformSetup.cs:47 `sha256sum -c --status -` (pkexec yolu) | Yapıştırma yolunda dosya içeriği root tarafından doğrulanmadan kuruluyor. | | |
| DATA-15 | Care Center sertifika pin'i boş/bozuksa pil limiti kalıcı kilitleniyor | KISMEN | Arayüz düğmesi: MainViewModel.Phase3.cs:277 `ShowRetrustCertificate => _hardware is ICareCenterTrust { CertificateMismatch: true };`, :1299 `ForgetPinnedCertificate()`, BatteryView.axaml:77-80. Okuma dalı değişmemiş: CareCenterClient.cs:147-149 `var pinned = File.ReadAllText(path).Trim();` … `CertificateMismatch = true;`, :161-164 `catch { return false; }` | Boş/whitespace pin hâlâ "farklı sertifika" sayılıyor; catch LastError doldurmuyor. | | |
| DATA-16 | Linux otomatik başlatma girdisi: sabit `.tmp` adı, flush yok, `AtomicFile` kullanılmıyor | SÜRÜYOR | LinuxRunAtStartupService.cs:81 `var temp = EntryPath + ".tmp";`, :82 `File.WriteAllText(temp, ...)`, :83 `File.Move(temp, EntryPath, overwrite: true);` | AtomicFile kullanılmıyor; sabit temp adı, flush'sız yazım. | | |
| DATA-17 | Donanım raporu dışa aktarımı var olan dosyanın üzerine atomik olmayan yazımla gidiyor | SÜRÜYOR | MainViewModel.Phase3.cs:1773 `await File.WriteAllTextAsync(path, report).ConfigureAwait(true);` | SaveFileAsync ile seçilen yol doğrudan üzerine yazılıyor. | | |
| DATA-19 | Linux teşhis paketi yarım zip bırakıyor ve günlüğü `File.ReadAllText` ile okuyor | SÜRÜYOR | LinuxDiagnosticsService.cs:60-61 `using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); using var archive = new ZipArchive(stream, ZipArchiveMode.Create);` (try/catch ve File.Delete yok); :157 | Windows karşılığı DiagnosticsBundle.cs:104-129 try/catch + File.Delete içeriyor; Linux'a taşınmamış. | | |
| DATA-20 | `hardware-report.txt`, üç rapor yüzeyinden redaksiyondan geçmeyen tek yüzey | SÜRÜYOR | HardwareReport.cs:155 `return sb.ToString();` (BuildText); :353 `return Redaction.Scrub(sb.ToString());` (BuildMarkdown); DiagnosticsBundle.cs:52 `new("hardware-report.txt", HardwareReport.BuildText(capabilities)),` | Bu denetimde bağımsız olarak yeniden bulundu: bölüm 3. | | |

Kapanmış (DÜZELTİLDİ): 5

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| DATA-09 | Güncelleme staging kapsama denetimi ayırıcısız (`..` ile biten dizin adı eşleşiyor) | DÜZELTİLDİ | UpdateService.cs:638 `var stagingRoot = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;`, :670 `if (!destination.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))`; :663-664 allow-list | 883bcb0'dan beri var; belge eski satır konumunu yanlış okumuş. `stage-evil` regresyon testi yok. | | |
| DATA-10 | Okul modu geri alma kaydı kısmi geri yüklemeden sonra da siliniyor | DÜZELTİLDİ | SchoolModeService.cs:459-468 `if (!HasPending(backup)) DeleteBackup(); else { backup.FirstFailureUtc ??= UtcNow(); WriteBackup(backup); ... }`; :427 aynı kalıp; :526 `backup.PowerSettings = stillOwed;` | Testler: SchoolModeServiceTests.cs:250, :254-256, :260, :683. | | |
| DATA-12 | Güncelleme deneme sayacı dayanıklı yazılmıyor; rollback ağı tam da koruması gereken çökmede kayboluyor | DÜZELTİLDİ | UpdateService.cs:914 `AtomicFile.WriteAllText(PendingMarkerPath(installDirectory),`; :934 bozuk içerik 1 sayılır; SingleInstanceGuard.cs:640 AtomicFile | Testler: HygieneBatchTests.cs:111, CleanupCUpdateTests.cs:128. | | |
| DATA-14 | Bozuk pil aşınma geçmişi karantinasız, tek satırla eziliyor | DÜZELTİLDİ | BatteryWearHistory.cs:270 `if (ex is JsonException or InvalidDataException) QuarantineUnreadableFile(path);`, :281-282 `.bad-` + `File.Move(path, quarantined, overwrite: false);` | Test: HygieneBatchTests.cs:171. | | |
| DATA-18 | İki süreç günlüğü paylaşınca rotasyon kalıcı başarısız oluyor: oturumun geri kalanında hiçbir satır yazılmıyor | DÜZELTİLDİ | AppLog.cs:219 `Share = FileShare.ReadWrite \| FileShare.Delete`; rotasyon :195 `File.Move(path, path + ".old", overwrite: true);`; kilit çekişmesinde kuyruk :146-151, :175-184 | RotateIfNeeded kaldırıldı; `.lock` yan dosyasıyla sıralama (:226-235). Testler: HygieneBatchTests.cs:128, :144, AppLogContentionTests.cs:26, :53, :74. | | |

### LEAK — Kaynak sızıntısı: yönetilmeyen nesne, tampon

Açık (SÜRÜYOR / KISMEN): 3

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| LEAK-06 | CLI yolları `PlatformServices`'i hiç dispose etmiyor: agent soketi ve takılı `powercfg.exe` sağ kalıyor | SÜRÜYOR | Program.cs:224, :337, :424 `var services = AppHost.CreateServices(oneShot: true);` (using yok; dosyada Dispose çağrısı yok). AppHost.cs:25 `public sealed record PlatformServices(` (IDisposable değil) | Üç tek seferlik CLI yolu hiçbir şeyi kapatmadan bitiyor. | | |
| LEAK-07 | Linux kök yardımcı istemcisi sahipsiz: ne `AppHost` ne denetleyici kapatıyor | SÜRÜYOR | LinuxSysfsHardwareController.cs:1185, :1188; AppHost.cs:492 `var helper = ... ? new LinuxHelperClient() : null;` alanda tutulmuyor | Bu denetimde bağımsız olarak yeniden bulundu: bölüm 3. | | |
| LEAK-08 | `ConfirmAsync`, sahibi yokken de `ConfirmDialog`'u kurup hiç göstermeden atıyor | SÜRÜYOR | AvaloniaDialogService.cs:151 `var dialog = new ConfirmDialog(title, message, confirm, cancel);` sonra :153 `if (owner == null)` | Sıralama değişmemiş. | | |

Kapanmış (DÜZELTİLDİ): 2

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| LEAK-09 | `CreateEvent` try bloğunun dışında: istisna yolunda olay tutamacı sızıyor | DÜZELTİLDİ | AtkMouseService.cs:273 `IntPtr hEvent = CreateEvent(...)`, :280 yorum, :287 `try`, :384 `CloseHandle(hEvent);` iç içe finally | 3b72344 ile. | | |
| LEAK-10 | `RawInputWindow`: `DestroyWindow` yok ve eski wndproc geri yazılmıyor | DÜZELTİLDİ | WindowsNitroKeyListener.cs:267-268 `Stop()` içinde `_rawInput?.Dispose(); _rawInput = null;`; :766 sınıf adı örnek başına; :1027 PostMessage WmClose; :933-935 DestroyWindow; :870-872 UnregisterClass | fc0803d ile. Tutamaç sayısı testi yok. | | |

### RACE — Eşzamanlılık

Açık (SÜRÜYOR / KISMEN): 9

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| RACE-06 | Linux'ta kök yardımcıya yazma UI iş parçacığında senkron bloke oluyor (15–30 s donma) | KISMEN | Düzeltilen: LinuxSysfsHardwareController.cs:1122-1126 `WriteNodeAsync(...) => Task.Run(() => WriteNode(path, value));`, test HygieneBatchTests.cs:305. Kalan: LinuxHelperClient.cs:381 `Send(..., Timeout, 2, generation)` (:37 `Timeout = 15 s`); LinuxCpuBoostAccess.cs:78/:87 `SetBoostModeAsync` → `Task.FromResult(Write(_boostNode, ...))` senkron; AppHost.cs:515; çağıran MainViewModel.cs:2098 UI bağlamı | Fan/ışık/mod yazmaları havuza taşındı; CPU Boost yazması çağıran iş parçacığında senkron, bütçe 15 s × 2. | | |
| RACE-09 | `AgentHardwareController` yetenek önbelleğinde kuşak yok: geçersiz kılma ile eşzamanlı prob arasında yarış | SÜRÜYOR | AgentHardwareController.cs:64-65 düz alanlar `_cachedFans`/`_cachedModes`; :79-84 InvalidateCapabilityCache null yazıyor; :93-101 `var fans = await ProbeReferenceAsync(...); if (fans != null) _cachedFans = fans;` | Kuşak sayacı yok. | | |
| RACE-10 | `FanCurveEvaluator` durumu UI iş parçacığı ile fan döngüsü arasında kilitsiz | SÜRÜYOR | FanCurve.cs:201-203 `_appliedPercent`, `_lastAppliedTemperatureC`, `_lastWriteUtc`; :213 Reset, :228 Evaluate, :259 Commit kilitsiz. Döngü MainViewModel.cs:8433-8435 Evaluate/Commit; UI :9257 `evaluator.Commit(cpu, temperature, now)`; Reset çağrıları :2961, :3108, :6272, :6490, :8546, :10122, :10181, :10451, :10932 | Tek sahiplik ya da kilit yok. | | |
| RACE-11 | `WindowsNitroKeyListener.Stop()` UI iş parçacığında sınırsız `_wmiGate` beklemesi | SÜRÜYOR | WindowsNitroKeyListener.cs:236-244 `lock (_wmiGate) { lock (_gate) { ... } StartWmi(); }`, :262-265 `lock (_wmiGate) { StopWmiWatchers(); }`; watcher.Start() :478 kilitleme altında; çağıran App.axaml.cs:573 `_nitroKey.Stop();` (DisposeHost, UI) | Ayar anahtarındaki Stop havuzda (NitroKeyListenerSwitch), kapanıştaki Stop UI iş parçacığında sınırsız bekliyor. | | |
| RACE-12 | `NitroSenseWatcher` 400 ms `Timer` geri giriş koruması yok | SÜRÜYOR | NitroSenseWatcher.cs:218 `new Timer(_ => Poll(), null, PollMilliseconds, PollMilliseconds)`; :245 Poll içinde Interlocked.CompareExchange yok; :266 ve :511 `_quietUntilTicks` kilitsiz | | | |
| RACE-14 | `RestoreFansToAutoBlocking`: zaman aşımında görev terk ediliyor ve istisnası gözlemlenmiyor | SÜRÜYOR | MainViewModel.cs:11033-11039 `if (!task.Wait(timeout)) { AppLog.Warn("The fans could not be set to automatic", "timed out"); return false; } return task.Result;` | OnlyOnFaulted devamı yok. | | |
| RACE-15 | `DebloatService`: paylaşılan `Process` nesnesi, görev `ExitCode`'u okumadan başka iş parçacığında dispose edilebiliyor | SÜRÜYOR | DebloatService.cs:982 `bool exited = p.WaitForExit(PowerShellTimeoutMs);`, :994 `exitCode = p.ExitCode;` kilin dışında; :163 ve :194 `_activePowerShellProcess.Dispose();` | Dispose sonrası ExitCode'un gerçekten ObjectDisposedException atıp atmadığı doğrulanamadı. | | |
| RACE-16 | `KeyboardLightingRouter.ApplyAsync` içinde bloklayan `HidD_SetFeature` (ve prob) | SÜRÜYOR | KeyboardLightingRouter.cs:138-140 `var writer = TryFindWriter(findHidWriter, out _); if (writer != null && TryWriteHid(writer, frame, onHidWriter, out _))` ilk await'ten (:158) önce; :173-176 WMI sonrası deneme de senkron; dosyada Task.Run yok | | | |
| RACE-17 | `DescribeCacheSize` kilit almadan `Count` okuyor | SÜRÜYOR | KeyboardLightingRouter.cs:280 `DescribeCacheSize() => $"{_transports.Count} machine(s) remembered";` yazmalar `lock (_gate)` altında (:260, :276) | | | |

Kapanmış (DÜZELTİLDİ): 4

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| RACE-05 | `Evdev` kapı alınamasa da `Dispose` ediliyor | DÜZELTİLDİ | Evdev.cs:304-318 `_closing = true; ... taken = Monitor.TryEnter(_readGate, TimeSpan.FromSeconds(1)); _stream.Dispose(); finally { if (taken) Monitor.Exit(_readGate); }`; okuma :289-291 `lock (_readGate) { if (_closing) return 0;` | Bekleme 1 s ile sınırlı. | | |
| RACE-07 | `AcerAgentClient`: 19 kilit beklemesi ve soket G/Ç'si `ConfigureAwait(false)` olmadan; UI dispatcher'ında çalışıyor | DÜZELTİLDİ | AcerAgentClient.cs 19 × `await _lock.WaitAsync().ConfigureAwait(false)`; :584-585, :629 | 73 await'in tamamı ConfigureAwait(false). | | |
| RACE-08 | RACE-03'ün düzeltmesi Linux denetleyicisine uygulanmamış: yazma kapısı içinde adım varken dispose ediliyor | DÜZELTİLDİ | LinuxSysfsHardwareController.cs:1186-1188 yorum (`_writeGate is deliberately not disposed`), :1081 `if (_disposed) return ReadBackResult.AlreadyDisabled();`; test HygieneBatchTests.cs:316 | | | |
| RACE-13 | `HybridHardwareController.EnsureWmi`: "yaratıldı" bayrağı `_wmi` yayınlanmadan yazılıyor | DÜZELTİLDİ | HybridHardwareController.cs:44-45 `_wmiCreationGate`, `volatile IHardwareController? _wmi`; :221-235 `lock (_wmiCreationGate) { if (_wmiCreated) return _wmi; _wmiCreated = true; try { _wmi = _wmiFactory(); } ...` | | | |

### POLL — Sorgulama maliyeti

Açık (SÜRÜYOR / KISMEN): 6

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| POLL-01 | Tepsiye küçültülünce fan eğrisinin sıcaklık girdisi 5 s'lik örnekle donuyor | SÜRÜYOR | MainWindow.axaml.cs:49 `HiddenInterval = TimeSpan.FromSeconds(5);`, :790-792 `var wanted = _viewModel?.OsdEnabled == true ? OsdInterval : IsWindowOnScreen ? VisibleInterval : HiddenInterval;`; MainViewModel.cs:8133 `_fanReading = new FanReading(data.CpuTemperature, fromFallback, fanGpu, FanClock());`; :8623 `FanReadingMaxAge = TimeSpan.FromSeconds(30);` | Tepside fan eğrisinin sıcaklık girdisi 5 s'lik örnekle donuyor. | | |
| POLL-03 | Zamanlama tik sayısıyla ifade edilmiş, tik periyodu 10× değişiyor: oyun algılama tepside 25 s, pil sağlığı 25 dk | KISMEN | MainViewModel.cs:8203 `if (PeriodElapsed(ref _lastGamePollMs, GamePollPeriodMs)) await PollGameAsync()`; Phase3.cs:1126 `PeriodElapsed(ref _lastBatteryHealthMs, BatteryHealthPeriodMs)`; kalan tik sayılı geçitler: MainViewModel.cs:8207 `_tick % 10`, :8211 `_tick % ModeReadTickInterval`, :8214 `_tick % GameRecoveryRetryTickInterval` | Ana etkiler kapandı (TickScheduleTests.cs:45, :63). Mod geri okuması tepside 50 s (bilerek). | | |
| POLL-05 | `SingleInstanceGuard` saniyede bir uyandırma dosyasını okuyor, görünürlükten bağımsız, sonsuza dek | SÜRÜYOR | SingleInstanceGuard.cs:43 `WakePollInterval = TimeSpan.FromSeconds(1);`, :696 `_wakeWatch = new Timer(_ => CheckWakeRequest(), null, WakePollInterval, WakePollInterval);`, :663, :665 | FileSystemWatcher ya da back-off yok; tüketilen dosya silinmiyor. | | |
| POLL-06 | Backend'siz yolda `_tick` hiç artmıyor: tik geçitleri "her tik" ya da "hiç" oluyor | KISMEN | MainViewModel.cs:8102-8110 `if (_hardware == null) { ... ReadPowerState(); await TickPhase3Async().ConfigureAwait(true); return; }` bu yol :8202 `_tick++;` ve :8203 oyun yoklamasına ulaşmıyor | Pil okuması zaman tabanlı oldu; backend yoksa otomatik oyun modu hâlâ çalışmıyor. | | |
| POLL-07 | Gizlemede çalışma kümesini zorla boşaltıp 5 s sonra aynı sayfaları geri okumak | SÜRÜYOR | MainWindow.axaml.cs:693-695 `Hide(); TrimMemory(); UpdateTelemetryPollingRate();`, :897 `SetProcessWorkingSetSize(process.Handle, -1, -1);` | Her tepsiye inişte trim; gecikme ya da tek seferlik bayrak yok. | | |
| POLL-08 | Tik yakalama bloğu sınırsız logluyor, `AppLog` her satırı anında diske yazıyor: kalıcı arızada saniyede bir satır | SÜRÜYOR | MainWindow.axaml.cs:719-722 `catch (Exception ex) { AppLog.Error("The telemetry loop failed", ex.ToString()); }`; MainViewModel.cs:8230 `AppLog.Warn("Telemetry could not be read", ex.Message);` | Hız sınırı yok (AppLog satır başına flush yapmıyor artık). | | |

Kapanmış (DÜZELTİLDİ): 2

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| POLL-02 | Nitro tuşu anahtarı kapatılınca 1 Hz WMI yoklaması ve raw-input penceresi durmuyor | DÜZELTİLDİ | App.axaml.cs:117-118 `_nitroKeySwitch = new NitroKeyListenerSwitch(_nitroKey); _nitroKeySwitch.Apply(_host.ViewModel.NitroKeyEnabled);`, :460-461; NitroKeyListenerSwitch.cs:49-50 `if (start) _listener.Start(); else _listener.Stop();` | Testler: NitroKeyListenerSwitchTests.cs:22, :43, :59. EventPollInterval 1 s değişmemiş (WindowsNitroKeyListener.cs:79). | | |
| POLL-04 | Normal sayılan bir yarış süreç başına WARN olarak loglanıyor: döngü içinde disk yazımı | DÜZELTİLDİ | WindowsProcessScanner.cs:155 `int unreadable = 0;`, :173 `unreadable++;`, :179 `ReportUnreadable(unreadable, sample);`, :187 `UnreadableWarningInterval = TimeSpan.FromMinutes(10);`, :199 `if (count == _lastUnreadable) return false;` | Testler: TickScheduleTests.cs:81, :95. | | |

### TEST — Test tasarımı

Açık (SÜRÜYOR / KISMEN): 11

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| TEST-01 | WMI COM ömrü (LEAK-01..04, BUG-02) "gözle doğrulandı" durumunda: sınıfın test dikişi yok | SÜRÜYOR | AcerWmiExecutor.cs:980 `private ManagementObject? EnsureGaming()` (:985 `new ManagementScope(WmiNamespace)`), :1373 `Failed(Exception ex)`; tek statik dikiş :850 | NitroLite.Tests altında ManagementObject/ManagementScope/ManagementEventWatcher/ManagementObjectSearcher 0 eşleşme. | | |
| TEST-02 | Fan geri vermenin çökme/kapanış kablolaması test edilmiyor; yalnız altındaki metot test ediliyor | KISMEN | ThermalSafetyAuditTests.cs:342 `Desktop_HandsFansBackOnShutdownProcessExitAndUnhandledException`, :349-356 | App.axaml.cs:193, :202, :203 kaynak metniyle sabitlendi. | | Düzenleyici: kapatmayı sağlayan test kaynak metni arıyor (TEST-15); davranış sınanmıyor. | |
| TEST-03 | Worker pipe'ının DACL'i ve Medium etiketi hiçbir testte doğrulanmıyor; SACL dalı suite'te ölü kod | SÜRÜYOR | WorkerPipe.cs:59, :75 SDDL satır içi üretiliyor | BuildPipeSecurity gibi saf fonksiyon yok; testlerde `D:P(`, `0x12019F`, `S:(ML` geçmiyor. | | |
| TEST-05 | Bir test tabanın altındaki yazmayı "beklenen sonuç" ilan ediyor; taban ile denetleyici hiç birlikte sınanmıyor | KISMEN | ThermalSafetyAuditTests.cs:326 `AgentFanPayload_CustomZeroAndFive_NeverGoesBelowTheFloor`, :335; AgentServiceCapabilityTests.cs:314 `Assert.Equal((FanMode.Custom, 5, 100), agent.LastFanWrite);` | Katmanları birleştiren kompozisyon testi yok. | | |
| TEST-06 | DATA-06 (log rotasyonu) ve DATA-04 (debloat yedek sırası) düzeltmelerinin regresyon testi yok | KISMEN | AppLogContentionTests.cs:74 `Rotation_SeesTheRealFileSize_EveryTime`; HygieneBatchTests.cs:144; DebloatService.cs:1133, :1158 | Başarısız rotasyon dalı (AppLog.cs:192-197) ve SaveBackupState sırası için test yok. | | |
| TEST-07 | Atomik olmayan yazma yolları için mimari koruyucu test yok | KISMEN | CleanupCUpdateTests.cs:145, :153 kaynak metni testi; ham yazmalar: LinuxRunAtStartupService.cs:82, LinuxCaptureWriter.cs:179, Program.cs:74, RealSysfsFileSystem.cs:105 | Ağacı tarayıp izinli liste dışında `File.WriteAllText(` aramayan test yok. | | |
| TEST-08 | İkinci, elle yazılmış koşucu `LiveSystemFact` kapısını atlıyor | SÜRÜYOR | NitroLite.Tests/Program.cs:186 `t.ServiceInitialization_InstantiatesAndQueriesCurrentMode();` koşulsuz; CpuPowerServiceTests.cs:57-58 `[LiveSystemFact]` | `LiveSystemTests.Enabled` kapısı yok. | | |
| TEST-09 | Negatif güvenlik iddiaları sabit `Task.Delay` ile sınırlandırılmış ("olmamış" ≠ "olmayacak") | SÜRÜYOR | FanSafetyTests.cs:511-514, :594-598 `await Task.Delay(2500);` | Negatif iddialar sabit gecikmeyle. | | |
| TEST-10 | İki canlı HID testi atlanmıyor, sessizce "geçiyor" | SÜRÜYOR | AtkMouseServiceTests.cs:85-94, :100-108 `if (Environment.GetEnvironmentVariable("NITROLITE_ENABLE_LIVE_HARDWARE_TESTS") != "1") { ...; return; }` | İki canlı test `[Fact]`, sessizce geçiyor. | | |
| TEST-11 | WQL birleştirme ve tek kaçış noktası hiç test edilmiyor | SÜRÜYOR | WindowsNitroKeyListener.cs:364 `new ObjectQuery($"SELECT * FROM meta_class WHERE __CLASS = '{className}'")`, :478 `new WqlEventQuery($"SELECT * FROM {className}")`; SingleInstanceGuard.cs:399 | WQL kaçış yardımcısı ve testi yok. | | |
| TEST-12 | `-Infinity` okuması eğri yolunda 30 %'ye düşüyor; testler yalnız NaN dalını kapsıyor | KISMEN | FanCurve.cs:109 `if (double.IsNaN(temperatureC)) return MaxPercent;` (yalnız NaN), :121; ManualFanFloor.cs:63 NaN/Infinity; üretim yolu kapılı FanCurve.cs:230 | İşlev düzeyinde asimetri duruyor; ThermalChaosScenarios.cs:91-96 `-Infinity`'yi 30 % bekleyerek bilerek sabitliyor. | | |

Kapanmış (DÜZELTİLDİ): 1

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| TEST-04 | Sıcaklık tabanı WMI sınırında yok; `-1` 50 %'ye sabitleniyor ve bu dal test edilmiyor | DÜZELTİLDİ | WmiHardwareController.cs:782-783 `NormalisePercent(int percent, int savedPercent = DefaultCustomPercent) => Math.Clamp(percent < 0 ? savedPercent : percent, ...)` | Testler: ThermalSafetyAuditTests.cs:156-163, :166-176, :179-192. | | |

### BUILD — Derleme ve yayınlama

Açık (SÜRÜYOR / KISMEN): 3

| ID | Bulgu | Durum | Kanıt (path:line) | Not |
|---|---|---|---|---|
| BUILD-01 | Ship edilen artefakt (single-file + `PublishTrimmed`) CI'da hiç üretilmiyor | SÜRÜYOR | .github/workflows/ci.yml:47-54 Windows işi yalnız build + test; tek trim doğrulaması Linux :107; `PublishTrimmed=true` yalnız scripts/publish-release.ps1:80 | Windows için trim'li publish ve `--version` duman testi yok. | | |
| BUILD-02 | `IL2026/IL2072/IL2104` trim uyarıları tüm trimmed publish için toptan susturulmuş | SÜRÜYOR | Directory.Build.props:52-54 `<PropertyGroup Condition="'$(PublishTrimmed)' == 'true'"> <NoWarn>$(NoWarn);IL2026;IL2072;IL2104</NoWarn> </PropertyGroup>` | Kaynakta `[UnconditionalSuppressMessage]` 0, TrimmerSingleWarn yok. | | |
| BUILD-03 | Sürüm dört `.csproj`'da ayrı yazılı; yalnız biri okunuyor, tutarlılık denetimi yok | SÜRÜYOR | NitroLite.Core.csproj:12, NitroLite.Windows.csproj:12, NitroLite.Linux.csproj:11, NitroLite.Desktop.csproj:13 `<Version>1.4.3</Version>`; Directory.Build.props'ta Version yok | Eşitliği doğrulayan MSBuild hedefi ya da test yok. | | |

## 5. Düzeltme yol haritası

Paketler, birlikte kapatılması kolay olan bulguları gruplar. Sıra, önce ölçüm gerektirenlerle başlar: A1, A3 ve C2'deki şüpheli bulgular bölüm 6'daki ölçüm yapılmadan kod değişikliğine girmemeli. Her paketteki "Kanıt" satırı, düzeltmenin işe yaradığını gösteren testleri adlandırır; adı geçmeyen testler yazılması gerekenleri tanımlar. Hiçbir paket uygulanmadı.

### Paket A — Ayrıcalık sınırı

**Kapatır:** SEC-29, SEC-33, SEC-30, SEC-31, SEC-34, SEC-35; eski SEC-08, SEC-15, SEC-21 ve SEC-25'in kalan kısmı. **Testler:** TEST-13, TEST-17.

**A1. Onarım ve temizleme betiklerinde güvenilir kökler** (SEC-29, SEC-33). `SystemToolsService.cs:32`, `:104`, `:710` ve `MemoryCleanerService.cs:351`: kökleri `[Environment]::GetFolderPath('Windows')` ile türet (`SystemToolsService.cs:452-454`'teki kalıp) ya da yükseltilmemiş uygulamada hesaplayıp `Loc.PsQuote` ile betiğe sabit metin olarak geçir. `ImagePath` değerini yazmadan önce yolu `Resolve-TrustedImage` ölçütüne tabi tut.
Kanıt: betik metninde `$env:windir`, `$env:SystemRoot` ve `$env:TEMP` kalmadığını doğrulayan test; sahte bir depo klasörüyle çalıştırılan betiğin seçtiği yolun güvenilir kökle başladığını doğrulayan test.

**A2. Yükseltilmiş otomatik başlatma** (SEC-30). `ElevatedStartupService.cs:407`: kullanıcı profili altındaki yol `HighestAvailable` görevi için güvenilir sayılmasın (`DirectoryTrust.cs:142`). Bu durumda görev yerine UAC isteyen işçi yolu kullanılsın ve pencereye neden gösterilsin.
Kanıt: TEST-13; `Launcher_RefusesAnExecutableInAFolderAnyAccountCanWrite` yeşil kalır.

**A3. Tek dosyalık paketin çıkarma dizini** (SEC-31). `scripts/publish-release.ps1:78-80`: yerel kitaplıkları kurulum klasöründe bırak ya da çıkarma taban dizinini yalnız Administrators ve SYSTEM'ün yazabildiği makine düzeyinde bir klasöre bağla. Kullanıcı düzeyinde yapılan ayar yeterli değil; aynı hesabın normal süreci onu değiştirebilir.
Kanıt: yayın paketini inceleyen `ReleasePackageFact` testi: çıkarma dizini `DirectoryTrust` tarafından güvenilir sayılır.

**A4. Tek örnek mutex'u** (SEC-34; eski SEC-25). `SingleInstanceGuard.cs:283`: mutex adına kullanıcı SID'ini ekle ya da sahibinin SID'ini doğrula. Mutex alınamadığında uygulama penceresini açsın ve kullanıcıya hangi hesabın ya da oturumun tuttuğunu yazsın.
Kanıt: TEST-17; devir başarısız olduğunda görünür bir mesaj gösterildiğini doğrulayan test.

**A5. Klasör güveni** (SEC-35; eski SEC-08, SEC-15, SEC-21). `DirectoryTrust.cs:73` ve `:142`: reddedilen hesapları değil, izin verilenleri say (SYSTEM, Administrators, TrustedInstaller). Kullanıcı profili altındaki klasörün ACL'si de okunsun; ACL okunamadığında "güvenilir" dönülmesin.
Kanıt: `IsExecutableTrusted_RefusesAFileEveryoneCanOverwrite` ve kardeş testleri yeşil kalır; başka bir hesaba ya da `Authenticated Users`'a yazma hakkı verilmiş geçici klasörle ve ACL'si okunamayan klasörle yeni testler.

### Paket B — Fan ve termal güvenlik

**Kapatır:** HW-28, HW-29, HW-31, HW-32, HW-30. **Testler:** TEST-15.

**B1. Kalıcı "sabit fan hızı bizde" işareti** (HW-28). İlk Custom ya da eğri yazmasından önce ayar dosyası dışında kalıcı bir işaret yaz; onaylanan Auto yazmasından sonra sil. Açılışta işaret duruyorsa kartı donanımdan okumadan önce bir kez `SetFanModeAsync(FanMode.Auto)` yaz. Linux'ta uygulamada `PosixSignalRegistration.Create(PosixSignal.SIGTERM, …)` ve `SIGINT` ile `RestoreFansToAutoBlocking` çağır (`LinuxHelperHost.cs:50-51`'deki kalıp).
Kanıt: işaret dosyası varken açılan görünüm modelinin donanımı ilk yazmasında Auto istediğini doğrulayan test (`FanSafetyTests.CleanExitHandsTheFansBackBeforeItSavesTheSettings` yanına); `CleanupBTests.WorkerHost_TheWindowDiesWithAFixedSpeed_FansGoBackToAuto` yeşil kalır.

**B2. Kapı içi denetim** (HW-29). `MainViewModel.cs:3048-3049` ve `:9234`: `ApplyCustomFanAsync` ve `ApplyCurveToHardwareAsync` koşulu `_writeGate` alındıktan sonra lambda içinde yeniden arasın: `_disposed || _handingBackFans || _handBackPending || FanWritesBlocked || GameActive || SelectedFanMode?.Mode != FanMode.Custom`. `ApplyCurveToHardwareAsync` kartı geri bırakma sürerken Custom'a çevirmesin.
Kanıt: `FanSafetyTests.NoFixedSpeedIsWrittenAfterTheHandback` genişletilir: geri bırakma kapıyı tutarken gelen kaydırıcı yazması donanım yazmasına dönüşmez, son yazma Auto kalır.

**B3. Geri bırakmanın sınırlanması** (HW-32). `MainViewModel.cs:8538-8543`: reddedilen Auto yazması 1,5 saniyede bir değil 30–60 saniyede bir denensin. Art arda başarısızlık sayısı aşılırsa kart Auto yapılsın ve döngü dursun; uyarı tek sefer yazılsın.
Kanıt: Auto yazmasını sürekli reddeden sahte donanımla yazma sayısını ve tek uyarı satırını doğrulayan test.

**B4. Sensör doğrulaması üç durumlu** (HW-30). `SensorDiscovery.cs:49-51`: `Resolve` "doğrulandı / çürütüldü / belirsiz" dönsün. İlk örnekte iki fan da 0 RPM ise sonuç belirsiz olsun, `_sensorProbeDone` doğru yapılmasın ve sonraki örneklerde prob yinelensin.
Kanıt: ilk örneği 0/0 RPM, ikinciyi ölçülmüş değerler veren sahte WMI yürütücüsüyle `tachometerConfirmed` değerinin ikinci örnekte doğru olduğunu doğrulayan test.

**B5. Linux'ta fan başına ölçüm bayrağı** (HW-31). `LinuxSysfsHardwareController.cs:311-325`: eksik takometre 0 RPM yerine ölçülmemiş sayılsın; `FanStallWatchdog` yalnız kendi takometresi yanıtlayan fanı yargılasın.
Kanıt: tek `fan*_input` girdisi sunan sahte hwmon aygıtında 88 °C'nin üzerinde bile arıza bildirilmediğini doğrulayan test.

**B6. Çıkış bağlantısını davranış olarak sınayan test** (TEST-15). `App.axaml.cs:202-203`'teki işleyicileri `internal` bir `AppLifecycle` sınıfına taşı.
Kanıt: sahte bir konakla `OnProcessExit` ve `OnUnhandledException` çağrılarının fan geri vermesini tetiklediğini doğrulayan test. Eski TEST-02 bu testle kapanır.

### Paket C — Ayar dosyası ve veri bütünlüğü

**Kapatır:** DATA-21, DATA-22, DATA-23, DATA-24, BUG-04, BUG-07, BUG-08; eski DATA-11'in komut tarafı. **Testler:** TEST-24.

**C1. Tek seferlik komutlar** (DATA-21; eski DATA-11). `Program.cs:203-216`: ayar dosyasına ya da okul modu kaydına dokunan `--cli` komutları (`optimize`, `restore-optimize`, `uninstall-cleanup`) başka örnek çalışırken `retry-mode-route` gibi reddedilsin; ya da komut açık pencereye devredilsin ve yazmayı pencere yapsın.
Kanıt: TEST-24.

**C2. Yönetici olarak başlatmada veri dosyaları** (DATA-22). Ön koşul bölüm 6'daki ölçümle doğrulanır. Düzeltme: pencere `asInvoker` olarak kalsın, yalnız işçi yükselsin; ya da yükseltilmiş örnek veri klasörünü ve dosyalarını açık Medium bütünlük etiketiyle oluştursun (işçi pipe'ının kanal için yaptığı düzeltmenin dosya karşılığı). Ayar kaydı ve günlük açma `UnauthorizedAccessException` verdiğinde bunu durum çubuğuna yaz.
Kanıt: yükseltilmiş sahte konakla `SaveSettings` başarısız olduğunda durum metninin değiştiğini doğrulayan test.

**C3. Yedek ve preset** (BUG-04, BUG-07, BUG-08). `BackupService.cs:229-242`: geri yükleme `GameSessionRecovery` kaydını da sıfırlasın. `SaveCustomPreset` yazma başarısız olursa preset'i bellekteki listeden çıkarsın. `LoadPresets` boş elemanı atlasın, tüm preset'leri değil.
Kanıt: kurtarma kaydı içeren yedek geri yüklenince kaydın boş olduğunu; yazması reddedilen sahte dosya sisteminde preset'in listede kalmadığını; tek boş elemanlı dosyanın kalan preset'leri yüklediğini doğrulayan üç test.

**C4. Sert kapanma sonrası geçici dosyalar** (DATA-23). Açılışta uygulama kendi klasöründeki, kendi ad kalıbına uyan geçici dosyaları silsin.
Kanıt: açılıştan önce klasöre bırakılan geçici dosyanın silindiğini doğrulayan test (`Fuzzing/FuzzInvariantTests.AtomicFileNeverLeavesAHalfWrittenFileOrATempFile` yanına).

**C5. Kaybedilen günlük satırları iz bıraksın** (DATA-24). Disk dolu ya da dosya kilitli olduğundan yazılamayan satırların sayısı, yazı yeniden başladığında günlüğe bir satır olarak yazılsın.
Kanıt: yazması reddedilen sahte dosya sistemiyle, hata giderildikten sonra kayıp satır sayısının günlüğe düştüğünü doğrulayan test.

### Paket D — Ağ ve Acer kanalı

**Kapatır:** SEC-32, SEC-39, SEC-38; eski SEC-05, SEC-06, SEC-11, SEC-12 ve SEC-07'nin kalan kısmı. **Testler:** TEST-18.

**D1. Uzak tabloda model karşılaştırması** (SEC-32). `ProfileCatalog.cs:407-408`: `DowngradeUnconfirmed` karşılaştırmasına `modelCodes` da girsin; model kodu farklı olan profilde `Verified` yanlış olsun.
Kanıt: aynı `id` ve sensör id'lerine, farklı `modelCodes` değerine sahip uzak profil `Sensors.Verified == false` döndürür (`RemoteProfilesTests`'e yeni örnek); `ThermalSafetyAuditTests.RemoteProfile_VerifiedTrue_IsIgnored` yeşil kalır. Eski SEC-07 bu testle kapanır.

**D2. Tanılama gönderimi** (eski SEC-06; bu denetimde yeniden doğrulandı). `AppHost.cs:781-785`: gönderimi açık bir ayara bağla (varsayılan kapalı ya da ilk çalıştırmada onay) ya da en azından `AutoUpdateCheck` ile aynı anahtara tabi tut. `README.md:106`'daki iki cümleyi uç noktayı ve gönderilen alanları adlandıracak biçimde düzelt.
Kanıt: anahtar kapalıyken `HardwareDiagnosticClient` oluşturulmadığını doğrulayan test.

**D3. Acer kanalının sahibi** (eski SEC-05 ve SEC-11; bu denetimde yeniden doğrulandı). `AcerAgentClient.cs:287-294`: dinleyen sürecin PID'ini (`GetExtendedTcpTable`) ve görüntü yolunu doğrula. Doğrulanamayan kanaldan gelen sıcaklıklar fan kararı için ölçülmemiş sayılsın.
Kanıt: sahte bir sunucuya bağlandığında doğrulamanın başarısız olduğunu ve sıcaklığın ölçülmemiş sayıldığını doğrulayan test.

**D4. İndirme son teslimi** (SEC-39). `UpdateService.DownloadAsync`: gövde okuması için son teslim ve iptal; başarısızlıkta yarı kalan dosya silinsin.
Kanıt: son teslim dolduğunda istisna verildiğini ve geçici dosyanın kalmadığını doğrulayan test; TEST-18.

**D5. Yayın özetinin kaynağı** (SEC-38). Özet de paketle aynı sunucudan geldiği için sunucuyu ele geçiren kişi özeti de değiştirebilir. Kalıcı çözüm yayınların imzalanması ve uygulamanın özeti bu imzadan doğrulaması; bu büyük bir iş ve bulgu DÜŞÜK olduğu için sonraya bırakılabilir. Kısa vadeli adım: `README.md`'ye, otomatik güncellemenin GitHub sürüm sayfasındaki SHA-256 değeriyle elle doğrulanabileceğini yazan bir not.
Kanıt: yanlış özetin reddedildiğini gösteren mevcut `UpdateServiceTests.VerifyDigest_RejectsAWrongOrMissingHash` yeşil kalır.

### Paket E — Linux yardımcısı ve sızıntılar

**Kapatır:** SEC-40, SEC-41, LEAK-11, LEAK-12; eski LEAK-07.

**E1. Yardımcı bağlantı kotası** (SEC-40). `LinuxHelperServer`: yetkisiz bağlantılara ayrı ve küçük bir kuyruk; gerçek istemciye yer ayrılsın.
Kanıt: onlarca eşzamanlı bağlantı açıldığında meşru istemcinin hâlâ yanıt aldığını doğrulayan test.

**E2. Yardımcı birimi** (SEC-41). `packaging/linux/nitrolite-helper.service.in`: `ProtectProc=invisible` (ya da `ProcSubset=pid`), `PrivateDevices=yes` ve boş olmayan, gerçek yetki listesi olan `CapabilityBoundingSet`.
Kanıt: birim dosyasını okuyup bu satırları ve değerlerini doğrulayan test.

**E3. `LinuxHelperClient` sahipliği** (eski LEAK-07; bu denetimde yeniden doğrulandı). `AppHost.cs:492-493`: istemciyi alan olarak tut ve `Dispose` anında kapat.
Kanıt: `AppHost` kapatıldıktan sonra yardımcı tarafının istemcinin kopmuş saydığını doğrulayan test.

**E4. İki küçük sızıntı** (LEAK-11, LEAK-12). `ScreenBrightnessService.SetBrightness`: `InvokeMethod`'un dönüş nesnesini `using` ile elden çıkar. IPC okuma tamponu: iptal ve `Dispose` yollarında `finally` ile havuza iade et.
Kanıt: iptal edilen okumalardan sonra havuzda kiralanan tampon kalmadığını doğrulayan test.

### Paket F — Günlük ve gizlilik

**Kapatır:** SEC-36, SEC-37; eski DATA-20. **Testler:** TEST-16.

**F1. Tanılama arşivi** (eski DATA-20; bu denetimde yeniden doğrulandı). `DiagnosticsBundle.cs:52`: `hardware-report.txt` girdisi `Redaction.Scrub`'dan geçsin; `HardwareReport.BuildText` (`HardwareReport.cs:155`) metni doğrudan döndürmesin.
**F2. İşçi ret satırı** (SEC-36). Hesap adı günlüğe ham yazılmasın; `Redaction` bu satırdan geçsin.
**F3. Günlük klasörü ACL'si** (SEC-37). Günlük klasörü, veri klasörüyle aynı izinlerle oluşturulsun.
Kanıt: TEST-16; kullanıcı adı, kullanıcı profili yolu ve makine adı içeren günlük ve ayar girdileriyle arşivin bunları içermediğini doğrulayan test.

### Paket G — Test altyapısı

**Kapatır:** TEST-14, TEST-16, TEST-19, TEST-20, TEST-21, TEST-22, TEST-23, TEST-25, TEST-26, TEST-27; eski TEST-03 ve TEST-08, TEST-09, TEST-10.

**G1. İşçi pipe DACL** (eski TEST-03; bu denetimde yeniden doğrulandı). SDDL dizesini `internal static string BuildSddl(SecurityIdentifier user)` yordamına çıkar. Test dizeyi `RawSecurityDescriptor` ile çözümlesin: DACL korumalı, ağ oturumuna reddedici ACE, tek kullanıcı ACE'i `0x12019F`, `WRITE_DAC` ve `WRITE_OWNER` yok, Medium SID için `NO_WRITE_UP` etiketi.

**G2. Windows kurulum hattı** (TEST-14). `WindowsUpdateService.InstallAsync` içindeki denetimleri test projesinden çağrılabilen bir çekirdeğe çıkar; yerel zip, suni indirme ve boş özetle `Fail` döndürüldüğünü ve kurulum klasörünün değişmediğini doğrula.

**G3. Tanılama arşivi redaksiyonu** (TEST-16). Paket F'in kanıtı.

**G4. Kalitesiz ve kırılgan testler** (TEST-19'den TEST-27'ya kadar). Yol kaçışı testi kapsama denetimine ulaşsın; fan tavanı testi gerçek alanı (`maxFanRpm`) kullansın; makine durumuna göre boş geçen testler açıkça `Skip` bildirsin; gerçek ProgramData yerine geçici klasör kullanılsın; paralelliği kapatan öznitelik adı bunu anlatan bir dosyaya taşınsın.

### Paket H — Mantık ve sorgulama maliyeti

**Kapatır:** BUG-05, BUG-06, BUG-09, BUG-10, BUG-11, BUG-12, RACE-18, RACE-19, POLL-09, POLL-10, POLL-11, POLL-12, POLL-13, POLL-14, POLL-15, POLL-16.

**H1. El ile eklenen oyun profili** (BUG-05). El ile ekleme yolundaki `ValidateCustomExecutable`, dosyayı yüklerken uygulanan anahtar kelime filtresiyle aynı kararı versin; ya da el ile eklenen profil o filtreden muaf tutulsun. Kullanıcıya silme yerine neden gösterilsin.
Kanıt: anahtar kelimeye benzeyen adlı dosyanın el ile eklenip yeniden yüklendikten sonra hâlâ listede olduğunu doğrulayan test.

**H2. Sorgulama maliyeti** (POLL-09'den POLL-16'a kadar, DÜŞÜK). Ön plan süreci adı ve süreç tablosu okumaları kısa süreliğine önbelleğe alınsın; `_tick % N` kapıları saat temelli `PeriodElapsed` ile değiştirilsin (eski POLL-03'ün kalan kısmı); `IsGameSessionActive` ya ayarlansın ya da ölü kod kaldırılsın.
Kanıt: `TickScheduleTests` ve `FanSafetyTests.TheFanLoopRunsFasterThanTheTrayTelemetryRate` yeşil kalır; gizli pencerede süreç tablosu okuma sayısının düştüğünü doğrulayan yeni test.

**H3. Kalan küçük mantık hataları** (BUG-06, BUG-09, BUG-10, BUG-11, BUG-12, RACE-18, RACE-19). Her birinin düzeltmesi kendi bulgu kaydının "Düzeltme" satırında duruyor. RACE-18 (başlangıçtaki oyun kurtarma yazmasının `_writeGate` almaması) bu pakette önce yapılsın: yazma kapısını almayan tek fan yazma yolu o.

### Paket I — Geliştirici betikleri, araştırma notları ve paket tanımları

**Kapatır:** BUILD-04, SEC-43, SEC-44, SEC-42, BUG-14, BUG-15, BUG-13, LEAK-13, BUG-17, BUG-18, BUG-19, BUG-20, TEST-28, BUG-21, BUG-22, BUG-16. Bu paketin hiçbir maddesi uygulama kodunu değiştirmiyor; fan, mod ya da MUX denetimini etkileyen bulgu bu alandan çıkmadı.

**I1. Paket tanımları** (BUILD-04). `packaging/scoop/nitrolite.json` ve `packaging/winget/manifests/` 1.4.3 paketini göstersin; `.github/ISSUE_TEMPLATE/bug_report.yml:50` yer tutucusu ile `packaging/README.md:43` ve `:61-62` sürüm örnekleri birlikte değişsin. `scripts/publish-release.ps1:18` ve `:294-309` Scoop manifestini her yayında yeniden yazıyor; bir sonraki yayında betiğin yazdığı dosya sürüm işlemesine girsin.
Kanıt: `packaging/README.md`'deki iki komut: `scoop install .\packaging\scoop\nitrolite.json` ve `winget validate --manifest <1.4.3 klasörü>`.

**I2. Araştırma raporlarındaki güvenlik zayıflatan ve yedeksiz adımlar** (SEC-43, BUG-22, BUG-21). `scripts/research/fps_analysis_report.md:271` ve `:506-507`: bellek bütünlüğünü kapatma ve sürüm geneli Defender dışlaması ya çıkarılsın ya da "sahibin kişisel makinesi, öneri değil" diye işaretlensin. `mux_analysis_report.md:140-146`: kayıt defteri değerini yazan satırın yanına önceki değeri yazdıran ve geri yükleyen bir çift satır, `AASSvc` için `-Force`'suz yeniden başlatma. `nitro_sense_analysis.md:670-672` ve `:766-767`: değiştirmeden önce her servisin `StartType` değerini bir geri yükleme dosyasına yazan, 7.1'in o dosyadan geri yüklediği bir betik.
Kanıt: geri yükleme dosyası tutan betiğin, `Manual` başlangıç türündeki bir sahte servis kaydını `Automatic` yapmadan eski değerine döndürdüğünü gösteren örnek çalıştırma.

**I3. Linux yakalama betiği** (BUG-14, BUG-15, SEC-42). `tools/linux-capture/nitrolite-capture.sh:227-232`: ad değişimi yalnız adın geçebileceği alana (ev klasörü yolu) uygulansın; `sed` ya da `cp` başarısız olursa çıkış kodu sıfırdan farklı olsun ve "Capture written" basılmasın; Bluetooth ve USB aygıtlarının `N: Name=` satırı düşülsün ya da anonimleştirilsin, README'ye yazılsın.
Kanıt: `host=ubuntu` ve `user=acer` değerleriyle çalışan birim testi: `acer_wmi` işaretçileri değişmez, `/home/acer` `<user>` olur; hedef klasör yazılamadığında betik sıfırdan farklı çıkış kodu verir.

**I4. Ekran görüntüsü betiği** (LEAK-13, BUG-17, BUG-18). `scripts/screenshot.ps1:254-256` ve `:473-478`: başlatma ve yakalama `try { } finally { }` içinde olsun, `Kill` ve `Remove-Item $dataDir` `finally`'ye geçsin; `$env:NITROLITE_*` değerlerinin eski hali `finally`'de geri yüklensin; yalnız önceki çalıştırmanın bıraktığı örnek sonlandırılsın.
Kanıt: yakalama adımı hata verecek biçimde çalıştırılan betikten sonra `Get-Process NitroLite.Desktop` boş döner, `%TEMP%\nl-shot-*` klasörü kalmaz, betiği çağılayan oturumda `$env:NITROLITE_DATA_DIR` eski değerindedir.

**I5. Betiklerin küçük kusurları** (BUG-13, BUG-19, BUG-20, BUG-16). Her birinin düzeltmesi kendi bulgu kaydının "Düzeltme" satırında duruyor: silinecek görevin yolu ve eyleminin doğrulanması, servis deneyinde `try/finally` ve yönetici denetimi, `$matches` adının değiştirilmesi, README'deki örnek dosya adı.
Kanıt: `test_ades_stop.ps1` Ctrl+C ile kesildiğinde servisin çalışır durumda kaldığının görülmesi.

**I6. Ölü "gate" betikleri** (TEST-28). `scripts/research/verify_*gate*.ps1`: depodan çıkarılsın ya da arşiv klasörüne alınsın; kalanlar kök yolunu doğru hesaplasın ve başarısızlıkta `exit 1` versin.
Kanıt: betikler olmayan bir yolla çalıştırıldığında çıkış kodunun sıfırdan farklı olduğu.

**I7. Kişisel envanter** (SEC-44). `scripts/research/*.md` dosyalarındaki oyun listesi, süreç tablosu ve zaman damgaları ayıklansın ya da raporlar depodan çıkarılsın; mimari analizi koruyan kısım kalsın.
Kanıt: depoda `EscapeFromTarkovArena.exe` ve `Lenovo R27q-30` aramalarının eşleşme vermemesi.


## 6. Şüpheli bulguların doğrulanması

Bu adımlar denetimde çalıştırılmadı. Her biri düzeltmeden önce yapılmalı; sonuç bulgunun şiddetini de belirler.

- **SEC-29** — Yükseltilmiş onarım betikleri sürücü deposu kökünü `$env:windir`'den alıyor; SYSTEM servis ImagePath değeri kullanıcı yazabilir klasöre yöneltilebilir
  Doğrulama: Atıl bir sanal makinede ya da test hesabında `HKCU\Environment` içine `windir` (ve `SystemRoot`) değeri yazıp "Klavye aydınlatmayı onar" aracını çalıştırın. Yükseltilmiş betik `$env:windir` için `C:\Windows` yerine yazılan değeri görüyorsa ilk ön koşul sağlanır. İkinci koşul için kopyalanan `predatorservice.exe`'nin yanına konan bir `.exe.config` dosyasının serviste yüklenip yüklenmediğine bakılır.
- **SEC-31** — Tek dosyalık paketin yerel kitaplıkları, klasör güven kontrolünün kapsamadığı kullanıcı geçici dizininden yükleniyor
  Doğrulama: Yayın paketini Program Files'a kurup bir kez yükseltilmiş başlatın. `%TEMP%\.net\NitroLite\<parmakizi>` altında `coreclr.dll` gibi dosyalar oluşuyorsa ve bu dosyaların izinleri hesabın normal sürecine yazma hakkı veriyorsa ön koşul sağlanır.
- **SEC-33** — Bellek temizleyicinin "yalıtılmış" klasörü `$env:SystemRoot\Temp` altında; kök yöneltilirse korumalı klasör yeniden adlandırılıp yerine DLL yerleştirilmiş kopya konabilir
  Doğrulama: SEC-29 ile aynı ön koşul (yükseltilmiş betiğin `$env:SystemRoot` değerini kullanıcı kaydından alması).
- **SEC-37** — Log dosyasının ACL'si Windows'ta hiç ayarlanmıyor
  Doğrulama: Standart bir kullanıcı hesabıyla oturum açıp UAC'de başka bir yönetici hesabının kimlik bilgilerini verin. Günlük dosyasının sahibini ve izinlerini `icacls <dosya>` ile listeleyin: dosyanın sahibi oturum açan hesap değilse ya da bu hesabın dışındaki gruplara okuma izni veriliyorsa bulgu doğrudur. Aynı hesap yükseltiliyorsa dosya kullanıcının kendi profil klasörünü kalıtımla alır ve başka yerel kullanıcı okuyamaz.
- **SEC-42** — Yakalama betiği aygıt adlarını (`N: Name=`) kaydediyor; kişiselleştirilmiş Bluetooth adı sızabilir
  Doğrulama: Bluetooth aygıtına kişisel bir ad verip bağlayın ve yakalama alın; `N: Name=` satırında o ad geçiyorsa bulgu doğrudur.
- **HW-30** — İlk telemetry örneğinde iki fan da 0 RPM ise sensör düzeni oturum sonuna kadar "doğrulanmamış" kalır
  Doğrulama: Fanlar dururken (soğuk makine, sessiz mod) donanımın iki takometre için ne döndürdüğüne bakın: 0 RPM dönüyorsa ön koşul sağlanır.
- **DATA-22** — Yönetici olarak çalışan NitroLite'nin oluşturduğu veri dosyaları Yüksek bütünlük etiketi taşır; sonraki normal çalıştırma ayar kaydedemez, log yazamaz ve hata da göstermez
  Doğrulama: Uygulamayı "Yönetici olarak çalıştır" ile bir kez açıp kapatın, sonra normal başlatın. `%LocalAppData%\NitroLite` altındaki `settings.json` ve günlük dosyası için `icacls <dosya>` çıktısında `Mandatory Label\High Mandatory Level` satırı varsa bulgu doğrudur; normal başlatmada ayar kaydı `UnauthorizedAccessException` verir.
- **POLL-16** — Linux'ta dGPU uyanıkken her 2 saniyede bir `nvidia-smi` süreci başlatılır; koruma tek yönlüdür
  Doğrulama: Linux'ta ayrık grafik işlemci uyanıkken `nvidia-smi` çağrılarının pil ömrüne etkisi ölçülmeden ORTA sayılmaz.
- **BUG-11** — OpenRGB geri okuması 4 LED'den az cihazda her zaman başarısız sayılır
  Koşul (denetçinin notu): ŞÜPHELİ (OpenRGB sunucusunun LED listesini nasıl sakladığı çalışma zamanı bilgisi)
- **BUG-13** — Zamanlanmış görev yalnızca adıyla siliniyor; görev yolu ve eylemi doğrulanmıyor
  Doğrulama: Yönetici PowerShell'de `Get-ScheduledTask -TaskName AcerNitroSenseMuxRestore | Select-Object TaskPath, State` çalıştırın. Yalnız `\` kökünde bir görev görünüyorsa bu makinede yanlış görev yoktur; başka bir `TaskPath` görünüyorsa betik o görevi de siler.
- **BUG-14** — Yakalama betiği ana makine/kullanıcı adını dosyanın tamamında global değiştiriyor; yol ve içerik bozulabilir
  Doğrulama: Ana makine adı `ubuntu` ya da kullanıcı adı `acer` veya `nitro` olan bir Linux makinede betiği çalıştırın. Çıktıda `acer_wmi` içeren `@@ file` ve `@@ dir` satırları `<machine>` ya da `<user>` ile değişmişse bulgu doğrudur.
- **BUG-19** — Acer servisi doğrulamadan durdurulup yeniden başlatılıyor; geri alma garantisi yok
  Doğrulama: Yönetici PowerShell'de `sc.exe qc AcerDeviceEnablingServiceV2` çıktısında `DEPENDENCIES` satırı varsa koşul sağlanır: `-Force` bağımlı servisleri de durdurur, `Start-Service` yalnız ana servisi geri başlatır.
- **BUG-21** — Debloat betiği altı Acer servisinin başlangıç türünü önceki değeri kaydetmeden Devre Dışı yapıyor; geri alma hepsini Automatic yapıyor
  Doğrulama: Betik çalıştırılmamış bir makinede `Get-CimInstance Win32_Service` ile altı servisin `StartMode` değerine bakın; biri `Auto` değilse geri alma betiği fabrika durumunu vermez.

## 7. Süreç notu

Denetimin bir alt görevi, bir kabuk komutunda yanlışlıkla çıktı yönlendirmesi kullandı ve Windows geçici dizininde (`%TEMP%`, depo dışı) 62 satırlık, 1.381 baytlık bir dosya oluşturdu: `C:\Users\caner\AppData\Local\Temp\cmds.txt`. İçeriği kaynak koddaki komut adlarının listesiydi. Depoya hiçbir yazma yapılmadı. Dosyanın denetimden önce var olmadığı dosyanın oluşturulma zamanından anlaşıldı ve denetim sonunda silindi.

## Ek A — Denetçi kapsamı: bulgu çıkmayan alanlar ve okunan dosyalar

Her denetçi, bulgu çıkarmadığı alanları da kanıt satırıyla yazdı. Bu bölümde denetçilerin raporlarındaki ilgili bölümler ve okudukları dosya listeleri olduğu gibi durur.

### ipc — Ayrıcalık ve IPC

audit-ipc — yetki sınırı: worker pipe, DirectoryTrust, yükseltilmiş otomatik başlatma, tek örnek (18 dosya, 3 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- Worker pipe ACL'si: WorkerPipe.cs:75 `D:P(D;;GA;;;NU)(A;;0x12019F;;;{user})S:(ML;;NW;;;ME)`; yalnız oturum açan kullanıcıya okuma/yazma (WRITE_DAC/WRITE_OWNER yok), ağ oturumlarına açık ret, Medium NW etiketi. Ayrıcalık yoksa `PipeOptions.CurrentUserOnly` (:45-50). `maxNumberOfServerInstances: 1` ikinci sunucu örneğini engeller.
- İstemci kimliği doğrulaması: WmiWorkerServer.IsExpectedClient (:124-150) GetNamedPipeClientProcessId sonucunu `--parent-pid` ile karşılaştırır; StartupMode.IsValidWorkerRequest `ParentProcessId > 0` ve `[A-Za-z0-9_.-]`, ≤128 karakter pipe adı zorunlu kılar (StartupMode.cs:51-75). Ebeveyn ölürse ParentWatchdog ≤1 saniyede iptal eder (WmiWorkerHost.cs:85-104).
- Çerçeve ayrıştırma: MaxFrameBytes = 1 MB (:178), `if (length <= 0 || length > MaxFrameBytes) return null;` (:368), ArrayPool ile tam okuma, geçersiz JSON Malformed olarak yanıtlanıp bağlantı korunur, handshake 5 s, Dispatch tüm istisnaları yakalar.
- Komut yüzeyi: WmiWorkerCommand kapalı sabit listesi; Dispatch her yazmayı WmiWorkerValidation ile doğrular; AcerWmiExecutor içindeki WMI yöntem adları sabit ya da sabit dizilerden; tek WQL dizesi sabit (`SELECT * FROM meta_class WHERE __CLASS LIKE 'Acer%'`); istemciden gelen tek dize (`effect`) `AcerWmiProtocol.KbModeFor` beyaz listesinden geçer, sensör kimlikleri 0..255'e sıkıştırılır.
- İstemci tarafı taklit: pipe adı GUID'li, WmiWorkerClient.ConnectAsync GetNamedPipeServerProcessId ile başlatılan worker PID'iyle karşılaştırır; sahte sunucu el sıkışmada yalnız tek kullanımlık nonce'ı görür ve bağlantı kesilir.
- Bağlantı kopması/zaman aşımı: SendAsync değişim başına 10 s, zaman aşımında pipe kapatılır; SendAsync her hatada istemciyi düşürür, bağlantı `_connectGate` ile serileştirilir; worker RunAsync finally'de pipe'ı dispose eder, ServeAndHandBackAsync her çıkışta fanları firmware'e geri verir.
- Linux kök yardımcısı: LinuxHelperHost yalnız systemd'den devralınan fd 3'ü (LISTEN_PID doğrulaması) ya da elle verilen `--socket` yolunu kullanır (lstat symlink izlemez); istemci yetkisi SO_PEERCRED + /proc/<pid>/stat başlangıç zamanı + pkcheck (LinuxHelperServer.cs:27-84).
- Autostart kaydı: tek seferlik UAC; görev XML'i WriteAndHoldAsync ile FileShare.Read altında geri okunarak doğrulanır; komut satırı System32 içindeki tam yola gider; XML kaçışlaması yeterli.

**Okunan dosyalar (tam, 18)**

NitroLite.Windows/Core/Hardware/Wmi/: WorkerPipe.cs (172), WmiWorkerServer.cs (640), WmiWorkerClient.cs (232), WmiWorkerLauncher.cs (286), WmiWorkerHost.cs (315), AcerWmiProtocol.cs (708), AcerWmiExecutor.cs (1427), WmiWorkerProtocol.cs (474, ek), WmiWorkerValidation.cs (108, ek). NitroLite.Windows/Core/: DirectoryTrust.cs (285), ElevatedStartupService.cs (609), ProcessRunner.cs (139). NitroLite.Desktop: SingleInstanceGuard.cs (729), Program.cs (526). NitroLite.Linux: LinuxHelperHost.cs (188). NitroLite.Core: StartupMode.cs (165). packaging/linux: nitrolite-helper.socket, nitrolite-helper.service.in.
Kısmen: LinuxHelperServer.cs (1-150), WmiHardwareController.cs (124-234, 1200-1300), MemoryCleanerService.cs (101-113), UpdateService.cs (grep), LinuxHelperClient.cs (grep), AppPaths.cs (grep), App.axaml.cs (99-102).

### inj — Enjeksiyon ve yol kaçışı

audit-inj — enjeksiyon: Process.Start noktaları, zip çıkarımı, URL/klasör açıcılar (37 dosya, 2 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- Süreç argümanları / komut enjeksiyonu: tüm Process.Start siteleri okundu. `ProcessStartInfoExtensions.WithArguments`, `LinuxCommand.ProcessCommandRunner`, `LinuxElevation` → ArgumentList; DebloatService, MemoryCleanerService, SystemToolsService → `-EncodedCommand` + `Loc.PsQuote`, servis adları ve başlangıç türleri sabit/izin listeli (ValidateStartupType, DebloatService.cs:106-124); BatteryWatchdogService.cs:477-484 → tırnaklı %TEMP%+GUID; CpuPowerService → GUID sabitleri; ProcessRunner.RunAsync çağıranları yalnız `schtasks.exe` + sabit görev adı + CreateNew/FileShare.Read ile tutulan geçici XML (ElevatedStartupService.cs:440-446, 540-545); WmiWorkerLauncher → `--pipe <GUID N>` ve `--parent-pid <int>` (StartupMode.Parse doğrular); App.axaml.cs:299-303 → Environment.ProcessPath + sabit `--restart`. Değişken içeren tek alıntılanmamış argüman dizgisi yok.
- Zip çıkarımı / güncelleyici: `UpdateService.ExtractInto` (636-703) yalnız `PackageFiles` (86) izin listesindeki adları yazar, `Path.GetFullPath` + staging köküne önek denetimi (638, 670), girdi başına 512 MB (570, 666, 689) ve toplam 1 GB (573, 691-692) sınırı, bağlantı oluşturmayan elle kopyalama; `TryExtractVerifiedToStaging` (598-612) doğrulama ve çıkarma için aynı FileShare.Read tanıtıcısını kullanır; `InstallFromStaging` (747-750) kopyalarken her dosyayı yeniden özetler (753-820); indirme `IsTrustedDownloadUrl` ile ana makine sabitli ve yönlendirmeler denetimli. DiagnosticsBundle ve LinuxDiagnosticsService yalnız zip oluşturur, çıkarım yok. Linux paket güncellemesi (LinuxUpdateService.RootInstallScript) kök tarafında kendi kopyasını doğrular.
- URL ve klasör açıcılar: `AppHost.OpenInDefaultBrowser` (306-328) ve `MainWindow.axaml.cs:645-652` içinde şema denetimi yok, ancak tüm çağıranlar sabit `https://` sabitleri, `IsSafeHttpsUrl`'den geçen ReleaseNotesUrl (UpdateService.cs:109-112, 150; WindowsUpdateService.cs:104-107; LinuxUpdateService.cs:231-234), `Uri.EscapeDataString` kullanan CompatibilityReportUrl.Build/BuildLinuxCapture ve BuildIssueUrl, ya da AppPaths.DataDirectory. Ağdan gelen hiçbir değer şema denetiminden geçmeden kabuğa ulaşmıyor.
- Oyun başlatma: depoda oyun/profil başlatan kod yok. GameProfileService profil adıyla dosya sistemi işlemi yapmıyor; WindowsGameLibraryScanner ve SteamLibraryPaths yalnız numaralandırma/okuma.
- Linux `sh -c`: yalnız sabit betikler (LinuxMemoryCleaner.cs:101 — sabit `echo 3 > /proc/sys/vm/drop_caches`; LinuxPlatformSetup.GrantScript, PredatorV4Script, LinuxUpdateService.RootInstallScript) ve konumsal argümanlarla (ArgumentList). LinuxPlatformSetup.GrantAccessAsync'in dosya özetine dayanan koruması üretimde geçerli (AppHost.cs:287-288, 292 → UdevGuide.EmbeddedRuleDigest).
- Komut satırı: Program.cs, StartupMode.cs, StartupOptions.cs, CliCommands.cs değerleri enum/tam sayıya ayrıştırıyor; hiçbiri bir sürece iletilmiyor. UdevGuide.InstallCommand yalnız panoya kopyalanacak metin üretir.

**Okunan dosyalar (tam, 37)**

NitroLite.Core: ProcessStartInfoExtensions.cs (23), SupportLinks.cs (28), UpdateService.cs (1297), StartupMode.cs (165), StartupOptions.cs (54), CliCommands.cs (199), AppPaths.cs (140), IDiagnosticsService.cs (27), Hardware/CompatibilityReportUrl.cs (190), GameProfileService.cs (897), SteamLibraryPaths.cs (57), Loc.cs (339).
NitroLite.Windows: Core/ProcessRunner.cs (139), Core/Hardware/Wmi/WmiWorkerLauncher.cs (286), Core/DirectoryTrust.cs (285), Core/WindowsPaths.cs (23), WindowsUpdateService.cs (115), Core/DiagnosticsBundle.cs (341), WindowsDiagnosticsService.cs (46), WindowsGameLibraryScanner.cs (318), Core/BatteryWatchdogService.cs (558), Core/CpuPowerService.cs (736), Core/DebloatService.cs (1595), Core/ElevatedErrorLog.cs (49), Core/MemoryCleanerService.cs (504), Core/SystemToolsService.cs (1327), Core/ElevatedStartupService.cs (609).
NitroLite.Linux: LinuxCommand.cs (94), LinuxDiagnosticsService.cs (181), LinuxMemoryCleaner.cs (316), LinuxUpdateService.cs (262), LinuxPlatformSetup.cs (380).
NitroLite.Desktop: App.axaml.cs (593), Program.cs (526), AppHost.cs (1216), Views/MainWindow.axaml.cs (910), UdevGuide.cs (93).
Kısmen: MainViewModel.cs (süreç/URL çağrıları çevresiyle ~1205-1215, 1371, 1456-1500, 7325-7385, 7540-7710, 9990-10070, 11128-11140), MainViewModel.Phase3.cs (1040-1065, 1600-1930), LinuxCaptureWriter.cs (285-335), LinuxHelperServer.cs (55-90), IMemoryCleaner.cs (grep), CliTaskRunner.cs (grep), SettingsView.axaml (grep).

### hw — Donanım ve termal güvenlik

audit-hw — donanım/termal güvenlik: fan, mod, MUX, şarj, aydınlatma yazmaları (70 dosya, 4 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- Değer aralığı: UI setter'ları `Math.Clamp(value, FanCurve.MinPercent, FanCurve.MaxPercent)` (MainViewModel.cs:3009, 3022), CurveAnchorViewModel.Percent kelepçesi (:511-518), FanCurve.Sanitize (30..100); her sabit hız `ManualFanFloor.EffectivePercent` üzerinden. Arka uçlar: WmiHardwareController.NormalisePercent (:782-783), işçi WmiWorkerValidation.IsValidFanPercent (0 ya da 30..100), AcerWmiExecutor.SetFanSpeed :336-349 ve RouteFanSpeed :327-332 ((0,0) → SetGamingBehavior(Auto, Auto), tek sıfır → Invalid), AcerWmiProtocol.EncodeFanSpeed :222-223, Linux NormalisePercent :508-510 ve PercentToPwm (0..255), servis yolu AcerAgentClient.BuildFanControlParameter :1095-1119. Bulgu yok.
- Okuma kaybı/bayatlama/yardımcı kopması: StepFanAsync :8363-8392 termal-bölge fallback'ini ve 30 sn'den eski okumayı (FanReadingMaxAge) yok sayar, 10 sn NoReadingGrace, sonra HandBackOnLostTemperatureAsync; 3 ardışık red sonrası :8317-8321 geri bırakma; FanCurveLoop adım istisnalarını yutar ve loglar. Uyku/dönme: OnSystemResumedAsync okuma yaşını ve izleyicileri sıfırlar, IsFanReadingStale :8663-8664 >10 sn adım boşluğunu uyku sayar. Bulgu yok (HW-29 ve HW-32 kenarlarıdır).
- Çıkış/oturum sonu: CleanExitAsync → RestoreFansToAutoAsync (`_handingBackFans`, StopAndWait(1 sn), kapı 1 sn, Auto); App.axaml.cs ProcessExit/UnhandledException/ShutdownRequested → RestoreFansToAutoBlocking; işçi ServeAndHandBackAsync :294-314 ve ReleaseManualFans :488-513; yardımcı ReleaseManualAsync/HandBackFansAsync. WMI yolu her zaman işçi üzerinden gider (HybridHardwareController.cs:241-260). Bulgu yok; süreç dışı kalmayan yollar HW-28.
- Bayat sıcaklığın fanı düşürmesi: döngü bayat/fallback okumayı hız hesabına sokmaz; UI kaynaklı yazmalarda okuma yoksa taban 0 °C'ye göre hesaplanır ve döngü bir adım içinde geri bırakır (:8381-8389). Bulgu yok (HW-29 ile ilişkili).
- WQL ve parametreler: tek sabit sorgu `SELECT * FROM meta_class WHERE __CLASS LIKE 'Acer%'` (AcerWmiExecutor.cs:1028); yöntem girdileri tamsayı ve sabit uzunluklu byte dizileri; sensör id'leri 0..255. Bulgu yok.
- Birimler: yüzde ↔ RPM ayrımı (DeriveRpm, DecodeFanPercent), pwm 0..255 dönüşümü, sysfs miliderece /1000 (LinuxHwmon.cs:161). Bulgu yok.
- MUX: işçi SetMuxMode :413-449 yalnız Optimus/DiscreteGpu, kayıt defteri `DgpuModeCapability > 0` ve bit maskesi zorunlu, yazılan `((ulong)MuxModeValue(mode) << 8) | MiscIndexMux` (:340-348); Enum.IsDefined doğrulaması (WmiWorkerValidation.cs:45); Linux "0"/"1". AC/oyun sırasında engel yok; değişiklik yeniden başlatmaya kadar hazırlanır, fan/termal açıdan güvenli; bulgu yok.
- Şarj sınırı: SetBatteryLimit `Enum.IsDefined`, sabit tampon `{mode,0,0,0}`, denetleyici geri okuması `observed == mode`, UI yeniden okuma (:5484-5513); enum Optimized80=0, Full=1, Adaptive=2. Bulgu yok.
- HID aydınlatma: Windows yazıcı uzunluğu `HidP_GetCaps.FeatureReportByteLength` (:318-319) ve < 11 ise yazmayı reddeder; kareler `EneKb5130Protocol.TryBuild` (sabit 11 byte, beyaz liste, kelepçeli parlaklık/hız/yön); yalnız `0x0CF2:0x5130` yazılır. Linux tanımlayıcısı VID/PID ve rapor tanımlayıcısında satıcı sayfası + Rapor Kimliği 0xA4 arar. Bulgu yok.
- Linux pwm kanalı/geri alma/hot-plug: LinuxCapabilityProbe.ResolveNodes `acer` adlı ilk hwmon aygıtının pwm1/pwm2/pwmN_enable düğümlerini kullanır; SetKernelFanModeAsync her başarısız yazmada yazdığı her enable düğümüne "2" yazar (:547-558), Auto "2" yazar. pwm1/pwm2 kanallarının CPU/GPU eşleşmesi çekirdek bilgisi (doğrulanamadı); pwm2 yoksa yalnız CPU fanı sürülür, GPU fanı donanım yazılımında Auto kalır (zararsız). Okuma her tick'te hwmon'u yeniden sayar; aygıt kaybolursa yazmalar reddedilir. Bulgu yok.
- Doğrudan WMI Custom yazması SetGamingFanBehavior(Custom) göndermeden SetGamingFanSpeed yazar; donanım yazılımının Custom davranış gerektirip gerektirmediği çalışma zamanı bilgisi. Her iki sonuç da güvenli (yok sayılır → Auto; uygulanır → Auto geri bırakması SetGamingFanBehavior(Auto, Auto)).

**Okunan dosyalar (tam, 70)**

NitroLite.Core: FanCurveLoop (191), FanCurve (265), ManualFanFloor (125), FanStallWatchdog (134), FanCurvePresets (93), ModePolicy (69), LightingLimits (31), LightingPolicy (290). Hardware/: BatteryChargeMode (26), CompatibilityReportUrl (190), DeviceCapabilities (29), DeviceIdentity (166), HardwareProbeResult (101), HardwareReportContext (52), ICareCenterTrust (28), IHardwareController (190), IHardwareSnapshotBackend (23), ILightingElevationControl (16), KeyboardCapability (134), LightingConfig (19), ModelProfile (188), PilotReport (29), ProfileCatalog (755), ProfileRoutes (59), RemoteProfiles (204), RuntimeSensorVerification (223), SensorPlausibility (73), UnsupportedMethodGate (111), UsbHidDevice (96), WindowsPowerMode (68). Hardware/Diagnostics/ (5 dosya). Hardware/Lighting/ (7 dosya). Hardware/OpenRgb/OpenRgbClient (458), OpenRgbProtocol (364). Hardware/Profiles/profile-flags.json, profiles.json. Hardware/Snapshot/ (6 dosya). Hardware/Verification/ControlVerdict, SessionVerification. Hardware/Wmi/AcerSensorIds (28), ReadBackPolicy (591), SensorDiscovery (69), WmiTransportUnavailableException (21).
NitroLite.Windows: Core/Hardware/Wmi/HybridHardwareController.cs (1529), WmiHardwareController.cs (1421), AcerWmiExecutor.cs (1427), AcerWmiProtocol.cs (708), AcerNativeProfiles.cs (106); Core/Hardware/Lighting/EneKb5130Writer.cs (131), HidLightingDevices.cs (454).
NitroLite.Linux: LinuxSysfsHardwareController.cs (1196), LinuxHidrawKeyboard.cs (219), LinuxHwmon.cs (197), LinuxCapabilityProbe.cs (338).
Kısmen: MainViewModel.cs (hedefli fan/mod/MUX/şarj/çıkış yolları), MainViewModel.Phase3.cs, App.axaml.cs (176-212, 316-452), WmiWorkerHost.cs (168-315), WmiWorkerServer.cs (278-525), AcerAgentClient.cs (1086-1125, 1150-1280, 1490-1523), AgentHardwareController.cs (236-357), LinuxHelperClient.cs (630-670), LinuxHelperServer.cs (400-444), GameProfileService.cs (640-815), WmiWorkerValidation.cs (ilk 60), Models.cs, AppLog.cs, LinuxHelperHost.cs (grep 50-51), IPlatformSetup.cs, IPlatformSnapshot.cs, LinuxCapabilities.cs, LinuxHardwareReport.cs, LinuxSelfTest.cs, AppHost.cs, MainViewModel.PlatformExtras.cs (grep).

### net — Ağ ve serileştirme

audit-net — ağ: güncelleyici, uzak profiller, tanılama istemcisi, destek bağlantıları (27 dosya, 4 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- Adresler: sabit adreslerin hepsi https (UpdateService.cs:96-98, RemoteProfiles.cs:47-48, HardwareDiagnosticClient.cs:58-59, SupportLinks.cs, IMemoryCleaner.cs:52,54). Tek http:// dizgileri XML ad alanları.
- Yönlendirmeler: güncelleyici ve uzak profil çekimi yönlendirmeleri elle izler (`AllowAutoRedirect = false`), her adımda şema ve tam ana makine yeniden denetlenir (UpdateService.cs:216-243, RemoteProfiles.cs:88-102). Tanılama POST'u yönlendirme izlemez (:249).
- TLS doğrulaması: üç istemcide açık. Tek özel geri çağırma CareCenterClient.cs:177 (döngü adresindeki wss ajanı için SHA-256 sabitlemesi, atlatma değil).
- Özet karşılaştırması: SHA-256 dosya açılmadan önce; Windows'ta doğrulama ve açma aynı tanıtıcıda (:603-608). Linux'ta root betiği kendi kopyasını kurulumdan önce yeniden doğrular (LinuxUpdateService.cs:100-109).
- Boyut ve süre sınırları: metadata 1 MiB ve 30 s; paket 1 GiB; arşiv girdisi 512 MiB; uzak tablo 512 KiB ve 15 s (RemoteProfiles.cs:51, 54).
- Arşiv açma: altı dosyalık izin listesi (:86), yol zaptı, beklenmeyen dosya paketin tamamını reddeder.
- Uzak tablo doğrulaması: `schemaVersion` 1 (ProfileCatalog.cs:330, 449-452), id ve model kodu desenleri, fan tavanı 1000..12000 RPM (:225-228), yöntem adları beyaz liste. Bozuk JSON reddedilir; yazım AtomicFile.WriteAllText (RemoteProfiles.cs:175).
- Tablonun donanıma etkisi: fan tavanları yalnız gösterimde (WmiHardwareController.cs:376, 451-452), güvenlik tabanları ve PWM aralığı sabit, `unsupportedMethods` yalnız bir denetimi kapatır. Güvensiz değer yazdıramaz; istisna SEC-32.
- Diğer ağ erişimi: yalnız döngü adresleri (OpenRGB 127.0.0.1:6742, Acer ajanı 127.0.0.1:46933, Care Center wss) ve kullanıcının açtığı tarayıcı bağlantıları.

**Okunan dosyalar (tam, 27)**

NitroLite.Core: UpdateService.cs (1297), IUpdateService.cs (156), SupportLinks.cs (28), AtomicFile.cs (162), BoundedTextFile.cs (49), AppPaths.cs (140); Hardware/: RemoteProfiles.cs (204), ProfileCatalog.cs (755), ModelProfile.cs (188), UnsupportedMethodGate.cs (111), ProfileRoutes.cs (59), RuntimeSensorVerification.cs (223), SensorPlausibility.cs (73), CompatibilityReportUrl.cs (190), Wmi/AcerSensorIds.cs (28), Snapshot/SnapshotRedaction.cs (51), Diagnostics/{HardwareDiagnosticClient (258), HardwareDiagnosticIdentity (37), HardwareDiagnosticReport (56), HardwareDiagnosticJsonContext (23), IHardwareDiagnosticSink (32)}.cs, OpenRgb/OpenRgbClient.cs (458). NitroLite.Windows: WindowsUpdateService.cs (115), Core/CareCenterClient.cs (273). NitroLite.Linux: LinuxUpdateService.cs (262). NitroLite.Desktop: AppHost.cs (1216), App.axaml.cs (593).
Kısmen: profiles.json (yapı), MainViewModel.Phase3.cs (1096-1106, 1618-1626, 1694-1708), MainViewModel.cs (8026-8034, 8140-8156, 8410-8426, 9222-9259), WmiHardwareController.cs (345-452), CapabilityProbe.cs (205-262), ReadBackPolicy.cs (185-215, 505-546), HybridHardwareController.cs (1255-1300), LinuxSysfsHardwareController.cs (grep), OpenRgbProtocol.cs (grep), LinuxCommand.cs (grep), ElevatedStartupService.cs (grep), SensorDiscovery.cs (grep), AppLog.cs (grep), README.md (42, 106), CHANGELOG.md (70-90), release.yml, ci.yml (grep), NitroLite.Tests (HygieneBatchTests, CapabilityProbeTests, RemoteProfilesTests, AuditG3SecurityTests, UpdateServiceTests, LinuxUpdateTests — ilgili bölümler).

### disc — Bilgi açığa vurma

audit-disc — bilgi sızıntısı (37 dosya baştan sona okundu, 4 bulgu; hepsi DÜŞÜK)

**Denetçinin sorulara yanıtları (kanıt)**

- Redaksiyon tek yerde, yazıcıda (AppLog.FormatLine). Rapor tarafında çağrı noktası bazlı: BuildMarkdown, LinuxHardwareReport.Redact, CompatibilityReportUrl.SanitizeReport, DiagnosticsBundle.Create (yalnızca ayarlar ve log). Kaçırılan: DATA-20.
- Log yeri: %LOCALAPPDATA%\NitroLite\nitrolite.log; Linux'ta klasör 0700, dosya 0600. Root yardımcı NITROLITE_DATA_DIR=/run/nitrolite-helper alıyor.
- Eşzamanlı yazma güvenli: nitrolite.log.lock FileShare.None ile açılıyor; kilit her ekleme ve rotasyon boyunca tutuluyor, rotasyon kilit altında.
- Büyüme sınırlı: 1 MB üzerinde nitrolite.log.old'a taşınıyor, tek önceki dosya, kuyruk 64 satır.
- Tanılama zip içeriği: Windows system.txt, hardware-report.txt, capabilities.json, nitrolite.log, nitrolite.log.old, settings.json; Linux system.txt, hardware-report.md, log, log.old, settings.json.
- GitHub bağlantısı: URL'ye title ve body (temizlenmiş Markdown raporu); Linux yakalama bağlantısında labels=linux ve zaman damgalı dosya adı.
- Çökme işleyicileri (App.axaml.cs:389-392, :417-418) yalnızca ex.ToString() yazıyor.
- Seri numarası, UUID, MAC, IP, ürün anahtarı hiçbir yerde okunmuyor; AESkey hiç açılmıyor.

**Kapsam**

Tam okunan 37 dosya: NitroLite.Core (AppLog, AppPaths, Redaction, BoundedTextFile, AtomicFile, IDiagnosticsService, StartupMode, HardwareProbeResult, HardwareReportContext, CompatibilityReportUrl, PilotReport, SnapshotRedaction, HardwareDiagnosticClient/Identity/Report, IHardwareDiagnosticSink, HardwareDiagnosticJsonContext), NitroLite.Windows (HardwareReport, SmbiosProbe, AcerRegistrySnapshot, ModeChangeSnapshot, ExternalModeObserver, NativeProfileLog, WmiWorkerHost, WmiWorkerLauncher, DiagnosticsBundle, ElevatedErrorLog, AgentCapabilityDump, WindowsDiagnosticsService, WindowsPlatformSnapshot), NitroLite.Linux (LinuxDiagnosticsService, LinuxHardwareReport), NitroLite.Desktop (App.axaml.cs, ClipboardService, MainViewModel.Phase3), NitroLite.Tests/AppLogContentionTests, wiki/Reporting-a-Bug.md.
Kısmen okunan: WmiWorkerServer.cs (84-245), WorkerPipe.cs (1-110), WmiWorkerClient.cs (118-135), CapabilityProbe.cs, AcerWmiProbe.cs, HardwareInfoService.cs, HidLightingDevices.cs, KeyboardLightingRouter.cs, ProfileCatalog.cs, HardwareSnapshot*.cs, GameProfileService.cs, Models.cs, LinuxPlatformSetup.cs, LinuxCaptureWriter.cs, LinuxHelperHost.cs, Program.cs, AppHost.cs, MainViewModel.cs (7290-7350, 7620-7730, 9980-10080), WindowsTelemetryFallbacks.cs, WindowsGameLibraryScanner.cs, packaging/linux/nitrolite-helper.service.in ve .socket.

### uleak1 — Yönetimsiz sızıntılar 1 (WMI, kayıt defteri, yoklama)

audit-uleak1 — yönetilmeyen nesne sızıntıları: WMI / kayıt defteri / yoklama (22 dosya, 1 bulgu)

Kapsamdaki 19 dosyanın tamamı baştan sona okundu; üç çağıran dosya da okundu. Tik başına ve saat başına kalıcı sızıntı: 0.

**Bulgu bulunmayan alanlar (kanıt)**

- Tik yolu, süreç içi (RefreshTelemetryAsync, MainViewModel.cs:8120-8125): GetNativeCpuFrequencyMhz AllocHGlobal (:339) / FreeHGlobal finally (:363); CpuTemperatureCelsius PDH sorgusu finally içinde kapatılıyor (WindowsTelemetryFallbacks.cs:126); GpuEngineSampler sorgu Dispose içinde kapatılıyor (:495, :570); ReadAdapterRoles her adaptör kolu finally içinde (:372).
- Tik yolu, yükseltilmiş işçi (AcerWmiExecutor): ReadTelemetry her tikte 5-7 InvokeGetter, giriş ve çıkış nesneleri using ile; EnsureGaming/EnsureBattery/EnsureApge bir kez çalışıyor, artıklar Dispose ediliyor (:993, :1050, :1104).
- BatteryWatchdogService: 30 saniyede bir WMI sorgusu (:238-273) ve yedi sorgu using ile; SystemEvents.PowerModeChanged yalnızca attachSystemEvents: true ile kuruluyor, üretim false veriyor (WindowsBatteryHealthService.cs:33).
- WMI satır döngüleri: 36 foreach döngüsü, hepsi kapatıyor. ManagementObjectSearcher.Get() sonucu using'siz çağrı yok. ManagementEventWatcher yok.
- Kayıt defteri: tüm OpenSubKey / OpenBaseKey / CreateSubKey sonuçları using ile (DebloatService.cs:214, :329, :1345, :1360; SystemToolsService.cs:336, :352, :844, :869, :1144; DiagnosticsBundle.cs:295-298; ModeChangeSnapshot.cs:67-70; AcerRegistrySnapshot.cs:84-85, :138).
- Ham IntPtr / SafeHandle: StorageTemperatureIoctl SafeFileHandle using (:84); SessionLogonTime WTSFreeMemory finally (:76); DebloatService.QueryServiceStatusDirect SC kolları iç içe finally (:373, :378).
- Process nesneleri: using ile ya da bilerek saklanıyor (DebloatService.cs:959-960, SystemToolsService.cs:1286-1312).

**Okunan dosyalar (tam)**

NitroLite.Windows/Core: HardwareMonitorService.cs (698), WindowsTelemetryFallbacks.cs (682), BatteryWatchdogService.cs (558), Hardware/AcerWmiProbe.cs (396), Hardware/SmbiosProbe.cs (124), Hardware/Wmi/AcerWmiExecutor.cs (1427), HardwareInfoService.cs (180), ScreenBrightnessService.cs (70), StorageHealthService.cs (584), StorageTemperatureIoctl.cs (169), Hardware/WindowsPowerModeService.cs (80), Hardware/AcerRegistrySnapshot.cs (149), DebloatService.cs (1595), SystemToolsService.cs (1327), DiagnosticsBundle.cs (341), Hardware/Wmi/ModeChangeSnapshot.cs (205).
NitroLite.Windows: WindowsMachineModel.cs (40), WindowsPowerStatus.cs (64), Core/SessionLogonTime.cs (79), WindowsHardwareMonitor.cs (175), WindowsBatteryHealthService.cs (92), WindowsStorageHealthService.cs (48).
Kısmen: SchoolModeService.cs (576-600, 612-618, 722-740), MainViewModel.cs (8040-8150), MainViewModel.Phase3.cs (1300-1345), CapabilityProbe.cs (1-80).

### uleak2 — Yönetimsiz sızıntılar 2 (IntPtr, SafeHandle, IPC tamponları)

audit-uleak2 — yönetilmeyen sızıntılar: yerel tanıtıcılar / HID / ham giriş / boru tamponları (25 dosya, 1 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- Tanıtıcılar ve yerel bellek (AllocHGlobal, SafeFileHandle, OpenProcess, CreateEvent, SetupDiGetClassDevs) normal, istisna ve erken dönüş yollarında serbest: WindowsNitroKeyListener.cs (ReadReport, RawInputWindow.Run, Dispose), WindowsProcessScanner.cs (TryGetImagePath), AtkMouseService.cs (SendAndReceivePacket, WriteAndReadPacket), CpuPowerService.cs (TryGetActiveScheme, LocalFree), MemoryCleanerService.cs (ReadMemoryLists), UsbHidInventory.cs, HidSnapshotSource.cs, HidLightingDevices.cs, WorkerPipe.cs (belirteç).
- Ham giriş: GetRawInputData önce boyut soruyor, `size <= 4096` sınırıyla kopyalıyor; RawInputFits ile boyut denetimi; pencere sınıfı örnek başına, ileti döngüsü çıkışında kayıttan kaldırılıyor.
- HID ve ioctl tamponları: ATK yanıtında `readBytes == REPORT_LEN_ATK_COL05`; HidD_GetFeature/SetFeature boyutları cihazın bildirdiği rapor uzunluğundan, ushort ile sınırlı; HidLightingDevices yalnız karar verilen arayüze yazma tanıtıcısı açıyor, eski tanıtıcı Dispose ediliyor.
- Zamanlayıcılar, kancalar, simgeler: SetWindowsHookEx kullanılmıyor; NitroSenseWatcher zamanlayıcısı kilit altında, Stop içinde atılıyor; MainWindow üç DispatcherTimer, Closed içinde temizlik; TrayIconHost simgesi bir kez.
- Süreç nesneleri: GetProcesses/GetProcessesByName ve powercfg süreçleri using ile; askıda süreç `_hangingProcess` ile kapatılıyor.
- IPC: kare uzunluğu 1 MB ile sınırlı; ConnectAsync her başarısızlık yolunda boruyu kapatıyor; ParentWatchdog süreç tanıtıcısını ve belirtecini kapatıyor.
- Linux: RealEvdevDevice.Open başarısızlıkta akışı kapatıyor; üç ioctl tamponu finally içinde; LinuxHidrawKeyboardWriter.TryWrite tanıtıcıyı finally içinde; rapor tanımlayıcı ayrıştırıcı indeksleri sınırlı; LinuxNitroKeyListener.EnsureProbed tutulmayan cihazları kapatıyor.
- Bulgu yazılmayan şüpheler: HidD_GetAttributes'ta Size alanı ayarlanmıyor (eski HW-15, sürüyor); WM_INPUT için DefWindowProc çağrılmıyor (doğrulanamadı).

**Okunan dosyalar (tam, 25)**

NitroLite.Windows: WindowsNitroKeyListener.cs (1177), NitroSenseWatcher.cs (684), WindowsProcessScanner.cs (256), Core/AtkMouseService.cs (509), Core/CpuPowerService.cs (736), Core/DisplayRefreshRateService.cs (329), Core/MemoryCleanerService.cs (504), Core/Hardware/UsbHidInventory.cs (302), Core/Hardware/Snapshot/HidSnapshotSource.cs (265), Core/Hardware/Lighting/HidLightingDevices.cs (454), Core/Hardware/Lighting/EneKb5130Writer.cs (131), Core/Hardware/Wmi/WorkerPipe.cs (172), WmiWorkerClient.cs (232), WmiWorkerServer.cs (640), WmiWorkerHost.cs (315), WmiWorkerLauncher.cs (286), WmiWorkerProtocol.cs (474).
NitroLite.Linux: Evdev.cs (336), LinuxHelperHost.cs (188), LinuxHidrawKeyboard.cs (219), LinuxNitroKeyListener.cs (297).
NitroLite.Desktop: Views/MainWindow.axaml.cs (910), Views/OsdOverlayWindow.axaml.cs (164), TrayIconHost.cs (285), NitroKeyListenerSwitch.cs (58).
Kısmen: App.axaml.cs (95-155, 225-285, 440-470, 545-593), WmiHardwareController.cs (125-245, 1222-1307), docs/NitroSense-REA-12-AN16-61-opmode-cercevesi.md (ilk 50), GameProfileService.cs / SchoolModeService.cs / MainViewModel.cs (yalnız QueryBoostModeExact grep).

### mleak — Yönetilen sızıntılar

audit-mleak — yönetilen sızıntılar: MainViewModel 1–3900, AppHost, App, TrayIconHost, pencereler, kontroller (17 dosya, 1 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- MainViewModel.cs 1–3900: `+=` aboneliği yok. MainViewModel tek kez oluşturulur (AppHost.cs:132). SettingsSaveRoute.Register tek slotlu statik işaret, Dispose içinde null (MainViewModel.cs:11630). _telemetryHistory 60 saniyelik ChartWindow'a kırpılır, _modeMarks 64, dört SparklineHistory halka tamponu kapasite 60. Altı Debouncer (797–815) her Run'da tek CTS, Dispose içinde atılır (11642–11655). _writeGate kasten atılmaz; WriteReactiveLightingAsync geçidi finally'de bırakır (3772/3814). Bitmap/render hedefi yok.
- AppHost.cs: linuxController.CapabilitiesChanged += / -= (1194). Dispose sırası: ViewModel, _nitroSense, _nitroKey, _batteryHealth, _schoolMode, _cpuBoost, _monitor, _hardware (1199–1214). ExternalModeObserver, hybrid.Dispose() → ModeObserver?.Dispose() ile serbest. Process.Start sonuçları using ile.
- App.axaml.cs: ProcessExit, UnhandledException, Dispatcher.UIThread.UnhandledException, SystemEvents.PowerModeChanged, ViewModel.PropertyChanged, NitroSenseActivated, NitroKeyPressed abonelikleri DisposeHost içinde kaldırılır (537–592). _recentUiExceptions 60 saniyeye kırpılır. Yalnız statik `SingleInstance.ActivationRequested += ...` kalmaz (bellek tutmaz, bulgu değil).
- TrayIconHost.cs: tek TrayIcon, tek WindowIcon, PropertyChanged Dispose içinde kaldırılır, Icon.Dispose(); DisposeHost ikonu TrayIcon.GetIcons listesinden çıkarır.
- MainWindow.axaml.cs: üç DispatcherTimer Closed içinde durdurulur; abonelikler kaldırılır; InitializeOnceAsync OneShotGate ile tek seferlik; _pages en fazla beş sayfa önbelleğe alır.
- OsdOverlayWindow / LightingView: kod arkasında abonelik yok; OSD penceresi etkin dönem başına bir kez.
- Controls (FanCurvePreview, NitroSlider, SparklineChart, TelemetryChart, WearTrendChart): çizim başına ayrımlar GC dönüşümü; SparklineChart/TelemetryChart nokta tamponlarını yeniden kullanır.
- Mvvm/ObservableObject: bulgu yok.
- NitroSenseWatcher.cs: System.Threading.Timer Start içinde kilit altında oluşturulur (218), Stop içinde değiştirilir/atılır; Process using içinde; CloseFor döngü bayrağı finally içinde sıfırlanır.
- ExternalModeObserver.cs: PeriodicTimer using içinde. _stop CTS (35) yalnız iptal edilir, atılmaz (tek zamanlayıcısız CTS, bulgu sayılmadı).
- BatteryWatchdogService.cs: PowerModeChanged aboneliği Dispose içinde kaldırılır (550), _cts ve _timer atılır (552–554); üretimde attachSystemEvents: false.

**Okunan dosyalar (tam, 17)**

NitroLite.Desktop: ViewModels/MainViewModel.cs (1–3900), AppHost.cs (1216), App.axaml.cs (593), TrayIconHost.cs (285), Views/MainWindow.axaml.cs (910), Views/OsdOverlayWindow.axaml.cs (164), Views/LightingView.axaml.cs (167), Controls/FanCurvePreview.cs (268), Controls/NitroSlider.cs (114), Controls/SparklineChart.cs (209), Controls/TelemetryChart.cs (250), Controls/WearTrendChart.cs (194), Mvvm/ObservableObject.cs (108). NitroLite.Windows: NitroSenseWatcher.cs (684), Core/Hardware/Wmi/ExternalModeObserver.cs (160), Core/BatteryWatchdogService.cs (558). NitroLite.Core: SettingsSaveRoute.cs (26).
Kısmen: MainViewModel.cs (3901–4200, 11513–11662), Program.cs (~215–262, 330–352, 418–440), LinuxHelperClient.cs (33, 77-78, 96-102, 459-533, 575-585, 612-632), LinuxSysfsHardwareController.cs (1180-1189), LinuxSelfTest.cs (28-45), WindowsBatteryHealthService.cs, HybridHardwareController.cs, AcerAgentClient.cs, WmiWorkerClient.cs, ColorPickerDialog/ConfirmDialog/OnboardingOverlay, DesktopThemeManager.cs, SparklineHistory.cs, SessionVerification.cs, AppLog.cs, Models.cs, HardwareMonitorService.cs, WindowsHardwareMonitor.cs, AtkMouseProfileService.cs, WindowsNitroKeyListener.cs (grep).

### race — Eşzamanlılık

audit-race — yarışlar: MainViewModel 3901–7800, Phase3, kapılar, döngüler (15 dosya, 3 bulgu; hepsi DÜŞÜK)

**Bulgu bulunmayan alanlar (kanıt)**

- Pipe istemcisi: `WmiWorkerClient.SendAsync` tek `_exchange` semaforuyla istek-yanıtı bölünmez kılar; zaman aşımında pipe'ı kapatır (WmiWorkerClient.cs:201-212). Tek çağıran `WmiHardwareController.SendAsync` (1245) token geçirmez.
- HardwareMonitorService: örnek durumu yalnız UI zincirinden erişilir (`_refreshing` kilidiyle, MainViewModel.cs:8120/8125); Dispose sonrası `if (_disposed) return;`.
- FanCurveLoop: `_stepGate` adımları serileştirir, `Stop()` ObjectDisposedException'ı yakalar, `Dispose()` 2 saniyeyle sınırlı StopAndWait; kuyruktaki adım `_handingBackFans` bayrağıyla (10886-10888) yazmaz.
- async void işleyiciler: TrayIconHost `RunMenuActionAsync` (try/catch), LightingView dört işleyici try/catch'li, MainWindow `_timer.Tick` → `TickSafelyAsync`, `Opened` → `InitializeOnceAsync` tek seferlik kapı.
- Yazma yeniden girişi: tüm donanım yazmaları `_writeGate` içinden (RunWriteAsync, RunQuietWriteAsync, WriteLightingConfigAsync, WriteFanPercentAsync, RewriteServiceFanModeAsync, HandBackOnLostTemperatureAsync, SetSchoolModeAsync, ReassertKeyboardLightingGatedAsync); aydınlatma `_lightingGeneration` + `stillWanted`; oyun yoklaması `GameProfileService._gate`; kilit sırası hep VM kapısı → servis kapısı.
- Ayarlar yedeği: `BlockSettingsSavesAfterRestore()` (Phase3.cs:1844); `SettingsModeRouteStore` kopyala-üzerine-yaz (ModeRoute.cs:86-91); `AtomicFile.WriteAllText` GUID'li geçici dosya. `RestoreFansToAutoAsync` içindeki `SaveSettings()` (10934) havuzdan çalışır (bulgu sayılmadı, etki düşük).
- TrayIconHost.OnViewModelPropertyChanged: `Labels` dalı CheckAccess içermiyor ama Labels yalnız UI iş parçacığında atanır (MainViewModel.cs:7322).

**Okunan dosyalar (tam, 15)**

NitroLite.Desktop: ViewModels/MainViewModel.cs (3901–7810), ViewModels/MainViewModel.Phase3.cs (1996), Mvvm/ObservableObject.cs (108), TrayIconHost.cs (285), Views/LightingView.axaml.cs (167), Views/MainWindow.axaml.cs (910), CliTaskRunner.cs (471). NitroLite.Core: FanCurveLoop.cs (191), SettingsManager.cs (239), SettingsSaveRoute.cs (26), ManualFanFloor.cs (125). NitroLite.Windows: Core/HardwareMonitorService.cs (698), Core/Hardware/Wmi/WmiWorkerClient.cs (232), Core/Hardware/Wmi/WorkerPipe.cs (172), WindowsHardwareMonitor.cs (175).
Kısmen: MainViewModel.cs (715-1115, 2935-3115, 7810-8620, 8700-8790, 9095-10380, 10690-11040, 11395-11662), GameProfileService.cs (120-420), FanCurve.cs (198-265), Program.cs (85-160, 195-260, 405-430), App.axaml.cs (325-360, 383-440), AppHost.cs (374-378, 915-935), AtomicFile.cs (1-140), ModeRoute.cs (70-100), WmiHardwareController.cs (1215-1300).

### data — Atomik yazma ve veri bütünlüğü

audit-data — kalıcı veri bütünlüğü: her yazma noktası (64 dosya, 3 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- AtomicFile: aynı klasörde geçici dosya, `FileOptions.WriteThrough` + `Flush(true)`, sonra taşıma; yedek taşıması önce yapıldığı için iki taşıma arasındaki pencerede önceki içerik `.bak` altında okunabilir; SettingsManager birincil → .bak → eski → varsayılan sırasıyla okur; boş/kısmi/bozuk ayar dosyası çökmeye yol açmaz (`PrimaryCorrupt`).
- RGB profilleri bozuk dosyayı `.bad-<zaman damgası>` adına taşır (RgbProfileService.cs:319-337); okul modu okunamayan kaydı silmez (SchoolModeService.cs:449-474); ActiveRgbStateStore, BatteryWearHistory (en fazla 15 günde bir yazar), ProfileCatalog/RemoteProfiles, oyun profilleri, SystemToolsService (`repair_backup.json`, `optimize_backup.json` değişiklikten önce yazılır, yazılamazsa işlem başlamaz) ve DebloatService kayıtları korunaklı.
- Sayı biçimi: tüm kalıcı veriler System.Text.Json ile kültürden bağımsız; kültür uyuşmazlığı yok.
- Güncelleyici sırası: doğrulama özel kopya üzerinden, kurulum iki aşalı, yarım kalmada sonraki açılışta kurtarma ya da geri alma.
- Linux: AtomicFile dosyaları 0600, veri klasörü 0700 (AppPaths.cs:66, AtomicFile.cs:155); sysfs yazıları kalıcı veri değil; `LinuxRunAtStartupService.cs:82-83` sabit `.tmp` adı tek örnek kilidi nedeniyle çakışmaz.
- Tek örnek kilidi, ElevatedStartupService geçici XML'i (CreateNew, açık tutulur, finally'de silinir), Windows tanı paketi, MemoryCleanerService, CapabilityProbe: bulgu yok.
- Yazma sıklığı: fan eğrisi ve ışık değişiklikleri debounce'lu, telemetri tiki başına ayar kaydı ya da log satırı yok; pil geçmişi 15 günde bir. Disk aşınması bulgusu yok.

**Okunan dosyalar (tam, 64)**

NitroLite.Core: AtomicFile (162), SettingsManager (239), AppPaths (140), JsonDefaults (17), SettingsSaveRoute (26), BoundedTextFile (49), AppLog (236), ActiveRgbStateStore (81), RgbProfileService (360), SchoolModeService (856), GameProfileService (897), BatteryWearHistory (343), BackupService (389), CliCommands (199), Models (949), ThemeCatalog (158); Hardware/ProfileCatalog (755), Hardware/RemoteProfiles (204); UpdateService (1297).
NitroLite.Desktop: Program (526), SingleInstanceGuard (729), AppHost (1216), CliTaskRunner (471), UdevGuide (93), ViewModels/MainViewModel.Phase3 (1996), ViewModels/MainViewModel.PlatformExtras (417), ViewModels/SparklineHistory (70), App.axaml (593).
NitroLite.Linux: LinuxCaptureWriter (347), LinuxDiagnosticsService (181), LinuxRunAtStartupService (134), LinuxUpdateService (262), LinuxBatteryHealthService (227), LinuxPlatformSetup (380), Evdev (336), LinuxHelperHost (188), LinuxHelperPolicy (140), LinuxHelperServer (624), LinuxHelperClient (674), Sysfs/RealSysfsFileSystem (183), Sysfs/SysfsBinary (53), LinuxPaths (132).
NitroLite.Windows: Core/DiagnosticsBundle (341), Core/ElevatedErrorLog (49), Core/ElevatedStartupService (609), Core/CareCenterClient (273), Core/DebloatService (1595), Core/SystemToolsService (1327), Core/MemoryCleanerService (504), Core/Hardware/Wmi/ModeChangeSnapshot (205), Core/Hardware/Wmi/NativeProfileLog (107), Core/Hardware/Wmi/WmiWorkerHost (315), Core/Hardware/Wmi/WmiWorkerLauncher (286), Core/Hardware/Wmi/ModeRoute (96), Core/Hardware/CapabilityProbe (486), Core/Hardware/CapabilityRescan (23), Core/BatteryWatchdogService (558); WindowsBatteryHealthService (92), WindowsUpdateService (115), WindowsRunAtStartupService (33), ElevatedAutoStartService (74), WindowsDiagnosticsService (46), WindowsSystemToolsService (45), WindowsDebloatService (133).
Kısmen: MainViewModel.cs (1310-1330, 1370-1382, 2078-2096, 7000-7075, 7836-7916, 8828-8848, 8996-9080, 9585-9700, 10770-10860, 10905-10940, 11426-11662), WorkerPipe.cs (10-16), HybridHardwareController.cs / WmiWorkerServer.cs / LinuxPowerServices.cs / IBatteryHealthService.cs / ShellLabels.cs / WindowsDirectWmiControl.cs (grep), packaging/README.md, packaging/scoop/nitrolite.json, wiki/Command-Line.md, wiki/Installing-on-Windows.md (`--uninstall-cleanup` satırları).

### poll — Sorgulama maliyeti

audit-poll — yoklama maliyeti: MainViewModel 7801–11662, izleyiciler, taramacılar, Linux döngüleri (17 dosya, 9 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- Uyku/resume sonrası tik patlaması yok: DispatcherTimer, System.Threading.Timer ve üç PeriodicTimer (pil watchdog 3 s, FanCurveLoop 1,5 s, ExternalModeObserver 5 s) kaçan tiki telafi etmez; IsFanReadingStale ve OnSystemResumedAsync boşluğu ele alır.
- FanCurveLoop yalnız Custom kipte çalışır; hedef değişmedikçe yazmaz.
- ExternalModeObserver 5 s, yalnız klavye denetçili modellerde, oturum başına en çok 10 blok.
- Pil watchdog 3 s durumu GetSystemPowerStatus (mikrosaniyeler); yavaş pil okuması 300 s'de bir; `_batteryBusy` üst üste binmeyi engeller.
- Grafik, OSD, reaktif aydınlatma kapılı. Atanan aralıkta tik başına MUX ya da kayıt defteri okuması yok. WindowsGameLibraryScanner yalnız kullanıcı komutuna bağlı. CpuPowerService powercfg geri dönüşü 60 s önbellekli (PowerCfgCacheTtl).
- Linux telemetri okumaları çekirdek sözde dosyaları (birkaç KB); `/proc/cpuinfo` bir kez. Linux yardımcı döngüleri olay temelli ve sınırlı. Windows'ta tik başına disk okuması yok.

**Okunan dosyalar (tam, 17)**

NitroLite.Desktop/ViewModels/MainViewModel.cs (7801–11662); NitroLite.Windows/Core: HardwareMonitorService.cs (698), WindowsTelemetryFallbacks.cs (682), BatteryWatchdogService.cs (558), CpuPowerService.cs (736); Hardware/Wmi/ExternalModeObserver.cs (160); NitroLite.Windows: WindowsProcessScanner.cs (256), WindowsGameLibraryScanner.cs (318), NitroSenseWatcher.cs (684), WindowsPowerStatus.cs (64), WindowsHardwareMonitor.cs (175); NitroLite.Core: FanCurveLoop.cs (191); NitroLite.Linux: LinuxNitroKeyListener.cs (297), Evdev.cs (336), LinuxHardwareMonitor.cs (296), LinuxNvidiaGpu.cs (176), LinuxProcessScanner.cs (113).
Kısmen: MainViewModel.cs (atanan aralık dışı: 1154-1167, 1855-1871, 2364-2390, 2696-2770, 2978-2988, 3646-3740, 5988-6010, 6308-6358, 6940-6984, 7281-7300), MainViewModel.Phase3.cs (570-645, 1060-1260), MainWindow.axaml.cs (37-185, 677-845), AppHost.cs (105-130, 455-470, 941-958), App.axaml.cs (100-136, 232-266, 436-465), GameProfileService.cs (255-385, 425-545), IProcessScanner.cs (60-90), Models.cs (grep), WindowsBatteryHealthService.cs (26-92), WindowsNitroKeyListener.cs (411-510), LinuxHelperClient.cs (170-325, 430-580), LinuxHelperServer.cs (220-372, 595-624), LinuxCommand.cs (grep), NitroKeyTests.cs (426-545), PerformanceAndHardeningTests.cs (401-474).

### build — Derleme sertleştirme ve Linux paketleme

audit-build — derleme/yapılandırma, Linux paketleme, DllImport taraması (62 dosya, 6 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- Proje ayarları: TreatWarningsAsErrors ve Nullable açık; unsafe, stackalloc, fixed yok. CheckForOverflowUnderflow kapalı ama ikili ayrıştırıcılar açık sınırlar kullanıyor. NoWarn yalnız belgelenmiş stil kuralları; Windows ve Linux içinde CA1305 de bastırılmış (somut kültür hatası yok). TrimMode=partial uygulama derlemelerine dokunmuyor.
- Manifest: asInvoker, uiAccess="false", PerMonitorV2; bulgu yok.
- Linux yardımcı yetkilendirmesi ve paketleme: SO_PEERCRED ile alınan pid ve başlangıç zamanı üzerinden /usr/bin/pkcheck, erişim yalnız etkin yerel oturuma açık. Yol listesi ve değer doğrulayıcıları yerinde. install.sh ve uninstall.sh içinde bulgu yok.
- DllImport taraması: dört üretim projesindeki 27 dosyanın tamamı okundu, bellek güvenliği kusuru yok. Yapı boyutları yerel tanımlarla eşleşiyor: RAWINPUT başlığı 24, RAWKEYBOARD 16, RID_DEVICE_INFO 32, WNDCLASSEXW 80, DISPLAYCONFIG_PATH_INFO 72, DEVMODEW 220, DISPLAY_DEVICEW 840, WTSINFOW 216. Raw input ayrıştırıcısı her uzunluğu denetliyor (size > 4096, sizeHid > 256, count > 16, dataStart + length > size). ProcessRunner.ResolveExecutable ve WindowsPaths yalın araç adlarını System32'ye çözüyor. NVML çözümleyicisi System32 ve Program Files\NVIDIA Corporation\NVSMI dışını yüklemiyor.
- Bulgu sayılmayan gözlemler: PDH termal bölge döngüsü count'ı kısarak kullanmıyor (eski HW-22, sürüyor; gerçekçi tetikleyici görülmedi). SP_DEVICE_INTERFACE_DETAIL_DATA_W için 8 baytlık cbSize, D3DKMTEnumAdapters2 boyut soran çağrısının durum kodu ve PowerReadFriendlyName davranışı doğrulanamadı.

**Okunan dosyalar (tam, 62)**

NitroLite.sln (90), Directory.Build.props (56), global.json (7), beş csproj (Core 44, Windows 62, Linux 34, Desktop 135, Tests 36), NitroLite.Desktop/app.manifest (24), Program.cs (526), Views/MainWindow.axaml.cs (910). NitroLite.Core: AppLog.cs (236), AppPaths.cs (140). NitroLite.Windows: Core/{AtkMouseService (509), BatteryWatchdogService (558), CpuPowerService (736), DebloatService (1595), DirectoryTrust (285), DisplayRefreshRateService (329), ElevatedStartupService (609), HardwareMonitorService (698), MemoryCleanerService (504), ProcessRunner (139), SessionLogonTime (79), StorageTemperatureIoctl (169), WindowsPaths (23), WindowsTelemetryFallbacks (682)}.cs; Core/Hardware/Lighting/{EneKb5130Writer (131), HidLightingDevices (454)}.cs; Core/Hardware/Snapshot/HidSnapshotSource.cs (265); Core/Hardware/UsbHidInventory.cs (302); Core/Hardware/WindowsPowerModeService.cs (80); Core/Hardware/Wmi/{WmiWorkerClient (232), WmiWorkerHost (315), WmiWorkerLauncher (286), WmiWorkerServer (640), WorkerPipe (172)}.cs; NitroSenseWatcher.cs (684), WindowsNitroKeyListener.cs (1177), WindowsPowerStatus.cs (64), WindowsProcessScanner.cs (256). NitroLite.Linux: Evdev (336), LinuxHelperHost (188), LinuxHelperPolicy (140), LinuxHelperServer (624), LinuxHidrawKeyboard (219). packaging/linux (13 dosya), packaging/README.md (104), packaging/scoop/nitrolite.json (36), scripts/publish-release.ps1 (326).
Kısmen: release.yml ve ci.yml (dotnet publish satırları), CHANGELOG.md, BUG_AUDIT.md, SystemToolsService.cs (Process.Start satırları :900, :1279).

### tests — Test tasarımı

audit-tests — test kapsamı: koruma → test eşlemesi (43 dosya tam, ~35 kısmen; 16 bulgu)

Not: koşucu yükseltilmediği için `WorkerPipe.cs:59` `if (!TryEnablePrivilege("SeSecurityPrivilege")) return null;` her zaman düşme dalını döndürür; üretim SDDL'i hiçbir testte çalışmaz.
Paralel test sınıfları riski gerçek değil: `NitroLite.Tests/RemainingFindingsRegressionTests.cs:6` `[assembly: CollectionBehavior(DisableTestParallelization = true)]`. CI testi yalnızca `windows-latest` üzerinde (.github/workflows/ci.yml:22,54; release.yml:26,85).

**Davranış → test eşlemesi (korunan alanlar, bulgu yok)**

- Pipe istemci PID kontrolü: `WmiWorkerTests.Pipe_ClientThatIsNotTheParent_IsRefusedAndTheWorkerKeepsListening` (:438), `Pipe_ClientThatIsTheParent_IsAccepted` (:417).
- Komut beyaz listesi, çerçeve sınırı: `WmiWorkerProtocolTests.ALengthPrefixOutsideTheCapIsRefusedWithoutAllocatingIt` (:181), `AFRameThatIsNotJsonReadsAsMalformedRatherThanClosed` (:158), `ATruncatedPayloadReadsAsClosed` (:172); `WmiWorkerTests.Framing_RejectsAnOversizedLengthHeader` (:307), `Pipe_UnknownCommand_IsRejectedWithoutReachingTheExecutor` (:506), `Pipe_FanPercentBelowTheFloor_IsRejectedBeforeWmi` (:518); `HalStep8Tests.Dispatch_RetiredCommands13And14_AreAnsweredAsUnknown` (:461).
- Yükseltilmiş başlatmadan önce klasör güveni: `SecurityHardeningTests.Launcher_RefusesAnExecutableInAFolderAnyAccountCanWrite` (:308), `Launcher_LogsARefusedLocationOnceAndDoesNotRecheckItEveryTick` (:435), `IsExecutableTrusted_*` (:350, :380, :404), `AuditG3SecurityTests` (:45-78).
- `Process.Start` argüman tıraklama: `HalStep6Tests.TaskXml_QuotesTheExecutableAndCarriesTheArguments` (:83), `TaskXml_DoesNotDoubleQuoteAnAlreadyQuotedPath` (:93), `AuditG3SecurityTests.PsQuote_*` (:279, :298), `LinuxRunAtStartupTests.Exec_IsQuotedPerTheDesktopEntrySpec` (:65).
- Güncelleme özeti/geri alma: `UpdateServiceTests.VerifyDigest_RejectsAWrongOrMissingHash` (:142), `ParseRelease_SameOrOlderVersion_IsIgnored` (:60); `AuditG3SecurityTests.TryExtractVerifiedToStaging_AWrongDigestExtractsNothing` (:141), `InstallFromStaging_RefusesAStagedFileThatChangedAfterItWasVerified` (:173); `LeakAndIntegrityTests.UpdateNow_WithNoPublishedDigest_DoesNotInstallAnUnverifiableFile` (:552). Zip beyaz listesi: `FilesystemUpdaterScenarios.TraversalEntry_IsRefused` (:78).
- Uzak profil doğrulaması: `RemoteProfilesTests.AProfileWithASensorIdOffTheFirmwareEnumIsRejected` (:82), `ARejectedDownloadLeavesThePreviousTableUntouched` (:172); `ThermalSafetyAuditTests.RemoteProfile_VerifiedTrue_IsIgnored` (:233); `CapabilityProbeTests.UserProfileWithAnOutOfRangeFanCeilingIsRejected` (:306).
- Isıl tabanlar: `FanCurveTests.TheSafetyFloorRisesWithTheTemperature` (:76), `PercentAtRaisesAQuietCurveToTheSafetyFloorWhenTheMachineIsHot` (:66); `FanSafetyTests.TheManualSliderIsRaisedToTheThermalFloor` (:41), `ZeroIsAcceptedAsAReleaseAndRejectedAsASpeed` (:219), `TheFanLoopKeepsSteppingAfterAStepThrows` (:128); `CliCommandsTests.AFanPercentageOutsideTheRangeTheServiceAccepts_IsRejected` (:108); `ChaosAndConcurrencyTests.AnImpossibleCustomFanPercentIsClampedRatherThanKept` (:482), `TheFanLoopNeverRunsTwoStepsAtOnceEvenWhenAStepOutlastsTheInterval` (:37).
- Çıkış/çökme/uyku: `FanSafetyTests.CleanExitHandsTheFansBackBeforeItSavesTheSettings` (:413), `ARefusedHandbackLeavesTheCurveArmedOnDisk` (:436), `NoFixedSpeedIsWrittenAfterTheHandback` (:579); `CleanupBTests.WorkerHost_TheWindowDiesWithAFixedSpeed_FansGoBackToAuto` (:845); `CleanupA1Tests.AResumeMakesTheNextStepWriteTheSameSpeedAgain` (:310), `ASleepDoesNotHandTheFansBackOverAnOldReading` (:338).
- Atomik yazma: `AuditRemediationTests.SettingsManager_SaveAtomic_ReplacesFileWithoutCorruption` (:261), `SettingsManager_LoadWithFallback_RecoversFromCorruptedSettings` (:296); `Fuzzing/FuzzInvariantTests.AtomicFileNeverLeavesAHalfWrittenFileOrATempFile` (:76); `LeakAndIntegrityTests.RgbProfileService_WithACorruptFile_QuarantinesItAndKeepsTheFactoryPresets` (:228); `FilesystemUpdaterScenarios.RestoreOfATruncatedBackup_LeavesTheLiveSettingsAlone` (:220).
- Redaksiyon: `CleanupCRedactionTests`, `HardwareSnapshotTests.NoIdentifierSurvivesTheCaptureOrTheDiff` (:180), `AppLogContentionTests.RedactionAndTheLineFormat_AreUnchanged` (:93), `ModeRouteDiscoveryTests.TheAesKey_IsNeverListedWithItsValue` (:653).
- Eşzamanlı yazım: Agent `HardwareAbstractionTests.Controller_SerialisesConcurrentWrites` (:209); Linux `ChaosAndConcurrencyTests.HundredsOfConcurrentModeFanAndLightingCommandsDoNotDeadlock` (:181), `HygieneBatchTests.CoolBoostWrite_WaitsBehindAWriteThatHoldsTheGate` (:335).
- Sorgulama: `TickScheduleTests` (:45, :63), `FanSafetyTests.TheFanLoopRunsFasterThanTheTrayTelemetryRate` (:119).

**Okunan dosyalar**

Tam (43): NitroLite.Tests/{NitroLite.Tests.csproj, Program.cs, TestDataIsolation.cs, LiveSystemFactAttribute.cs, ReleasePackageFactAttribute.cs, StaTestRunner.cs, WmiWorkerTests.cs, WmiWorkerProtocolTests.cs, CleanupBTests.cs, SecurityHardeningTests.cs, AuditG3SecurityTests.cs, UpdateServiceTests.cs, Scenarios/FilesystemUpdaterScenarios.cs, Scenarios/CultureAndInstanceScenarios.cs, RemoteProfilesTests.cs, FanCurveTests.cs, FanSafetyTests.cs, ThermalSafetyAuditTests.cs, LeakAndIntegrityTests.cs, ChaosAndConcurrencyTests.cs, CleanupCRedactionTests.cs, AppLogContentionTests.cs, CliCommandsTests.cs, TickScheduleTests.cs, MemoryCleanerToolTests.cs, AutoStartRefusalTests.cs}; NitroLite.Windows/Core/Hardware/Wmi/{WmiWorkerServer.cs, WorkerPipe.cs, WmiWorkerProtocol.cs, WmiWorkerHost.cs}; NitroLite.Windows/Core/{StartupMode.cs, DirectoryTrust.cs, ElevatedStartupService.cs, Hardware/Wmi/WmiWorkerLauncher.cs, ProcessStartInfoExtensions.cs, ProcessRunner.cs}; NitroLite.Windows/WindowsUpdateService.cs; NitroLite.Core/UpdateService.cs; NitroLite.Core/Hardware/RemoteProfiles.cs; NitroLite.Desktop/SingleInstanceGuard.cs; NitroLite.Core/FanCurve.cs; NitroLite.Core/FanCurveLoop.cs.
Kısmen (~35): App.axaml.cs, MainWindow.axaml.cs, MainViewModel.cs (10420-10490), Desktop/Program.cs (175-262), WmiHardwareController.cs, ve test dosyalarında hedefli aramalar (bkz. bulgu konumları).

### linux — Linux katmanı ve ayrıcalıklı yardımcı

audit-linux — NitroLite.Linux (46 .cs, 9.855 satır), csproj, packaging/linux 13 dosya (61 dosya, 2 bulgu; hepsi DÜŞÜK)

Linux katmanında komut enjeksiyonu, ayrıcalık sınırı atlaması, yol çapraz geçişi, sızıntı ya da ısıl risk bulgusu yok. Yardımcı programın sınırı (istemci hiçbir yol ekleyemiyor, yol dize-eşitliğiyle karşılaştırılıyor, değerler yazılmadan önce doğrulanıyor, çağıran SO_PEERCRED + pkcheck ile bağlantı başına yetkilendiriliyor) uçtan uca izlendi ve sağlam.

**Bulgu bulunmayan alanlar (kanıt)**

- Komut enjeksiyonu: tüm Process.Start çağrıları `UseShellExecute = false` + ArgumentList (LinuxCommand.cs:63-73, LinuxMemoryCleaner.cs:270-277). `/bin/sh -c` ile çalışan üç yerde kullanıcı verisi komut dizesine gömülmemiş: LinuxPlatformSetup.Run betiği konumsal `$1...` argümanlarıyla (:318-319), LinuxUpdateService.InstallCommand paket yolunu ve özeti argüman olarak geçirir (:126-127), root betiği kurulumdan önce kendi kopyasının özetini doğrular. Bellek temizleyici komutu yalnız sabitlerden (LinuxMemoryCleaner.cs:114).
- Öngörülebilir adla dosya oluşturma: root süreç yalnız systemd'in oluşturduğu `/run/nitrolite-helper` içine yazıyor (RuntimeDirectory=, NITROLITE_DATA_DIR=, service:19-21). Kullanıcı tarafındaki yazmalar (LinuxRunAtStartupService.cs:77-83 .tmp + File.Move, LinuxDiagnosticsService.cs:60 CreateNew, LinuxCaptureWriter.cs:176-179 kullanıcı seçili klasör, LinuxUpdateService.cs:204 GUID'li geçici dosya) kullanıcının kendi dizininde. LinuxHelperHost.OpenListener `--socket` yolundaki sembolik bağı/normal dosyayı lstat ile reddeder (:92-109, :128-186).
- Helper sınırı: yalnız `list` ve `write`; satır üst sınırı 4096 bayt; değer ≤128 karakter, CR/LF/NUL reddi (LinuxHelperPolicy.cs:52-58); pwm alt sınırı 76 = %30 (:118); her bağlantı için `pid,start,uid` ile polkit; pkcheck yalnız sabit yollardan (LinuxHelperServer.cs:82).
- Fan güvenliği: `pwmN_enable` önce yazılır, başarısızlıkta "2"ye geri alınır (LinuxSysfsHardwareController.cs:536-573); yardımcı son sahip bağlantı kapanınca ve SIGTERM'de iade yapar (LinuxHelperHost.cs:31-46, LinuxHelperServer.cs:258-267, 403-436); fan döngüsü adımları istisnaya dayanıklı, istemcinin 15 s zaman aşımı (FanCurveLoop.cs:171-174, LinuxHelperClient.cs:37). Sıcaklık okunamadığında `?? 0`, MainViewModel 10 sn okuma yokluğunda fanları Otomatik'e devreder.
- hwmon kanalı: yalnız adı "acer" olan ilk hwmon üzerinde sabit pwm1/pwm2 ve *_enable.
- udev kuralı: yalnız acer-wmi platform aygıtı, power_supply tip Battery, 0cf2:5130 HID ve "Acer WMI hotkeys" girdi düğümü gruba/oturuma verilir; fan nitelikleri bilerek dışlanır (99-nitrolite.rules:38, 42, 54, 63, 81-82, 89). Tüm chgrp/chmod komutları sabit yollu.
- /proc ve /sys ayrıştırma: tüm Parse/TryParse InvariantCulture; `/proc/<pid>/stat` son `)`'dan sayılır (LinuxHelperServer.cs:104-112).
- Evdev/hidraw tamponları: EVIOCGNAME 256 bayt, FreeHGlobal finally'de; hidraw her yazım için O_CLOEXEC ile açılıp finally'de kapatılır.
- install.sh/uninstall.sh: `--system` öneki bileşen bileşen root sahipliği ve başkalarına yazılabilirlik için denetleniyor (install.sh:90-113); kaldırma betiği rm -rf öncesi yürütülebilir dosya varlığını ve red listesini kontrol ediyor.

**Okunan dosyalar (tam)**

NitroLite.Linux (46 .cs): Evdev (336), LinuxBatteryHealthService (227), LinuxCapabilities (172), LinuxCapabilityProbe (338), LinuxCapture (236), LinuxCaptureWriter (347), LinuxChargeTypes (45), LinuxCommand (94), LinuxCpuBoostAccess (118), LinuxDebloatService (39), LinuxDiagnosticsService (181), LinuxDmiProbe (88), LinuxGameLibraryScanner (274), LinuxHardwareMonitor (296), LinuxHardwareReport (216), LinuxHelperClient (674), LinuxHelperHost (188), LinuxHelperPolicy (140), LinuxHelperServer (624), LinuxHidrawKeyboard (219), LinuxHwmon (197), LinuxKeyboardProtocol (225), LinuxMemoryCleaner (316), LinuxModelSupport (117), LinuxNitroKeyListener (297), LinuxNvidiaGpu (176), LinuxPaths (132), LinuxPlatformProfile (98), LinuxPlatformSetup (380), LinuxPowerServices (45), LinuxPowerSupply (72), LinuxProcessScanner (113), LinuxRunAtStartupService (134), LinuxScreenBrightnessService (212), LinuxSelfTest (196), LinuxStorageHealthService (25), LinuxSysfsHardwareController (1196), LinuxSystemToolsService (30), LinuxTrayProbe (29), LinuxUpdateService (262), NullMouseProfileService (34), PowerProfilesDaemon (273), Sysfs/ISysfsFileSystem (78), Sysfs/InMemorySysfsFileSystem (130), Sysfs/RealSysfsFileSystem (183), Sysfs/SysfsBinary (53). NitroLite.Linux.csproj (34). packaging/linux: 99-nitrolite.rules (97), build-packages.sh (60), install.sh (239), io.github.canerztk8.nitrolite.policy (26), nfpm.yaml (87), nitrolite-helper.service.in (43), nitrolite-helper.socket (19), nitrolite.desktop (20), package-postinstall.sh (29), package-postremove.sh (22), package-preremove.sh (16), test-package.sh (58), uninstall.sh (162). NitroLite.Core/FanCurveLoop.cs (191).
Kısmen: nitrolite.svg (resim), AppLog.cs (76-125), AppPaths.cs, ProfileCatalog.cs, UpdateService.cs, MainViewModel.cs (grep), AppHost.cs, UdevGuide.cs, FanCurve.cs (ilgili satırlar).

### winsvc — Windows servisleri ve sistem araçları

audit-winsvc — Windows servisleri ve sistem araçları (21 dosya, 4 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- Debloat beyaz listesi: hedef servisler sabit (Tier1Services, RequiredServices filtresi), görev adı sabit, kayıt defteri yolları sabit; `debloat_backup_state.json` yalnız sabit servisler için başlangıç türü seçebilir, tür iki tarafta doğrulanıyor (DebloatService.cs:119-121, 816-828, 1217-1224).
- Sistem araçları beyaz listesi: `repair_backup.json` (ParseRepairBackup, SystemToolsService.cs:367-393) ve `optimize_backup.json` (MergeMissing, :732-752) yalnız sabit isimleri geçiriyor; yükseltilmiş betikler aynı listeleri yeniden denetliyor (:457-506, :1040-1060). Yükseltilmiş taraf kullanıcı veri klasöründen dosya açmıyor; hata günlükleri `FileMode.CreateNew` (ElevatedErrorLog.cs:30-38), adlar GUID (AppPaths.cs:139).
- Bellek temizleyici: yalnız bekleme listesi (`/StandbyList`); sabit SHA-256, doğrulama sırasında tutulan tanıtıcı, yönetici DACL'li izole kopya.
- Pil gözcüsü: BatteryWatchdogService hiçbir şey yazmıyor, eşik eylemi yok, döngü yalnız iptal/Dispose ile bitiyor.
- Güç planı: CpuPowerService kalıcı kullanıcı ayarı yazıyor (PerfBoostMode AC/DC), başarısızlıkta geri alıyor.
- IOCTL/yapı boyutları: StorageTemperatureIoctl 512 baytlık çıktı, dönen uzunluk ve başlık alanları sınırlı (ParseDescriptor). DisplayRefreshRateService yapıları SDK düzeniyle eşleşiyor (72, 84, 840, 220 bayt).
- Tarayıcılar: WindowsProcessScanner her Process'i using ile; WindowsGameLibraryScanner kayıt defteri/vdf/Epic yollarını yalnız sürücü harfli yerel yol olarak kabul ediyor (SteamLibraryPaths.TryNormalize), reparse noktalarını atlıyor, taranan yol başlatılmıyor.
- AcerAgentClient çerçeveleme: uzunluk alanı yok; küme parantezi taraması 1 MB ile sınırlı (:350, :638), zaman aşımında bağlantı kapatılıyor.

**Okunan dosyalar**

Kapsam (tam): NitroLite.Windows/Core/DebloatService.cs (1595), SystemToolsService.cs (1327), AcerAgentClient.cs (1523), CpuPowerService.cs (736), MemoryCleanerService.cs (504), BatteryWatchdogService.cs (558), DisplayRefreshRateService.cs (329), ScreenBrightnessService.cs (70), StorageHealthService.cs (584); NitroLite.Windows/WindowsGameLibraryScanner.cs (318), WindowsPowerStatus.cs (64).
Destek (tam): NitroLite.Windows/Core/StorageTemperatureIoctl.cs (169); NitroLite.Windows/WindowsProcessScanner.cs (256), WindowsDebloatService.cs (133), WindowsSystemToolsService.cs (45); NitroLite.Windows/Core/WindowsPowerSchemeAccess.cs (22), WindowsPaths.cs (23), ElevatedErrorLog.cs (49); NitroLite.Core/AppPaths.cs (140), SteamLibraryPaths.cs (57), FanCurveLoop.cs (191).
Kısmen: NitroLite.Core/Loc.cs (20-129, 140-199), MainViewModel.cs (8295-8424), CliTaskRunner.cs (322-470), SchoolModeService.cs (grep), AgentHardwareController.cs (grep 217), HybridHardwareController.cs (grep 417), CareCenterClient.cs (grep 71-74).

### logiccore — Çekirdek mantık (yedek, oyun profilleri, preset)

audit-logiccore — NitroLite.Core kök dosyaları: mantık hataları (65 dosya, 4 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- GameProfileService.cs: oyun başlangıcı, yerini alma ve çıkıştaki uygula/geri al sırası doğru; GameSessionSnapshot değerleri donanımdan okunur, boost yalnız oturumun yazdığı değeri geri yazar (RestorableAcBoost/DcBoost), okul modu etkileşimi tutarlı; geri yükleme sırası mod → boost → fan.
- SchoolModeService.cs: gece yarısı/yaz saati içeren zamanlama kodu yok (UTC); enum doğrulaması dışında mantık hatası yok.
- FanCurveLoop.cs: CTS Stop ile iptal edilir, RunAsync finally'de bırakılır.
- Models.cs (AppSettings.Normalize), ThemeCatalog.cs: bilinmeyen enum değerleri aralık denetimiyle varsayılana düşüyor.
- FanCurvePresets.cs: Loc.T statik başlatması AppHost.cs:387 `Loc.SetLanguage` sonrası ilk kez çalışır.
- TelemetryFormatter.cs, TelemetryMetrics.cs, BackupService.cs: sayı/tarih biçimleri InvariantCulture ya da yalnız görüntüleme.
- RefreshRateAutomation, ModePolicy, ManualFanFloor, FanStallWatchdog, FanCurve, LightingPolicy, ReactiveLighting, ChargingLighting, BatteryWearHistory, Loc, SettingsManager, AtomicFile, AppPaths, StartupMode, CliCommands, AppLog, Redaction ve arayüz dosyaları: mantık hatası yok.
- UpdateService.cs (mantık için): sürüm karşılaştırması (Normalize, TryParseTag), iki aşamalı kurulum/geri alma, MaxUnconfirmedStarts ve kesinti kurtarma mantığında bulgu yok.
- Raporlanmayan: GameProfileService.PollAsync içinde `_gate.WaitAsync().ConfigureAwait(false)` sonrası `_settings.GameProfiles` enumerasyonu havuzda çalışır (en kötü durumda bir yoklama adımı "Game detection error" ile atlanır).

**Okunan dosyalar (tam, 65)**

NitroLite.Core kökü: Models.cs (949), GameProfileService.cs (897), SchoolModeService.cs (856), UpdateService.cs (1297), SettingsManager.cs (239), SettingsSaveRoute.cs (26), JsonDefaults.cs (17), AtomicFile.cs (162), BoundedTextFile.cs (49), AppPaths.cs (140), StartupMode.cs (165), StartupOptions.cs (54), ProcessStartInfoExtensions.cs (23), DesktopShell.cs (16), IProcessScanner.cs (88), CpuBoostMode.cs (17), ModePolicy.cs (69), BatteryWearHistory.cs (343), IBatteryHealthService.cs (85), IHardwareMonitor.cs (70), ICpuBoostAccess.cs (31), IDisplayRefreshRateService.cs (36), IScreenBrightnessService.cs (16), FanCurve.cs (265), FanCurveLoop.cs (191), FanStallWatchdog.cs (134), ManualFanFloor.cs (125), FanCurvePresets.cs (93), Loc.cs (339), RefreshRateAutomation.cs (223), ChargingLighting.cs (151), LightingPolicy.cs (290), LightingLimits.cs (31), ActiveRgbStateStore.cs (81), ReactiveLighting.cs (554), RgbProfileService.cs (360), BackupService.cs (389), GameLibraryRules.cs (293), TelemetryFormatter.cs (118), TelemetryMetrics.cs (177), ThemeCatalog.cs (158), UiFontCatalog.cs (157), AppLog.cs (236), Redaction.cs (243), SteamLibraryPaths.cs (57), SupportLinks.cs (28), NitroKeyDebounceGuard.cs (66), OneShotGate.cs (31), CliCommands.cs (199), IMemoryCleaner.cs (78), IDebloatService.cs (79), IAutoStartService.cs (47), IRunAtStartupService.cs (31), IDiagnosticsService.cs (27), IDialogService.cs (48), IDirectWmiControl.cs (37), IGameLibraryScanner.cs (43), IMouseProfileService.cs (39), INitroKeyListener.cs (41), INitroSenseWatcher.cs (47), IPlatformSetup.cs (67), IStorageHealthService.cs (43), ISystemToolsService.cs (47), IPlatformSnapshot.cs (96), IUpdateService.cs (156).
Kısmen: MainViewModel.cs (1385-1410, 5895-5915, 6040-6100, 6870-7240, 9940-10000, 10060-10170), MainViewModel.Phase3.cs (1795-1895), AppHost.cs (376-387), NitroLite.Tests (grep).

### logichw — Donanım profilleri ve cihaz desteği

audit-logichw — donanım mantığı: NitroLite.Core/Hardware + FanCurveLoop (51 dosya, 4 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

Fan eğrisi interpolasyonu kapsam dosyalarında yok (FanCurveLoop.cs yalnız zamanlamayı yönetir; iptal/kilitleme/hata yolu bulgu yok). HardwareSnapshotDiff ve SnapshotRedaction bulgu yok. ReadBackPolicy ve SessionVerification deneme sayıları (3), oturum eşiği (3), taşıma yok sayımı, readBackAfterRefusal yolları tasarım belgesiyle tutarlı. ENE KB5130 kare dizilimi ve OpenRGB protokol çözümleyicisi kod içinde tutarlı ve sınırlı (gerçek donanım/upstream wire düzeni çevrimdışı doğrulanamadı). Tüm sayı/saat biçimlendirmeleri InvariantCulture.

**Okunan dosyalar (tam, 51)**

NitroLite.Core: FanCurveLoop.cs (191). Hardware/: BatteryChargeMode.cs, CompatibilityReportUrl.cs, DeviceCapabilities.cs, DeviceIdentity.cs, HardwareProbeResult.cs, HardwareReportContext.cs, ICareCenterTrust.cs, IHardwareController.cs, IHardwareSnapshotBackend.cs, ILightingElevationControl.cs, KeyboardCapability.cs, LightingConfig.cs, ModelProfile.cs, PilotReport.cs, ProfileCatalog.cs (755), ProfileRoutes.cs, RemoteProfiles.cs, RuntimeSensorVerification.cs, SensorPlausibility.cs, UnsupportedMethodGate.cs, UsbHidDevice.cs, WindowsPowerMode.cs. Hardware/Diagnostics/: HardwareDiagnosticClient.cs, HardwareDiagnosticIdentity.cs, HardwareDiagnosticJsonContext.cs, HardwareDiagnosticReport.cs, IHardwareDiagnosticSink.cs. Hardware/Lighting/: EneKb5130Protocol.cs, HidLightingControllers.cs, IHidLightingWriter.cs, IHidOperatingModeWriter.cs, KeyboardLightingFrame.cs, KeyboardLightingRouter.cs, KeyboardLightingRuntime.cs. Hardware/OpenRgb/: OpenRgbClient.cs (458), OpenRgbProtocol.cs. Hardware/Profiles/: profile-flags.json, profiles.json (1540). Hardware/Snapshot/: HardwareSnapshot.cs, HardwareSnapshotDiff.cs, HardwareSnapshotEntry.cs, HidSnapshotFilter.cs, IHardwareSnapshotSource.cs, SnapshotRedaction.cs. Hardware/Verification/: ControlVerdict.cs, SessionVerification.cs. Hardware/Wmi/: AcerSensorIds.cs, ReadBackPolicy.cs (591), SensorDiscovery.cs, WmiTransportUnavailableException.cs.
Kısmen: WmiHardwareController.cs (320-420, 412-520, 840-860, 1100-1160), HybridHardwareController.cs (1225-1300), HidSnapshotSource.cs (1-60, 95-175), UsbHidInventory.cs (150-200), LinuxSysfsHardwareController.cs (860-960), MainViewModel.cs (8140-8160), Program.cs (381), HardwareSnapshotTests.cs (295-330), HalStep5Tests.cs (455-490), CapabilityProbeTests.cs (55-72), Models.cs (6-20).

### desk — Masaüstü kabuğu (pencere, çıkış)

audit-desk — Desktop dosyaları (MainViewModel.cs dışında): yaşam döngüsü, komut satırı, bağlamalar (34 dosya, 1 bulgu)

**Bulgu bulunmayan alanlar (kanıt)**

- Başlangıç sırası ve yarım kalan tekil nesneler: AppHost.CreateServices Windows/Linux kurulumunu try/catch içine alıyor; MainViewModel.InitializeAsync donanım bölümünü try/catch/finally ile sarıyor. MainWindow.InitializeOnceAsync OSD aboneliğini ilk okuma başarısınca atlıyor; gerçekçi fırlatma yolu izlenemedi.
- Kapanışta durmayan servis: uygulama dışı `new Thread` yalnız WindowsNitroKeyListener içinde ve IsBackground = true; zamanlayıcılar havuz tabanlı. AppHost.Dispose sırası: ViewModel → NitroSense/NitroKey/battery → schoolMode → cpuBoost → monitor → hardware.
- Komut satırı: bilinmeyen bayraklar stderr ve günlüğe yazılıyor; bilinmeyen `--cli` komutu 2, onay eksikliği 3, başarısızlık 1, başarı 0. One-shot komutlar çalışan pencerenin yanında çalışıyor ve kullanıcıyı uyarıyor.
- Pano yalnız yazma; sürükle-bırak yolu yok; dialoglar her kullanımda oluşturulup Close ile kapatılıyor.
- RestoreBackupAsync geri yüklemeden önce `BlockSettingsSavesAfterRestore` ile kayıtları durduruyor; BackupService.Restore doğrulamaları yazmadan önce yapıyor.
- İş parçacığından UI erişimi: ConfigureAwait(false) yolları ya RunOnUi kullanıyor ya Status yazmıyor; tepsideki handler CheckAccess kontrolü yapıyor.
- Tepsi simgesi yaşam döngüsü: tek TrayIconHost, App.DisposeHost içinde listeden çıkarıldıktan sonra Dispose ediliyor. İkinci örnekten aktivasyon UI Dispatcher'a post ediliyor; argümanlar iletilmiyor (tasarım gereği).
- Yerelleştirme: `Loc.T($"…")` çağrıları [InterpolatedStringHandler] üzerinden şablon araması yapıyor; 247 `Labels.X` binding'inin tamamı ShellLabels içinde mevcut.
- AppHost güncelleme/çıkış: RepairInstallFolder her başta çalışıyor, bekleyen güncelleme varken `.old` korunuyor; RecordStartupAttempt yuva alındıktan sonra; MarkStartupHealthy 10 s sonra.
- AXAML bağlama taraması: `AvaloniaUseCompiledBindingsByDefault=true`; 62 komut adı, tüm XAML handler'ları, DynamicResource/StaticResource anahtarları ve iki yönlü bağlanan özelliklerin setter'ları doğrulandı; çalışmayan bağlama/komut bulunmadı.

**Okunan dosyalar (tam, 34)**

NitroLite.Desktop: Program.cs (526), App.axaml.cs (593), AppHost.cs (1216), TrayIconHost.cs (285), CliTaskRunner.cs (471), AvaloniaDialogService.cs (170), ClipboardService.cs (20), NitroKeyActivationGate.cs (45), NitroKeyListenerSwitch.cs (58), TrayMenuPolicy.cs (74), ViewModels/MainViewModel.Phase3.cs (1996), ViewModels/ShellLabels.cs (957), Views/MainWindow.axaml.cs (910), Views/ColorPickerDialog.axaml.cs (301), Views/ConfirmDialog.axaml.cs (61), Views/LightingView.axaml.cs (167), Views/OnboardingOverlay.axaml.cs (56), Views/OsdOverlayWindow.axaml.cs (164), Views/BatteryView/DashboardView/MonitoringView/SettingsView.axaml.cs (8'er), Controls/FanCurvePreview.cs (268), Controls/NitroSlider.cs (114), Controls/SparklineChart.cs (209), Controls/TelemetryChart.cs (250), Controls/WearTrendChart.cs (194), Converters/HexToBrushConverter.cs (69), Converters/RampToBrushConverter.cs (74), Mvvm/ObservableObject.cs (108). Bağlam: NitroLite.Core/Loc.cs (339), StartupOptions.cs (54), NitroLite.Desktop.csproj (135), app.manifest (24).
Kısmen: MainWindow.axaml, SettingsView.axaml, OnboardingOverlay.axaml, OsdOverlayWindow.axaml, ConfirmDialog.axaml, DashboardView.axaml, LightingView.axaml, MonitoringView.axaml, BatteryView.axaml, ColorPickerDialog.axaml (bağlama/komut kablolaması); MainViewModel.cs (izlenen bölgeler); SingleInstanceGuard.cs (imzalar); BackupService.cs (140-300), RgbProfileService.cs (60-100, 148-175, 340-365); NitroLite.Windows birkaç dosya (grep); FanCurve.cs, DesktopShell.cs.

### devscripts — Geliştirici betikleri ve paketleme tanımları

OKUNAN DOSYA SAYISI: 55
BULGU SAYISI: 16

**Bulgu bulunmayan alanlar (kanıt)**

- tools/linux-capture/samples/an16-41-ubuntu-26.04.txt (1341 satır, üç parçada tamamen okundu): MAC deseni (`([0-9a-f]{2}:){5}`), `serial|uniq|phys=|uuid|modalias`, `/home/|caner|<user>|<machine>|machine-id` aramaları yalnızca 3. satırdaki `@@ meta note` ile eşleşti (temizlik notu). 4. satırın DMI listesi `sys_vendor … bios_date` ile sınırlı; pil bölümünde `manufacturer`/`model_name` var, `serial_number` yok; `HID_ID`/`HID_NAME` dışında uevent satırı yok (örn. 745-747); `U: Uniq=` ve `P: Phys=` satırı yok (953-1244 arası `@@ info input-devices`). Ağ bilgisi yok.
- tools/linux-capture/nitrolite-capture.sh (komut oluşturma ve yıkım): `cmd()` `"$@"` ile çağırır (84), `info()` sabit dizgiyle `sh -c` çalıştırır (212-216), `file()`/`hex()` yolları tırnaklar (31, 51); `rm -f "$TMP"` yalnızca `mktemp` çıktısı (22-23); `/sys`'e yazma, `sudo`/`pkexec` çağrısı yok (205-207 yalnızca varlık sorar). Komut enjeksiyonu ve yıkıcı işlem bulunamadı.
- scripts/probe-mode-selectors.ps1: 3 satır; `throw 'This diagnostic was withdrawn after unexpected restarts on AN16-61. Do not run older copies.'` (3) her şeyden önce çalışır; parametre bloğu dışında hiçbir işlem yok.
- scripts/stats.ps1: `& gh @arguments` dizi serme (33), `$Repo` tek argüman olarak `repos/$Repo` içine girer (58, 73, 103, 108); yalnızca okuma uçları (`api repos/...`, `auth status`); dosya yazma ve shell yeniden ayrıştırma yok.
- scripts/research/verify_hardware_gate2.ps1 (54): `Get-CimClass` (6, 11), `Get-CimInstance` (17, 36), `Get-Content` (27), `Get-ItemProperty` (40-41, 53), `Get-PnpDevice` (49); WMI yöntemi çağrısı (`Invoke-CimMethod`) yok, kayıt defteri yazma yok.
- scripts/research/ salt-okuma betikleri: check_battery_runtime.ps1 (Get-ChildItem/Get-Content/Get-CimInstance, 5-14), check_nvidia_dds.ps1 (Get-Service/Get-Process/Get-ItemProperty, 5-18), check_reboot_events.ps1 (`Get-WinEvent`, 5-8), check_scm_deps.ps1 (`sc.exe qc $name` ve `reg.exe query` sabit diziden, 20, 25-27; yazma yok), dissect_battery_logic.ps1 ve dissect_bb.ps1 (`[IO.File]::ReadAllBytes` ile ikili okuma, 5; yazma yok), find_asar.ps1, find_cc_logs.ps1, inspect_ades.ps1, inspect_agf_methods.ps1, inspect_agm.ps1, inspect_nitrosense_js.ps1, list_unpacked.ps1, parse_recent_battery.ps1 (yalnız `Get-*` ve regex). Donanıma yazma, servis ve görev değiştirme bulunamadı.
- scripts/research/trace_dependencies.ps1: `& strings.exe /accepteula $hwService` (19) sabit yol, `/accepteula` yalnız Sysinternals EULA onayını HKCU'ya yazar; geri kalan okuma.
- scripts/research/verify_r2_audit.ps1 (341): Rapor içi betikler `[System.Management.Automation.Language.Parser]::ParseInput` ile yalnız ayrıştırılır (215-229), çalıştırılmaz; 3. bölüm canlı sistemden okur (241-243, 248, 340) ve yalnız konsola yazar; dosya yazma ve ayar değiştirme yok.
- scripts/research/fps_analysis_report.md 4.1 "Master Read-Only Verification Script": `nvidia-smi --query-gpu`, `powercfg /getactivescheme`, `powercfg /query`, `Get-Counter`, `Get-ChildItem`, `Get-Process`, `Get-CimInstance`; yazan `powercfg` ya da kayıt defteri komutu yok. Öneri 2/5/9/11 el ile yapılacak adımlardır (betik değil); güvenlik zayıflatan olanlar SEC-43'te.
- scripts/research/mux_analysis_report.md 2.2 TCP probe: `127.0.0.1:46933`'e `{"Function":"SUPPORT_GPU_MODE"}` sorgusu yazar, yanıt okur; donanım yazma yok.
- scripts/screenshot.ps1 (enjeksiyon ve silme kapsamı): `Start-Process -FilePath $Exe -PassThru` (256) argümansız; `settings.json` dizgi birleştirme (194-210) yalnız JSON, `$Theme` `ValidateSet`, `$MouseProfile`/`$FanCurveFlat` `ValidateRange`; eski görüntü silme regex ile sınırlı (229-231); `Remove-Item $dataDir -Recurse` hedefi GUID'li geçici klasör (185).
- scripts/research/nitro_sense_analysis.md ve mux_analysis_report.md gizli bilgi taraması: `C:\Users`, `/home/`, e-posta, MAC, `serial number`, özel IP deseni hiçbir eşleşme vermedi (457. satırdaki "serial number" Acer servisinin kendi davranışını anlatır).
- packaging/scoop/nitrolite.json: `$schema`, `url`, `hash` (64 onaltılık), `extract_dir`, `bin`, `shortcuts`, `checkver.github`, `autoupdate`; kod çalıştıran alan yok; adres HTTPS.
- packaging/winget (15 dosya): `InstallerType: zip` + `NestedInstallerType: portable`, `RelativeFilePath: NitroLite\NitroLite.exe`, `InstallerSha256` 64 onaltılık büyük harf (her sürüm), tüm `*Url` alanları `https://github.com/canerztk8/NitroLite/...`; `InstallerSwitches`, `ElevationRequirement`, betik alanı yok. `Publisher`/`Author` alanlarındaki gerçek ad yayımlama amacıyla bilinçli verilmiş; bulgu sayılmadı.
- packaging/README.md (104): betik içermez; `scoop install`/`winget validate` komutları sabit yollarla (18, 28-29, 61-62). 4-5 ve 77. satırlar paket yöneticisinin SmartScreen'i atlatmasını açıkça yazar; imzasız ikili için bilinçli, belgelenmiş bir seçimdir, kusur değil.
- .github/FUNDING.yml: `github: canerztk8`, `ko_fi: cztrk` (2-3); hesapların sahibe ait olduğu çevrimdışı doğrulanamadı, bulgu yok. config.yml: `blank_issues_enabled: true` gerekçeli (1-4), bağlantılar HTTPS. hardware-pilot.yml:9 kullanıcudan seri numaralarını atmasını ister. bug_report.yml:12 ve 95-96 kullanıcı adının günlüğe girebileceğini uyarır; otomatik veri toplama yok.
- Ayrıcalık yükseltme: Kapsamdaki hiçbir betik kendini yükseltmez (`runas`, `-Verb RunAs`, `sudo`, `pkexec` çağrısı yok); yükseltme gerektiren betikler (`Remove-Mux-Logon-Task.ps1`, `test_ades_stop.ps1`) yönetici denetimi yapmaz, bu BUG-13 ve BUG-19 düzeltmelerine yazıldı.
- Donanıma yazma (fan, mod, MUX, pil sınırı, aydınlatma): Kapsamdaki hiçbir betik WMI `Set*` yöntemi, `Invoke-CimMethod`, EC/HID yazma ya da `bcdedit`/`diskpart` çağırmaz; yalnız `screenshot.ps1` uygulama aracılığıyla (`-FanCurveFlat`, 30-100 aralığına sınırlı) dolaylı etkiler (LEAK-13).

**Okunan dosyalar (tam, 55)**

- tools/Remove-Mux-Logon-Task.ps1 — 18 satır
- tools/linux-capture/README.md — 36 satır
- tools/linux-capture/nitrolite-capture.sh — 232 satır
- tools/linux-capture/samples/an16-41-ubuntu-26.04.txt — 1341 satır
- scripts/screenshot.ps1 — 483 satır
- scripts/stats.ps1 — 127 satır
- scripts/probe-mode-selectors.ps1 — 3 satır
- scripts/research/check_battery_report.ps1 — 15 satır
- scripts/research/check_battery_runtime.ps1 — 14 satır
- scripts/research/check_nvidia_dds.ps1 — 18 satır
- scripts/research/check_reboot_events.ps1 — 8 satır
- scripts/research/check_scm_deps.ps1 — 27 satır
- scripts/research/check_today_battery.ps1 — 11 satır
- scripts/research/dissect_battery_logic.ps1 — 26 satır
- scripts/research/dissect_bb.ps1 — 50 satır
- scripts/research/find_asar.ps1 — 5 satır
- scripts/research/find_cc_logs.ps1 — 11 satır
- scripts/research/fps_analysis_report.md — 602 satır
- scripts/research/inspect_ades.ps1 — 55 satır
- scripts/research/inspect_agf_methods.ps1 — 12 satır
- scripts/research/inspect_agm.ps1 — 12 satır
- scripts/research/inspect_nitrosense_js.ps1 — 16 satır
- scripts/research/list_unpacked.ps1 — 5 satır
- scripts/research/mux_analysis_report.md — 151 satır
- scripts/research/nitro_sense_analysis.md — 931 satır
- scripts/research/parse_recent_battery.ps1 — 18 satır
- scripts/research/test_ades_stop.ps1 — 32 satır
- scripts/research/trace_dependencies.ps1 — 91 satır
- scripts/research/verify_empirical_gate_v2_2.ps1 — 209 satır
- scripts/research/verify_gate_r2_v2_2_empirical.ps1 — 276 satır
- scripts/research/verify_gate_r3_1_empirical.ps1 — 76 satır
- scripts/research/verify_hardware_gate2.ps1 — 54 satır
- scripts/research/verify_r2_audit.ps1 — 341 satır
- packaging/README.md — 104 satır
- packaging/scoop/nitrolite.json — 36 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.3/canerztk8.NitroLite.yaml — 6 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.3/canerztk8.NitroLite.installer.yaml — 17 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.3/canerztk8.NitroLite.locale.en-US.yaml — 35 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.4/canerztk8.NitroLite.yaml — 6 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.4/canerztk8.NitroLite.installer.yaml — 17 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.4/canerztk8.NitroLite.locale.en-US.yaml — 35 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.5/canerztk8.NitroLite.yaml — 6 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.5/canerztk8.NitroLite.installer.yaml — 17 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.5/canerztk8.NitroLite.locale.en-US.yaml — 35 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.5-f/canerztk8.NitroLite.yaml — 6 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.5-f/canerztk8.NitroLite.installer.yaml — 17 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.5-f/canerztk8.NitroLite.locale.en-US.yaml — 36 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.6/canerztk8.NitroLite.yaml — 6 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.6/canerztk8.NitroLite.installer.yaml — 17 satır
- packaging/winget/manifests/c/canerztk8/NitroLite/1.2.6/canerztk8.NitroLite.locale.en-US.yaml — 36 satır
- .github/FUNDING.yml — 3 satır
- .github/ISSUE_TEMPLATE/bug_report.yml — 109 satır
- .github/ISSUE_TEMPLATE/config.yml — 11 satır
- .github/ISSUE_TEMPLATE/hardware-pilot.yml — 23 satır

## Düzeltme durumu — 2026-12-09

Bu bölüm, yukarıdaki 74 yeni bulgunun hangisinin kapandığını, hangisinin kısmen kaldığını ve hangisinin sahip kararı
olduğunu kaydeder. Tüm düzeltmeler yerel `main` üzerinde commit edildi; her paket bağımsız bir denetçi tarafından
incelendi (dört denetçi turu; düzeltmeleri kıran mutasyon kontrolleriyle) ve tam test listesi temiz bir dışa aktarımda
0 başarısızla koşuldu.

### Kapandı

| Grup | Bulgular |
|---|---|
| Ayrıcalık | SEC-29, SEC-30 (bilinçli davranış değişikliği), SEC-33, SEC-35, SEC-36, TEST-13, TEST-17, TEST-19 |
| Fan / EC | HW-28 (marker yolu), HW-29, HW-30, HW-31 (Linux birim testi), HW-32, RACE-18, RACE-19, TEST-23, eski SEC-05 (kod) |
| Veri / günlük | DATA-21, DATA-23, DATA-24, BUG-04, BUG-06, BUG-07, BUG-08, eski DATA-20, TEST-16, TEST-24 |
| Ağ / güncelleme / Linux | SEC-32, SEC-39, SEC-40 (kota), SEC-41, LEAK-11, LEAK-12, eski LEAK-07, TEST-14, TEST-18, TEST-20 |
| Sorgulama / mantık | POLL-09…POLL-15, BUG-05, BUG-09, BUG-10, BUG-11, TEST-21 (kısmen), TEST-22, TEST-25 (kısmen), TEST-27 |
| Betikler / paket | BUILD-04, SEC-42 (betik + uygulama içi yakalama), SEC-43, LEAK-13, TEST-28, BUG-13…BUG-22 |

### Kısmen kalanlar

- **HW-28**: uygulama ölüyken Acer servisi yolu için bekçi yok; tek seferlik `--cli` sabit hız yazması işaret bırakmıyor;
  işaret kullanıcı başına. Oyun profili ve okul modu yazmaları işareti tutuyor, açılışta bir kez Otomatik yazılıyor.
- **SEC-34**: adı elinde tutan yabancı süreç açılışı geciktirebiliyor (kabul edilen sınır; zorla almak iki fan döngüsü
  riski taşır). Kanıta dayalı karar, sahipsiz adı devralma ve pipe PID doğrulaması kapandı.
- **SEC-37**: günlük dosyasının DACL'i ve etiketi yazılıyor; veri klasörü yolunun işçiye komut satırı dışından
  verilmesi kapsam dışı kaldı.
- **Eski SEC-06**: otomatik donanım raporu artık `AutoUpdateCheck` anahtarına bağlı, uç nokta günlükte ve README'de
  adlandırılıyor; ayrı bir opt-in ayarı eklenmedi (sahip kararı).
- **SEC-40**: çağıran başına kota ve ret bütçesi eklendi; logind'in etkin oturum kullanıcısıyla karşılaştırma yapılmadı
  (Linux'ta doğrulanamaz; polkit nihai denetim olarak kaldı).
- **POLL-16**: `nvidia-smi` aralığı 8 saniyeye çıkarıldı ve kart uyku/erişilemezken hiç başlatılmıyor; NVML P/Invoke'a
  taşınmadı (sahip kararı, bu makinede doğrulanamaz).
- **TEST-21 / TEST-25**: dikişsiz WMI arka yüzleri ve xunit 2.9.3'te dinamik `Skip` olmadığı için üç makine bağımlı
  test kaldı; `%TEMP%` altına ACE'li klasör açılamıyor (klasör güveni haklı olarak reddediyor), testler kullanıcı
  profilinde kendi klasörlerini kullanıyor.
- **DATA-22 / SEC-42**: pencere durum satırı ve eski örnek yakalamadaki aygıt adları sahibin kararına bırakıldı
  (durum satırı eklendi; yayımlanmış örnek dosya geriye dönük yeniden yazılmadı, README'de not edildi).

### Sahip kararı

- **SEC-31**: tek dosyalık paket yerel kitaplıkları kullanıcının geçici klasöründen yüklüyor; düzeltme ya yayın
  biçiminde (`IncludeNativeLibrariesForSelfExtract=false`, kitaplıklar exe'nin yanında) ya da bir kurulum
  programında. Kodla güvenli biçimde kapatılamaz.
- **SEC-38**: paket imzalama; README'ye "checksums, not signatures" notu eklendi.
- **SEC-44**: `scripts/research` altındaki kişisel envanter; dosyalar değiştirilmedi.

### Doğrulama

- Her paket: `dotnet build NitroLite.sln -c Release -warnaserror` → 0 uyarı / 0 hata; tam test listesi 0 başarısız.
- Son durum (temiz dışa aktarım, sahibin commit edilmemiş çalışma ağacı olmadan): 4503 geçen / 0 başarısız / 6 atlanan
  (4509 toplam).
- Gerçek donanımda denenmesi gerekenler: fan iadesi (çökme/öldürme/oturum kapanışı), Acer kanal doğrulaması,
  Linux hwmon fanları, yükseltilmiş onarım betikleri, zamanlanmış görev reddi/düzenlemesi, Linux yardımcısının
  birim sertleştirmesi ve `kill -TERM` davranışı.
