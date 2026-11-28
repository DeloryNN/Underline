# Underline

**Türkçe** · [English](#english)

Şarkı sözlerini ve ekrandaki altyazıları anında çeviren küçük bir Windows programı. Ücretsiz ve açık kaynak.

- **Şarkı modu:** Spotify, YouTube ya da tarayıcıda çalan şarkıyı tanır, zamanlı sözleri bulur ve satır satır çevirir.
- **Altyazı modu:** Ekranda seçtiğin bölgedeki altyazıyı okur (Windows OCR) ve yaklaşık 0,15 saniyede çevirisini gösterir.
- **Sade altyazı:** İngilizce altyazının üstünü örter, yalnızca çeviriyi gösterir.
- **İnternetsiz çeviri:** Çeviri bilgisayarda yapılır (Firefox çeviri modelleri). İnternet yalnızca yedek olarak kullanılır.
- 5 tema, yazı tipi ve boyut ayarları, Türkçe / İngilizce arayüz.

## Kurulum

**Kurulum dosyasıyla (önerilen):** [Releases](../../releases) sayfasından `Underline-Setup-x.y.z.exe`'yi indirip çalıştır. Yönetici izni istemez; Başlat menüsüne (istersen masaüstüne) kısayol koyar. Kaldırmak için: Ayarlar → Uygulamalar → Underline → Kaldır.

**Kurulumsuz (taşınabilir):** `Underline-x.y.z-win64.zip`'i bir klasöre çıkar ve `Underline.exe`'yi çalıştır.

Windows "Bilinmeyen yayımcı" / SmartScreen uyarısı gösterebilir: program dijital olarak imzalı değil. **Ek bilgi → Yine de çalıştır** ile açabilirsin.

Sessiz kurulum: `Underline-Setup-x.y.z.exe /S` (klasör seçmek için `/D=C:\yol\Underline`).

**Gereksinimler:** Windows 10 veya 11 (64 bit), .NET Framework 4.8 (Windows'ta hazır gelir), AVX destekli işlemci (yaklaşık 2012 sonrası; yoksa internet çevirisi kullanılır).

## Kullanım

- Fareyi pencerenin üstüne getirince düğmeler görünür: mod seçimi, bölge seçme, çeviri dili, ayarlar (⚙).
- **Altyazı modu:** "Bölge seç" ile altyazının çıktığı alanı fareyle çiz.
- Sağ tık ya da ⚙ menüsünde tema, yazı tipi, çeviri motoru ve arayüz dili var.
- Başka bir dilin altyazısını okumak için o dili Windows'a ekle: Ayarlar → Zaman ve dil → Dil.
- Yeni çeviri dili eklemek için: `translation\add-language.ps1 de` (Almanca örneği; `-List` ile tüm diller).

**Ayarlar nerede?** `%APPDATA%\Underline` klasöründe. Programın yanında `settings.ini` dosyası varsa (taşınabilir kullanım) ayarlar orada tutulur.

**Bir sorun mu var?** Beklenmedik bir hata olursa ayrıntılar `%APPDATA%\Underline\error.log` dosyasına yazılır. Bir [issue](../../issues) açıp bu dosyayı ekleyebilirsin.

## Kaynak koddan derleme

Ek bir araç gerekmez; Windows'taki hazır C# derleyicisi kullanılır.

```powershell
.\build.ps1
```

Çeviri motoru ve modeller depoda yok (büyük dosyalar). Bunları yayın zip'inden alabilir ya da kendin indirebilirsin:

- `translation\engine\translateLocally.exe` → [translateLocally Releases](https://github.com/XapaJIaMnu/translateLocally/releases) (Windows sürümü)
- `translation\models\` → `translation\add-language.ps1 tr`

Yayın dosyalarını oluşturmak için: `.\package.ps1` (`dist\` klasörüne zip ve kurulum exe'si üretir; kurulum kodu `installer\Setup.cs`).

## Lisans

Underline [MIT lisansı](LICENSE) ile dağıtılır. Kullanılan diğer parçalar ve lisansları: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
Şarkı sözleri [LRCLIB](https://lrclib.net)'ten kullanıcının bilgisayarında alınır; sözlerin hakları sahiplerine aittir.

---

<a id="english"></a>
# Underline (English)

A small Windows app that instantly translates song lyrics and on-screen subtitles. Free and open source.

- **Song mode:** detects the song playing in Spotify, YouTube or your browser, finds time-synced lyrics and translates them line by line.
- **Subtitle mode:** reads the subtitles in a screen area you select (Windows OCR) and shows the translation in about 0.15 s.
- **Clean subtitles:** covers the original subtitle and shows only the translation.
- **Offline translation:** translation runs on your computer (Firefox Translations models). The internet is only a fallback.
- 5 themes, font and size settings, Turkish / English interface.

## Install

**Installer (recommended):** download `Underline-Setup-x.y.z.exe` from [Releases](../../releases) and run it. No administrator rights needed; it adds a Start menu shortcut (and optionally a desktop one). To remove: Settings → Apps → Underline → Uninstall.

**Portable:** extract `Underline-x.y.z-win64.zip` to a folder and run `Underline.exe`.

Windows may show an "Unknown publisher" / SmartScreen warning because the app is not code-signed. Click **More info → Run anyway**.

Silent install: `Underline-Setup-x.y.z.exe /S` (choose a folder with `/D=C:\path\Underline`).

**Requirements:** Windows 10 or 11 (64-bit), .NET Framework 4.8 (built into Windows), a CPU with AVX (roughly 2012 or newer; otherwise online translation is used).

## Usage

- Move the mouse over the window to show the buttons: mode, select area, translation language, settings (⚙).
- **Subtitle mode:** use "Select area" and drag over where the subtitles appear.
- Right-click or ⚙ for theme, font, translation engine and interface language.
- To read subtitles in another language, add it to Windows: Settings → Time & language → Language.
- To add a translation language: `translation\add-language.ps1 de` (German example; `-List` lists all).

**Settings** are stored in `%APPDATA%\Underline`, or next to the exe if a `settings.ini` file is there (portable use).

**Problems?** Unexpected errors are written to `%APPDATA%\Underline\error.log`. Please open an [issue](../../issues) and attach it.

## Build from source

No extra tools needed; it uses the C# compiler that ships with Windows: `.\build.ps1`

The translation engine and models are not in the repository (large files). Take them from the release zip, or download `translateLocally.exe` from [translateLocally Releases](https://github.com/XapaJIaMnu/translateLocally/releases) into `translation\engine\` and run `translation\add-language.ps1 tr`. To build the release zip and installer: `.\package.ps1` (installer source: `installer\Setup.cs`).

## License

Underline is released under the [MIT License](LICENSE). Third-party components and their licenses: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
Lyrics are fetched from [LRCLIB](https://lrclib.net) on the user's computer; all lyrics belong to their respective owners.
