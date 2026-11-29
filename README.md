# Underline

**Türkçe** · [English](#english)

Ekrandaki altyazıları ve çalan şarkının sözlerini anında Türkçeye çeviren küçük bir Windows programı. Çeviri tamamen bilgisayarında yapılır: internet gerekmez, hiçbir şey dışarı gönderilmez. Ücretsiz ve açık kaynak.

- **Altyazı modu:** Videodaki altyazıyı okur (Windows OCR) ve çevirisini yaklaşık 0,1 saniyede gösterir. Altyazının yerini kendisi bulur; istersen bölgeyi elle de seçebilirsin.
- **Sade altyazı:** Program penceresi gizlenir; İngilizce altyazının üstünde, aynı boyda yalnızca Türkçe çeviri görünür.
- **Şarkı modu:** Spotify, YouTube ya da tarayıcıda çalan şarkıyı tanır, zamanlı sözleri bulur ve satır satır çevirir.
- **Akıllı altyazı çevirisi:** İki altyazıya bölünen cümleleri birlikte çevirir; iki satırlı altyazılar, `[iç çeker]` gibi ses notları, konuşmacı adları ve TAMAMI BÜYÜK HARF yazılar doğru işlenir.
- 5 tema, yazı tipi ve boyut ayarları, Türkçe / İngilizce arayüz.

> Şimdilik yalnızca **İngilizce → Türkçe** çeviri var.

## Kurulum

**Kurulum dosyasıyla (önerilen):** [Releases](../../releases) sayfasından `Underline-Setup-x.y.z.exe`'yi indirip çalıştır. Yönetici izni istemez; Başlat menüsüne (istersen masaüstüne) kısayol koyar. Eski sürümün üstüne kurabilirsin, ayarların korunur. Kaldırmak için: Ayarlar → Uygulamalar → Underline → Kaldır.

**Kurulumsuz (taşınabilir):** `Underline-x.y.z-win64.zip`'i bir klasöre çıkar ve `Underline.exe`'yi çalıştır.

Windows "Bilinmeyen yayımcı" / SmartScreen uyarısı gösterebilir: program dijital olarak imzalı değil. **Ek bilgi → Yine de çalıştır** ile açabilirsin.

Sessiz kurulum: `Underline-Setup-x.y.z.exe /S` (klasör seçmek için `/D=C:\yol\Underline`).

**Gereksinimler:** Windows 10 veya 11 (64 bit), .NET Framework 4.8 (Windows'ta hazır gelir), yaklaşık 500 MB boş bellek (RAM). İndirme boyutu ~220 MB (çeviri modeli dahil).

## Kullanım

- Fareyi pencerenin üstüne getirince düğmeler görünür: mod seçimi, otomatik bulma (**Oto**), bölge seçme, sade altyazı (⤢), ayarlar (⚙).
- **Altyazı modu:** Videoyu oynat; altyazı birkaç saniye içinde kendiliğinden bulunur. Bulamazsa "Bölge seç" ile altyazının çıktığı alanı fareyle çiz.
- **Sade altyazıdan çıkmak:** görev çubuğundaki simgeye tıkla ya da çeviriye çift tıkla.
- Sağ tık ya da ⚙ menüsünde tema, yazı tipi, yazı boyu ve arayüz dili var.
- İngilizce dışında bir dilin altyazısını okumak için o dili Windows'a ekle: Ayarlar → Zaman ve dil → Dil (o dil için çeviri modeli henüz yok).

**Ayarlar nerede?** `%APPDATA%\Underline` klasöründe. Programın yanında `settings.ini` dosyası varsa (taşınabilir kullanım) ayarlar orada tutulur.

**Bir sorun mu var?** Beklenmedik bir hata olursa ayrıntılar `%APPDATA%\Underline\error.log` dosyasına yazılır. Bir [issue](../../issues) açıp bu dosyayı ekleyebilirsin.

## Nasıl çalışıyor?

- **Ekran okuma:** Windows'un hazır OCR'ı. Okumadan önce yalnızca altyazı renkli (beyaz/sarı) pikseller bırakılır; hareketli arka planda da doğru okur.
- **Çeviri:** [OPUS-MT tc-big en→tr](https://huggingface.co/onnx-community/opus-mt-tc-big-en-tr) modeli, [ONNX Runtime](https://onnxruntime.ai) ile bilgisayarda çalışır. Model, bellek ve hız için küçültüldü (`tools\`): son katman 8 bitle hesaplanıyor, kelime listesi her dil için ayrı kırpıldı. Sonuç: ~430 MB bellek, altyazı başına ~60–125 ms.
- **Şarkı sözleri:** [LRCLIB](https://lrclib.net)'ten alınır (bunun için internet gerekir).

## Kaynak koddan derleme

Ek bir araç gerekmez; Windows'taki hazır C# derleyicisi kullanılır.

```powershell
.\build.ps1
```

Çeviri modeli ve ONNX Runtime depoda yok (büyük dosyalar). En kolayı, yayın zip'indeki `translation\` klasörünü proje klasörüne kopyalamak. Kendin hazırlamak istersen:

- `translation\runtime\onnxruntime.dll` → [Microsoft.ML.OnnxRuntime](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime) paketindeki `runtimes\win-x64\native\onnxruntime.dll`
- `translation\opus\entr\` → [onnx-community/opus-mt-tc-big-en-tr](https://huggingface.co/onnx-community/opus-mt-tc-big-en-tr): `encoder_model_quantized.onnx` → `encoder.onnx`, `decoder_model_merged_quantized.onnx` → `decoder.onnx`, ayrıca `source.spm`, `target.spm`, `vocab.json`, `config.json`. Sonra küçültmek için (Python + `onnx` gerekir): önce `tools\shrink-decoder.py`, ardından `tools\trim-vocab.py`. Küçültülmemiş model de çalışır, yalnızca daha fazla bellek kullanır.

Yayın dosyalarını oluşturmak için: `.\package.ps1` (`dist\` klasörüne zip ve kurulum exe'si üretir; kurulum kodu `installer\Setup.cs`).

## Lisans

Underline [MIT lisansı](LICENSE) ile dağıtılır. Kullanılan diğer parçalar ve lisansları (OPUS-MT modeli CC-BY 4.0, ONNX Runtime MIT): [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
Şarkı sözleri [LRCLIB](https://lrclib.net)'ten kullanıcının bilgisayarında alınır; sözlerin hakları sahiplerine aittir.

Bu proje [Claude Code](https://claude.com/claude-code) ile geliştirildi.

---

<a id="english"></a>
# Underline (English)

A small Windows app that instantly translates on-screen subtitles and the lyrics of the song playing into Turkish. Translation runs entirely on your computer: no internet needed, nothing is sent anywhere. Free and open source.

- **Subtitle mode:** reads the subtitles in a video (Windows OCR) and shows the translation in about 0.1 s. It finds the subtitles by itself; you can also select the area manually.
- **Clean subtitles:** the app window hides and only the translation is shown over the original subtitle, at the same size.
- **Song mode:** detects the song playing in Spotify, YouTube or your browser, finds time-synced lyrics and translates them line by line.
- **Smart subtitle translation:** sentences split across two subtitles are translated together; two-line subtitles, sound notes like `[sighs]`, speaker names and ALL CAPS text are handled properly.
- 5 themes, font and size settings, Turkish / English interface.

> For now only **English → Turkish** translation is available.

## Install

**Installer (recommended):** download `Underline-Setup-x.y.z.exe` from [Releases](../../releases) and run it. No administrator rights needed; it adds a Start menu shortcut (and optionally a desktop one). It can be installed over an older version; your settings are kept. To remove: Settings → Apps → Underline → Uninstall.

**Portable:** extract `Underline-x.y.z-win64.zip` to a folder and run `Underline.exe`.

Windows may show an "Unknown publisher" / SmartScreen warning because the app is not code-signed. Click **More info → Run anyway**.

Silent install: `Underline-Setup-x.y.z.exe /S` (choose a folder with `/D=C:\path\Underline`).

**Requirements:** Windows 10 or 11 (64-bit), .NET Framework 4.8 (built into Windows), about 500 MB of free memory (RAM). Download size ~220 MB (translation model included).

## Usage

- Move the mouse over the window to show the buttons: mode, automatic detection (**Auto**), select area, clean subtitles (⤢), settings (⚙).
- **Subtitle mode:** play the video; the subtitles are found within a few seconds. If not, use "Select area" and drag over where the subtitles appear.
- **To leave clean subtitles:** click the taskbar tray icon or double-click the translation.
- Right-click or ⚙ for theme, font, text size and interface language.
- To read subtitles in a language other than English, add it to Windows: Settings → Time & language → Language (there is no translation model for it yet).

**Settings** are stored in `%APPDATA%\Underline`, or next to the exe if a `settings.ini` file is there (portable use).

**Problems?** Unexpected errors are written to `%APPDATA%\Underline\error.log`. Please open an [issue](../../issues) and attach it.

## How it works

- **Screen reading:** the OCR built into Windows. Before reading, only subtitle-colored (white/yellow) pixels are kept, so it works on moving backgrounds too.
- **Translation:** the [OPUS-MT tc-big en→tr](https://huggingface.co/onnx-community/opus-mt-tc-big-en-tr) model running locally with [ONNX Runtime](https://onnxruntime.ai). The model was slimmed down for memory and speed (`tools\`): the output layer runs in 8-bit and the vocabulary is trimmed per language. Result: ~430 MB of memory, ~60–125 ms per subtitle.
- **Lyrics:** fetched from [LRCLIB](https://lrclib.net) (this needs the internet).

## Build from source

No extra tools needed; it uses the C# compiler that ships with Windows: `.\build.ps1`

The translation model and ONNX Runtime are not in the repository (large files). The easiest way is to copy the `translation\` folder from the release zip into the project folder. To prepare them yourself:

- `translation\runtime\onnxruntime.dll` → `runtimes\win-x64\native\onnxruntime.dll` from the [Microsoft.ML.OnnxRuntime](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime) package
- `translation\opus\entr\` → from [onnx-community/opus-mt-tc-big-en-tr](https://huggingface.co/onnx-community/opus-mt-tc-big-en-tr): `encoder_model_quantized.onnx` → `encoder.onnx`, `decoder_model_merged_quantized.onnx` → `decoder.onnx`, plus `source.spm`, `target.spm`, `vocab.json`, `config.json`. Then, to slim it down (needs Python + `onnx`): run `tools\shrink-decoder.py`, then `tools\trim-vocab.py`. The unmodified model also works, it just uses more memory.

To build the release zip and installer: `.\package.ps1` (installer source: `installer\Setup.cs`).

## License

Underline is released under the [MIT License](LICENSE). Third-party components and their licenses (OPUS-MT model CC-BY 4.0, ONNX Runtime MIT): [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
Lyrics are fetched from [LRCLIB](https://lrclib.net) on the user's computer; all lyrics belong to their respective owners.

Built with [Claude Code](https://claude.com/claude-code).
