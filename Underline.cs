// Underline (eski adı: Şarkı Çevirmen) — çalan şarkının sözlerini satır satır gösterir, altında Türkçe çevirisi.
// Derleme: build.ps1 (Windows'un hazır C# derleyicisi)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Reflection;
using Windows.Media.Control;

// Dosya bilgisi (Özellikler → Ayrıntılar)
[assembly: AssemblyTitle("Underline")]
[assembly: AssemblyProduct("Underline")]
[assembly: AssemblyDescription("Underline Çeviri / Underline Translate — şarkı sözü ve altyazı çevirisi")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

static class Kayit
{
    public static string Dosya;   // --kayit verilirse dolu
    public static void Yaz(string s)
    {
        if (Dosya == null) return;
        try { lock (typeof(Kayit)) File.AppendAllText(Dosya, DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n", Encoding.UTF8); } catch { }
    }
}

static class WinRT
{
    // Eski derleyici WinRT "await" desteklemediği için işlem bitene kadar bekliyoruz.
    public static T Bekle<T>(this Windows.Foundation.IAsyncOperation<T> op, int ms = 3000)
    {
        int bas = Environment.TickCount;
        while (op.Status == Windows.Foundation.AsyncStatus.Started)
        {
            if (Environment.TickCount - bas > ms) { try { op.Cancel(); } catch { } return default(T); }
            Thread.Sleep(5);
        }
        if (op.Status != Windows.Foundation.AsyncStatus.Completed) return default(T);
        return op.GetResults();
    }
}

class Satir
{
    public double Zaman;   // saniye
    public string Orj;
    public string Tr;
}

class Sozler
{
    public List<Satir> Satirlar = new List<Satir>();
    public bool Senkron;
    public string Dil;     // algılanan dil (ör. "en")
}

static class Ayarlar
{
    static string dosya;
    static Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public static void Yukle(string klasor)
    {
        dosya = Path.Combine(klasor, "settings.ini");
        if (!File.Exists(dosya)) return;
        foreach (var s in File.ReadAllLines(dosya, Encoding.UTF8))
        {
            int i = s.IndexOf('=');
            if (i > 0 && !s.TrimStart().StartsWith(";")) d[s.Substring(0, i).Trim()] = s.Substring(i + 1).Trim();
        }
    }
    public static int Sayi(string k, int v) { string s; int r; return d.TryGetValue(k, out s) && int.TryParse(s, out r) ? r : v; }
    public static string Metin(string k, string v) { string s; return d.TryGetValue(k, out s) && s.Length > 0 ? s : v; }
    public static bool Evet(string k, bool v) { string s; return d.TryGetValue(k, out s) ? (s == "1" || s.ToLower() == "evet") : v; }
    public static void Yaz(string k, object v) { d[k] = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture); }
    public static void Kaydet()
    {
        try
        {
            var sb = new StringBuilder("; Underline ayarları (sağ tık menüsünden de değişir)\r\n");
            foreach (var kv in d) sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
            File.WriteAllText(dosya, sb.ToString(), Encoding.UTF8);
        }
        catch { }
    }
}

static class Servis
{
    static readonly JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

    static WebClient Istemci()
    {
        var w = new WebClient { Encoding = Encoding.UTF8 };
        w.Headers[HttpRequestHeader.UserAgent] = "Underline/1.0";
        return w;
    }

    // ---------- İsim temizleme ----------
    static readonly Regex parantez = new Regex(@"\s*[\(\[【]([^\)\]】]*)[\)\]】]", RegexOptions.Compiled);
    static readonly Regex gereksiz = new Regex(@"official|video|lyric|audio|visuali[sz]er|\bhd\b|\b4k\b|remaster|\bmv\b|clip|klip|music|m[üu]zik|sözleri|altyaz|feat|\bft\.|prod\.|version|edit\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex sonEk = new Regex(@"\s+-\s+[^-]*(remaster|live|version|edit|mix|mono|stereo|bonus|demo|acoustic)[^-]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex featRe = new Regex(@"\s+(feat\.?|ft\.?|featuring)\s+.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string BaslikTemizle(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = parantez.Replace(s, m => gereksiz.IsMatch(m.Groups[1].Value) ? "" : m.Value);
        s = sonEk.Replace(s, "");
        s = featRe.Replace(s, "");
        s = s.Replace("\"", "").Replace("“", "").Replace("”", "");
        return Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '|');
    }

    public static string SanatciTemizle(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = Regex.Replace(s, @"\s*-\s*Topic$", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"VEVO$", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s*(Official)$", "", RegexOptions.IgnoreCase);
        s = featRe.Replace(s, "");
        int v = s.IndexOfAny(new[] { ',', '&' });
        if (v > 0) s = s.Substring(0, v);
        return s.Trim();
    }

    // ---------- Sözler (LRCLIB, ücretsiz) ----------
    public static Sozler SozBul(string sanatci, string baslik, double sure)
    {
        string a = SanatciTemizle(sanatci), t = BaslikTemizle(baslik);
        var adaylar = new List<string[]>();
        adaylar.Add(new[] { a, t });
        int tire = baslik.IndexOf(" - ");
        if (tire > 0)
        {
            string sol = BaslikTemizle(baslik.Substring(0, tire)), sag = BaslikTemizle(baslik.Substring(tire + 3));
            adaylar.Add(new[] { sol, sag });   // YouTube: "Sanatçı - Şarkı"
            adaylar.Add(new[] { sag, sol });
        }
        foreach (var ad in adaylar)
        {
            if (ad[1].Length == 0) continue;
            string url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(ad[1]);
            if (ad[0].Length > 0) url += "&artist_name=" + Uri.EscapeDataString(ad[0]);
            var s = EnIyiSonuc(url, sure);
            if (s != null) return s;
        }
        // Son çare: serbest arama
        string q = (tire > 0 ? BaslikTemizle(baslik) : (a + " " + t)).Trim();
        if (q.Length > 0) return EnIyiSonuc("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(q), sure);
        return null;
    }

    static Sozler EnIyiSonuc(string url, double sure)
    {
        string json;
        using (var w = Istemci()) json = w.DownloadString(url);
        var dizi = js.DeserializeObject(json) as object[];
        if (dizi == null || dizi.Length == 0) return null;

        Dictionary<string, object> enIyi = null; double enIyiPuan = double.MaxValue;
        foreach (var o in dizi)
        {
            var x = o as Dictionary<string, object>;
            if (x == null) continue;
            bool senk = x.ContainsKey("syncedLyrics") && x["syncedLyrics"] is string && ((string)x["syncedLyrics"]).Length > 0;
            bool duz = x.ContainsKey("plainLyrics") && x["plainLyrics"] is string && ((string)x["plainLyrics"]).Length > 0;
            if (!senk && !duz) continue;
            double d = 0;
            if (x.ContainsKey("duration") && x["duration"] != null) d = Convert.ToDouble(x["duration"]);
            double fark = sure > 0 && d > 0 ? Math.Abs(d - sure) : 3;
            if (sure > 0 && d > 0 && fark > 15) continue;          // bambaşka sürüm
            double puan = fark + (senk ? 0 : 30);
            if (puan < enIyiPuan) { enIyiPuan = puan; enIyi = x; }
        }
        if (enIyi == null) return null;

        var soz = new Sozler();
        string senkMetin = enIyi.ContainsKey("syncedLyrics") ? enIyi["syncedLyrics"] as string : null;
        if (!string.IsNullOrEmpty(senkMetin))
        {
            soz.Senkron = true;
            var zr = new Regex(@"\[(\d+):(\d+(?:[\.:]\d+)?)\]");
            foreach (var satir in senkMetin.Replace("\r", "").Split('\n'))
            {
                var ms = zr.Matches(satir);
                if (ms.Count == 0) continue;
                string metin = zr.Replace(satir, "").Trim();
                foreach (Match m in ms)
                {
                    double sn = int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value.Replace(':', '.'), System.Globalization.CultureInfo.InvariantCulture);
                    soz.Satirlar.Add(new Satir { Zaman = sn, Orj = metin });
                }
            }
            soz.Satirlar.Sort((p, r) => p.Zaman.CompareTo(r.Zaman));
        }
        else
        {
            // Zamanı yok: satırları şarkı süresine eşit yayıyoruz (yaklaşık).
            var satirlar = new List<string>();
            foreach (var s in ((string)enIyi["plainLyrics"]).Replace("\r", "").Split('\n'))
                if (s.Trim().Length > 0) satirlar.Add(s.Trim());
            double toplam = sure > 0 ? sure : 200, bas = toplam * 0.08, adim = (toplam * 0.88 - bas) / Math.Max(1, satirlar.Count);
            for (int i = 0; i < satirlar.Count; i++) soz.Satirlar.Add(new Satir { Zaman = bas + i * adim, Orj = satirlar[i] });
        }
        return soz.Satirlar.Count > 0 ? soz : null;
    }

    // ---------- Çeviri (Google, ücretsiz uç) ----------
    public static string SonDil;

    static List<string> Gonder(string metin)
    {
        string json;
        using (var w = Istemci())
        {
            w.Headers[HttpRequestHeader.ContentType] = "application/x-www-form-urlencoded;charset=UTF-8";
            json = w.UploadString("https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=" + Hedef + "&dt=t",
                                  "q=" + Uri.EscapeDataString(metin));
        }
        var kok = js.DeserializeObject(json) as object[];
        var sb = new StringBuilder();
        if (kok != null && kok.Length > 0 && kok[0] is object[])
            foreach (var seg in (object[])kok[0])
            {
                var sa = seg as object[];
                if (sa != null && sa.Length > 0 && sa[0] is string) sb.Append((string)sa[0]);
            }
        if (kok != null && kok.Length > 2 && kok[2] is string) SonDil = (string)kok[2];
        return new List<string>(sb.ToString().Replace("\r", "").Split('\n'));
    }

    // Normal mod için canlı çeviri: önce Google; Google "çok fazla istek" (429) derse bir süre ona hiç gitmeden
    // MyMemory'ye (ücretsiz, resmî açık servis) geçer. kaynak: metnin dil kodu (ör. "en").
    static int googleSerbest, googleCeza, mmSerbest;
    static readonly object servisKilit = new object();
    public static string SonServis = "";

    static bool Zamani(int t) { return t == 0 || (int)(Environment.TickCount - t) >= 0; }

    // Çeviri dili ve motoru (menüden değişir)
    public static volatile string Hedef = "tr";
    public static YerelCeviri Yerel;
    public static volatile bool YerelOnce = true;   // true: önce bilgisayardaki model; false: önce Google

    // Yeni motor: OPUS-MT (Opus.cs). Eski motorlar (Firefox modeli + translateLocally, Google, MyMemory) şimdilik
    // pasif: kodları duruyor, EskiMotorlar = true yapılırsa eskisi gibi çalışır (kullanıcının kararı, 2026-11-29).
    public static OpusCeviri Opus;
    public const bool EskiMotorlar = false;

    public static string DesteklenmiyorMesaji(string kaynak)
    {
        if (Opus == null || !Opus.Var) return Program.L("Çeviri modeli bulunamadı (translation\\opus klasörü)", "Translation model not found (translation\\opus folder)");
        return Program.L("Bu dil için çeviri modeli yok (şimdilik yalnızca İngilizce → Türkçe)", "No translation model for this language yet (English → Turkish only for now)");
    }

    static string OpusCevir(string metin, string kaynak)
    {
        if (kaynak != null && kaynak == Hedef) return metin;
        if (Opus == null || !Opus.Destekler(kaynak, Hedef)) throw new NotSupportedException(DesteklenmiyorMesaji(kaynak));
        SonServis = "OPUS-MT";
        return Opus.Cevir(metin, kaynak, Hedef);
    }

    static string YereldeCevir(string metin, string kaynak)
    {
        var r = Yerel.Cevir(metin, kaynak, Hedef);
        SonServis = "Yerel";
        return r;
    }

    public static string CevirCanli(string metin, string kaynak)
    {
        if (!EskiMotorlar) return OpusCevir(metin, kaynak);
        if (kaynak != null && kaynak == Hedef) return metin;
        bool yerelOlur = Yerel != null && Yerel.Destekler(kaynak, Hedef);
        if (yerelOlur && YerelOnce)
        {
            try { return YereldeCevir(metin, kaynak); }
            catch (Exception e) { Kayit.Yaz("yerel çeviri başarısız, internete geçiliyor: " + e.Message); }
        }
        try { return CevirInternet(metin, kaynak); }
        catch (Exception)
        {
            if (yerelOlur && !YerelOnce) { try { return YereldeCevir(metin, kaynak); } catch { } }
            throw;
        }
    }

    // Altyazı (OCR) metnini çevirir. Küçük çeviri modeli bazı altyazı biçimlerinde bozuluyordu; önce düzeltir:
    // - TAMAMI BÜYÜK HARF yazı anlamsız çevriliyordu → cümle düzenine çevrilir
    // - OCR'ın "I" yerine okuduğu "l" / "|" ("l don't") olumsuzluğu kaybettiriyordu → "I"
    // - "- Soru? - Cevap." iki konuşmacılı satırlarda model söz uyduruyordu → her konuşma ayrı çevrilir
    // - Yalnızca yazılar çevrilir: [köşeli], (normal), {süslü} parantezlerin içi ayrı çevrilir, parantezler korunur;
    //   ♪ # * gibi baştaki/sondaki işaretler olduğu gibi kalır; <i> gibi etiketler atılır
    // onceki / oncekiCeviri: hemen önce gösterilen altyazı ve çevirisi (bağlam). Önceki altyazı cümle bitmeden
    // kesildiyse ("I think that" → "we should go.") bu altyazı cümlenin tamamına göre çevrilir.
    public static string CevirAltyazi(string metin, string kaynak, string onceki = null, string oncekiCeviri = null)
    {
        string m = Duzenle(metin, kaynak);
        SonServis = "";
        if (!EskiMotorlar && onceki != null && oncekiCeviri != null && Opus != null && Opus.Destekler(kaynak, Hedef))
        {
            string c = BagliCevir(Duzenle(onceki, kaynak), oncekiCeviri, m, kaynak);
            if (c != null) return c;
        }
        return CevirAltyaziTek(m, kaynak);
    }

    static string Duzenle(string metin, string kaynak)
    {
        string m = Regex.Replace(metin, @"<[^<>]{0,12}>", " ");   // <i>, </i>, <b> ...
        m = Regex.Replace(m, @"\s+", " ").Trim();
        if (kaynak == "en") m = IngilizceDuzelt(m);
        return m;
    }

    // Bölünmüş cümlenin devamı mı? Önceki altyazı . ! ? ile bitmiyorsa (… / ... devam işaretidir) ve iki altyazı da
    // düz yazıysa (konuşma çizgisi, parantez, ♪ yok) birlikte çevrilir. Olmazsa null (normal çeviri yapılır).
    static string BagliCevir(string onceki, string oncekiCeviri, string m, string kaynak)
    {
        Func<string, bool> duz = s => s.Length > 0 && !Regex.IsMatch(s, @"[\[\]\(\)\{\}♪♫#]|^[-–—]|\s[-–—]\s|^\p{Lu}[\p{Lu} .'-]{0,24}:");
        if (!duz(onceki) || !duz(m)) return null;
        bool oncekiDevam = Regex.IsMatch(onceki, @"(\.\.\.|…|,|;|:|[\p{L}\p{N}'])$");
        // "..." ile biten altyazı bazen yarım bırakılmış sözdür; devamı sayılması için bu altyazı da "..." ya da küçük harfle başlamalı
        bool buDevam = Regex.IsMatch(m, @"^(\.\.\.|…)") || char.IsLower(m[0]);
        if (!oncekiDevam) return null;
        if (Regex.IsMatch(onceki, @"(\.\.\.|…)$") && !buDevam) return null;
        string k1 = Regex.Replace(onceki, @"\s*(\.\.\.|…)$", "");
        string k2 = Regex.Replace(m, @"^(\.\.\.|…)\s*", "");
        if (k1.Length == 0 || k2.Length == 0) return null;
        // Türkçede fiil sonda olduğu için yarım cümle ayrı çevrilemiyor: ikinci altyazıda cümlenin TAMAMININ çevirisi
        // gösterilir. (Önceki çeviriyi zorla devam ettirmek denendi; ilk yarı yanlış çevrildiyse devamı da bozuluyordu.)
        try
        {
            string c = Opus.Cevir(k1 + " " + k2, kaynak, Hedef);
            c = Temizle(c).Trim('♪', '♫', '#', '*', ' ');
            if (c.Length < 2) return null;
            SonServis = "OPUS-MT (bağlamlı)";
            Kayit.Yaz("bağlamlı çeviri: [" + k1 + "] + [" + k2 + "] → " + c);
            return c;
        }
        catch (Exception e) { Kayit.Yaz("bağlamlı çeviri başarısız: " + e.Message); return null; }
    }

    static string CevirAltyaziTek(string m, string kaynak)
    {
        // Konuşma çizgisi: en başta ya da cümle/parantez sonundan sonra ("... gidiyorsun? - Eve.") — "well - I mean" bölünmez
        var parcalar = Regex.Split(m, @"^[-–—]\s*|(?<=[.!?…""\]\)♪])\s+[-–—]\s*(?=\S)");
        var l = new List<string>();
        foreach (var p in parcalar) if (p.Trim().Length > 0) l.Add(p.Trim());
        if (l.Count >= 2)
        {
            var sb = new StringBuilder();
            foreach (var p in l) { if (sb.Length > 0) sb.Append(' '); sb.Append("- ").Append(CevirParca(p, kaynak)); }
            return sb.ToString();
        }
        return l.Count == 1 ? CevirParca(l[0], kaynak) : "";
    }

    // Parantezli kısımları ayırır; her yazı parçasını kendi başına çevirip işaretleri yerine koyar.
    // [köşeli] ve {süslü} her yerde ayrılır (ses notları); (normal) parantez yalnızca baştaysa/sondaysa —
    // cümle ortasındaki "(and I quote)" cümleyi bölmesin.
    static string CevirParca(string p, string kaynak)
    {
        var sb = new StringBuilder();
        var parcalar = new List<string>();
        foreach (Match g in Regex.Matches(p, @"\[[^\]]*(?:\]|$)|\([^)]*(?:\)|$)|\{[^}]*(?:\}|$)|[^\[\(\{]+|[\[\(\{]")) parcalar.Add(g.Value);
        for (int i = 1; i < parcalar.Count - 1; i++)
        {
            if (!parcalar[i].StartsWith("(") || parcalar[i - 1].StartsWith("[") || parcalar[i + 1].StartsWith("[")) continue;
            // ortadaki (…) önceki ve sonraki düz yazıyla birleşir
            parcalar[i - 1] = parcalar[i - 1] + parcalar[i] + parcalar[i + 1];
            parcalar.RemoveRange(i, 2); i--;
        }
        foreach (var s0 in parcalar)
        {
            string s = s0;
            // Konuşmacı adı ("JOHN:", "MARY ANN:") çevrilmez — tek başına da, "JOHN: Get in the car." gibi satır başında da
            var ka = Regex.Match(s.Trim(), @"^(\p{Lu}[\p{Lu}\p{N} .'-]{1,24}:)(?:\s+(.*))?$", RegexOptions.Singleline);
            if (ka.Success)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(ka.Groups[1].Value);
                s = ka.Groups[2].Value;
                if (s.Trim().Length == 0) continue;
            }
            string ac = "", ic = s, kap = "";
            if (s.Length > 0 && "[({".IndexOf(s[0]) >= 0)
            {
                ac = s.Substring(0, 1);
                char beklenen = s[0] == '[' ? ']' : s[0] == '(' ? ')' : '}';
                bool kapali = s.Length > 1 && s[s.Length - 1] == beklenen;
                kap = kapali ? s.Substring(s.Length - 1) : beklenen.ToString();   // OCR kapanışı kaçırdıysa tamamla
                ic = s.Substring(1, s.Length - 1 - (kapali ? 1 : 0));
            }
            string c = ac.Length > 0 ? (SesNotu(ic.Trim(), kaynak) ?? CevirYazi(ic.Trim(), kaynak)) : CevirYazi(ic.Trim(), kaynak);
            if (c.Length == 0 && ac.Length == 0) continue;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(ac).Append(c).Append(kap);
        }
        return Regex.Replace(sb.ToString(), @"\s+([,.!?…:;])", "$1").Trim();
    }

    // Altyazılardaki sık ses notları (işitme engelliler için): küçük model bunları çoğu zaman saçma çeviriyor
    static readonly Dictionary<string, string> sesNotlari = new Dictionary<string, string> {
        { "sighs", "iç çeker" }, { "sighing", "iç çekerek" }, { "sighs heavily", "derin iç çeker" }, { "gasps", "nefesi kesilir" }, { "gasping", "nefes nefese" },
        { "laughs", "güler" }, { "laughing", "gülerek" }, { "laughter", "kahkahalar" }, { "laughs nervously", "gergin güler" },
        { "chuckles", "kıkırdar" }, { "chuckling", "kıkırdayarak" }, { "chuckles softly", "hafifçe kıkırdar" }, { "giggles", "kıkırdar" }, { "giggling", "kıkırdayarak" },
        { "scoffs", "burun kıvırır" }, { "groans", "inler" }, { "groaning", "inleyerek" }, { "grunts", "homurdanır" }, { "grunting", "homurdanarak" },
        { "screams", "çığlık atar" }, { "screaming", "çığlık atarak" }, { "shouts", "bağırır" }, { "shouting", "bağırarak" }, { "yells", "bağırır" }, { "yelling", "bağırarak" },
        { "cries", "ağlar" }, { "crying", "ağlayarak" }, { "sobs", "hıçkırarak ağlar" }, { "sobbing", "hıçkırarak ağlayarak" },
        { "sniffles", "burnunu çeker" }, { "sniffs", "koklar" }, { "coughs", "öksürür" }, { "coughing", "öksürerek" },
        { "whispers", "fısıldar" }, { "whispering", "fısıldayarak" }, { "mutters", "mırıldanır" }, { "muttering", "mırıldanarak" },
        { "pants", "soluk soluğa" }, { "panting", "soluk soluğa" }, { "breathing heavily", "derin derin soluyarak" }, { "exhales", "nefes verir" },
        { "clears throat", "boğazını temizler" }, { "sneezes", "hapşırır" }, { "yawns", "esner" }, { "humming", "mırıldanarak şarkı söylüyor" },
        { "music", "müzik" }, { "music playing", "müzik çalıyor" }, { "upbeat music", "hareketli müzik" }, { "dramatic music", "dramatik müzik" },
        { "tense music", "gergin müzik" }, { "soft music", "yumuşak müzik" }, { "music continues", "müzik devam ediyor" }, { "music stops", "müzik durur" },
        { "applause", "alkışlar" }, { "cheering", "tezahürat" }, { "crowd cheering", "kalabalık tezahürat ediyor" }, { "silence", "sessizlik" },
        { "door slams", "kapı çarpar" }, { "door closes", "kapı kapanır" }, { "door opens", "kapı açılır" }, { "door creaks", "kapı gıcırdar" },
        { "knocking", "kapı çalınıyor" }, { "knocks", "kapı çalınır" }, { "knock on door", "kapı çalınır" }, { "footsteps", "ayak sesleri" },
        { "phone ringing", "telefon çalıyor" }, { "phone rings", "telefon çalar" }, { "phone buzzing", "telefon titriyor" }, { "doorbell rings", "kapı zili çalar" },
        { "gunshot", "silah sesi" }, { "gunshots", "silah sesleri" }, { "explosion", "patlama" }, { "thunder", "gök gürültüsü" },
        { "dog barking", "köpek havlıyor" }, { "birds chirping", "kuşlar cıvıldıyor" }, { "siren wailing", "siren çalıyor" }, { "sirens wailing", "sirenler çalıyor" },
        { "engine starts", "motor çalışır" }, { "tires screech", "lastikler cayırdar" }, { "glass shatters", "cam kırılır" },
        { "indistinct chatter", "anlaşılmayan konuşmalar" }, { "indistinct talking", "anlaşılmayan konuşmalar" }, { "inaudible", "duyulmuyor" },
        { "speaking spanish", "İspanyolca konuşuyor" }, { "speaking french", "Fransızca konuşuyor" }, { "continues", "devam eder" },
    };
    static string SesNotu(string ic, string kaynak)
    {
        if (kaynak != "en" || Hedef != "tr") return null;
        string k = Regex.Replace(Regex.Replace(ic.ToLowerInvariant(), @"[^a-z ]", " "), @"\s+", " ").Trim();
        string v;
        if (!sesNotlari.TryGetValue(k, out v)) return null;
        // Kaynak büyük harfle başlıyorsa çeviri de öyle (Türkçe kurallarıyla: i → İ)
        return ic.Length > 0 && char.IsUpper(ic[0]) ? char.ToUpper(v[0], new System.Globalization.CultureInfo("tr-TR")) + v.Substring(1) : v;
    }

    // Yalnızca yazıyı çevirir: baştaki/sondaki işaretler (♪ # * ~ " vb.) çevirmene gitmez, olduğu gibi geri eklenir.
    // Cümle sonu noktalaması (. , ! ? …) anlam için çevirmene gider.
    static string CevirYazi(string s, string kaynak)
    {
        var m = Regex.Match(s, @"^([^\p{L}\p{N}¿¡'""]*)(.*?)([^\p{L}\p{N}.,!?…'""]*)$", RegexOptions.Singleline);
        string bas = m.Groups[1].Value, yazi = m.Groups[2].Value, son = m.Groups[3].Value;
        bas = Regex.Replace(bas, @"\s+", ""); son = Regex.Replace(son, @"\s+", "");
        bool harfVar = false;
        foreach (char c in yazi) if (char.IsLetter(c)) { harfVar = true; break; }
        if (!harfVar) return s.Trim();
        string c2 = Temizle(CevirCanli(yazi.Trim(), kaynak));
        c2 = c2.Trim('♪', '♫', '#', '*', ' ');   // model işareti kendisi de eklemesin
        return ((bas.Length > 0 ? bas + " " : "") + c2 + (son.Length > 0 ? " " + son : "")).Trim();
    }
    // Kaynakta olmayan baştaki konuşma çizgisini ("- ") atar (model bazen ekliyor)
    static string Temizle(string c)
    {
        return Regex.Replace(c ?? "", @"^\s*[-–—]\s*", "").Trim();
    }

    static string IngilizceDuzelt(string m)
    {
        // "|" ya da "l" tek başına → "I" (I, I'm, I'll, I'd, I've)
        m = Regex.Replace(m, @"(?<![\p{L}\p{N}'])[l|](?=(?:'(?:m|ll|d|ve|M|LL|D|VE))?(?:\s|$|[,.!?]))", "I");
        int buyuk = 0, kucuk = 0;
        foreach (char c in m) { if (char.IsUpper(c)) buyuk++; else if (char.IsLower(c)) kucuk++; }
        if (buyuk >= 4 && buyuk > kucuk * 3)
        {
            // Türkçe ayarlı Windows'ta "I" → "ı" olmasın diye Invariant
            var sb = new StringBuilder(m.ToLowerInvariant());
            bool basta = true;
            for (int i = 0; i < sb.Length; i++)
            {
                char c = sb[i];
                if (char.IsLetter(c)) { if (basta) sb[i] = char.ToUpperInvariant(c); basta = false; }
                else if (c == '.' || c == '!' || c == '?' || c == '-' || c == '–' || c == '—') basta = true;
            }
            m = Regex.Replace(sb.ToString(), @"(?<![\p{L}'])i(?=(?:'(?:m|ll|d|ve))?(?:\s|$|[,.!?]))", "I");
        }
        return m;
    }

    static string CevirInternet(string metin, string kaynak)
    {
        bool googleOlur; lock (servisKilit) googleOlur = Zamani(googleSerbest);
        if (googleOlur)
        {
            try
            {
                var r = CevirTek(metin);
                lock (servisKilit) googleCeza = 0;
                SonServis = "Google";
                return r;
            }
            catch (WebException e)
            {
                var hr = e.Response as HttpWebResponse;
                bool sinir = hr != null && ((int)hr.StatusCode == 429 || (int)hr.StatusCode == 503);
                bool zaman = e.Status == WebExceptionStatus.Timeout;
                if (!sinir && !zaman) throw;
                lock (servisKilit)
                {
                    googleCeza = googleCeza == 0 ? 30000 : Math.Min(googleCeza * 2, 120000);
                    googleSerbest = Environment.TickCount + googleCeza;
                    if (googleSerbest == 0) googleSerbest = 1;
                }
                Kayit.Yaz("Google meşgul (" + (sinir ? ((int)hr.StatusCode).ToString() : "zaman aşımı") + "), " + googleCeza / 1000 + " sn MyMemory kullanılacak");
            }
        }
        bool mmOlur; lock (servisKilit) mmOlur = Zamani(mmSerbest);
        if (kaynak == null || kaynak.Length != 2 || !mmOlur) throw new WebException(SinirMesaji());
        var sonuc = MyMemory(metin, kaynak);
        SonServis = "MyMemory";
        return sonuc;
    }

    // Ekranda gösterilecek açıklama: hangi servis neden çalışmıyor, ne zaman yeniden denenecek
    public static string SinirMesaji()
    {
        int g; lock (servisKilit) g = googleSerbest == 0 ? 0 : Math.Max(0, googleSerbest - Environment.TickCount);
        bool mmBitti; lock (servisKilit) mmBitti = !Zamani(mmSerbest);
        string s = Program.L("Google çok istek geldiği için geçici olarak sınır koydu", "Google is temporarily limiting requests (too many)");
        if (g > 0) s += " (" + Math.Max(1, g / 1000) + Program.L(" sn sonra yeniden denenecek)", " s until retry)");
        if (mmBitti) s += Program.L("; yedek servisin (MyMemory) günlük ücretsiz hakkı doldu", "; the backup service's (MyMemory) free daily quota is used up");
        return s;
    }

    static string MyMemory(string metin, string kaynak)
    {
        var req = (HttpWebRequest)WebRequest.Create("https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(metin) + "&langpair=" + kaynak + "%7C" + Hedef);
        req.Timeout = 6000; req.ReadWriteTimeout = 6000; req.UserAgent = "Underline/1.0";
        string json;
        try
        {
            using (var resp = req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
        }
        catch (WebException e)
        {
            // 429 = günlük hak doldu: 1 saat boyunca hiç sorma (her denemede sınırı uzatmasın)
            var hr = e.Response as HttpWebResponse;
            if (hr != null && (int)hr.StatusCode == 429)
            {
                lock (servisKilit) { mmSerbest = Environment.TickCount + 3600000; if (mmSerbest == 0) mmSerbest = 1; }
                throw new WebException(SinirMesaji());
            }
            throw;
        }
        var d = js.DeserializeObject(json) as Dictionary<string, object>;
        if (d == null) throw new WebException("MyMemory: boş cevap");
        if (d.ContainsKey("quotaFinished") && d["quotaFinished"] is bool && (bool)d["quotaFinished"])
        {
            lock (servisKilit) { mmSerbest = Environment.TickCount + 3600000; if (mmSerbest == 0) mmSerbest = 1; }
            throw new WebException("MyMemory günlük sınırı doldu");
        }
        var rd = d.ContainsKey("responseData") ? d["responseData"] as Dictionary<string, object> : null;
        string t = rd != null && rd.ContainsKey("translatedText") ? rd["translatedText"] as string : null;
        if (string.IsNullOrEmpty(t) || Convert.ToString(d["responseStatus"]) != "200") throw new WebException("MyMemory: " + Convert.ToString(d.ContainsKey("responseDetails") ? d["responseDetails"] : ""));
        return WebUtility.HtmlDecode(t).Trim();
    }

    // Google'ın ücretsiz ucuyla tek metni çevirir (5 sn zaman aşımı, bağlantı açık tutulur).
    public static string CevirTek(string metin)
    {
        var req = (HttpWebRequest)WebRequest.Create("https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=" + Hedef + "&dt=t");
        req.Method = "POST"; req.Timeout = 5000; req.ReadWriteTimeout = 5000; req.KeepAlive = true;
        req.UserAgent = "Underline/1.0";
        req.ContentType = "application/x-www-form-urlencoded;charset=UTF-8";
        req.ServicePoint.Expect100Continue = false;
        var veri = Encoding.UTF8.GetBytes("q=" + Uri.EscapeDataString(metin));
        req.ContentLength = veri.Length;
        using (var st = req.GetRequestStream()) st.Write(veri, 0, veri.Length);
        string json;
        using (var resp = req.GetResponse())
        using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
        var kok = js.DeserializeObject(json) as object[];
        var sb = new StringBuilder();
        if (kok != null && kok.Length > 0 && kok[0] is object[])
            foreach (var seg in (object[])kok[0])
            {
                var sa = seg as object[];
                if (sa != null && sa.Length > 0 && sa[0] is string) sb.Append((string)sa[0]);
            }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    // Şarkı sözlerinin dilini kabaca tahmin eder (yerel model kaynak dili bilmek zorunda). Bilinmiyorsa null.
    public static string DilTahmin(List<string> metinler)
    {
        int tr = 0, en = 0;
        var trK = new HashSet<string> { "ve", "bir", "bu", "ben", "sen", "ne", "da", "de", "çok", "gibi", "için", "beni", "seni", "yok", "var", "mı", "mi" };
        var enK = new HashSet<string> { "the", "and", "you", "i", "me", "my", "is", "it", "to", "of", "your", "that", "in", "on", "don't", "i'm", "we" };
        foreach (var m in metinler)
        {
            foreach (char c in m) if ("ğĞışŞİ".IndexOf(c) >= 0) tr += 2;
            foreach (var k in Regex.Split(m.ToLowerInvariant(), @"[^\p{L}']+"))
            {
                if (trK.Contains(k)) tr++;
                if (enK.Contains(k)) en++;
            }
        }
        if (tr + en < 5) return null;
        if (tr > en * 2) return "tr";
        if (en > tr * 2) return "en";
        return null;
    }

    public static Dictionary<string, string> Cevir(List<string> metinler)
    {
        string dil = DilTahmin(metinler);
        if (dil != null && dil == Hedef) { SonDil = dil; return new Dictionary<string, string>(); }   // zaten hedef dilde
        if (!EskiMotorlar)
        {
            if (Opus == null || !Opus.Destekler(dil, Hedef)) throw new NotSupportedException(DesteklenmiyorMesaji(dil));
            var c = Opus.CevirToplu(metinler, dil, Hedef);
            var sonuc = new Dictionary<string, string>();
            for (int i = 0; i < metinler.Count; i++) sonuc[metinler[i]] = c[i];
            SonDil = dil; SonServis = "OPUS-MT";
            return sonuc;
        }
        bool yerelOlur = Yerel != null && Yerel.Destekler(dil, Hedef);
        if (yerelOlur && YerelOnce)
        {
            try { return CevirYerelToplu(metinler, dil); }
            catch (Exception e) { Kayit.Yaz("yerel toplu çeviri başarısız: " + e.Message); }
        }
        try { return CevirGoogleToplu(metinler); }
        catch (Exception)
        {
            if (yerelOlur && !YerelOnce) return CevirYerelToplu(metinler, dil);
            throw;
        }
    }

    static Dictionary<string, string> CevirYerelToplu(List<string> metinler, string dil)
    {
        var sonuc = new Dictionary<string, string>();
        // Satırlar tek seferde gönderilir (hızlı); satır sayısı tutmazsa tek tek çevrilir
        var c = Yerel.Cevir(string.Join("\n", metinler), dil, Hedef, 30000).Replace("\r", "").Split('\n');
        if (c.Length == metinler.Count)
            for (int i = 0; i < c.Length; i++) sonuc[metinler[i]] = c[i].Trim();
        else
            foreach (var m in metinler) sonuc[m] = Yerel.Cevir(m, dil, Hedef);
        SonDil = dil; SonServis = "Yerel";
        return sonuc;
    }

    static Dictionary<string, string> CevirGoogleToplu(List<string> metinler)
    {
        var sonuc = new Dictionary<string, string>();
        var parca = new List<string>(); int uzunluk = 0;
        Action bosalt = () =>
        {
            if (parca.Count == 0) return;
            var tr = Gonder(string.Join("\n", parca));
            if (tr.Count == parca.Count)
                for (int i = 0; i < parca.Count; i++) sonuc[parca[i]] = tr[i].Trim();
            else
                foreach (var p in parca)   // satırlar kaydıysa tek tek çevir
                {
                    var t1 = Gonder(p);
                    sonuc[p] = string.Join(" ", t1).Trim();
                }
            parca.Clear(); uzunluk = 0;
        };
        foreach (var m in metinler)
        {
            if (uzunluk + m.Length > 1500) bosalt();
            parca.Add(m); uzunluk += m.Length + 1;
        }
        bosalt();
        // Toplu gönderimde Google bazı satırları çevirmeden geri verebiliyor: onları tek tek dene.
        if (SonDil != Hedef)
            foreach (var m in metinler)
            {
                string c;
                if (sonuc.TryGetValue(m, out c) && !string.Equals(c, m.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                try { sonuc[m] = string.Join(" ", Gonder(m)).Trim(); } catch (WebException) { }
            }
        return sonuc;
    }

    // ---------- Önbellek ----------
    public static string OnbellekYolu(string klasor, string anahtar)
    {
        using (var md5 = MD5.Create())
        {
            var h = md5.ComputeHash(Encoding.UTF8.GetBytes(anahtar.ToLowerInvariant()));
            return Path.Combine(klasor, BitConverter.ToString(h).Replace("-", "").Substring(0, 16) + ".txt");
        }
    }

    public static void OnbellekYaz(string yol, Sozler s)
    {
        var sb = new StringBuilder();
        sb.Append(s.Senkron ? "S" : "D").Append('\t').Append(s.Dil ?? "").Append('\n');
        foreach (var x in s.Satirlar)
            sb.Append(x.Zaman.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append('\t')
              .Append(x.Orj.Replace('\t', ' ')).Append('\t').Append((x.Tr ?? "").Replace('\t', ' ')).Append('\n');
        Directory.CreateDirectory(Path.GetDirectoryName(yol));
        File.WriteAllText(yol, sb.ToString(), Encoding.UTF8);
    }

    public static Sozler OnbellekOku(string yol)
    {
        if (!File.Exists(yol)) return null;
        var sat = File.ReadAllText(yol, Encoding.UTF8).Split('\n');
        var s = new Sozler();
        var ilk = sat[0].Split('\t');
        s.Senkron = ilk[0] == "S"; s.Dil = ilk.Length > 1 ? ilk[1] : "";
        for (int i = 1; i < sat.Length; i++)
        {
            var p = sat[i].Split('\t');
            if (p.Length < 3) continue;
            s.Satirlar.Add(new Satir { Zaman = double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), Orj = p[1], Tr = p[2] });
        }
        return s.Satirlar.Count > 0 ? s : null;
    }
}

// ================= İnternetsiz çeviri (Firefox/Bergamot modelleri + translateLocally) =================
// translation\models\<kaynak><hedef>\ klasörlerindeki her model bir yön (ör. entr = İngilizce→Türkçe).
// Doğrudan model yoksa İngilizce üzerinden aktarılır (ör. de→en→tr). translateLocally sürekli açık tutulur
// (-p: 4 bayt uzunluk + JSON mesajlar), böylece model her cümlede yeniden yüklenmez.
class YerelCeviri : IDisposable
{
    readonly string exe, modelKlasoru;
    readonly HashSet<string> yonler = new HashSet<string>();   // "entr", "tren" ...
    readonly object kilit = new object();
    readonly JavaScriptSerializer js = new JavaScriptSerializer();
    Process p; Stream gir;
    int sonId;
    readonly Dictionary<int, string> cevaplar = new Dictionary<int, string>();
    readonly AutoResetEvent cevapOlay = new AutoResetEvent(false);
    bool kuruldu;

    public YerelCeviri(string klasor)
    {
        exe = Path.Combine(klasor, @"translation\engine\translateLocally.exe");
        modelKlasoru = Path.Combine(klasor, @"translation\models");
        if (File.Exists(exe) && Directory.Exists(modelKlasoru))
            foreach (var d in Directory.GetDirectories(modelKlasoru))
            {
                string ad = Path.GetFileName(d).ToLowerInvariant();
                if (ad.Length == 4 && Directory.GetFiles(d, "model*.bin").Length > 0) yonler.Add(ad);
            }
    }

    public bool Var { get { return yonler.Count > 0; } }

    // Modellerde geçen tüm diller (İngilizce dahil)
    public List<string> Diller()
    {
        var l = new List<string>();
        foreach (var y in yonler) { foreach (var k in new[] { y.Substring(0, 2), y.Substring(2) }) if (!l.Contains(k)) l.Add(k); }
        l.Sort();
        return l;
    }

    List<string> Yol(string kaynak, string hedef)
    {
        if (kaynak == null || hedef == null || kaynak == hedef) return null;
        if (yonler.Contains(kaynak + hedef)) return new List<string> { kaynak + hedef };
        if (kaynak != "en" && hedef != "en" && yonler.Contains(kaynak + "en") && yonler.Contains("en" + hedef))
            return new List<string> { kaynak + "en", "en" + hedef };
        return null;
    }
    public bool Destekler(string kaynak, string hedef) { return Yol(kaynak, hedef) != null; }

    // Modelleri translateLocally'nin aradığı yere (%APPDATA%\translateLocally\sc-xxyy) koyar; değişmemişse dokunmaz.
    void ModelleriKur()
    {
        string kok = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "translateLocally");
        foreach (var y in yonler)
        {
            string kay = Path.Combine(modelKlasoru, y), hed = Path.Combine(kok, "underline-" + y);
            Directory.CreateDirectory(hed);
            string model = null, lex = null, vSrc = null, vTrg = null, vOrt = null;
            foreach (var f in Directory.GetFiles(kay))
            {
                string ad = Path.GetFileName(f);
                string h = Path.Combine(hed, ad);
                var fi = new FileInfo(f);
                if (!File.Exists(h) || new FileInfo(h).Length != fi.Length) File.Copy(f, h, true);
                string k = ad.ToLowerInvariant();
                if (k.StartsWith("model") && k.EndsWith(".bin")) model = ad;
                else if (k.StartsWith("lex") && k.EndsWith(".bin")) lex = ad;
                else if (k.StartsWith("srcvocab")) vSrc = ad;
                else if (k.StartsWith("trgvocab")) vTrg = ad;
                else if (k.StartsWith("vocab")) vOrt = ad;
            }
            if (model == null) continue;
            var sb = new StringBuilder();
            sb.Append("relative-paths: true\nmodels:\n    - ").Append(model)
              .Append("\nvocabs:\n    - ").Append(vSrc ?? vOrt).Append("\n    - ").Append(vTrg ?? vOrt).Append('\n');
            if (lex != null) sb.Append("shortlist:\n    - ").Append(lex).Append("\n    - false\n");
            sb.Append("beam-size: 1\nnormalize: 1.0\nword-penalty: 0\nmini-batch: 16\nmaxi-batch: 1000\nmaxi-batch-sort: src\n" +
                      "workspace: 256\nmax-length-factor: 2.0\nskip-cost: true\ngemm-precision: int8shiftAlphaAll\n");
            DegisirseYaz(Path.Combine(hed, "config.intgemm8bitalpha.yml"), sb.ToString());
            string s = y.Substring(0, 2), t = y.Substring(2);
            DegisirseYaz(Path.Combine(hed, "model_info.json"),
                "{ \"modelName\": \"" + Ad(s) + "-" + Ad(t) + " (Sarki Cevirmen)\", \"shortName\": \"" + s + "-" + t + "-sc\", \"type\": \"tiny\", " +
                "\"src\": \"" + Ad(s) + "\", \"trg\": \"" + Ad(t) + "\", \"version\": 1.0, \"API\": 1.0 }\n");
            DegisirseYaz(Path.Combine(hed, "modelMeta.json"), "{ \"installedOn\": \"\", \"modelUrl\": \"\", \"repositoryUrl\": \"\" }\n");
        }
    }
    static string Ad(string kod) { try { return new System.Globalization.CultureInfo(kod).EnglishName; } catch { return kod; } }
    static void DegisirseYaz(string yol, string icerik)
    {
        if (File.Exists(yol) && File.ReadAllText(yol) == icerik) return;
        File.WriteAllText(yol, icerik, new UTF8Encoding(false));
    }

    void Baslat()
    {
        if (!kuruldu) { ModelleriKur(); kuruldu = true; }
        // Çökmeden kalmış eski kopyaları kapat
        foreach (var e in Process.GetProcessesByName("translateLocally"))
            try { if (string.Equals(e.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) e.Kill(); } catch { }
        // .NET, girdi akışının başına UTF-8 işareti (BOM) koyarsa translateLocally onu mesaj boyutu sanıp kapanıyor
        try { Console.InputEncoding = new UTF8Encoding(false); } catch { }
        var psi = new ProcessStartInfo(exe, "-p")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        var yeni = Process.Start(psi);
        yeni.ErrorDataReceived += (s, e) => { if (e.Data != null && e.Data.Length > 0) Kayit.Yaz("yerel çeviri: " + e.Data); };
        yeni.BeginErrorReadLine();
        p = yeni; gir = yeni.StandardInput.BaseStream;
        var cik = yeni.StandardOutput.BaseStream;
        new Thread(() => Dinle(yeni, cik)) { IsBackground = true }.Start();
        Kayit.Yaz("yerel çeviri başladı");
    }

    void Dinle(Process kendi, Stream cik)
    {
        try
        {
            var u = new byte[4];
            while (true)
            {
                Oku(cik, u);
                var b = new byte[BitConverter.ToInt32(u, 0)];
                Oku(cik, b);
                string json = Encoding.UTF8.GetString(b);
                var m = Regex.Match(json, "\"id\"\\s*:\\s*(\\d+)");
                if (!m.Success) continue;   // ilerleme vb. mesajlar
                lock (cevaplar) cevaplar[int.Parse(m.Groups[1].Value)] = json;
                cevapOlay.Set();
            }
        }
        catch { }
        lock (kilit) if (p == kendi) p = null;   // kapandı: sonraki istekte yeniden başlar
        cevapOlay.Set();
    }
    static void Oku(Stream s, byte[] b)
    {
        int o = 0;
        while (o < b.Length) { int n = s.Read(b, o, b.Length - o); if (n <= 0) throw new EndOfStreamException(); o += n; }
    }

    string Tek(string yon, string metin, int zamanAsimi)
    {
        int id; Process kendi;
        lock (kilit)
        {
            if (p == null || p.HasExited) Baslat();
            kendi = p;
            id = ++sonId;
            string istek = js.Serialize(new Dictionary<string, object> {
                { "id", id }, { "command", "Translate" },
                { "data", new Dictionary<string, object> { { "text", metin }, { "src", yon.Substring(0, 2) }, { "trg", yon.Substring(2) }, { "html", false } } } });
            var b = Encoding.UTF8.GetBytes(istek);
            gir.Write(BitConverter.GetBytes(b.Length), 0, 4); gir.Write(b, 0, b.Length); gir.Flush();
        }
        int bas = Environment.TickCount;
        while (true)
        {
            string json = null;
            lock (cevaplar) if (cevaplar.TryGetValue(id, out json)) cevaplar.Remove(id);
            if (json != null)
            {
                var d = js.DeserializeObject(json) as Dictionary<string, object>;
                var veri = d != null && d.ContainsKey("data") ? d["data"] as Dictionary<string, object> : null;
                if (d != null && d.ContainsKey("success") && d["success"] is bool && (bool)d["success"] && veri != null && veri.ContainsKey("target"))
                {
                    var t = veri["target"] as Dictionary<string, object>;
                    if (t != null && t["text"] is string) return (string)t["text"];
                }
                throw new Exception("yerel çeviri hatası: " + Regex.Replace(json, @"\s+", " "));
            }
            int kalan = zamanAsimi - (Environment.TickCount - bas);
            if (kendi.HasExited || kalan <= 0)
            {
                // Takıldı ya da kapandı: kapat, sonraki istekte yeniden başlasın
                lock (kilit) { try { if (!kendi.HasExited) kendi.Kill(); } catch { } if (p == kendi) p = null; }
                throw new TimeoutException("yerel çeviri yanıt vermedi");
            }
            cevapOlay.WaitOne(Math.Min(kalan, 200));
        }
    }

    public string Cevir(string metin, string kaynak, string hedef, int zamanAsimi = 8000)
    {
        var yol = Yol(kaynak, hedef);
        if (yol == null) throw new NotSupportedException(kaynak + "→" + hedef + " için model yok");
        string s = metin;
        foreach (var y in yol) s = Tek(y, s, zamanAsimi);
        return Regex.Replace(s, @"[ \t]+", " ").Trim();
    }

    public void Dispose()
    {
        lock (kilit) { try { if (p != null && !p.HasExited) p.Kill(); } catch { } p = null; }
    }
}

// ---------- Altyazı modu: ekrandaki yazıyı okur (Windows'un hazır OCR'ı, internetsiz) ----------
class EkranOkuyucu
{
    readonly Windows.Media.Ocr.OcrEngine motor;
    public readonly string Etiket, Kod;
    public Rectangle Kutu;      // son okunan altyazının resimdeki yeri
    public double Yukseklik;    // son okunan altyazının harf yüksekliği (piksel)
    public int SatirSayisi;     // son okunan altyazının satır sayısı

    // Maskeli resimde (yazı = siyah) r içindeki yazı piksellerinin sınırı
    static Rectangle MurekkepSiniri(byte[] b, int w, int h, Rectangle r)
    {
        r.Intersect(new Rectangle(0, 0, w, h));
        if (r.IsEmpty) return r;
        int x0 = r.Right, x1 = r.Left - 1, y0 = r.Bottom, y1 = r.Top - 1;
        for (int y = r.Top; y < r.Bottom; y++)
        {
            int i = (y * w + r.Left) * 4;
            for (int x = r.Left; x < r.Right; x++, i += 4)
                if (b[i] == 0)
                {
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (y < y0) y0 = y;
                    if (y > y1) y1 = y;
                }
        }
        return x1 < x0 ? r : Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1);
    }
    EkranOkuyucu(Windows.Media.Ocr.OcrEngine m, string etiket) { motor = m; Etiket = etiket; Kod = etiket.Substring(0, 2).ToLowerInvariant(); }

    // Yüklü OCR dilleri: etiket → görünen ad
    public static List<KeyValuePair<string, string>> Diller()
    {
        var l = new List<KeyValuePair<string, string>>();
        try { foreach (var d in Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages) l.Add(new KeyValuePair<string, string>(d.LanguageTag, d.NativeName)); } catch { }
        return l;
    }

    public static EkranOkuyucu Olustur(string etiket)
    {
        try
        {
            var m = Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(etiket));
            return m == null ? null : new EkranOkuyucu(m, etiket);
        }
        catch { return null; }
    }

    // Resimdeki altyazıyı okur. Altyazı genelde bölgedeki en büyük yazıdır: ondan belirgin küçük satırlar
    // (oynatıcı düğmeleri, süre, başlık) ve harf oranı düşük satırlar atılır. Satırlar boşlukla birleştirilir.
    // Altyazı rengi (beyaz/açık gri ya da sarı) olan pikseller siyah, gerisi beyaz: hareketli video
    // arka planı OCR'ı şaşırtıyordu, böylece "beyaz kâğıt üstünde siyah yazı" gibi temiz okunuyor.
    // Tampon her karede yeniden ayrılmaz (büyük dizi her seferinde çöp toplayıcıyı yoruyordu).
    public static void Kopyala(Bitmap bmp, ref byte[] b)
    {
        int w = bmp.Width, h = bmp.Height;
        if (b == null || b.Length != w * h * 4) b = new byte[w * h * 4];
        var bd = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try { Marshal.Copy(bd.Scan0, b, 0, b.Length); } finally { bmp.UnlockBits(bd); }
    }

    public static bool YaziRengi(int B, int G, int R)
    {
        if (R <= 175 || G <= 170) return false;   // hızlı ön eleme: iki koşul da R ve G'nin yüksek olmasını ister
        int mx = Math.Max(R, Math.Max(G, B)), mn = Math.Min(R, Math.Min(G, B));
        return (mn > 175 && mx - mn < 55) || (R > 190 && B < 110 && Math.Abs(R - G) < 60);
    }

    public static void Maskele(byte[] b)
    {
        for (int i = 0; i < b.Length; i += 4)
        {
            byte v = YaziRengi(b[i], b[i + 1], b[i + 2]) ? (byte)0 : (byte)255;
            b[i] = v; b[i + 1] = v; b[i + 2] = v; b[i + 3] = 255;
        }
    }

    // b: Maskele'den geçmiş resim
    // ortaX >= 0 ise (otomatik bulmada) ortası altyazının ortasından tol pikselden uzak satırlar atılır: bölgeye giren başka yazılar
    // cekirdek: asıl bölge (resim ondan biraz büyük okunur). Çekirdekteki satırlar alınır; dışındakiler yalnızca alınan bir
    // satıra bitişik ve hizalıysa (iki satırlık altyazının taşan satırı) eklenir. Boşsa resmin tamamı çekirdektir.
    public string Oku(byte[] b, int w, int h, double ortaX = -1, double tol = 0, Rectangle cekirdek = default(Rectangle))
    {
        var dw = new Windows.Storage.Streams.DataWriter();
        dw.WriteBytes(b);
        var sb = Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(dw.DetachBuffer(), Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, w, h);
        var sonuc = motor.RecognizeAsync(sb).Bekle(2000);
        sb.Dispose();
        Kutu = Rectangle.Empty;
        if (sonuc == null) return "";
        if (cekirdek.IsEmpty) cekirdek = new Rectangle(0, 0, w, h);
        var l = new List<Satir>();
        foreach (var s in sonuc.Lines)
        {
            string t = s.Text.Trim();
            int harf = 0, toplam = 0;
            foreach (char c in t) { if (char.IsLetter(c)) harf++; if (!char.IsWhiteSpace(c)) toplam++; }
            if (harf < 2 || harf < toplam * 0.5) continue;
            double yuk = 0, x0 = double.MaxValue, y0 = double.MaxValue, x1 = 0, y1 = 0;
            foreach (var k in s.Words)
            {
                var br = k.BoundingRect;
                yuk = Math.Max(yuk, br.Height);
                x0 = Math.Min(x0, br.X); y0 = Math.Min(y0, br.Y); x1 = Math.Max(x1, br.X + br.Width); y1 = Math.Max(y1, br.Y + br.Height);
            }
            if (x1 <= x0) continue;
            if (ortaX >= 0 && Math.Abs((x0 + x1) / 2 - ortaX) > Math.Max(tol, yuk * 1.5)) continue;
            l.Add(new Satir { Metin = t, Kutu = RectangleF.FromLTRB((float)x0, (float)y0, (float)x1, (float)y1), Yuk = yuk });
        }
        // Çekirdekte (yüksekliğinin en az yarısı içeride) olan satırlar ve aralarındaki en büyük harf boyu
        var ic = new bool[l.Count];
        double enBuyuk = 0;
        for (int i = 0; i < l.Count; i++)
        {
            var k = l[i].Kutu;
            double ortak = Math.Min(k.Bottom, cekirdek.Bottom) - Math.Max(k.Top, cekirdek.Top);
            ic[i] = ortak >= k.Height * 0.5 && k.Right > cekirdek.Left && k.Left < cekirdek.Right;
            if (ic[i]) enBuyuk = Math.Max(enBuyuk, l[i].Yuk);
        }
        // Boy sınırı %45: yalnızca küçük harfli satır ("a new one") uzun/kuyruklu harfli satırın ~yarısı kadar görünür
        var al = new bool[l.Count];
        for (int i = 0; i < l.Count; i++) al[i] = ic[i] && l[i].Yuk >= enBuyuk * 0.45;
        // Taşan satırlar: alınan bir satırın hemen üstünde/altında, onunla yatayda çakışan, benzer boyda
        for (bool degisti = true; degisti; )
        {
            degisti = false;
            for (int i = 0; i < l.Count; i++)
            {
                if (al[i] || l[i].Yuk < enBuyuk * 0.45 || l[i].Yuk > enBuyuk * 2.4) continue;
                var k = l[i].Kutu;
                for (int j = 0; j < l.Count; j++)
                {
                    if (!al[j]) continue;
                    var a = l[j].Kutu;
                    double bosluk = Math.Max(a.Top - k.Bottom, k.Top - a.Bottom);
                    double ox = Math.Abs((a.Left + a.Right) / 2 - (k.Left + k.Right) / 2);
                    bool cakisir = Math.Min(a.Right, k.Right) - Math.Max(a.Left, k.Left) > Math.Min(a.Width, k.Width) * 0.5 || ox < Math.Max(l[i].Yuk, l[j].Yuk) * 2;
                    double boy = Math.Max(l[i].Yuk, l[j].Yuk);
                    if (bosluk < boy * 0.9 && cakisir) { al[i] = true; degisti = true; break; }
                }
            }
        }
        // Alınan satırlar yukarıdan aşağı
        var secilen = new List<Satir>();
        for (int i = 0; i < l.Count; i++) if (al[i]) secilen.Add(l[i]);
        secilen.Sort((p, q) => p.Kutu.Top.CompareTo(q.Kutu.Top));
        var sbm = new StringBuilder();
        RectangleF kap = RectangleF.Empty;
        foreach (var s in secilen)
        {
            if (sbm.Length > 0) sbm.Append(' ');
            sbm.Append(s.Metin);
            kap = kap.IsEmpty ? s.Kutu : RectangleF.Union(kap, s.Kutu);
            enBuyuk = Math.Max(enBuyuk, s.Yuk);   // sade şeridin yazı boyu: alınan satırların en büyüğü
        }
        // Kalan satırların resimdeki kapladığı alan (sade görünümde İngilizce yazının üstünü örtmek için)
        Kutu = kap.IsEmpty ? Rectangle.Empty : Rectangle.FromLTRB((int)kap.Left, (int)kap.Top, (int)Math.Ceiling(kap.Right), (int)Math.Ceiling(kap.Bottom));
        // OCR kutusu yazıdan birkaç piksel büyük: maskedeki gerçek yazı piksellerine göre daralt (şerit altyazıya tam otursun)
        if (!Kutu.IsEmpty) Kutu = MurekkepSiniri(b, w, h, Kutu);
        SatirSayisi = secilen.Count;
        Yukseklik = enBuyuk;
        return Regex.Replace(sbm.ToString(), @"\s+", " ").Trim();
    }

    // Otomatik bulma için: resimdeki tüm yazı satırları (Maskele'den geçmiş resim), konum ve harf yüksekliğiyle
    public struct Satir { public string Metin; public RectangleF Kutu; public double Yuk; }
    public List<Satir> Satirlar(byte[] b, int w, int h)
    {
        var l = new List<Satir>();
        var dw = new Windows.Storage.Streams.DataWriter();
        dw.WriteBytes(b);
        var sb = Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(dw.DetachBuffer(), Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, w, h);
        var sonuc = motor.RecognizeAsync(sb).Bekle(4000);
        sb.Dispose();
        if (sonuc == null) return l;
        foreach (var s in sonuc.Lines)
        {
            string t = s.Text.Trim();
            int harf = 0, toplam = 0;
            foreach (char c in t) { if (char.IsLetter(c)) harf++; if (!char.IsWhiteSpace(c)) toplam++; }
            if (harf < 3 || harf < toplam * 0.6) continue;
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = 0, y1 = 0, yuk = 0;
            foreach (var k in s.Words)
            {
                var br = k.BoundingRect;
                x0 = Math.Min(x0, br.X); y0 = Math.Min(y0, br.Y);
                x1 = Math.Max(x1, br.X + br.Width); y1 = Math.Max(y1, br.Y + br.Height);
                yuk = Math.Max(yuk, br.Height);
            }
            if (x1 <= x0) continue;
            l.Add(new Satir { Metin = t, Kutu = RectangleF.FromLTRB((float)x0, (float)y0, (float)x1, (float)y1), Yuk = yuk });
        }
        return l;
    }

    public static uint EnBuyukBoyut { get { try { return Windows.Media.Ocr.OcrEngine.MaxImageDimension; } catch { return 2600; } } }

    // 0..1 benzerlik (yalnızca harf/rakamlar, küçük harf): OCR'ın kare kare ufak farklarını aynı altyazı saymak için
    public static double Benzerlik(string a, string b)
    {
        a = Sadelestir(a); b = Sadelestir(b);
        if (a.Length == 0 || b.Length == 0) return a.Length == b.Length ? 1 : 0;
        var d = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) d[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int onceki = d[0]; d[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int gecici = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), onceki + (a[i - 1] == b[j - 1] ? 0 : 1));
                onceki = gecici;
            }
        }
        return 1.0 - (double)d[b.Length] / Math.Max(a.Length, b.Length);
    }
    static string Sadelestir(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s.ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }
}

// ---------- Altyazıyı otomatik bulma ----------
// Ekranın tamamı ara ara okunur. Altyazının diğer yazılardan farkı: AYNI YERDE durur ama METNİ DEĞİŞİR,
// ve ORTALANMIŞTIR (farklı uzunluktaki satırların ortası aynı, sol kenarı farklı).
// - Menü, başlık, oynatıcı yazıları: yerinde durur ama metni değişmez → elenir
// - Yorumlar, sohbet, liste gibi kayan/sola yaslı yazılar: ortası tutmaz → elenir
// - Süre, saat: harf yok → zaten okunmaz
// Bir yerde en az 3 farklı (ya da altta ve çok belirgin ortalıysa 2) altyazı görülünce orası altyazı bölgesi olur.
class AltyaziBulucu
{
    class Iz
    {
        public double Ox, Alt, Yuk;              // yatay orta, alt kenar, harf yüksekliği (ekran pikseli)
        public float SolMin = float.MaxValue, SolMax = float.MinValue;
        public RectangleF Kapsam;
        public readonly List<string> Metinler = new List<string>();
        public string Son = "";
        public int SonGorulme;
    }
    readonly List<Iz> izler = new List<Iz>();
    public Rectangle Ekran;
    public byte[] TB, TIz, TIz2;    // tarama tamponları (her seferinde yeniden ayrılmasın)
    public double OrtaX, OrtaTol;   // bulunan altyazının yatay ortası (ekran) ve izin verilen sapma

    public void Sifirla() { izler.Clear(); }

    struct Blok { public string Metin; public RectangleF Kutu; public double Yuk; }

    // satirlar: ekran koordinatında. Dönen: altyazı bölgesi bulunduysa o bölge, yoksa Rectangle.Empty
    public Rectangle Ekle(List<EkranOkuyucu.Satir> satirlar, int simdi, out string aciklama)
    {
        aciklama = null;
        double enKucuk = Math.Max(12, Ekran.Height * 0.012);   // arayüz yazıları altyazıdan küçük olur
        // 1) Üst üste, ortaları hizalı, boyları benzer satırları tek blokta topla (iki satırlık altyazı)
        var l = new List<EkranOkuyucu.Satir>();
        foreach (var s in satirlar) if (s.Yuk >= enKucuk && s.Kutu.Width < Ekran.Width * 0.95f) l.Add(s);
        l.Sort((a, b) => a.Kutu.Top.CompareTo(b.Kutu.Top));
        var bloklar = new List<Blok>();
        var kullanildi = new bool[l.Count];
        for (int i = 0; i < l.Count; i++)
        {
            if (kullanildi[i]) continue;
            kullanildi[i] = true;
            var k = l[i].Kutu; double yuk = l[i].Yuk; string m = l[i].Metin;
            for (int j = i + 1; j < l.Count; j++)
            {
                if (kullanildi[j]) continue;
                var s = l[j];
                double ox1 = k.Left + k.Width / 2, ox2 = s.Kutu.Left + s.Kutu.Width / 2;
                bool hizali = Math.Abs(ox1 - ox2) < Math.Max(yuk * 2, Ekran.Width * 0.03);
                bool yakin = s.Kutu.Top - k.Bottom < Math.Max(yuk, s.Yuk) * 0.9 && s.Kutu.Top > k.Top;
                bool benzer = s.Yuk > yuk * 0.45 && s.Yuk < yuk * 2.2;   // yalnızca küçük harfli satır daha alçak görünür
                if (hizali && yakin && benzer) { kullanildi[j] = true; k = RectangleF.Union(k, s.Kutu); yuk = Math.Max(yuk, s.Yuk); m += " " + s.Metin; }
            }
            bloklar.Add(new Blok { Metin = m, Kutu = k, Yuk = yuk });
        }

        // 2) Blokları önceki taramalardaki izlerle eşle (alt kenar ve yatay orta aynı yerde mi)
        foreach (var b in bloklar)
        {
            double ox = b.Kutu.Left + b.Kutu.Width / 2, alt = b.Kutu.Bottom;
            Iz iz = null;
            foreach (var z in izler)
                if (Math.Abs(z.Ox - ox) < Math.Max(Ekran.Width * 0.03, z.Yuk * 1.5) && Math.Abs(z.Alt - alt) < z.Yuk * 1.2 &&
                    b.Yuk > z.Yuk * 0.7 && b.Yuk < z.Yuk * 1.4) { iz = z; break; }
            if (iz == null) { iz = new Iz { Ox = ox, Alt = alt, Yuk = b.Yuk, Kapsam = b.Kutu }; izler.Add(iz); }
            else
            {
                iz.Ox = iz.Ox * 0.7 + ox * 0.3; iz.Alt = iz.Alt * 0.7 + alt * 0.3; iz.Yuk = iz.Yuk * 0.7 + b.Yuk * 0.3;
                iz.Kapsam = RectangleF.Union(iz.Kapsam, b.Kutu);
            }
            iz.SonGorulme = simdi;
            iz.SolMin = Math.Min(iz.SolMin, b.Kutu.Left); iz.SolMax = Math.Max(iz.SolMax, b.Kutu.Left);
            if (EkranOkuyucu.Benzerlik(b.Metin, iz.Son) < 0.75)
            {
                bool yeni = true;
                foreach (var e in iz.Metinler) if (EkranOkuyucu.Benzerlik(e, b.Metin) >= 0.75) { yeni = false; break; }
                if (yeni) { iz.Metinler.Add(b.Metin); if (iz.Metinler.Count > 20) iz.Metinler.RemoveAt(0); }
            }
            iz.Son = b.Metin;
        }
        izler.RemoveAll(z => simdi - z.SonGorulme > 90000);

        // 3) Altyazı olabilecek en iyi iz
        Iz enIyi = null;
        foreach (var z in izler)
        {
            int n = z.Metinler.Count;
            double solFark = z.SolMax - z.SolMin;
            bool altta = z.Alt > Ekran.Top + Ekran.Height * 0.55;
            bool olur = (n >= 3 && solFark >= z.Yuk * 2) || (n >= 2 && altta && solFark >= z.Yuk * 3);
            if (olur && (enIyi == null || n > enIyi.Metinler.Count)) enIyi = z;
        }
        if (enIyi == null) return Rectangle.Empty;
        aciklama = enIyi.Metinler.Count + " farklı altyazı: \"" + string.Join("\" / \"", enIyi.Metinler.ToArray()) + "\"";
        return Bolge(enIyi);
    }

    // İzden okunacak bölge: altyazının ortasına göre geniş, yukarı doğru 3 satıra kadar yer (altyazı alttan büyür)
    Rectangle Bolge(Iz z)
    {
        OrtaX = z.Ox; OrtaTol = Math.Max(Ekran.Width * 0.03, z.Yuk * 1.5);
        double yarim = Math.Max(Math.Max(z.Kapsam.Width * 0.75, z.Yuk * 16), Ekran.Width * 0.22);
        double sol = Math.Max(Ekran.Left, z.Ox - yarim), sag = Math.Min(Ekran.Right, z.Ox + yarim);
        double ust = Math.Max(Ekran.Top, Math.Min(z.Kapsam.Top, z.Alt - z.Yuk * 4.2) - z.Yuk * 0.4);
        double alt = Math.Min(Ekran.Bottom, z.Alt + z.Yuk * 0.8);
        return Rectangle.FromLTRB((int)sol, (int)ust, (int)Math.Ceiling(sag), (int)Math.Ceiling(alt));
    }
}

// Ekranda sürükleyerek altyazı bölgesi seçtirir (Esc: vazgeç)
class BolgeSecici : Form
{
    Point bas; bool suruk; Rectangle secim;
    public Rectangle Sonuc;
    readonly Rectangle eski;
    public BolgeSecici(Rectangle mevcut)
    {
        eski = mevcut;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
        Bounds = SystemInformation.VirtualScreen; TopMost = true; ShowInTaskbar = false;
        BackColor = Color.Black; Opacity = 0.45; DoubleBuffered = true; Cursor = Cursors.Cross; KeyPreview = true;
    }
    Rectangle Ekrana(Rectangle r) { r.Offset(Left, Top); return r; }
    Rectangle Forma(Rectangle r) { r.Offset(-Left, -Top); return r; }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } base.OnKeyDown(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; Close(); return; }
        bas = e.Location; suruk = true; secim = Rectangle.Empty; Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!suruk) return;
        secim = Rectangle.FromLTRB(Math.Min(bas.X, e.X), Math.Min(bas.Y, e.Y), Math.Max(bas.X, e.X), Math.Max(bas.Y, e.Y));
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!suruk) return;
        suruk = false;
        if (secim.Width >= 60 && secim.Height >= 20) { Sonuc = Ekrana(secim); DialogResult = DialogResult.OK; Close(); }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var p = new Pen(Color.FromArgb(62, 230, 193), 3)) g.DrawRectangle(p, suruk ? secim : Forma(eski));
        var ana = Forma(Screen.PrimaryScreen.Bounds);
        using (var f = new Font("Segoe UI Semibold", 20))
            TextRenderer.DrawText(g, Program.L("Altyazının çıktığı bölgeyi fareyle sürükleyerek seç  (Esc: vazgeç)", "Drag with the mouse to select where subtitles appear  (Esc: cancel)"), f,
                new Rectangle(ana.X, ana.Y + 40, ana.Width, 60), Color.White, TextFormatFlags.HorizontalCenter);
    }
}

class Pencere : Form
{
    readonly string klasor, onbellek;
    readonly object kilit = new object();
    volatile bool kapaniyor;

    // Çalar bilgisi (arka plan iş parçası günceller)
    string sarkiAdi = "";
    string anahtar = "";
    double pozisyon;          // sn
    DateTime pozZamani = DateTime.UtcNow;
    bool caliyor;
    double sure;
    Sozler sozler;
    string durum = Program.L("Çalan şarkı bekleniyor…", "Waiting for a song to play…");
    int nesil;

    // Mod: "sarki" ya da "altyazi". (Dinleme/Normal modu şimdilik kaldırıldı.)
    string mod = "sarki";
    string nOrj = "", nTr = "", nDurum = Program.L("Altyazı bekleniyor…", "Waiting for subtitles…");
    DateTime nZaman = DateTime.UtcNow;
    // Ekrandaki parça: numarası, metin sürümü, gösterilen çevirinin sürümü
    int nNo = -1, nSurum, nTrSurum;
    // Çeviri isteği (yalnızca en yenisi): parça no, sürüm, metin
    int cNo, cSurum; string cMetin, cDil; bool cVar, cAra;
    readonly AutoResetEvent ceviriOlay = new AutoResetEvent(false);
    int sonIstek;   // son çeviri isteğinin zamanı (TickCount)
    string bOnceki, bOncekiCeviri; int bOncekiZaman;   // bağlam: son çevrilen altyazı (bölünmüş cümleler için)
    readonly Dictionary<string, string> ceviriOnbellek = new Dictionary<string, string>();

    // Altyazı modu (ekrandaki altyazıyı okuyup çevirir)
    volatile bool altyaziMi;
    Rectangle bolge;            // ekran koordinatı
    volatile bool bolgeVar;     // kullanıcı bölge seçti mi
    // Otomatik bulma (settings.ini: AltyaziOtomatik): ekran taranır, altyazının yeri kendiliğinden bulunur
    volatile bool otomatik, otoKilit, otoSifirla;
    Rectangle otoBolge;         // otomatik bulunan bölge (ekran koordinatı)
    readonly AltyaziBulucu bulucu = new AltyaziBulucu();
    bool BolgeHazir { get { return bolgeVar || otomatik; } }
    volatile string altyaziDili; // OCR dil etiketi (ör. en-US)
    int ocrMs;                  // son okuma süresi (başlıkta gösterilir)
    bool nKayboldu = true;      // ekranda şu an altyazı yok
    Rectangle nKutu;            // son altyazının ekrandaki yeri
    double nYuk;                // son altyazının harf yüksekliği
    int nSatir;                 // son altyazının satır sayısı

    // Sade altyazı: pencere gizlenir, altyazının üstünde yalnızca çeviri görünür
    bool sade;
    SadeKatman katman;
    NotifyIcon tepsi;
    ContextMenuStrip sadeMenu;
    string sadeImza = "";
    Bitmap sadeSon;             // önizleme için son çizilen kare
    Point sadeKonum;

    // Görünüm
    int yaziBoyu, ofsetMs;
    string gosterilen = "";
    readonly Dictionary<float, Font> fontlar = new Dictionary<float, Font>();
    readonly Font baslikFont = new Font("Segoe UI", 8.5f);
    // Renkler o anki temadan (Tema.Su)
    static Color zemin { get { return Tema.Su.Zemin; } }
    static Color orjRenk { get { return Tema.Su.Orj; } }
    static Color trRenk { get { return Tema.Su.Vurgu; } }
    static Color soluk { get { return Tema.Su.Soluk; } }
    // Yazı tipi (settings.ini: YaziTipi, KalinYazi, YaziBoyu, SadeOlcek)
    string yaziTipi = "Segoe UI Semibold";
    bool kalin;
    int sadeOlcek = 100;        // sade altyazıda çeviri yazısı, orijinal altyazıya göre yüzde
    // Sade altyazı görünümü (settings.ini SadeGorunum): "klasik" (koyu kutu, her altyazıya göre boyutlanır),
    // "sabit" (koyu kutu, en büyük altyazıya göre büyür, küçülmez), "video" (kutu yok, İngilizce videonun renkleriyle örtülür)
    string sadeGorunum = "klasik";
    int sadeOpak = 95;          // koyu kutunun opaklığı (%; SadeOpaklik, 40–100). 100 → pencerede 0,999 (SadeKatman.Ciz)
    readonly System.Windows.Forms.Timer zamanlayici = new System.Windows.Forms.Timer();
    ContextMenuStrip menu;

    // Deneme modu
    readonly string denemeSanatci, denemeBaslik, onizlemeDosya;
    readonly double denemeBaslangic, onizlemeBekle;
    readonly bool onizlemeFare;
    readonly string hakkindaResim;   // --hakkinda-resim: Hakkında penceresini resme çizip kapanır
    readonly bool hataDene;          // --hata-dene: çökme yakalayıcıyı sınamak için kasıtlı hata

    public Pencere(string[] args)
    {
        klasor = Program.ExeKlasoru;                             // program dosyaları (translation\)
        onbellek = Path.Combine(Program.VeriKlasoru, "cache");  // ayarlar ve önbellek: Program.VeriKlasoru
        Ayarlar.Yukle(Program.VeriKlasoru);

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--deneme" && i + 2 < args.Length) { denemeSanatci = args[i + 1]; denemeBaslik = args[i + 2]; i += 2; }
            else if (args[i] == "--baslangic" && i + 1 < args.Length) denemeBaslangic = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else if (args[i] == "--onizleme" && i + 2 < args.Length) { onizlemeDosya = args[i + 1]; onizlemeBekle = double.Parse(args[i + 2], System.Globalization.CultureInfo.InvariantCulture); i += 2; }
            else if (args[i] == "--mod" && i + 1 < args.Length) mod = args[++i];
            else if (args[i] == "--fare") onizlemeFare = true;   // önizlemede fare üstündeymiş gibi çiz
            else if (args[i] == "--kayit" && i + 1 < args.Length) Kayit.Dosya = args[++i];
            else if (args[i] == "--hakkinda-resim" && i + 1 < args.Length) hakkindaResim = args[++i];
            else if (args[i] == "--hata-dene") hataDene = true;
        }

        // Tema ve yazı tipi (--tema / --yazitipi / --boyut yalnızca denemede, kaydedilmez)
        Tema.Su = Tema.Bul(Ayarlar.Metin("Tema", "ametist"));
        yaziTipi = Ayarlar.Metin("YaziTipi", "Segoe UI Semibold");
        kalin = Ayarlar.Evet("KalinYazi", false);
        sadeOlcek = Math.Max(50, Math.Min(200, Ayarlar.Sayi("SadeOlcek", 100)));
        sadeGorunum = GorunumKodu(Ayarlar.Metin("SadeGorunum", "klasik"));
        int sgi = Array.IndexOf(args, "--sade-gorunum");
        if (sgi >= 0 && sgi + 1 < args.Length) sadeGorunum = GorunumKodu(args[sgi + 1]);
        sadeOpak = Math.Max(40, Math.Min(100, Ayarlar.Sayi("SadeOpaklik", 95)));
        sadeKutuRenk = Ayarlar.Metin("SadeKutuRengi", ""); sadeYaziRenk = Ayarlar.Metin("SadeYaziRengi", "");
        SadeKatman.Ozel = RenkCoz(sadeKutuRenk, Color.Empty);
        int ti = Array.IndexOf(args, "--tema");
        if (ti >= 0 && ti + 1 < args.Length) Tema.Su = Tema.Bul(args[ti + 1]);
        int yi = Array.IndexOf(args, "--yazitipi");
        if (yi >= 0 && yi + 1 < args.Length) yaziTipi = args[yi + 1];

        // Çeviri: hedef dil ve motor (bilgisayardaki model önce / internet önce)
        Servis.Hedef = Ayarlar.Metin("HedefDil", Program.Tr ? "tr" : "en");   // uluslararası sürümde varsayılan: İngilizceye
        Servis.YerelOnce = Ayarlar.Metin("CeviriMotoru", "yerel") != "internet";
        int hi = Array.IndexOf(args, "--hedef");
        if (hi >= 0 && hi + 1 < args.Length) Servis.Hedef = args[hi + 1];
        int mi = Array.IndexOf(args, "--motor");
        if (mi >= 0 && mi + 1 < args.Length) Servis.YerelOnce = args[mi + 1] != "internet";
        if (Servis.EskiMotorlar) Servis.Yerel = new YerelCeviri(klasor);
        Servis.Opus = new OpusCeviri(klasor);
        // Model büyük (~530 MB): açılışta arka planda yüklenir, ilk çeviri beklemesin
        if (Servis.Opus.Var && Servis.Hedef == "tr")
            new Thread(() => Servis.Opus.Isit("en", "tr")) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        bool modArg = Array.IndexOf(args, "--mod") >= 0;
        if (!modArg) mod = Ayarlar.Metin("Mod", "sarki");
        if (mod != "altyazi") mod = "sarki";   // eski "normal" ayarı şarkı moduna döner
        altyaziMi = mod == "altyazi";

        // Altyazı bölgesi: kullanıcı seçmeden okuma başlamaz (yoksa ekrandaki her yazı çevriliyordu)
        string bs = Ayarlar.Metin("AltyaziBolge", "");
        int ab = Array.IndexOf(args, "--altyazi-bolge");
        if (ab >= 0 && ab + 1 < args.Length) bs = args[ab + 1];
        var bp = bs.Split(',');
        int bx, by, bw, bh;
        if (bp.Length == 4 && int.TryParse(bp[0], out bx) && int.TryParse(bp[1], out by) && int.TryParse(bp[2], out bw) && int.TryParse(bp[3], out bh) && bw >= 60 && bh >= 20)
            { bolge = new Rectangle(bx, by, bw, bh); bolgeVar = true; }
        otomatik = Ayarlar.Evet("AltyaziOtomatik", !bolgeVar);   // bölge hiç seçilmemişse varsayılan: otomatik
        if (ab >= 0) otomatik = false;
        if (Array.IndexOf(args, "--oto") >= 0) otomatik = true;
        if (altyaziMi && !BolgeHazir && onizlemeDosya == null) Shown += (s, e) => BeginInvoke((Action)BolgeSec);
        altyaziDili = Ayarlar.Metin("AltyaziDili", "");
        // Altyazı dili hedef dille aynıysa hiçbir şey çevrilmez (yanlışlıkla seçilmiş olabilir) → yeniden otomatik seç
        if (altyaziDili.Length >= 2 && Servis.Hedef != null &&
            altyaziDili.Substring(0, 2).Equals(Servis.Hedef, StringComparison.OrdinalIgnoreCase)) altyaziDili = "";
        if (altyaziDili.Length == 0)
        {
            var dl = EkranOkuyucu.Diller();
            altyaziDili = "en-US";
            bool enVar = false;
            foreach (var d in dl) if (d.Key.StartsWith("en")) { altyaziDili = d.Key; enVar = true; break; }
            if (!enVar && dl.Count > 0) altyaziDili = dl[0].Key;
        }

        Text = Program.Ad;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        MaximizeBox = false;
        BackColor = zemin;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        MinimumSize = new Size(380, 110);
        try { Icon = Logo.Ikon(Tema.Su); } catch { }   // logo temanın renkleriyle

        var ekran = Screen.PrimaryScreen.WorkingArea;
        int w = Ayarlar.Sayi("Genislik", 520), h = Ayarlar.Sayi("Yukseklik", 160);
        int x = Ayarlar.Sayi("X", ekran.Right - w - 20), y = Ayarlar.Sayi("Y", ekran.Bottom - h - 20);
        var r = new Rectangle(x, y, w, h);
        bool gorunur = false;
        foreach (var sc in Screen.AllScreens) if (sc.WorkingArea.IntersectsWith(r)) gorunur = true;
        if (!gorunur) r = new Rectangle(ekran.Right - w - 20, ekran.Bottom - h - 20, w, h);
        Bounds = r;

        TopMost = Ayarlar.Evet("UstteKal", true);
        Opacity = Ayarlar.Sayi("Saydamlik", 92) / 100.0;
        yaziBoyu = Math.Max(8, Math.Min(48, Ayarlar.Sayi("YaziBoyu", 14)));
        int bi = Array.IndexOf(args, "--boyut");
        if (bi >= 0 && bi + 1 < args.Length) yaziBoyu = int.Parse(args[bi + 1]);
        ofsetMs = Ayarlar.Sayi("SenkronMs", 0);

        MenuKur();
        // Deneme: --menu-yaz dosya.txt → ⚙ menüsünün ağacını (o anki moda göre görünenler) yazar ve çıkar
        int myi = Array.IndexOf(args, "--menu-yaz");
        if (myi >= 0 && myi + 1 < args.Length)
        {
            var sb = new StringBuilder();
            menu.Show(-3000, -3000); menu.Close();   // Opening çalışsın (görünürlükler)
            Action<ToolStripItemCollection, int> yaz = null;
            yaz = (c, d) =>
            {
                foreach (ToolStripItem it in c)
                {
                    if (!it.Available && d == 0) continue;
                    var mo = it as ToolStripMenuItem;
                    if (mo != null) mo.DropDown.Show(-3000, -3000);   // alt menünün DropDownOpening'i çalışsın (işaretler)
                    sb.Append(new string(' ', d * 4)).Append(it is ToolStripSeparator ? "────" : ((mo != null && mo.Checked ? "✓ " : "") + it.Text + (it.Enabled ? "" : "  [pasif]"))).AppendLine();
                    if (mo != null) { if (mo.HasDropDownItems) yaz(mo.DropDownItems, d + 1); mo.DropDown.Close(); }
                }
            };
            yaz(menu.Items, 0);
            File.WriteAllText(args[myi + 1], sb.ToString(), new UTF8Encoding(false));
            Environment.Exit(0);
        }
        zamanlayici.Interval = 100;
        zamanlayici.Tick += (s, e) => Guncelle();
        zamanlayici.Start();

        var t = new Thread(denemeSanatci != null ? (ThreadStart)DenemeDongusu : CalarDongusu) { IsBackground = true };
        t.Start();
        new Thread(CeviriDongusu) { IsBackground = true }.Start();
        new Thread(AltyaziDongusu) { IsBackground = true }.Start();
        if (Array.IndexOf(args, "--sade") >= 0 && altyaziMi && BolgeHazir) Shown += (s, e) => BeginInvoke((Action)(() => SadeDegis(true)));
        if (hakkindaResim != null) Shown += (s, e) => BeginInvoke((Action)(() => { HakkindaGoster(hakkindaResim); Close(); }));
        if (hataDene) Shown += (s, e) => BeginInvoke((Action)(() => { throw new InvalidOperationException("Deneme hatası (--hata-dene)"); }));

        if (onizlemeDosya != null)
        {
            var oz = new System.Windows.Forms.Timer { Interval = (int)(onizlemeBekle * 1000) };
            oz.Tick += (s, e) =>
            {
                oz.Stop(); Guncelle();
                if (sade) { SadeOnizlemeKaydet(); Close(); return; }
                using (var bmp = new Bitmap(Width, Height)) { DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height)); bmp.Save(onizlemeDosya); }
                Close();
            };
            oz.Start();
        }
    }

    // ---------- Menü ----------
    // Menüler mod'a göre sadeleşir: yalnızca o anki moda ait ayarlar görünür.
    ToolStripMenuItem[] HedefOgeleri()
    {
        var hedefler = Servis.Yerel != null ? Servis.Yerel.Diller() : Servis.Opus.Diller();
        foreach (var k0 in new[] { "tr", "en" }) if (!hedefler.Contains(k0)) hedefler.Add(k0);
        var l = new List<ToolStripMenuItem>();
        foreach (var k0 in hedefler)
        {
            string k = k0;
            var it = new ToolStripMenuItem(DilAdi(k)) { Tag = k };
            it.Click += (s, e) => HedefDegis(k);
            l.Add(it);
        }
        return l.ToArray();
    }

    static void Isaretle(ToolStripItemCollection c, object deger)
    {
        foreach (ToolStripItem it in c)
        {
            var mi = it as ToolStripMenuItem;
            if (mi != null && mi.Tag != null) mi.Checked = mi.Tag.Equals(deger);
        }
    }

    void HedefDegis(string k)
    {
        if (Servis.Hedef == k) return;
        Servis.Hedef = k; Ayarlar.Yaz("HedefDil", k); Ayarlar.Kaydet();
        lock (ceviriOnbellek) ceviriOnbellek.Clear();
        lock (kilit) { nTr = ""; anahtar = ""; }   // şarkı modunda sözler yeni dile göre yeniden yüklenir
        gosterilen = ""; Invalidate();
    }

    void UstteDegis()
    {
        TopMost = !TopMost;
        Ayarlar.Yaz("UstteKal", TopMost ? 1 : 0); Ayarlar.Kaydet();
        Invalidate();
    }

    void MenuKur()
    {
        var yf = new Font("Segoe UI", 9.5f);
        menu = new ContextMenuStrip { Font = yf };

        // Çeviri dili için ayrı küçük menü (başlıktaki "→ TR" düğmesi açar)
        dilMenusu = new ContextMenuStrip { Font = yf };
        dilMenusu.Items.Add(new ToolStripMenuItem(Program.L("Çeviri dili", "Translation language")) { Enabled = false });
        dilMenusu.Items.Add(new ToolStripSeparator());
        dilMenusu.Items.AddRange(HedefOgeleri());
        dilMenusu.Opening += (s, e) => Isaretle(dilMenusu.Items, Servis.Hedef);

        // Mod
        var mSarki = new ToolStripMenuItem(Program.L("♪  Şarkı modu  (sözleri bulur)", "♪  Song mode  (finds the lyrics)"));
        var mAltyazi = new ToolStripMenuItem(Program.L("▤  Altyazı modu  (ekrandaki altyazıyı okur)", "▤  Subtitle mode  (reads on-screen subtitles)"));
        mSarki.Click += (s, e) => ModDegis("sarki");
        mAltyazi.Click += (s, e) => ModDegis("altyazi");

        // Altyazı moduna özel
        var bolgeSec = new ToolStripMenuItem(Program.L("Altyazı bölgesini seç…", "Select subtitle area…"));
        bolgeSec.Click += (s, e) => BolgeSec();
        var otoOge = new ToolStripMenuItem(Program.L("Altyazıyı otomatik bul  (bölge seçmeden)", "Find subtitles automatically  (no area needed)"));
        otoOge.Click += (s, e) => OtoDegis(!otomatik);
        var sadeOge = new ToolStripMenuItem(Program.L("Sade altyazıyı aç  (yalnızca çeviri)", "Open clean subtitles  (translation only)"));
        sadeOge.Click += (s, e) => SadeDegis(true);
        var gorunumOge = SadeGorunumMenusu();
        var ocrMenu = new ToolStripMenuItem(Program.L("Altyazının dili", "Subtitle language"));
        foreach (var d in EkranOkuyucu.Diller())
        {
            string k = d.Key;
            var it = new ToolStripMenuItem(d.Value) { Tag = k };
            it.Click += (s, e) => { altyaziDili = k; Ayarlar.Yaz("AltyaziDili", k); Ayarlar.Kaydet(); gosterilen = ""; };
            ocrMenu.DropDownItems.Add(it);
        }
        var ekDil = new ToolStripMenuItem(Program.L("Başka dil ekle… (Windows ayarları)", "Add another language… (Windows settings)"));
        ekDil.Click += (s, e) =>
        {
            MessageBox.Show(Program.L("Başka bir dilin altyazısını okumak için o dili Windows'a ekle:\nAyarlar → Zaman ve dil → Dil → Dil ekle.\nDil eklenince programı yeniden başlat; menüde görünür.", "To read subtitles in another language, add that language to Windows:\nSettings → Time & language → Language → Add a language.\nThen restart the app; it will appear in the menu."), Program.L("Altyazının dili", "Subtitle language"));
            try { Process.Start("ms-settings:regionlanguage"); } catch { }
        };
        ocrMenu.DropDownItems.Add(new ToolStripSeparator());
        ocrMenu.DropDownItems.Add(ekDil);
        ocrMenu.DropDownOpening += (s, e) => Isaretle(ocrMenu.DropDownItems, altyaziDili);

        // Şarkı moduna özel
        var senk = new ToolStripMenuItem(Program.L("Söz zamanlaması", "Lyrics timing"));
        var ileri = new ToolStripMenuItem(Program.L("Sözler geç kalıyor → 0,5 sn öne al", "Lyrics are late → shift 0.5 s earlier"));
        var geri = new ToolStripMenuItem(Program.L("Sözler erken geliyor → 0,5 sn geri al", "Lyrics are early → shift 0.5 s later"));
        var sifir = new ToolStripMenuItem(Program.L("Sıfırla", "Reset"));
        ileri.Click += (s, e) => OfsetDegis(500);
        geri.Click += (s, e) => OfsetDegis(-500);
        sifir.Click += (s, e) => OfsetDegis(-ofsetMs);
        senk.DropDownItems.AddRange(new ToolStripItem[] { ileri, geri, new ToolStripSeparator(), sifir });
        senk.DropDownOpening += (s, e) => sifir.Text = Program.L("Sıfırla (şu an ", "Reset (now") + (ofsetMs / 1000.0).ToString("+0.0;-0.0;0") + Program.L(" sn)", " s)");
        var yenile = new ToolStripMenuItem(Program.L("Sözleri yeniden indir", "Download lyrics again"));
        yenile.Click += (s, e) =>
        {
            string a; lock (kilit) a = anahtar;
            if (a.Length == 0) return;
            try { File.Delete(OnbellekDosyasi(a)); } catch { }
            lock (kilit) anahtar = "";   // döngü yeniden yükleyecek
        };

        // Çeviri
        var hedefMenu = new ToolStripMenuItem(Program.L("Çeviri dili", "Translation language"));
        hedefMenu.DropDownItems.AddRange(HedefOgeleri());
        hedefMenu.DropDownOpening += (s, e) => Isaretle(hedefMenu.DropDownItems, Servis.Hedef);
        var motorMenu = new ToolStripMenuItem(Program.L("Çeviri motoru", "Translation engine"));
        var mYerel = new ToolStripMenuItem(Program.L("Bilgisayarda (internetsiz, sınırsız — önerilen)", "On this computer (offline, unlimited — recommended)"));
        var mInternet = new ToolStripMenuItem(Program.L("İnternet önce (Google; bazen engellenebilir)", "Internet first (Google; may sometimes be blocked)"));
        mYerel.Click += (s, e) => { Servis.YerelOnce = true; Ayarlar.Yaz("CeviriMotoru", "yerel"); Ayarlar.Kaydet(); };
        mInternet.Click += (s, e) => { Servis.YerelOnce = false; Ayarlar.Yaz("CeviriMotoru", "internet"); Ayarlar.Kaydet(); };
        motorMenu.DropDownItems.AddRange(new ToolStripItem[] { mYerel, mInternet });
        motorMenu.DropDownOpening += (s, e) =>
        {
            if (Servis.Yerel == null) return;   // eski motorlar pasif
            mYerel.Checked = Servis.YerelOnce; mInternet.Checked = !Servis.YerelOnce;
            mYerel.Enabled = Servis.Yerel.Var;
            if (!Servis.Yerel.Var) mYerel.Text = Program.L("Bilgisayarda (model bulunamadı: translation klasörü)", "On this computer (no model found in the translation folder)");
        };
        if (!Servis.EskiMotorlar)
        {
            // Şimdilik tek motor: OPUS-MT (eski motorlar pasif)
            motorMenu.DropDownItems.Clear();
            motorMenu.DropDownItems.Add(new ToolStripMenuItem(Servis.Opus.Var
                ? Program.L("OPUS-MT — bilgisayarda, internetsiz", "OPUS-MT — on this computer, offline")
                : Program.L("OPUS-MT — model bulunamadı (translation\\opus)", "OPUS-MT — model not found (translation\\opus)")) { Checked = Servis.Opus.Var, Enabled = false });
        }

        // Görünüm: tema, yazı tipi, yazı boyutu
        var tema = new ToolStripMenuItem(Program.L("Tema", "Theme"));
        foreach (var t0 in Tema.Hepsi)
        {
            var t = t0;
            var it = new ToolStripMenuItem(t.Ad) { Tag = t.Kod, Image = TemaOrnegi(t) };
            it.Click += (s, e) => TemaDegis(t);
            tema.DropDownItems.Add(it);
        }
        tema.DropDownOpening += (s, e) => Isaretle(tema.DropDownItems, Tema.Su.Kod);

        var yaziTip = new ToolStripMenuItem(Program.L("Yazı tipi", "Font"));
        var yuklu = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in FontFamily.Families) yuklu.Add(f.Name);
        foreach (var ad0 in new[] { "Segoe UI Semibold", "Segoe UI", "Bahnschrift", "Calibri", "Arial", "Verdana", "Tahoma",
                                     "Trebuchet MS", "Georgia", "Cambria", "Consolas", "Comic Sans MS" })
        {
            if (!yuklu.Contains(ad0)) continue;
            string ad = ad0;
            var it = new ToolStripMenuItem(ad == "Segoe UI Semibold" ? ad + Program.L("  (varsayılan)", "  (default)") : ad) { Tag = ad };
            try { it.Font = new Font(ad, 9.5f); } catch { }   // her ad kendi yazı tipiyle görünür
            it.Click += (s, e) => YaziTipiDegis(ad, kalin);
            yaziTip.DropDownItems.Add(it);
        }
        var digerTip = new ToolStripMenuItem(Program.L("Diğer yazı tipleri…", "More fonts…"));
        digerTip.Click += (s, e) => YaziTipiSec();
        var kalinOge = new ToolStripMenuItem(Program.L("Kalın", "Bold"));
        kalinOge.Click += (s, e) => YaziTipiDegis(yaziTipi, !kalin);
        yaziTip.DropDownItems.Add(new ToolStripSeparator());
        yaziTip.DropDownItems.Add(kalinOge);
        yaziTip.DropDownItems.Add(digerTip);
        yaziTip.DropDownOpening += (s, e) =>
        {
            Isaretle(yaziTip.DropDownItems, yaziTipi);
            kalinOge.Checked = kalin;
            bool listede = false;
            foreach (ToolStripItem x in yaziTip.DropDownItems) if (yaziTipi.Equals(x.Tag)) listede = true;
            digerTip.Text = listede ? Program.L("Diğer yazı tipleri…", "More fonts…") : Program.L("Diğer yazı tipleri…  (şu an: ", "More fonts…  (current:") + yaziTipi + ")";
            digerTip.Checked = !listede;
        };

        var yazi = new ToolStripMenuItem(Program.L("Yazı boyutu", "Text size"));
        var buyut = new ToolStripMenuItem(Program.L("Büyüt  (Ctrl + fare tekeri)", "Larger  (Ctrl + mouse wheel)"));
        var kucult = new ToolStripMenuItem(Program.L("Küçült", "Smaller"));
        buyut.Click += (s, e) => YaziBoyuDegis(yaziBoyu + 1);
        kucult.Click += (s, e) => YaziBoyuDegis(yaziBoyu - 1);
        yazi.DropDownItems.AddRange(new ToolStripItem[] { buyut, kucult, new ToolStripSeparator() });
        foreach (var b in new[] { new object[] { Program.L("Küçük", "Small"), 11 }, new object[] { Program.L("Orta", "Medium"), 14 }, new object[] { Program.L("Büyük", "Large"), 18 },
                                  new object[] { Program.L("Çok büyük", "Extra large"), 23 }, new object[] { Program.L("Dev", "Huge"), 30 } })
        {
            int v = (int)b[1];
            var it = new ToolStripMenuItem((string)b[0] + "  (" + v + ")") { Tag = v };
            it.Click += (s, e) => YaziBoyuDegis(v);
            yazi.DropDownItems.Add(it);
        }
        yazi.DropDownOpening += (s, e) =>
        {
            Isaretle(yazi.DropDownItems, yaziBoyu);
            buyut.Text = Program.L("Büyüt  (şu an ", "Larger  (now") + yaziBoyu + Program.L("; Ctrl + fare tekeri)", "; Ctrl + mouse wheel)");
            buyut.Enabled = yaziBoyu < 48; kucult.Enabled = yaziBoyu > 8;
        };
        var saydam = new ToolStripMenuItem(Program.L("Saydamlık", "Opacity"));
        foreach (int v0 in new[] { 100, 92, 80, 65 })
        {
            int v = v0;
            var it = new ToolStripMenuItem(Program.L("%" + v, v + "%")) { Tag = v };
            it.Click += (s, e) => { Opacity = v / 100.0; Ayarlar.Yaz("Saydamlik", v); Ayarlar.Kaydet(); };
            saydam.DropDownItems.Add(it);
        }
        saydam.DropDownOpening += (s, e) => Isaretle(saydam.DropDownItems, (int)Math.Round(Opacity * 100));
        // Arayüz dili (= sürüm adı): Türkçe → Underline Çeviri, English → Underline Translate. Yeniden başlatınca geçerli.
        var arayuz = new ToolStripMenuItem(Program.L("Arayüz dili", "Interface language"));
        foreach (var d0 in new[] { new[] { "yerel", "Türkçe  (Underline Çeviri)" }, new[] { "uluslararasi", "English  (Underline Translate)" } })
        {
            string kod = d0[0];
            var it = new ToolStripMenuItem(d0[1]) { Tag = kod };
            it.Click += (s, e) =>
            {
                if ((kod == "yerel") == Program.Tr) return;
                Ayarlar.Yaz("Pazar", kod); Ayarlar.Kaydet();
                MessageBox.Show(kod == "yerel" ? "Dil değişikliği program yeniden başlatılınca geçerli olur."
                                               : "The language change takes effect after restarting the app.", Program.Ad);
            };
            arayuz.DropDownItems.Add(it);
        }
        arayuz.DropDownOpening += (s, e) => Isaretle(arayuz.DropDownItems, Ayarlar.Metin("Pazar", Program.Tr ? "yerel" : "uluslararasi"));
        var ustte = new ToolStripMenuItem(Program.L("Her zaman üstte", "Always on top"));
        ustte.Click += (s, e) => UstteDegis();

        var hakkinda = new ToolStripMenuItem(Program.L("Hakkında…", "About…"));
        hakkinda.Click += (s, e) => HakkindaGoster();

        var cik = new ToolStripMenuItem(Program.L("Kapat", "Close"));
        cik.Click += (s, e) => Close();

        // Ana menü sade: her konu kendi alt menüsünde; yalnızca o anki moda ait olanlar görünür
        var modMenu = new ToolStripMenuItem(Program.L("Mod", "Mode"));
        modMenu.DropDownItems.AddRange(new ToolStripItem[] { mSarki, mAltyazi });
        var altyaziMenu = new ToolStripMenuItem(Program.L("Altyazı", "Subtitles"));
        altyaziMenu.DropDownItems.AddRange(new ToolStripItem[] { sadeOge, new ToolStripSeparator(), otoOge, bolgeSec, ocrMenu });
        var sozMenu = new ToolStripMenuItem(Program.L("Sözler", "Lyrics"));
        sozMenu.DropDownItems.AddRange(new ToolStripItem[] { senk, yenile });
        var ceviriMenu = new ToolStripMenuItem(Program.L("Çeviri", "Translation"));
        ceviriMenu.DropDownItems.AddRange(new ToolStripItem[] { hedefMenu, motorMenu });
        saydam.Text = Program.L("Pencere saydamlığı", "Window opacity");
        var pencereMenu = new ToolStripMenuItem(Program.L("Pencere görünümü", "Window appearance"));
        pencereMenu.DropDownItems.AddRange(new ToolStripItem[] { tema, yaziTip, yazi, saydam, new ToolStripSeparator(), ustte, arayuz });

        menu.Items.AddRange(new ToolStripItem[] {
            modMenu, altyaziMenu, sozMenu, gorunumOge, ceviriMenu, pencereMenu, new ToolStripSeparator(),
            hakkinda, cik });
        menu.Opening += (s, e) =>
        {
            mSarki.Checked = !altyaziMi; mAltyazi.Checked = altyaziMi;
            altyaziMenu.Visible = gorunumOge.Visible = altyaziMi;
            sozMenu.Visible = !altyaziMi;
            otoOge.Checked = otomatik;
            ustte.Checked = TopMost;
        };
    }

    // ---------- Hakkında: sürüm, bağlantı, kullanılan parçaların lisansları ----------
    void HakkindaGoster(string resimYolu = null)
    {
        var f = new Form
        {
            Text = Program.L("Hakkında", "About") + " — " + Program.Ad,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(470, 330), TopMost = TopMost,
            Font = new Font("Segoe UI", 9.5f), BackColor = zemin, ForeColor = Tema.Su.Orj, Icon = Icon
        };
        var ust = new Label
        {
            Text = Program.Ad + "  " + Program.Surum, Font = new Font("Segoe UI Semibold", 14f), ForeColor = Tema.Su.Vurgu,
            AutoSize = false, Bounds = new Rectangle(16, 12, 438, 32)
        };
        var aciklama = new Label
        {
            Text = Program.L("Şarkı sözlerini ve ekrandaki altyazıları anında çevirir. Ücretsiz ve açık kaynak.",
                             "Instantly translates song lyrics and on-screen subtitles. Free and open source."),
            ForeColor = Tema.Su.Soluk, AutoSize = false, Bounds = new Rectangle(16, 46, 438, 42)
        };
        var lisans = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Tema.Su.Sec, ForeColor = Tema.Su.Orj, Bounds = new Rectangle(16, 92, 438, 176),
            Text = Program.L("Kullanılan parçalar ve lisansları:", "Third-party components and licenses:") + "\r\n\r\n"
                + Program.L("• Çeviri modeli: OPUS-MT tc-big en→tr (Helsinki Üniversitesi) — CC-BY-4.0\r\n", "• Translation model: OPUS-MT tc-big en→tr (University of Helsinki) — CC-BY-4.0\r\n")
                + "  https://huggingface.co/Helsinki-NLP/opus-mt-tc-big-en-tr\r\n  https://creativecommons.org/licenses/by/4.0/\r\n\r\n"
                + "• ONNX Runtime (Microsoft) — MIT\r\n  https://github.com/microsoft/onnxruntime\r\n\r\n"
                + Program.L("• Şarkı sözleri: LRCLIB (lrclib.net)\r\n", "• Song lyrics: LRCLIB (lrclib.net)\r\n")
                + Program.L("• Ekran okuma: Windows OCR\r\n\r\n", "• Screen reading: Windows OCR\r\n\r\n")
                + Program.L("Tam metinler: program klasöründeki THIRD-PARTY-NOTICES.txt", "Full texts: THIRD-PARTY-NOTICES.txt in the program folder") + "\r\n\r\n"
                + Program.L("Ayarlar klasörü: ", "Settings folder: ") + Program.VeriKlasoru
        };
        var github = new Button { Text = "GitHub", Bounds = new Rectangle(16, 282, 110, 32), FlatStyle = FlatStyle.Flat, ForeColor = Tema.Su.Vurgu };
        github.Click += (s, e) => { try { Process.Start(Program.Depo); } catch { } };
        string notlar = Path.Combine(Program.ExeKlasoru, "THIRD-PARTY-NOTICES.txt");
        var lisansBtn = new Button { Text = Program.L("Lisanslar", "Licenses"), Bounds = new Rectangle(134, 282, 110, 32), FlatStyle = FlatStyle.Flat, Enabled = File.Exists(notlar) };
        lisansBtn.Click += (s, e) => { try { Process.Start(notlar); } catch { } };
        var tamam = new Button { Text = Program.L("Tamam", "OK"), Bounds = new Rectangle(344, 282, 110, 32), FlatStyle = FlatStyle.Flat, DialogResult = DialogResult.OK };
        f.AcceptButton = tamam; f.CancelButton = tamam;
        f.Controls.AddRange(new Control[] { ust, aciklama, lisans, github, lisansBtn, tamam });
        f.Shown += (s, e) => tamam.Focus();
        if (resimYolu != null)   // deneme: --hakkinda-resim dosya.png
        {
            using (f) using (var b = new Bitmap(f.Width, f.Height)) { f.Show(); Application.DoEvents(); f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(resimYolu); }
            return;
        }
        using (f) f.ShowDialog(this);
    }

    // ---------- Tema ve yazı tipi ----------
    static Bitmap TemaOrnegi(Tema t)
    {
        var b = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(b))
        {
            using (var br = new SolidBrush(t.Zemin)) g.FillRectangle(br, 0, 0, 16, 16);
            using (var br = new SolidBrush(t.Orj)) g.FillRectangle(br, 3, 4, 10, 3);
            using (var br = new SolidBrush(t.Vurgu)) g.FillRectangle(br, 3, 9, 10, 3);
            using (var p = new Pen(t.Cerceve)) g.DrawRectangle(p, 0, 0, 15, 15);
        }
        return b;
    }

    void TemaDegis(Tema t)
    {
        Tema.Su = t;
        if (onizlemeDosya == null) { Ayarlar.Yaz("Tema", t.Kod); Ayarlar.Kaydet(); }
        BackColor = zemin;
        if (katman != null) katman.TemaUygula();
        try
        {
            var eski = Icon;
            Icon = Logo.Ikon(t);
            if (tepsi != null) tepsi.Icon = Icon;
            if (eski != null) eski.Dispose();
        }
        catch { }
        sadeImza = "\u0002"; gosterilen = ""; Invalidate();
        if (sade) SadeGuncelle();
    }

    void YaziTipiDegis(string ad, bool k)
    {
        yaziTipi = ad; kalin = k;
        if (onizlemeDosya == null) { Ayarlar.Yaz("YaziTipi", ad); Ayarlar.Yaz("KalinYazi", k ? 1 : 0); Ayarlar.Kaydet(); }
        foreach (var f in fontlar.Values) f.Dispose();
        fontlar.Clear();
        if (sadeAile != null) { sadeAile.Dispose(); sadeAile = null; }
        sadeEm = 0;   // yeni yazı tipinin ölçüsüyle yeniden hesaplansın
        sadeImza = "\u0002"; gosterilen = ""; Invalidate();
        if (sade) SadeGuncelle();
    }

    void YaziTipiSec()
    {
        using (var fd = new FontDialog { ShowEffects = false, ShowColor = false, FontMustExist = true, AllowVerticalFonts = false,
                                         MinSize = 8, MaxSize = 48, Font = FontAl(yaziBoyu) })
        {
            if (fd.ShowDialog(this) != DialogResult.OK) return;
            YaziTipiDegis(fd.Font.FontFamily.Name, fd.Font.Bold);
            YaziBoyuDegis((int)Math.Round(fd.Font.SizeInPoints));
        }
    }

    void YaziBoyuDegis(int v)
    {
        v = Math.Max(8, Math.Min(48, v));
        if (v == yaziBoyu) return;
        yaziBoyu = v;
        if (onizlemeDosya == null) { Ayarlar.Yaz("YaziBoyu", v); Ayarlar.Kaydet(); }
        gosterilen = ""; Invalidate();
    }

    static string GorunumKodu(string s) { return s == "sabit" || s == "video" ? s : "klasik"; }

    // Sade altyazı renkleri: "" = temaya uygun, değilse "#RRGGBB" (settings.ini SadeKutuRengi / SadeYaziRengi)
    string sadeKutuRenk = "", sadeYaziRenk = "";
    static Color RenkCoz(string s, Color varsayilan)
    {
        if (string.IsNullOrEmpty(s)) return varsayilan;
        try { return ColorTranslator.FromHtml(s); } catch { return varsayilan; }
    }
    Color SadeYaziRengi(bool kutusuz) { return RenkCoz(sadeYaziRenk, kutusuz ? Color.White : Tema.Su.SadeYazi); }
    void SadeRenkUygula()
    {
        SadeKatman.Ozel = RenkCoz(sadeKutuRenk, Color.Empty);
        if (katman != null) katman.TemaUygula();
        sadeImza = "\u0002"; if (sade) SadeGuncelle();
    }

    static Bitmap RenkOrnegi(Color c)
    {
        var bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var br = new SolidBrush(c)) g.FillEllipse(br, 1, 1, 13, 13);
            using (var p = new Pen(Color.FromArgb(140, 128, 128, 128))) g.DrawEllipse(p, 1, 1, 13, 13);
        }
        return bmp;
    }

    // Renk alt menüsü: ilk seçenek "Temaya uygun", sonra hazır renkler (örnek daireli)
    ToolStripMenuItem RenkMenusu(string baslik, string[][] renkler, Func<Color> temaRengi, Func<string> oku, Action<string> yaz)
    {
        var m = new ToolStripMenuItem(baslik);
        var temaOge = new ToolStripMenuItem(Program.L("Temaya uygun  (varsayılan)", "Match the theme  (default)")) { Tag = "" };
        temaOge.Click += (s, e) => yaz("");
        m.DropDownItems.Add(temaOge);
        m.DropDownItems.Add(new ToolStripSeparator());
        foreach (var r in renkler)
        {
            string hex = r[0];
            var it = new ToolStripMenuItem(r[1]) { Tag = hex, Image = RenkOrnegi(ColorTranslator.FromHtml(hex)) };
            it.Click += (s, e) => yaz(hex);
            m.DropDownItems.Add(it);
        }
        m.DropDownOpening += (s, e) =>
        {
            var eski = temaOge.Image; temaOge.Image = RenkOrnegi(temaRengi()); if (eski != null) eski.Dispose();
            Isaretle(m.DropDownItems, oku());
        };
        return m;
    }

    // Altyazı moduna özel "Sade altyazı görünümü" menüsü: kutu tipi, renkler, opaklık, çeviri boyu (her biri alt menüde)
    ToolStripMenuItem SadeGorunumMenusu()
    {
        var m = new ToolStripMenuItem(Program.L("Sade altyazı görünümü", "Clean subtitle style"));
        var tip = new ToolStripMenuItem(Program.L("Kutu", "Box"));
        var gorunumler = new List<ToolStripMenuItem>();
        foreach (var b in new[] {
            new[] { "klasik", Program.L("Klasik  (altyazıya göre boyutlanır)", "Classic  (sized to each subtitle)") },
            new[] { "sabit",  Program.L("Sabit  (boyutu değişmez)", "Fixed  (size stays the same)") },
            new[] { "video",  Program.L("Kutusuz  (videoya karışır)", "No box  (blends into the video)") } })
        {
            string v = b[0];
            var it = new ToolStripMenuItem(b[1]) { Tag = v };
            it.Click += (s, e) =>
            {
                sadeGorunum = v;
                if (onizlemeDosya == null) { Ayarlar.Yaz("SadeGorunum", v); Ayarlar.Kaydet(); }
                sabitAnahtar = ""; sadeImza = "\u0002"; if (sade) SadeGuncelle();
            };
            gorunumler.Add(it); tip.DropDownItems.Add(it);
        }
        tip.DropDownOpening += (s, e) => { foreach (var it in gorunumler) it.Checked = (string)it.Tag == sadeGorunum; };

        var kutuRenk = RenkMenusu(Program.L("Kutu rengi", "Box color"), new[] {
                new[] { "#000000", Program.L("Siyah", "Black") },
                new[] { "#26262B", Program.L("Koyu gri", "Dark gray") },
                new[] { "#141E3C", Program.L("Lacivert", "Navy") },
                new[] { "#2A1838", Program.L("Mor", "Purple") },
                new[] { "#3A1218", Program.L("Bordo", "Burgundy") },
                new[] { "#10301F", Program.L("Koyu yeşil", "Dark green") } },
            () => Tema.Su.SadeZemin, () => sadeKutuRenk,
            v => { sadeKutuRenk = v; if (onizlemeDosya == null) { Ayarlar.Yaz("SadeKutuRengi", v); Ayarlar.Kaydet(); } SadeRenkUygula(); });
        var yaziRenk = RenkMenusu(Program.L("Yazı rengi", "Text color"), new[] {
                new[] { "#FFFFFF", Program.L("Beyaz", "White") },
                new[] { "#FFE14D", Program.L("Sarı", "Yellow") },
                new[] { "#D8D8D8", Program.L("Açık gri", "Light gray") },
                new[] { "#5EE6D0", Program.L("Turkuaz", "Turquoise") },
                new[] { "#9BE38A", Program.L("Açık yeşil", "Light green") },
                new[] { "#FFB3D9", Program.L("Pembe", "Pink") } },
            () => SadeYaziRengi(sadeGorunum == "video"), () => sadeYaziRenk,
            v => { sadeYaziRenk = v; if (onizlemeDosya == null) { Ayarlar.Yaz("SadeYaziRengi", v); Ayarlar.Kaydet(); } SadeRenkUygula(); });

        var boy = new ToolStripMenuItem(Program.L("Yazı boyu", "Text size"));
        boy.DropDownItems.AddRange(SadeBoyOgeleri());
        boy.DropDownOpening += (s, e) => Isaretle(boy.DropDownItems, sadeOlcek);

        var opak = new ToolStripMenuItem(Program.L("Kutu opaklığı", "Box opacity"));
        foreach (var v0 in new[] { 100, 95, 85, 75, 65, 50 })
        {
            int v = v0;
            var it = new ToolStripMenuItem("%" + v + (v == 95 ? Program.L("  (varsayılan)", "  (default)") : "")) { Tag = v };
            if (!Program.Tr) it.Text = v + "%" + (v == 95 ? "  (default)" : "");
            it.Click += (s, e) =>
            {
                sadeOpak = v;
                if (onizlemeDosya == null) { Ayarlar.Yaz("SadeOpaklik", v); Ayarlar.Kaydet(); }
                sadeImza = "\u0002"; if (sade) SadeGuncelle();
            };
            opak.DropDownItems.Add(it);
        }
        opak.DropDownOpening += (s, e) => Isaretle(opak.DropDownItems, sadeOpak);
        m.DropDownItems.AddRange(new ToolStripItem[] { tip, kutuRenk, opak, new ToolStripSeparator(), yaziRenk, boy });
        m.DropDownOpening += (s, e) =>
        {
            kutuRenk.Enabled = opak.Enabled = sadeGorunum != "video";   // kutusuz görünümde kutu yok
        };
        return m;
    }

    ToolStripItem[] SadeBoyOgeleri()
    {
        var l = new List<ToolStripItem>();
        foreach (var b in new[] { new object[] { Program.L("Orijinal altyazıyla aynı", "Same as the original subtitles"), 100 }, new object[] { Program.L("%85  (biraz küçük)", "85%  (a bit smaller)"), 85 },
                                  new object[] { Program.L("%70  (küçük)", "70%  (small)"), 70 },
                                  new object[] { Program.L("%115", "115%"), 115 }, new object[] { Program.L("%130", "130%"), 130 }, new object[] { Program.L("%150  (çok büyük)", "150%  (very large)"), 150 } })
        {
            int v = (int)b[1];
            var it = new ToolStripMenuItem((string)b[0]) { Tag = v };
            it.Click += (s, e) =>
            {
                sadeOlcek = v;
                if (onizlemeDosya == null) { Ayarlar.Yaz("SadeOlcek", v); Ayarlar.Kaydet(); }
                sadeImza = "\u0002"; if (sade) SadeGuncelle();
            };
            l.Add(it);
        }
        return l.ToArray();
    }

    // Seçilen yazı tipi; o stil yoksa (ör. yalnızca kalın olan bir tip) var olanı, o da olmazsa Segoe UI
    Font YeniFont(float boy)
    {
        var stiller = kalin ? new[] { FontStyle.Bold, FontStyle.Regular } : new[] { FontStyle.Regular, FontStyle.Bold };
        foreach (var st in stiller) { try { return new Font(yaziTipi, boy, st); } catch { } }
        return new Font("Segoe UI", boy, kalin ? FontStyle.Bold : FontStyle.Regular);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) != 0) YaziBoyuDegis(yaziBoyu + (e.Delta > 0 ? 1 : -1));
        base.OnMouseWheel(e);
    }

    void ModDegis(string m)
    {
        if (m != "altyazi") m = "sarki";
        mod = m; altyaziMi = m == "altyazi";
        lock (kilit) { nOrj = ""; nTr = ""; nNo = -1; nDurum = Program.L("Altyazı bekleniyor…", "Waiting for subtitles…"); nKayboldu = true; }
        if (!altyaziMi && sade) SadeDegis(false);
        EkrandanGizle(altyaziMi);
        if (onizlemeDosya == null) { Ayarlar.Yaz("Mod", m); Ayarlar.Kaydet(); }
        gosterilen = ""; Guncelle(); Invalidate();
        if (altyaziMi && !BolgeHazir && onizlemeDosya == null) BeginInvoke((Action)BolgeSec);
    }

    void OtoDegis(bool ac)
    {
        otomatik = ac; otoKilit = false; otoSifirla = true;
        Ayarlar.Yaz("AltyaziOtomatik", ac ? "1" : "0"); Ayarlar.Kaydet();
        lock (kilit) { nOrj = ""; nTr = ""; nNo = -1; nKayboldu = true; nDurum = ac ? Program.L("Altyazı aranıyor…", "Looking for subtitles…") : Program.L("Altyazı bekleniyor…", "Waiting for subtitles…"); }
        if (!altyaziMi) ModDegis("altyazi");
        else if (!BolgeHazir) BeginInvoke((Action)BolgeSec);
        gosterilen = ""; Guncelle(); Invalidate();
    }

    // Altyazı modunda pencere kendi okuduğu ekran görüntüsünde görünmesin (altyazının üstünde durabilir)
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    void EkrandanGizle(bool gizle)
    {
        try { if (IsHandleCreated) SetWindowDisplayAffinity(Handle, gizle ? 0x11u : 0u); } catch { }
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); if (altyaziMi) EkrandanGizle(true); }

    // Şarkı çevirisi önbelleği hedef dile göre ayrı (Türkçe için eski dosya adları korunur)
    string OnbellekDosyasi(string ank)
    {
        return Servis.OnbellekYolu(onbellek, Servis.Hedef == "tr" ? ank : ank + "|" + Servis.Hedef);
    }

    static readonly Dictionary<string, string> dilAdlari = new Dictionary<string, string> {
        { "tr", "Türkçe" }, { "en", "İngilizce" }, { "de", "Almanca" }, { "fr", "Fransızca" }, { "es", "İspanyolca" },
        { "it", "İtalyanca" }, { "pt", "Portekizce" }, { "ru", "Rusça" }, { "uk", "Ukraynaca" }, { "pl", "Lehçe" },
        { "nl", "Felemenkçe" }, { "ar", "Arapça" }, { "ja", "Japonca" }, { "ko", "Korece" }, { "zh", "Çince" },
        { "az", "Azerbaycan Türkçesi" }, { "el", "Yunanca" }, { "bg", "Bulgarca" }, { "cs", "Çekçe" }, { "sv", "İsveççe" },
        { "fa", "Farsça" }, { "hu", "Macarca" }, { "ro", "Romence" }, { "fi", "Fince" }, { "da", "Danca" } };
    static string DilAdi(string k)
    {
        string a;
        if (!Program.Tr) { try { return new System.Globalization.CultureInfo(k).EnglishName; } catch { return k; } }
        if (dilAdlari.TryGetValue(k, out a)) return a;
        try { return new System.Globalization.CultureInfo(k).NativeName; } catch { return k; }
    }

    void BolgeSec()
    {
        Rectangle eski; lock (kilit) eski = bolge;
        using (var f = new BolgeSecici(eski))
        {
            if (f.ShowDialog() != DialogResult.OK)
            {
                if (!BolgeHazir) NDurum(Program.L("Altyazı bölgesi seçilmedi. Seçmek için üstteki Bölge seç düğmesine bas", "No subtitle area selected. Press Select area at the top to choose one"));
                return;
            }
            var r = f.Sonuc;
            lock (kilit) bolge = r;
            bolgeVar = true;
            otomatik = false; otoKilit = false;   // elle seçilen bölge otomatik bulmayı kapatır
            Ayarlar.Yaz("AltyaziOtomatik", "0");
            Ayarlar.Yaz("AltyaziBolge", r.X + "," + r.Y + "," + r.Width + "," + r.Height); Ayarlar.Kaydet();
        }
        if (!altyaziMi) ModDegis("altyazi");
    }

    // ---------- Altyazı modu: bölgeyi sürekli oku, yazı değişince göster ve çevir ----------
    void AltyaziDongusu()
    {
        EkranOkuyucu ocr = null;
        Bitmap bmp = null;
        byte[] oncekiIz = null, iz = null, maske = null;
        string gosterilenM = "", adayM = ""; int no = 100000, bosSayac = 0;
        int sonYazi = 0, sonTarama = 0;
        int stKare = 0, stOcr = 0, stKopya = 0, stOcrMs = 0, stBas = Environment.TickCount;   // kayıt için istatistik
        while (!kapaniyor)
        {
            if (!altyaziMi || !BolgeHazir) { oncekiIz = null; Thread.Sleep(300); continue; }
            int t0 = Environment.TickCount;
            if (Kayit.Dosya != null && t0 - stBas >= 10000)
            {
                Kayit.Yaz("istatistik (" + (t0 - stBas) / 1000 + " sn): " + stKare + " kare, " + stOcr + " OCR, kopyalama toplam " + stKopya + " ms, OCR toplam " + stOcrMs + " ms");
                stKare = stOcr = stKopya = stOcrMs = 0; stBas = t0;
            }
            stKare++;
            try
            {
                string dil = altyaziDili;
                if (ocr == null || ocr.Etiket != dil)
                {
                    ocr = EkranOkuyucu.Olustur(dil);
                    if (ocr == null) { NDurum(Program.L("Bu dil için yazı tanıma yüklü değil (⚙ Ayarlar → Altyazının dili)", "Text recognition for this language isn't installed (⚙ Settings → Subtitle language)")); Thread.Sleep(2000); continue; }
                    oncekiIz = null;
                }
                if (otomatik)
                {
                    if (otoSifirla) { otoSifirla = false; bulucu.Sifirla(); bulucu.Ekran = Rectangle.Empty; bulucu.TIz = null; otoKilit = false; }
                    int simdi = Environment.TickCount;
                    // Bulunmadıysa sürekli ara; bulunduysa uzun süre altyazı gelmezse (video değişmiş olabilir) arada bir yeniden ara
                    if (!otoKilit || (simdi - sonYazi > 20000 && simdi - sonTarama > 2000))
                    {
                        sonTarama = simdi;
                        Rectangle once; lock (kilit) once = otoBolge;
                        bool kilitliydi = otoKilit;
                        Rectangle yeni = OtoTara(ocr);
                        if (!yeni.IsEmpty)
                        {
                            lock (kilit) otoBolge = yeni;
                            otoKilit = true; sonYazi = simdi; oncekiIz = null;
                            if (!kilitliydi || !yeni.IntersectsWith(once)) Kayit.Yaz("altyazı bölgesi bulundu: " + yeni);
                        }
                        if (!otoKilit)
                        {
                            if (no == 100000) NDurum(Program.L("Altyazı aranıyor…", "Looking for subtitles…"));
                            Thread.Sleep(Math.Max(100, 450 - (Environment.TickCount - t0)));
                            continue;
                        }
                    }
                }
                Rectangle r; lock (kilit) r = otomatik ? otoBolge : bolge;
                // Elle seçilen bölge biraz büyük okunur: altyazı iki satıra çıkınca taşan satır da yakalansın
                // (dışarıdaki satırlar yalnızca bölgedeki altyazıya bitişikse alınır, bkz. EkranOkuyucu.Oku)
                Rectangle cek = Rectangle.Empty;
                if (!otomatik) r = Genislet(r, Screen.FromRectangle(r).Bounds, out cek);
                if (bmp == null || bmp.Width != r.Width || bmp.Height != r.Height)
                {
                    if (bmp != null) bmp.Dispose();
                    bmp = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                }
                int k0 = Environment.TickCount;
                EkranKopyala(bmp, r);
                EkranOkuyucu.Kopyala(bmp, ref maske);
                stKopya += Environment.TickCount - k0;

                // OCR'ın göreceği resim (altyazı renkli pikseller) değişmediyse tekrar okumaya gerek yok.
                // Videonun kendisi oynasa da altyazı aynıysa bu resim aynı kalır → OCR çoğu karede atlanır.
                // Karşılaştırma seyrek örnekle yapılır; tam maske yalnızca okunacaksa çıkarılır.
                Iz(maske, bmp.Width, bmp.Height, ref iz);
                bool ayni = oncekiIz != null && IzFarki(iz, oncekiIz) < 0.003;
                var tmp = oncekiIz; oncekiIz = iz; iz = tmp;
                if (!ayni)
                {
                    int o0 = Environment.TickCount;
                    EkranOkuyucu.Maskele(maske);
                    string m = otomatik ? ocr.Oku(maske, bmp.Width, bmp.Height, bulucu.OrtaX - r.X, bulucu.OrtaTol) : ocr.Oku(maske, bmp.Width, bmp.Height, -1, 0, cek);
                    ocrMs = Environment.TickCount - o0;
                    stOcr++; stOcrMs += ocrMs;
                    if (m.Length == 0)
                    {
                        if (++bosSayac == 2) { adayM = ""; lock (kilit) nKayboldu = true; Kayit.Yaz("altyazı kayboldu"); }
                    }
                    else
                    {
                        bosSayac = 0; sonYazi = Environment.TickCount;
                        var k = ocr.Kutu;
                        lock (kilit)
                        {
                            nKayboldu = false;
                            nKutu = k.IsEmpty ? Rectangle.Empty : new Rectangle(r.X + k.X, r.Y + k.Y, k.Width, k.Height);
                            nYuk = ocr.Yukseklik; nSatir = ocr.SatirSayisi;
                        }
                        double b = EkranOkuyucu.Benzerlik(m, gosterilenM);
                        if (b < 0.8)
                        {
                            // Yeni altyazı: hemen göster ve çevir
                            gosterilenM = m; adayM = m; no++;
                            Kayit.Yaz("okundu (" + ocrMs + " ms): " + m);
                            if (m.Length > 260)
                            {
                                // Altyazı bu kadar uzun olmaz: bölge sayfa/menü gibi başka yazıları da kapsıyor; boşuna istek atma
                                Goster(m, no, ocr.Kod, false, false);
                                lock (kilit) if (nNo == no) nTr = Program.L("(Yazı çok uzun — seçilen bölge altyazıdan büyük olabilir; üstteki Bölge seç ile küçült)", "(Text too long — the selected area may be larger than the subtitles; shrink it with Select area)");
                            }
                            else Goster(m, no, ocr.Kod, false);
                        }
                        else if (m != gosterilenM)
                        {
                            // Aynı altyazının biraz farklı okunuşu: iki kez üst üste aynı okunursa düzeltme say
                            if (m == adayM) { gosterilenM = m; Kayit.Yaz("düzeltildi (" + ocrMs + " ms): " + m); Goster(m, no, ocr.Kod, false); }
                            adayM = m;
                        }
                        else adayM = m;
                    }
                    if (no == 100000) NDurum(Program.L("Altyazı bekleniyor…", "Waiting for subtitles…"));
                }
                else if (bosSayac == 1)
                {
                    // Boş okunduktan sonra görüntü değişmedi: altyazı gerçekten gitti (yeniden okumaya gerek yok)
                    bosSayac = 2; adayM = ""; lock (kilit) nKayboldu = true; Kayit.Yaz("altyazı kayboldu");
                }
            }
            catch (Exception ex) { Kayit.Yaz("altyazı hatası: " + ex.Message); Thread.Sleep(500); }
            int gecen = Environment.TickCount - t0;
            Thread.Sleep(Math.Max(40, 180 - gecen));
        }
    }

    // Elle seçilen bölgeyi yukarı/aşağı genişletir; cek: asıl bölgenin genişletilmiş resimdeki yeri
    public static Rectangle Genislet(Rectangle r, Rectangle ekr, out Rectangle cek)
    {
        int yukari = Math.Max(r.Height * 6 / 5, 60), asagi = Math.Max(r.Height * 4 / 5, 40);
        var gr = Rectangle.FromLTRB(r.Left, Math.Max(ekr.Top, r.Top - yukari), r.Right, Math.Min(ekr.Bottom, r.Bottom + asagi));
        cek = new Rectangle(r.X - gr.X, r.Y - gr.Y, r.Width, r.Height);
        return gr;
    }

    // ---------- Otomatik bulma: videonun olduğu ekranın tamamını okur ----------
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    Bitmap taramaBmp;

    Rectangle OtoTara(EkranOkuyucu ocr)
    {
        Rectangle ekr;
        try { var fw = GetForegroundWindow(); ekr = (fw != IntPtr.Zero ? Screen.FromHandle(fw) : Screen.PrimaryScreen).Bounds; }
        catch { ekr = Screen.PrimaryScreen.Bounds; }
        if (taramaBmp == null || taramaBmp.Width != ekr.Width || taramaBmp.Height != ekr.Height)
        {
            if (taramaBmp != null) taramaBmp.Dispose();
            taramaBmp = new Bitmap(ekr.Width, ekr.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }
        EkranKopyala(taramaBmp, ekr);
        return OtoTaraResim(bulucu, ocr, taramaBmp, ekr);
    }

    // Ekran resmini okuyup bulucuya verir. ekr: resmin ekrandaki yeri. Bölge bulunursa onu, yoksa Empty döndürür.
    public static Rectangle OtoTaraResim(AltyaziBulucu bulucu, EkranOkuyucu ocr, Bitmap ekranResmi, Rectangle ekr)
    {
        if (bulucu.Ekran != ekr) { bulucu.Sifirla(); bulucu.Ekran = ekr; bulucu.TIz = null; }
        // Yazı tanıma büyük resim kabul etmez (≈2600 px): 4K gibi ekranlarda yarıya küçült
        int olcek = Math.Max(1, (int)Math.Ceiling(Math.Max(ekr.Width, ekr.Height) / (double)EkranOkuyucu.EnBuyukBoyut));
        Bitmap resim = ekranResmi;
        if (olcek > 1)
        {
            resim = new Bitmap(ekr.Width / olcek, ekr.Height / olcek, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(resim)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(ekranResmi, 0, 0, resim.Width, resim.Height); }
        }
        try
        {
            EkranOkuyucu.Kopyala(resim, ref bulucu.TB);
            Iz(bulucu.TB, resim.Width, resim.Height, ref bulucu.TIz2);
            bool ayni = bulucu.TIz != null && IzFarki(bulucu.TIz2, bulucu.TIz) < 0.0005;
            var tmp = bulucu.TIz; bulucu.TIz = bulucu.TIz2; bulucu.TIz2 = tmp;
            if (ayni) return Rectangle.Empty;   // yazılar değişmedi: yeni bilgi yok
            EkranOkuyucu.Maskele(bulucu.TB);
            int o0 = Environment.TickCount;
            var satirlar = ocr.Satirlar(bulucu.TB, resim.Width, resim.Height);
            int ms = Environment.TickCount - o0;
            for (int i = 0; i < satirlar.Count; i++)
            {
                var s = satirlar[i]; var k = s.Kutu;
                s.Kutu = new RectangleF(ekr.X + k.X * olcek, ekr.Y + k.Y * olcek, k.Width * olcek, k.Height * olcek);
                s.Yuk *= olcek;
                satirlar[i] = s;
            }
            string acik;
            var r = bulucu.Ekle(satirlar, Environment.TickCount, out acik);
            Kayit.Yaz("tarama (" + ms + " ms, " + satirlar.Count + " satır)" + (r.IsEmpty ? "" : " → bölge " + r + ", " + acik));
            return r;
        }
        finally { if (resim != ekranResmi) resim.Dispose(); }
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint rop);
    // Saydam (katmanlı) pencereler de görünsün diye CAPTUREBLT ile kopyalanır
    static void EkranKopyala(Bitmap bmp, Rectangle r)
    {
        IntPtr ekran = GetDC(IntPtr.Zero);
        try
        {
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try { BitBlt(hdc, 0, 0, r.Width, r.Height, ekran, r.X, r.Y, 0x00CC0020 | 0x40000000); }
                finally { g.ReleaseHdc(hdc); }
            }
        }
        finally { ReleaseDC(IntPtr.Zero, ekran); }
    }

    // Altyazı renkli piksellerin seyrek örneklenmiş izi (ham resimden); dizi yeniden kullanılır
    static void Iz(byte[] b, int w, int h, ref byte[] iz)
    {
        const int adim = 3;
        int n = ((w + adim - 1) / adim) * ((h + adim - 1) / adim);
        if (iz == null || iz.Length != n) iz = new byte[n];
        int k = 0;
        for (int y = 0; y < h; y += adim)
            for (int x = 0, i = y * w * 4; x < w; x += adim, i += adim * 4)
                iz[k++] = EkranOkuyucu.YaziRengi(b[i], b[i + 1], b[i + 2]) ? (byte)1 : (byte)0;
    }
    static double IzFarki(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return 1;
        int f = 0;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) f++;
        return (double)f / a.Length;
    }

    void NDurum(string s) { lock (kilit) nDurum = s; }

    // Tanınan metni ekrana koyar ve çevirisini ister. Eski parçanın sonucu yenisinin üstüne yazılmaz.
    // cevrilsin=false: yalnızca orijinal metin güncellenir (kısa cümlenin ara hali; kesin hali birazdan gelip çevrilecek)
    void Goster(string metin, int no, string dil, bool ara, bool cevrilsin = true)
    {
        bool turkce = dil == Servis.Hedef;   // zaten hedef dilde: çevrilmez
        lock (kilit)
        {
            if (no < nNo) return;
            if (no != nNo) { nNo = no; nTrSurum = 0; nTr = turkce ? "" : "…"; }
            nOrj = metin; nSurum++; nZaman = DateTime.UtcNow;
            if (turkce) { nTr = ""; nTrSurum = nSurum; return; }
            if (!cevrilsin) { Kayit.Yaz("ara #" + no + " gösterildi: " + metin); return; }
            cNo = no; cSurum = nSurum; cMetin = metin; cDil = dil; cAra = ara; cVar = true;
        }
        Kayit.Yaz((ara ? "ara #" : "SON #") + no + " gösterildi: " + metin);
        ceviriOlay.Set();
    }

    void CeviriDongusu()
    {
        bool isindi = false;
        while (!kapaniyor)
        {
            ceviriOlay.WaitOne(1000);
            // Normal moda geçilince bağlantıyı önceden kur (ilk çeviri gecikmesin)
            if (altyaziMi && !isindi) { isindi = true; try { Servis.CevirCanli("hello", "en"); } catch { } }
            while (!kapaniyor)
            {
                int no, surum; string metin, dil; bool ara; int bekle = 0;
                lock (kilit)
                {
                    if (!cVar) break;
                    // Ara sonuçlar en fazla 2,5 sn'de bir çevrilir (servis isteği sınırlamasın diye); kesin metin hemen çevrilir.
                    // İnternet servislerine aralıklı gidilir (engellemesinler diye); bilgisayardaki modelde bekleme yok
                    bool yerel = !Servis.EskiMotorlar || (Servis.YerelOnce && Servis.Yerel != null && Servis.Yerel.Destekler(cDil, Servis.Hedef));
                    if (yerel) { }
                    else if (cAra && sonIstek != 0 && Environment.TickCount - sonIstek < 2500) bekle = 2500 - (Environment.TickCount - sonIstek);
                    // Kesin metinler de en fazla 0,7 sn'de bir (hızla değişen yazılar servisi engellemeye itmesin; arada gelen eskiler atlanır)
                    else if (sonIstek != 0 && Environment.TickCount - sonIstek < 700) bekle = 700 - (Environment.TickCount - sonIstek);
                    no = cNo; surum = cSurum; metin = cMetin; dil = cDil; ara = cAra;
                    string onb; bool onbVar; lock (ceviriOnbellek) onbVar = ceviriOnbellek.TryGetValue(metin, out onb);
                    if (onbVar) bekle = 0;
                    if (bekle <= 0) cVar = false;
                }
                if (bekle > 0) { ceviriOlay.WaitOne(bekle); continue; }   // bu arada daha yeni (belki kesin) metin gelebilir
                string c;
                try
                {
                    lock (ceviriOnbellek) ceviriOnbellek.TryGetValue(metin, out c);
                    if (c == null)
                    {
                        sonIstek = Environment.TickCount; if (sonIstek == 0) sonIstek = 1;
                        // Bağlam: önceki altyazı son 8 sn içinde çevrildiyse ve farklıysa
                        bool bagli = !ara && bOnceki != null && bOnceki != metin && Environment.TickCount - bOncekiZaman < 8000;
                        bool bagliOldu = false;
                        if (bagli)
                        {
                            c = Servis.CevirAltyazi(metin, dil, bOnceki, bOncekiCeviri);
                            bagliOldu = Servis.SonServis.Contains("(");
                        }
                        else c = Servis.CevirAltyazi(metin, dil);
                        // bağlama göre çevrilen sonuç önbelleğe alınmaz (başka yerde aynı yazı tek başına gelebilir)
                        if (!bagliOldu) lock (ceviriOnbellek) { if (ceviriOnbellek.Count > 500) ceviriOnbellek.Clear(); ceviriOnbellek[metin] = c; }
                    }
                    if (!ara) { bOnceki = metin; bOncekiCeviri = c; bOncekiZaman = Environment.TickCount; }
                }
                catch (Exception ex)
                {
                    Kayit.Yaz("çeviri hatası: " + ex.Message);
                    string neden = ex is NotSupportedException ? ex.Message
                        : ex.Message.StartsWith("Google") ? ex.Message
                        : ex is WebException && ((WebException)ex).Status == WebExceptionStatus.NameResolutionFailure ? Program.L("İnternete ulaşılamıyor", "Can't reach the internet")
                        : Program.L("Çeviri servisi şu an yanıt vermiyor", "The translation service isn't responding right now");
                    lock (kilit) if (no == nNo && nTr == "…") nTr = "(" + neden + ")";
                    continue;
                }
                bool kondu = false;
                lock (kilit) if (no == nNo && surum > nTrSurum) { nTr = c; nTrSurum = surum; kondu = true; }
                if (kondu) Kayit.Yaz("çeviri #" + no + " gösterildi: " + c);
            }
        }
    }

    void OfsetDegis(int d)
    {
        ofsetMs += d;
        Ayarlar.Yaz("SenkronMs", ofsetMs); Ayarlar.Kaydet();
    }

    // ---------- Çalar okuma ----------
    void CalarDongusu()
    {
        GlobalSystemMediaTransportControlsSessionManager yonetici = null;
        string sonAnahtar = null;
        while (!kapaniyor)
        {
            try
            {
                if (yonetici == null) yonetici = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().Bekle();
                var ses = yonetici == null ? null : yonetici.GetCurrentSession();
                if (ses == null)
                {
                    lock (kilit) { caliyor = false; if (sozler == null) durum = Program.L("Şu an çalan bir şey yok", "Nothing is playing right now"); }
                    Thread.Sleep(1000);
                    continue;
                }
                var p = ses.TryGetMediaPropertiesAsync().Bekle();
                var tl = ses.GetTimelineProperties();
                var pb = ses.GetPlaybackInfo();
                if (p == null) { Thread.Sleep(500); continue; }

                bool calan = pb != null && pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                double toplam = (tl.EndTime - tl.StartTime).TotalSeconds;
                double poz = tl.Position.TotalSeconds;
                double gecen = (DateTimeOffset.Now - tl.LastUpdatedTime).TotalSeconds;
                if (calan && gecen > 0 && gecen < 3600) poz += gecen;   // son güncellemeden beri geçen süre
                if (toplam > 0 && poz > toplam) poz = toplam;

                string sanatci = p.Artist ?? "", baslik = p.Title ?? "";
                string yeni = sanatci + "|" + baslik;
                bool yukle = false;
                lock (kilit)
                {
                    pozisyon = poz; pozZamani = DateTime.UtcNow; caliyor = calan; sure = toplam;
                    if (anahtar != yeni || sonAnahtar != yeni)
                    {
                        if (baslik.Length > 0) { anahtar = yeni; yukle = true; }
                        sonAnahtar = yeni;
                    }
                }
                if (yukle) SozYukle(sanatci, baslik, toplam);
            }
            catch { yonetici = null; Thread.Sleep(1000); }
            Thread.Sleep(400);
        }
    }

    void DenemeDongusu()
    {
        lock (kilit)
        {
            pozisyon = denemeBaslangic; pozZamani = DateTime.UtcNow; caliyor = true;
            anahtar = denemeSanatci + "|" + denemeBaslik;
        }
        SozYukle(denemeSanatci, denemeBaslik, 0);
    }

    void SozYukle(string sanatci, string baslik, double toplam)
    {
        int benim;
        string ad = sanatci.Length > 0 ? sanatci + " — " + baslik : baslik;
        lock (kilit) { benim = ++nesil; sarkiAdi = ad; sozler = null; durum = Program.L("Sözler aranıyor…", "Searching for lyrics…"); }
        string ank = sanatci + "|" + baslik;
        var t = new Thread(() =>
        {
            try
            {
                string yol = OnbellekDosyasi(ank);
                var s = Servis.OnbellekOku(yol);
                if (s == null)
                {
                    // Süre henüz gelmediyse biraz bekle (bazı uygulamalar geç bildiriyor)
                    if (toplam <= 0 && denemeSanatci == null) { Thread.Sleep(800); lock (kilit) toplam = sure; }
                    s = Servis.SozBul(sanatci, baslik, toplam);
                    if (s == null) { lock (kilit) if (nesil == benim) durum = Program.L("Bu şarkının sözleri bulunamadı", "No lyrics found for this song"); return; }
                    lock (kilit) if (nesil == benim) { sozler = s; durum = Program.L("Çevriliyor…", "Translating…"); }

                    var tekil = new List<string>();
                    var gorulen = new HashSet<string>();
                    foreach (var x in s.Satirlar) if (x.Orj.Length > 0 && gorulen.Add(x.Orj)) tekil.Add(x.Orj);
                    var tr = Servis.Cevir(tekil);
                    s.Dil = Servis.SonDil;
                    var yeniSatirlar = new List<Satir>();
                    foreach (var x in s.Satirlar)
                    {
                        string c; tr.TryGetValue(x.Orj, out c);
                        yeniSatirlar.Add(new Satir { Zaman = x.Zaman, Orj = x.Orj, Tr = c ?? "" });
                    }
                    s = new Sozler { Satirlar = yeniSatirlar, Senkron = s.Senkron, Dil = s.Dil };
                    try { Servis.OnbellekYaz(yol, s); } catch { }
                }
                lock (kilit) if (nesil == benim) { sozler = s; durum = ""; }
            }
            catch (NotSupportedException e) { lock (kilit) if (nesil == benim) durum = e.Message; }
            catch (WebException) { lock (kilit) if (nesil == benim) durum = sozler != null ? Program.L("Çeviri yapılamadı (internet?)", "Translation failed (internet?)") : Program.L("Sözler indirilemedi (internet?)", "Couldn't download the lyrics (internet?)"); }
            catch (Exception) { lock (kilit) if (nesil == benim) durum = Program.L("Bir hata oldu", "Something went wrong"); }
        }) { IsBackground = true };
        t.Start();
    }

    // ---------- Ekran ----------
    // Fare pencerenin dışındayken sade görünüm (yalnızca başlık + yazılar, videonun üstünde dikkat dağıtmaz);
    // fare gelince başlıkta mod sekmeleri ve düğmeler belirir.
    class Dugme
    {
        public Rectangle R; public string Yazi; public bool Ikon; public string Ipucu;
        public Action Tik; public bool Secili, Tehlike;
    }
    readonly List<Dugme> dugmeler = new List<Dugme>();
    int ustundeki = -1;
    bool fareIcerde;
    Rectangle baslikAlani, sekmeAlani, bolgeKutusu;
    ContextMenuStrip dilMenusu;
    const int BASLIK = 28;
    readonly Font ikonFont = new Font("Segoe MDL2 Assets", 9f);
    static Color baslikZemin { get { return Tema.Su.Baslik; } }
    static Color secZemin { get { return Tema.Su.Sec; } }

    string ustMetin = "", altMetin = "", baslikMetin = "";
    bool ustSoluk;
    double ilerleme = -1;     // şarkının neresindeyiz (0..1); bilinmiyorsa -1

    string OcrDilAdi() { string d = altyaziDili ?? ""; return d.Length >= 2 ? DilAdi(d.Substring(0, 2).ToLowerInvariant()) : d; }

    void Guncelle()
    {
        if (IsDisposed || Disposing) return;   // kapanırken zamanlayıcı son kez tetiklenebiliyor (error.log 2026-11-29)
        if (sade) { SadeGuncelle(); return; }
        bool ic =onizlemeFare || Bounds.Contains(Cursor.Position) || menu.Visible || dilMenusu.Visible;
        if (ic != fareIcerde) { fareIcerde = ic; if (!ic) ustundeki = -1; Invalidate(); }
        if (ustundeki >= 0 && !onizlemeFare && (ustundeki >= dugmeler.Count || !dugmeler[ustundeki].R.Contains(PointToClient(Cursor.Position))))
            { ustundeki = -1; Invalidate(); }

        string ad, d; Sozler s; double poz, top; bool cal;
        lock (kilit)
        {
            ad = sarkiAdi; d = durum; s = sozler; cal = caliyor; top = sure;
            poz = pozisyon + (caliyor ? (DateTime.UtcNow - pozZamani).TotalSeconds : 0);
        }

        string u, a, b; bool sol = false; double il = -1;
        if (altyaziMi)
        {
            string o, t, dd; DateTime z;
            lock (kilit) { o = nOrj; t = nTr; dd = nDurum; z = nZaman; }
            b = !BolgeHazir ? Program.L("Altyazı — bölge seçilmedi", "Subtitles — no area selected") : Program.L("Altyazı  ·  ", "Subtitles  ·") + (otomatik ? Program.L("Oto  ·  ", "Auto  ·  ") : "") + OcrDilAdi() + " → " + DilAdi(Servis.Hedef);
            if (!BolgeHazir) { u = ""; a = ""; }   // gövdede "bölge seç" kutusu çizilir
            else if (o.Length == 0) { u = dd; a = ""; sol = true; }
            else { u = o; a = t == "…" ? Program.L("Çevriliyor…", "Translating…") : t; sol = (DateTime.UtcNow - z).TotalSeconds > 15; }
        }
        else
        {
            double pz = poz + ofsetMs / 1000.0;
            if (s == null) { u = d; a = ""; sol = true; }
            else
            {
                int idx = -1;
                for (int i = 0; i < s.Satirlar.Count; i++) { if (s.Satirlar[i].Zaman <= pz) idx = i; else break; }
                if (idx < 0) { u = "♪"; a = s.Senkron ? "" : Program.L("(Bu şarkının sözleri zamanlı değil, satırlar yaklaşık)", "(This song's lyrics aren't timed; lines are approximate)"); sol = true; }
                else
                {
                    var x = s.Satirlar[idx];
                    u = x.Orj.Length == 0 ? "♪" : x.Orj;
                    a = x.Orj.Length == 0 ? "" : (x.Tr ?? "");
                    if (a.Length == 0 && x.Orj.Length > 0) a = d.Length > 0 ? d : "";
                    else if (s.Dil == Servis.Hedef) a = "";   // zaten hedef dilde
                }
            }
            b = ad.Length > 0 ? ad : Program.L("Şarkı — çalan şarkı bekleniyor", "Song — waiting for a song to play");
            if (!cal && s != null) b += Program.L("  (duraklatıldı)", "  (paused)");
            if (top > 0 && ad.Length > 0) il = Math.Max(0, Math.Min(1, poz / top));
        }

        string imza = b + "\u0001" + u + "\u0001" + a + "\u0001" + yaziBoyu + "\u0001" + sol + "\u0001" + BolgeHazir + otomatik + "\u0001" + (int)(il * 1000);
        if (imza != gosterilen)
        {
            gosterilen = imza; ustMetin = u; altMetin = a; baslikMetin = b; ustSoluk = sol; ilerleme = il;
            Invalidate();
        }
    }

    // ---------- Sade altyazı ----------
    // Ana pencere gizlenir; altyazının tam üstünde koyu bir şerit (İngilizce yazıyı örter) ve içinde yalnızca çeviri.
    // Altyazı kaybolunca şerit de kaybolur. Çıkmak: görev çubuğundaki simgeye tıkla, çeviriye çift tıkla ya da sağ tık.
    bool sadeIpucuGosterildi;
    Rectangle sadeKutu;

    void SadeDegis(bool ac)
    {
        if (ac == sade) return;
        if (ac)
        {
            if (!altyaziMi) ModDegis("altyazi");
            if (!BolgeHazir) { BolgeSec(); if (!BolgeHazir) return; }
            if (sadeMenu == null)
            {
                sadeMenu = new ContextMenuStrip { Font = new Font("Segoe UI", 9.5f), Renderer = menu.Renderer };
                var don = new ToolStripMenuItem(Program.L("Pencereye dön (sade altyazıdan çık)", "Back to window (exit clean subtitles)"));
                don.Click += (s, e) => SadeDegis(false);
                var bs = new ToolStripMenuItem(Program.L("Altyazı bölgesini seç…", "Select subtitle area…"));
                bs.Click += (s, e) => BolgeSec();
                var kp = new ToolStripMenuItem(Program.L("Kapat", "Close"));
                kp.Click += (s, e) => Close();
                sadeMenu.Items.AddRange(new ToolStripItem[] { don, bs, SadeGorunumMenusu(), new ToolStripSeparator(), kp });
            }
            if (katman == null)
            {
                katman = new SadeKatman();
                katman.SagTik = () => sadeMenu.Show(Cursor.Position);
                katman.CiftTik = () => SadeDegis(false);
            }
            if (tepsi == null)
            {
                tepsi = new NotifyIcon { Icon = Icon ?? SystemIcons.Application, Text = Program.Ad + Program.L(" — sade altyazı (tıkla: pencereye dön)", " — clean subtitles (click: back to window)"), ContextMenuStrip = sadeMenu };
                tepsi.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) SadeDegis(false); };
            }
            sade = true; sadeImza = "\u0002"; sadeKutu = Rectangle.Empty; sadeNo = -1;
            Hide();
            if (onizlemeDosya == null)
            {
                tepsi.Visible = true;
                if (!sadeIpucuGosterildi)
                {
                    sadeIpucuGosterildi = true;
                    tepsi.ShowBalloonTip(5000, Program.L("Sade altyazı açık", "Clean subtitles on"), Program.L("Yalnızca çeviri görünür. Pencereye dönmek için bu simgeye tıkla ya da çeviriye çift tıkla.", "Only the translation is shown. Click this icon or double-click the translation to return to the window."), ToolTipIcon.Info);
                }
            }
            SadeGuncelle();
        }
        else
        {
            sade = false;
            if (katman != null) katman.Gizle();
            if (tepsi != null) tepsi.Visible = false;
            Show(); gosterilen = ""; Guncelle(); Invalidate();
        }
    }

    FontFamily sadeAile;
    readonly StringFormat sadeFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };

    int sadeNo = -1;            // şeridin ait olduğu altyazı
    float sadeEm;               // çeviri yazı boyu (piksel); altyazıdan altyazıya ancak belirgin farkla değişir
    int sadeStil;               // sade yazı tipinin stili (SadeAileHazirla)
    int sadeSatir;              // şeridin ait olduğu altyazının İngilizce satır sayısı
    // Sabit kutu: o bölgede (ve o yazı boyunda) çizilen en büyük şerit; bölge/yazı boyu/yazı tipi değişince sıfırlanır
    Rectangle sabitBant;
    string sabitAnahtar = "";
    int sadeCizim;              // son çizim zamanı (kutusuz görünümde videodan alınan zemini tazelemek için)

    void SadeGuncelle()
    {
        string t, o; bool yok; Rectangle k; double yk; Rectangle b; int no, sat;
        lock (kilit) { t = nTr; o = nOrj; yok = nKayboldu || o.Length == 0; k = nKutu; yk = nYuk; b = bolge; no = nNo; sat = nSatir; }
        if (t == "…") t = "";   // çeviri gelene kadar yalnızca şerit (İngilizce örtülü kalır)

        // OCR her karede kutuyu ve harf boyunu bir iki piksel (bazen yanlış okunan bir parçayla daha fazla) oynatır.
        // Şerit titremesin, boşuna yeniden çizilmesin diye: aynı altyazı boyunca kutu yalnızca büyür (3 px'ten
        // küçük farklar yok sayılır), yazı boyu ise altyazının ilk okunuşunda belirlenir.
        if (no != sadeNo) { sadeNo = no; sadeKutu = k; sadeSatir = sat; if (yk > 0) YaziBoyuAyarla(yk, o); }
        else if (!k.IsEmpty)
        {
            if (sadeKutu.IsEmpty) sadeKutu = k;
            else if (k.Left < sadeKutu.Left - 3 || k.Top < sadeKutu.Top - 3 || k.Right > sadeKutu.Right + 3 || k.Bottom > sadeKutu.Bottom + 3)
                sadeKutu = Rectangle.Union(sadeKutu, k);
        }
        if (sat > sadeSatir) sadeSatir = sat;   // aynı altyazıda satır sayısı yalnızca artar (OCR bir satırı kaçırabilir)
        if (sadeEm <= 0 && yk > 0) YaziBoyuAyarla(yk, o);
        k = sadeKutu;
        float em = (float)Math.Round((sadeEm > 0 ? sadeEm : 30) * sadeOlcek / 100f);

        bool video = sadeGorunum == "video", sabit = sadeGorunum == "sabit";
        string imza = yok ? "" : t + "\u0001" + k + "\u0001" + em + "\u0001" + b + "\u0001" + sadeSatir + "\u0001" + sadeGorunum + "\u0001" + sadeOpak;
        // Kutusuz görünümde zemin videodan alındığı için yazı aynı kalsa da ~150 ms'de bir tazelenir
        bool tazele = video && imza.Length > 0 && imza == sadeImza && Environment.TickCount - sadeCizim > 150;
        if (imza == sadeImza && !tazele) return;
        bool yeni = imza != sadeImza;
        sadeImza = imza;
        if (yok) { katman.Gizle(); return; }

        SadeAileHazirla();
        var ekran = Screen.FromRectangle(b).Bounds;
        Rectangle ing = k.IsEmpty ? new Rectangle(b.X, b.Y + b.Height / 2 - 12, b.Width, 24) : k;
        // k yazının kendi piksellerine göre (sıkı); siyah kenar çizgisi ve yumuşatma payı için biraz büyütülür
        int kenar = Math.Max(2, (int)Math.Round(em * (video ? 0.15f : 0.08f)));
        ing = Rectangle.Inflate(ing, kenar, kenar);
        // Kutu iç boşluğu: yanlarda yazı boyunun ~%40'ı, üst-altta ~%15'i (eskiden %55 / %28 + sabit pay)
        int padX = Math.Max(8, (int)Math.Round(em * 0.4f)), padY = Math.Max(4, (int)Math.Round(em * 0.15f));
        if (video) { padX = Math.Max(4, (int)(em * 0.15f)); padY = Math.Max(3, (int)(em * 0.1f)); }
        bool hata = t.StartsWith("(");
        float boy = hata ? em * 0.7f : em;
        int enGenis = ekran.Width - 40 - 2 * padX;
        // Satır genişliği: İngilizce tek satırsa çeviri de gereksiz bölünmesin (ekranın en az yarısı).
        // İngilizce birden çok satırsa çeviri de aynı sayıda, dengeli satıra bölünür: kutu İngilizcenin yüksekliği
        // kadar olmak zorunda, tek satır uzun çeviri hem geniş hem boş bir kutu bırakıyordu.
        int maxW = Math.Min(enGenis, Math.Max(ing.Width, ekran.Width / 2));
        if (t.Length > 0 && sadeSatir >= 2)
            using (var tek = new GraphicsPath())
            {
                tek.AddString(t, sadeAile, sadeStil, boy, new RectangleF(0, 0, 100000, 4000), sadeFormat);
                float w1 = tek.GetBounds().Width;
                maxW = (int)Math.Min(enGenis, Math.Max(ing.Width * 1.05f, w1 / sadeSatir * 1.12f));
            }

        using (var yol = new GraphicsPath())
        {
            Rectangle bant = video ? ing : Rectangle.Inflate(ing, padX / 2, padY / 2);
            float dx = 0, dy = 0;
            if (t.Length > 0)
            {
                yol.AddString(t, sadeAile, sadeStil, boy, new RectangleF(0, 0, maxW, 4000), sadeFormat);
                var tb = yol.GetBounds();
                dx = ing.X + ing.Width / 2f - (tb.X + tb.Width / 2);
                // Çeviri İngilizceden yüksekse (fazla satır) gerçek altyazı gibi yukarı doğru büyür; değilse ortalanır
                dy = tb.Height > ing.Height + 4 ? ing.Bottom - tb.Bottom : ing.Y + ing.Height / 2f - (tb.Y + tb.Height / 2);
                // Ekrandan taşmasın: kesilmek yerine içeri kaydır
                float alt = ekran.Bottom - 2 - padY, ust = ekran.Top + 2 + padY, sol = ekran.Left + 2 + padX, sag = ekran.Right - 2 - padX;
                if (tb.Bottom + dy > alt) dy = alt - tb.Bottom;
                if (tb.Top + dy < ust) dy = ust - tb.Top;
                if (tb.Right + dx > sag) dx = sag - tb.Right;
                if (tb.Left + dx < sol) dx = sol - tb.Left;
                var ts = Rectangle.Round(new RectangleF(tb.X + dx, tb.Y + dy, tb.Width, tb.Height));
                bant = Rectangle.Union(bant, Rectangle.Inflate(ts, padX, padY));
            }
            if (sabit)
            {
                // Sabit kutu: bu bölgede daha önce çizilen en büyük şeritle birleştir; kutu yalnızca büyür.
                // Hata mesajları, çevirisi gelmemiş kareler ve ekranı neredeyse kaplayan okumalar büyütmez.
                string anahtar = b + "|" + em + "|" + sadeAile.Name + "|" + sadeStil;
                if (anahtar != sabitAnahtar) { sabitAnahtar = anahtar; sabitBant = Rectangle.Empty; }
                if (!sabitBant.IsEmpty) bant = Rectangle.Union(bant, sabitBant);
                if (t.Length > 0 && !hata && bant.Width < ekran.Width * 0.9f) sabitBant = bant;
            }
            bant.Intersect(ekran);
            if (bant.Width < 4 || bant.Height < 4) { katman.Gizle(); return; }
            if (sabit && t.Length > 0)
            {
                // Yazı sabit kutunun ortasında dursun
                var tb = yol.GetBounds();
                dx = bant.X + bant.Width / 2f - (tb.X + tb.Width / 2);
                dy = bant.Y + bant.Height / 2f - (tb.Y + tb.Height / 2);
            }
            using (var m = new Matrix()) { m.Translate(dx - bant.X, dy - bant.Y); yol.Transform(m); }

            // Kutu görünümünde köşeleri pencerenin Region'ı keser (yarıçap yazı boyuyla orantılı); resim düz zemin + yazı (PArgb: hızlı çizim)
            var bmp = new Bitmap(bant.Width, bant.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                if (video) VideoZemin(bmp, bant, ekran); else g.Clear(SadeKatman.Zemin);
                if (t.Length > 0)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    if (video)
                    {
                        // Gerçek altyazı gibi: beyaz yazı, siyah kenar
                        using (var kalem = new Pen(Color.FromArgb(230, 0, 0, 0), Math.Max(3f, em * 0.14f)) { LineJoin = LineJoin.Round })
                            g.DrawPath(kalem, yol);
                        using (var br = new SolidBrush(hata ? Color.FromArgb(200, 200, 200) : SadeYaziRengi(true))) g.FillPath(br, yol);
                    }
                    else
                        using (var br = new SolidBrush(hata ? soluk : SadeYaziRengi(false))) g.FillPath(br, yol);
                }
            }
            // Kutusuz görünüm neredeyse tam opak (1.0 olamaz: pencere ekran kopyasından gizlenemez, program kendi şeridini okur)
            katman.Ciz(bmp, bant.Location, video ? 0 : Math.Max(8, Math.Min(18, (int)Math.Round(em * 0.55f))), video ? 0.99 : sadeOpak / 100.0);
            sadeCizim = Environment.TickCount;
            if (sadeSon != null) sadeSon.Dispose();
            sadeSon = bmp; sadeKonum = bant.Location;
            if (yeni) Kayit.Yaz("şerit " + bant + " yazı " + em.ToString("0") + " harf " + yk.ToString("0") + " satır " + sadeSatir + " görünüm " + sadeGorunum + " kutu " + k);
        }
    }

    // OCR'ın verdiği harf yüksekliği = en uzun kelimenin mürekkep yüksekliği; kelimeye göre değişir ("you" ile "doing"
    // arasında %30 fark var). Bu yüzden sabit çarpan yerine orijinal metin seçili yazı tipiyle çizilip aynı ölçü
    // (kelime başına mürekkep yüksekliği, en büyüğü) alınır; yazı boyu bunu altyazıdakine eşitleyecek şekilde seçilir.
    // %12'den küçük farklarda eski boy korunur: altyazıdan altyazıya yazı boyu zıplamasın.
    // Kutusuz görünümün zemini: şeridin hemen üstündeki ve altındaki birkaç piksel satırı videodan okunur (şerit penceresi
    // ekran kopyasında görünmez), her sütunda üstten alta renk geçişi yapılır, yatayda yumuşatılır. İngilizce yazı böylece
    // videonun o anki renkleriyle örtülür; kenarlar çevreyle aynı renkte olduğu için kutu gibi durmaz.
    Bitmap videoTampon;
    void VideoZemin(Bitmap hedef, Rectangle bant, Rectangle ekran)
    {
        const int satir = 3;
        var kap = Rectangle.FromLTRB(bant.Left, Math.Max(ekran.Top, bant.Top - satir), bant.Right, Math.Min(ekran.Bottom, bant.Bottom + satir));
        if (videoTampon == null || videoTampon.Width < kap.Width || videoTampon.Height < kap.Height)
        {
            if (videoTampon != null) videoTampon.Dispose();
            videoTampon = new Bitmap(Math.Max(kap.Width, 64), Math.Max(kap.Height, 32), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        }
        EkranKopyala(videoTampon, kap);
        int w = bant.Width, h = bant.Height;
        int ust = bant.Top - kap.Top, alt = bant.Bottom - kap.Top;   // tampondaki şerit sınırları
        int ustN = Math.Max(0, ust), altN = Math.Max(0, kap.Height - alt);
        var kaynak = videoTampon.LockBits(new Rectangle(0, 0, kap.Width, kap.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var u = new float[w * 3]; var a = new float[w * 3];
        try
        {
            int adim = kaynak.Stride;
            var sat = new byte[adim];
            Action<int, float[], float> topla = (y, dizi, oran) =>
            {
                Marshal.Copy(kaynak.Scan0 + y * adim, sat, 0, adim);
                for (int x = 0; x < w; x++) { dizi[x * 3] += sat[x * 4] * oran; dizi[x * 3 + 1] += sat[x * 4 + 1] * oran; dizi[x * 3 + 2] += sat[x * 4 + 2] * oran; }
            };
            // Üst/alt satır yoksa (ekran kenarı) şeridin kendi ilk/son satırı kullanılır
            if (ustN > 0) for (int y = 0; y < ustN; y++) topla(y, u, 1f / ustN); else topla(Math.Max(0, ust), u, 1f);
            if (altN > 0) for (int y = alt; y < kap.Height; y++) topla(y, a, 1f / altN); else topla(Math.Min(kap.Height - 1, alt - 1), a, 1f);
        }
        finally { videoTampon.UnlockBits(kaynak); }
        Yumusat(u, w, 10); Yumusat(a, w, 10);

        var bd = hedef.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            var sat = new byte[bd.Stride];
            for (int y = 0; y < h; y++)
            {
                float t = h > 1 ? y / (float)(h - 1) : 0, s = 1 - t;
                for (int x = 0; x < w; x++)
                {
                    sat[x * 4]     = (byte)(u[x * 3] * s + a[x * 3] * t);
                    sat[x * 4 + 1] = (byte)(u[x * 3 + 1] * s + a[x * 3 + 1] * t);
                    sat[x * 4 + 2] = (byte)(u[x * 3 + 2] * s + a[x * 3 + 2] * t);
                    sat[x * 4 + 3] = 255;
                }
                Marshal.Copy(sat, 0, bd.Scan0 + y * bd.Stride, w * 4);
            }
        }
        finally { hedef.UnlockBits(bd); }
    }

    // Yatay kutu bulanıklığı (r yarıçap), iki geçiş
    static void Yumusat(float[] d, int w, int r)
    {
        var tmp = new float[d.Length];
        for (int gecis = 0; gecis < 2; gecis++)
            for (int c = 0; c < 3; c++)
            {
                float top = 0; int n = 0;
                for (int x = 0; x < Math.Min(w, r + 1); x++) { top += d[x * 3 + c]; n++; }
                for (int x = 0; x < w; x++)
                {
                    tmp[x * 3 + c] = top / n;
                    int ek = x + r + 1, cik = x - r;
                    if (ek < w) { top += d[ek * 3 + c]; n++; }
                    if (cik >= 0) { top -= d[cik * 3 + c]; n--; }
                }
                for (int x = 0; x < w; x++) d[x * 3 + c] = tmp[x * 3 + c];
            }
    }

    void YaziBoyuAyarla(double yk, string orj)
    {
        SadeAileHazirla();
        float hedef = SadeEmHesapla(sadeAile, sadeStil, orj, yk);
        hedef = (float)Math.Round(Math.Max(12, Math.Min(72, hedef)));
        if (sadeEm <= 0 || Math.Abs(hedef - sadeEm) > sadeEm * 0.12f) sadeEm = hedef;
    }

    void SadeAileHazirla()
    {
        if (sadeAile == null) { try { sadeAile = new FontFamily(yaziTipi); } catch { sadeAile = new FontFamily("Segoe UI"); } }
        sadeStil = kalin && sadeAile.IsStyleAvailable(FontStyle.Bold) ? (int)FontStyle.Bold
                 : sadeAile.IsStyleAvailable(FontStyle.Regular) ? (int)FontStyle.Regular : (int)FontStyle.Bold;
    }

    // yk: OCR'daki en uzun kelimenin yüksekliği (px). Dönen: bu yazı tipinde aynı kelimeleri aynı boyda gösteren em (px).
    public static float SadeEmHesapla(FontFamily aile, int stil, string orj, double yk)
    {
        const float olcu = 100f;
        float enUzun = 0;
        if (!string.IsNullOrEmpty(orj))
            foreach (var kelime in orj.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                using (var p = new GraphicsPath())
                {
                    p.AddString(kelime, aile, stil, olcu, PointF.Empty, StringFormat.GenericTypographic);
                    enUzun = Math.Max(enUzun, p.GetBounds().Height);
                }
        if (enUzun < olcu * 0.3f) enUzun = olcu * 0.9f;   // ölçülemediyse: kuyruklu-şapkalı kelime varsayımı
        return (float)(yk * olcu / enUzun);
    }

    Dugme Ekle(Rectangle r, string yazi, bool ikon, string ipucu, Action tik)
    {
        var d = new Dugme { R = r, Yazi = yazi, Ikon = ikon, Ipucu = ipucu, Tik = tik };
        dugmeler.Add(d);
        return d;
    }

    // Başlıktaki düğmelerin yerleri (her çizimde yeniden; sıra sabit olduğu için "üstündeki" sırası korunur)
    void DugmeleriKur(int W)
    {
        dugmeler.Clear();
        const int y = 4, h = 20;
        Ekle(new Rectangle(6, y, 62, h), Program.L("♪  Şarkı", "♪  Song"), false, Program.L("Şarkı modu: çalan şarkının sözlerini bulur ve çevirir", "Song mode: finds and translates the lyrics of the song playing"), () => ModDegis("sarki")).Secili = !altyaziMi;
        Ekle(new Rectangle(68, y, 70, h), Program.L("▤  Altyazı", "▤  Subtitles"), false, Program.L("Altyazı modu: ekrandaki altyazıyı okur ve çevirir", "Subtitle mode: reads and translates on-screen subtitles"), () => ModDegis("altyazi")).Secili = altyaziMi;
        sekmeAlani = new Rectangle(6, y, 132, h);

        int x = W - 6;
        x -= 28; Ekle(new Rectangle(x, y, 28, h), "", true, Program.L("Kapat", "Close"), Close).Tehlike = true;
        x -= 28; var ayar = Ekle(new Rectangle(x, y, 28, h), "", true, Program.L("Ayarlar", "Settings"), null);
        ayar.Tik = () => MenuGoster(menu, ayar.R);
        x -= 28; Ekle(new Rectangle(x, y, 28, h), TopMost ? "" : "", true,
                      TopMost ? Program.L("Her zaman üstte: açık (kapatmak için tıkla)", "Always on top: on (click to turn off)") : Program.L("Her zaman üstte: kapalı (açmak için tıkla)", "Always on top: off (click to turn on)"), UstteDegis).Secili = TopMost;
        x -= 50; var dil = Ekle(new Rectangle(x, y, 48, h), "→ " + Servis.Hedef.ToUpperInvariant(), false, Program.L("Çeviri dili: ", "Translation language:") + DilAdi(Servis.Hedef) + Program.L(" (değiştirmek için tıkla)", " (click to change)"), null);
        dil.Tik = () => MenuGoster(dilMenusu, dil.R);
        if (altyaziMi)
        {
            x -= 28; Ekle(new Rectangle(x, y, 28, h), "", true, Program.L("Sade altyazı: pencere gizlenir, altyazının yerinde yalnızca çeviri görünür", "Clean subtitles: hides the window and shows only the translation over the subtitles"), () => SadeDegis(true));
            x -= 74; Ekle(new Rectangle(x, y, 72, h), Program.L("Bölge seç", "Select area"), false, Program.L("Altyazının çıktığı ekran bölgesini seç", "Select the screen area where subtitles appear"), BolgeSec);
            x -= 44; Ekle(new Rectangle(x, y, 42, h), Program.L("Oto", "Auto"), false,
                otomatik ? Program.L("Altyazıyı otomatik bul: açık (kapatmak için tıkla)", "Find subtitles automatically: on (click to turn off)")
                         : Program.L("Altyazıyı otomatik bul: kapalı (açmak için tıkla)", "Find subtitles automatically: off (click to turn on)"),
                () => OtoDegis(!otomatik)).Secili = otomatik;
        }
        else
        {
            string su = ofsetMs == 0 ? "" : Program.L("  (şu an ", "  (now") + (ofsetMs / 1000.0).ToString("+0.0;-0.0;0") + Program.L(" sn)", " s)");
            x -= 38; Ekle(new Rectangle(x, y, 36, h), Program.L("+0,5", "+0.5"), false, Program.L("Sözler geç kalıyorsa 0,5 sn öne al", "If lyrics are late, shift them 0.5 s earlier") + su, () => OfsetDegis(500));
            x -= 38; Ekle(new Rectangle(x, y, 36, h), Program.L("−0,5", "−0.5"), false, Program.L("Sözler erken geliyorsa 0,5 sn geri al", "If lyrics are early, shift them 0.5 s later") + su, () => OfsetDegis(-500));
        }
        baslikAlani = Rectangle.FromLTRB(sekmeAlani.Right + 8, y, x - 6, y + h);
    }

    void MenuGoster(ContextMenuStrip m, Rectangle r) { m.Show(this, new Point(r.Left, r.Bottom + 3)); }

    readonly StringFormat ortalaFormat = new StringFormat
    {
        Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
        Trimming = StringTrimming.EllipsisWord, FormatFlags = StringFormatFlags.NoClip
    };

    Font FontAl(float boy)
    {
        Font f;
        if (!fontlar.TryGetValue(boy, out f)) { f = YeniFont(boy); fontlar[boy] = f; }
        return f;
    }

    void Yaz(Graphics g, string metin, Rectangle r, Color renk, float boy) { Yaz(g, metin, r, renk, boy, StringAlignment.Center); }

    // dikey: Far = alttan hizala (üst yazı), Near = üstten (alt yazı) — iki satır ortada birbirine yakın durur
    void Yaz(Graphics g, string metin, Rectangle r, Color renk, float boy, StringAlignment dikey)
    {
        if (string.IsNullOrEmpty(metin)) return;
        // GDI (TextRenderer) Türkçe "ı" harfinden sonra kelimeyi bölebiliyor; GDI+ kullanıyoruz.
        Font f = FontAl(boy);
        for (float b = boy; b >= 8; b -= 1)   // sığmazsa küçült
        {
            f = FontAl(b);
            var olc = g.MeasureString(metin, f, r.Width, ortalaFormat);
            if (olc.Height <= r.Height) break;
        }
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using (var sf = (StringFormat)ortalaFormat.Clone())
        using (var br = new SolidBrush(renk)) { sf.LineAlignment = dikey; g.DrawString(metin, f, br, r, sf); }
    }

    // Önizleme (--sade --onizleme): ekranın o anki hâli + üstüne şerit, tek resimde (şerit ekran kopyasında görünmediği için elle eklenir)
    void SadeOnizlemeKaydet()
    {
        Rectangle b; lock (kilit) b = bolge;
        var alan = sadeSon != null ? Rectangle.Union(b, new Rectangle(sadeKonum, sadeSon.Size)) : b;
        alan.Inflate(20, 20); alan.Intersect(Screen.FromRectangle(b).Bounds);
        using (var bmp = new Bitmap(alan.Width, alan.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            EkranKopyala(bmp, alan);
            using (var g = Graphics.FromImage(bmp))
            {
                using (var k = new Pen(Color.FromArgb(120, 255, 200, 0))) g.DrawRectangle(k, b.X - alan.X, b.Y - alan.Y, b.Width - 1, b.Height - 1);
                if (sadeSon != null) g.DrawImageUnscaled(sadeSon, sadeKonum.X - alan.X, sadeKonum.Y - alan.Y);
            }
            bmp.Save(onizlemeDosya);
        }
    }

    static GraphicsPath Yuvarlak(Rectangle r, int y)
    {
        var p = new GraphicsPath();
        int d = y * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    void Doldur(Graphics g, Rectangle r, Color c, int yaricap)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var p = Yuvarlak(r, yaricap)) using (var br = new SolidBrush(c)) g.FillPath(br, p);
        g.SmoothingMode = SmoothingMode.None;
    }

    void DugmeCiz(Graphics g, Dugme d, bool ustunde)
    {
        var r = d.R; r.Inflate(-1, 0);
        Color zem = Color.Empty, yazi = soluk;
        if (d.Secili) { zem = secZemin; yazi = trRenk; }
        if (ustunde)
        {
            zem = d.Tehlike ? Color.FromArgb(196, 58, 58) : d.Secili ? Tema.Su.SecUstunde : Tema.Su.Ustunde;
            yazi = d.Tehlike ? Color.White : d.Secili ? trRenk : orjRenk;
        }
        if (!zem.IsEmpty) Doldur(g, r, zem, 4);
        TextRenderer.DrawText(g, d.Yazi, d.Ikon ? ikonFont : baslikFont, r, yazi,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(zemin);
        int W = ClientSize.Width, H = ClientSize.Height;
        DugmeleriKur(W);

        // Başlık şeridi
        using (var br = new SolidBrush(baslikZemin)) g.FillRectangle(br, 0, 0, W, BASLIK);
        const TextFormatFlags tek = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
        if (fareIcerde)
        {
            Doldur(g, sekmeAlani, Tema.Su.Sekme, 5);
            for (int i = 0; i < dugmeler.Count; i++) DugmeCiz(g, dugmeler[i], i == ustundeki);
            bool ip = ustundeki >= 0 && ustundeki < dugmeler.Count;
            if (baslikAlani.Width > 30)
                TextRenderer.DrawText(g, ip ? dugmeler[ustundeki].Ipucu : baslikMetin, baslikFont, baslikAlani, ip ? orjRenk : soluk, tek);
        }
        else
        {
            TextRenderer.DrawText(g, altyaziMi ? "▤" : "♪", baslikFont, new Rectangle(6, 4, 18, 20), trRenk, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, baslikMetin, baslikFont, new Rectangle(26, 4, W - 34, 20), soluk, tek);
        }
        // Şarkının ilerleme çizgisi (başlığın alt kenarında)
        using (var p = new Pen(Tema.Su.Cizgi)) g.DrawLine(p, 0, BASLIK - 1, W, BASLIK - 1);
        if (ilerleme >= 0)
            using (var br = new SolidBrush(Color.FromArgb(140, trRenk))) g.FillRectangle(br, 0, BASLIK - 2, (int)(W * ilerleme), 2);

        int ust = BASLIK + 2;
        if (altyaziMi && !BolgeHazir)
        {
            // Bölge seçilmemiş: tıklanabilir büyük kutu
            bolgeKutusu = new Rectangle(14, ust + 8, W - 28, H - ust - 18);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var yol = Yuvarlak(bolgeKutusu, 8))
            using (var p = new Pen(Color.FromArgb(160, trRenk), 1.5f) { DashStyle = DashStyle.Dash })
                g.DrawPath(p, yol);
            g.SmoothingMode = SmoothingMode.None;
            var r1 = new Rectangle(bolgeKutusu.X, bolgeKutusu.Y, bolgeKutusu.Width, bolgeKutusu.Height / 2 + 4);
            var r2 = new Rectangle(bolgeKutusu.X, r1.Bottom, bolgeKutusu.Width, bolgeKutusu.Bottom - r1.Bottom - 4);
            Yaz(g, Program.L("Altyazı bölgesini seçmek için tıkla", "Click to select the subtitle area"), r1, trRenk, Math.Min(yaziBoyu, 14), StringAlignment.Far);
            Yaz(g, Program.L("ya da üstteki Oto ile otomatik buldur", "or let Auto at the top find them"), r2, soluk, Math.Min(yaziBoyu, 14) - 3, StringAlignment.Near);
        }
        else
        {
            bolgeKutusu = Rectangle.Empty;
            int orta = ust + (H - ust) / 2;
            Yaz(g, ustMetin, new Rectangle(12, ust + 4, W - 24, orta - ust - 8), ustSoluk ? soluk : orjRenk, yaziBoyu, StringAlignment.Far);
            Yaz(g, altMetin, new Rectangle(12, orta + 4, W - 24, H - orta - 10), trRenk, yaziBoyu, StringAlignment.Near);
        }

        using (var p = new Pen(Tema.Su.Cerceve)) g.DrawRectangle(p, 0, 0, W - 1, H - 1);
    }

    int DugmeBul(Point pt)
    {
        for (int i = 0; i < dugmeler.Count; i++) if (dugmeler[i].R.Contains(pt)) return i;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!fareIcerde) { fareIcerde = true; Invalidate(); }
        int u = DugmeBul(e.Location);
        if (u != ustundeki) { ustundeki = u; Invalidate(); }
        Cursor = u >= 0 || bolgeKutusu.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { if (ustundeki >= 0) { ustundeki = -1; Invalidate(); } base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            int i = DugmeBul(e.Location);
            if (i >= 0 && dugmeler[i].Tik != null) { dugmeler[i].Tik(); gosterilen = ""; Invalidate(); }
            else if (bolgeKutusu.Contains(e.Location)) BolgeSec();
        }
        else if (e.Button == MouseButtons.Right) menu.Show(this, e.Location);
        base.OnMouseClick(e);
    }

    // Kenarlıksız pencereyi sürükleme ve kenarlardan boyutlandırma
    const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDBLCLK = 0xA3, WM_NCRBUTTONUP = 0xA5;
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCLBUTTONDBLCLK) return;   // çift tıkla büyümesin
        if (m.Msg == WM_NCRBUTTONUP) { menu.Show(Cursor.Position); return; }
        if (m.Msg == WM_NCHITTEST)
        {
            int lp = m.LParam.ToInt32();
            var pt = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
            const int k = 7;
            bool sol = pt.X < k, sag = pt.X >= ClientSize.Width - k, yuk = pt.Y < k, asa = pt.Y >= ClientSize.Height - k;
            int r;
            if (yuk && sol) r = 13; else if (yuk && sag) r = 14; else if (asa && sol) r = 16; else if (asa && sag) r = 17;
            else if (DugmeBul(pt) >= 0 || bolgeKutusu.Contains(pt)) r = 1;   // istemci alanı (düğmeler)
            else if (sol) r = 10; else if (sag) r = 11; else if (yuk) r = 12; else if (asa) r = 15;
            else r = 2;                                  // başlık gibi davran: sürüklenir
            m.Result = (IntPtr)r;
            return;
        }
        base.WndProc(ref m);
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }   // hafif gölge
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        kapaniyor = true;
        if (tepsi != null) { tepsi.Visible = false; tepsi.Dispose(); }
        if (katman != null) katman.Close();
        if (Servis.Yerel != null) Servis.Yerel.Dispose();
        if (Servis.Opus != null) Servis.Opus.Dispose();
        if (onizlemeDosya == null && WindowState == FormWindowState.Normal)
        {
            Ayarlar.Yaz("X", Left); Ayarlar.Yaz("Y", Top); Ayarlar.Yaz("Genislik", Width); Ayarlar.Yaz("Yukseklik", Height);
            Ayarlar.Kaydet();
        }
        base.OnFormClosing(e);
    }
}

// Sade altyazı katmanı: kenarsız, köşeleri yuvarlak, hafif saydam, odak almaz, ekran kopyasında görünmez.
// (Piksel başına saydam pencere kullanılmadı: Windows o pencereleri ekran kopyasından gizleyemiyor, program kendi çevirisini okuyordu.)
class SadeKatman : Form
{
    public static Color Ozel = Color.Empty;   // kullanıcının seçtiği kutu rengi (boşsa temanın rengi)
    public static Color Zemin { get { return Ozel.IsEmpty ? Tema.Su.SadeZemin : Ozel; } }
    public Action SagTik, CiftTik;
    bool gorunur;
    Bitmap resim;
    Size bolgeBoyu;

    public SadeKatman()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Text = Program.L("Sade altyazı", "Clean subtitles");
        BackColor = Zemin;
        DoubleBuffered = true;
        Opacity = 0.95;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 | 0x08000000 | 0x8;   // TOOLWINDOW | NOACTIVATE | TOPMOST
            return cp;
        }
    }
    protected override bool ShowWithoutActivation { get { return true; } }

    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { SetWindowDisplayAffinity(Handle, 0x11); } catch { }   // altyazıyı okurken kendi çevirisini görmesin
    }

    // DİKKAT: Opacity 1.0 yapılırsa pencere katmanlı olmaz, ekran kopyasından gizlenemez (program kendi şeridini okur)
    int yaricap = -1;
    public void Ciz(Bitmap bmp, Point konum, int r, double opak)
    {
        resim = bmp;
        if (!IsHandleCreated) CreateHandle();
        if (r != yaricap) { yaricap = r; bolgeBoyu = Size.Empty; }
        // %100 seçilince 0,999 kullanılır (WinForms bunu 254/255 yapar, gözle tam opak): tam 1.0'da pencere katmanlı
        // olmaz, ekran kopyasından gizlenemez ve program kendi şeridini okuyup titrer
        opak = Math.Max(0.3, Math.Min(0.999, opak));
        if (Math.Abs(Opacity - opak) > 0.004) Opacity = opak;
        // NOACTIVATE (+ ilk seferde SHOWWINDOW); en üstte kal (oynatıcı tam ekrana geçse bile)
        SetWindowPos(Handle, new IntPtr(-1), konum.X, konum.Y, bmp.Width, bmp.Height, 0x0010 | (gorunur ? 0u : 0x0040u));
        gorunur = true;
        if (bmp.Size != bolgeBoyu)   // yuvarlak köşeler yalnızca boyut değişince yeniden kurulur
        {
            bolgeBoyu = bmp.Size;
            var eski = Region;
            if (yaricap <= 0) Region = null;   // kutusuz görünüm: düz dikdörtgen (kenarları videoyla aynı renkte)
            else using (var p = new GraphicsPath())
            {
                int d = Math.Min(yaricap * 2, bmp.Height), w = bmp.Width, h = bmp.Height;
                p.AddArc(0, 0, d, d, 180, 90); p.AddArc(w - d, 0, d, d, 270, 90);
                p.AddArc(w - d, h - d, d, d, 0, 90); p.AddArc(0, h - d, d, d, 90, 90);
                p.CloseFigure();
                Region = new Region(p);
            }
            if (eski != null) eski.Dispose();
        }
        Invalidate(); Update();
    }

    protected override void OnPaintBackground(PaintEventArgs e) { if (resim == null) e.Graphics.Clear(Zemin); }
    public void TemaUygula() { BackColor = Zemin; }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (resim != null) e.Graphics.DrawImageUnscaled(resim, 0, 0);
    }

    public void Gizle() { if (gorunur && IsHandleCreated) { ShowWindow(Handle, 0); gorunur = false; } }

    protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Right && SagTik != null) SagTik(); base.OnMouseUp(e); }
    protected override void OnMouseDoubleClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left && CiftTik != null) CiftTik(); base.OnMouseDoubleClick(e); }
}

// Arayüz temaları (settings.ini: Tema=gece|gunduz|ametist|gunbatimi|okyanus)
class Tema
{
    public string Kod, Ad;
    public Color Zemin, Baslik, Sekme, Cizgi, Cerceve, Orj, Vurgu, Soluk, Sec, SecUstunde, Ustunde,
                 MenuZemin, MenuSec, MenuCerceve, MenuYazi, SadeZemin, SadeYazi;

    static Color C(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }
    static Tema Yap(string kod, string ad, params int[] r)
    {
        return new Tema { Kod = kod, Ad = ad, Zemin = C(r[0]), Baslik = C(r[1]), Sekme = C(r[2]), Cizgi = C(r[3]), Cerceve = C(r[4]),
            Orj = C(r[5]), Vurgu = C(r[6]), Soluk = C(r[7]), Sec = C(r[8]), SecUstunde = C(r[9]), Ustunde = C(r[10]),
            MenuZemin = C(r[11]), MenuSec = C(r[12]), MenuCerceve = C(r[13]), MenuYazi = C(r[14]), SadeZemin = C(r[15]), SadeYazi = C(r[16]) };
    }

    //                     zemin     başlık    sekme     çizgi     çerçeve   orijinal  vurgu     soluk     seçili    seç+üst   üstünde   menü      menü seç  menü çer  menü yazı sade zem  sade yazı
    public static readonly Tema[] Hepsi = {
        Yap("ametist", Program.L("Ametist  (mor, pembe — varsayılan)", "Amethyst  (purple, pink — default)"),
                               0x1A1220, 0x22182A, 0x2C2036, 0x302438, 0x3E2F48, 0xF3ECF7, 0xF0A6FC, 0x8E7F99, 0x4A2B57, 0x5A3569, 0x3A2B45, 0x211729, 0x352643, 0x46365A, 0xEDE4F2, 0x120C16, 0xFBF3FF),
        Yap("gece", Program.L("Gece  (koyu, turkuaz)", "Night  (dark, turquoise)"),
                               0x121418, 0x191C21, 0x21252B, 0x24282E, 0x30353C, 0xF0F0F0, 0x3EE6C1, 0x788088, 0x20463E, 0x28564C, 0x2C3139, 0x1B1E23, 0x2A3038, 0x343A42, 0xE8E8E8, 0x0A0B0D, 0xFAFAFA),
        Yap("gunduz", Program.L("Gündüz  (açık renk)", "Day  (light)"),
                               0xF6F7F9, 0xE8EBEF, 0xDCE0E6, 0xD3D8DF, 0xBFC6CF, 0x1E2228, 0x0B7A66, 0x6B7480, 0xCBE9E1, 0xB5DFD3, 0xD5DAE1, 0xFFFFFF, 0xE3E8EE, 0xC8CFD8, 0x1E2228, 0xF4F5F7, 0x15181C),
        Yap("gunbatimi", Program.L("Gün batımı  (sıcak, turuncu)", "Sunset  (warm, orange)"),
                               0x1F1714, 0x281D18, 0x33261F, 0x3A2B23, 0x4A372C, 0xF7EEE8, 0xFF9F43, 0x9A887C, 0x5A3A1E, 0x6E4824, 0x43332A, 0x261C17, 0x3B2C24, 0x4E3B30, 0xF2E8E1, 0x140E0B, 0xFFF3E6),
        Yap("okyanus", Program.L("Okyanus  (lacivert, mavi)", "Ocean  (navy, blue)"),
                               0x0F1A2B, 0x142238, 0x1A2C46, 0x1E3150, 0x2A4166, 0xE8F0FA, 0x5CC8FF, 0x7088A8, 0x1C4468, 0x23557F, 0x243A5A, 0x13203A, 0x213656, 0x2E4870, 0xE3ECF7, 0x0A1220, 0xF2F8FF),
    };
    public static Tema Su = Hepsi[0];
    public static Tema Bul(string kod)
    {
        foreach (var t in Hepsi) if (string.Equals(t.Kod, kod, StringComparison.OrdinalIgnoreCase)) return t;
        return Hepsi[0];
    }
}

// Logo: "U ve alt çizgi". Temanın renkleriyle çizilir (zemin = tema zemini, U = vurgu rengi, çizgi = yazı rengi).
// 140×140'lık ızgarada tasarlandı, istenen boya ölçeklenir.
static class Logo
{
    static GraphicsPath Yuvarlak(RectangleF r, float y)
    {
        var p = new GraphicsPath(); float d = y * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    public static Bitmap Ciz(Tema t, int s)
    {
        var b = new Bitmap(s, s, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float k = s / 140f; g.ScaleTransform(k, k);
            using (var p = Yuvarlak(new RectangleF(1, 1, 138, 138), 30))
            {
                using (var br = new SolidBrush(t.Zemin)) g.FillPath(br, p);
                using (var pen = new Pen(t.Cerceve, 2)) g.DrawPath(pen, p);
            }
            using (var u = new GraphicsPath())
            using (var pen = new Pen(t.Vurgu, 16) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                u.AddLine(46, 30, 46, 66);
                u.AddArc(46, 42, 48, 48, 180, -180);
                u.AddLine(94, 66, 94, 30);
                g.DrawPath(pen, u);
            }
            using (var c = Yuvarlak(new RectangleF(32, 106, 76, 12), 6))
            using (var br = new SolidBrush(t.Orj)) g.FillPath(br, c);
        }
        return b;
    }

    // Çok boyutlu .ico (32 bit, saydam). 256'lık boy PNG olarak (yalnızca exe dosyası simgesi için).
    public static byte[] Ico(Tema t, bool buyuk)
    {
        var boylar = buyuk ? new[] { 16, 20, 24, 32, 40, 48, 64, 256 } : new[] { 16, 20, 24, 32, 40, 48, 64 };
        var veriler = new List<byte[]>();
        foreach (int s in boylar)
            using (var bmp = Ciz(t, s))
            using (var ms = new MemoryStream())
            {
                if (s >= 256) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); veriler.Add(ms.ToArray()); continue; }
                var w = new BinaryWriter(ms);
                int maske = (s + 31) / 32 * 4 * s;
                w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
                w.Write(0); w.Write(s * s * 4 + maske); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                for (int y = s - 1; y >= 0; y--)   // alttan üste, BGRA
                    for (int x = 0; x < s; x++) { var c = bmp.GetPixel(x, y); w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A); }
                w.Write(new byte[maske]);
                w.Flush(); veriler.Add(ms.ToArray());
            }
        using (var o = new MemoryStream())
        {
            var w = new BinaryWriter(o);
            w.Write((short)0); w.Write((short)1); w.Write((short)boylar.Length);
            int ofset = 6 + 16 * boylar.Length;
            for (int i = 0; i < boylar.Length; i++)
            {
                int s = boylar[i];
                w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32); w.Write(veriler[i].Length); w.Write(ofset);
                ofset += veriler[i].Length;
            }
            foreach (var v in veriler) w.Write(v);
            w.Flush(); return o.ToArray();
        }
    }

    public static Icon Ikon(Tema t) { return new Icon(new MemoryStream(Ico(t, false))); }

    // --logo-yaz klasör: exe simgesi (underline.ico, Ametist) + her temanın önizleme resmi
    public static void Yaz(string klasor)
    {
        File.WriteAllBytes(Path.Combine(klasor, "underline.ico"), Ico(Tema.Bul("ametist"), true));
        foreach (var t in Tema.Hepsi)
            foreach (int s in new[] { 16, 32, 256 })
                using (var b = Ciz(t, s)) b.Save(Path.Combine(klasor, "logo-" + t.Kod + "-" + s + ".png"));
    }
}

// Menü renkleri o anki temadan okunur (tema değişince menüler de değişir)
class KoyuRenkler : ProfessionalColorTable
{
    static Tema T { get { return Tema.Su; } }
    public override Color ToolStripDropDownBackground { get { return T.MenuZemin; } }
    public override Color ImageMarginGradientBegin { get { return T.MenuZemin; } }
    public override Color ImageMarginGradientMiddle { get { return T.MenuZemin; } }
    public override Color ImageMarginGradientEnd { get { return T.MenuZemin; } }
    public override Color MenuBorder { get { return T.MenuCerceve; } }
    public override Color MenuItemBorder { get { return T.MenuSec; } }
    public override Color MenuItemSelected { get { return T.MenuSec; } }
    public override Color MenuItemSelectedGradientBegin { get { return T.MenuSec; } }
    public override Color MenuItemSelectedGradientEnd { get { return T.MenuSec; } }
    public override Color MenuItemPressedGradientBegin { get { return T.MenuSec; } }
    public override Color MenuItemPressedGradientEnd { get { return T.MenuSec; } }
    public override Color SeparatorDark { get { return T.MenuCerceve; } }
    public override Color SeparatorLight { get { return T.MenuZemin; } }
    public override Color CheckBackground { get { return T.Sec; } }
    public override Color CheckSelectedBackground { get { return T.SecUstunde; } }
    public override Color CheckPressedBackground { get { return T.SecUstunde; } }
}

class KoyuCizici : ToolStripProfessionalRenderer
{
    public KoyuCizici() : base(new KoyuRenkler()) { RoundedEdges = false; }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Tema.Su.MenuYazi : Tema.Su.Soluk;
        base.OnRenderItemText(e);
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Tema.Su.Soluk;
        base.OnRenderArrow(e);
    }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle; r.Inflate(2, 2);
        if (e.Image != null)   // resimli öğe (tema örneği): resmin etrafına çerçeve
        {
            using (var p = new Pen(Tema.Su.Vurgu, 2)) e.Graphics.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            return;
        }
        using (var br = new SolidBrush(Tema.Su.Sec)) e.Graphics.FillRectangle(br, r);
        TextRenderer.DrawText(e.Graphics, "✓", e.Item.Font, r, Tema.Su.Vurgu, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }
}

static class Program
{
    // Uygulamanın adı pazara göre: yerel (Türkiye) "Underline Çeviri", uluslararası "Underline Translate".
    // Varsayılan Windows'un görüntü diline göre; settings.ini "Pazar=yerel|uluslararasi" ya da --pazar ile değişir.
    // Arayüz dili de pazara bağlı: yerel → Türkçe, uluslararası → İngilizce.
    public static string Ad = "Underline Translate";
    public static bool Tr;
    public static string L(string tr, string en) { return Tr ? tr : en; }
    public static void AdBelirle(string pazar)
    {
        Tr = pazar == "yerel" ? true : pazar == "uluslararasi" ? false
           : System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr";
        Ad = Tr ? "Underline Çeviri" : "Underline Translate";
    }

    public const string Surum = "1.1.0";
    public const string Depo = "https://github.com/DeloryNN/underline";

    // Ayarların ve önbelleğin klasörü. Exe'nin yanında settings.ini varsa orası (taşınabilir kullanım),
    // yoksa %APPDATA%\Underline (Program Files gibi yazılamayan yerlerde de çalışsın diye).
    public static string ExeKlasoru { get { return Path.GetDirectoryName(Application.ExecutablePath); } }
    static string veri;
    public static string VeriKlasoru
    {
        get
        {
            if (veri != null) return veri;
            if (File.Exists(Path.Combine(ExeKlasoru, "settings.ini"))) veri = ExeKlasoru;
            else
            {
                veri = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Underline");
                try { Directory.CreateDirectory(veri); } catch { veri = ExeKlasoru; }
            }
            return veri;
        }
    }

    // Environment.OSVersion bildirim dosyası (manifest) olmadan 6.2 döndürür; gerçek yapı numarası kayıt defterinde.
    static string WindowsSurumu()
    {
        try
        {
            using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                return k.GetValue("ProductName") + " " + k.GetValue("DisplayVersion", k.GetValue("ReleaseId", "")) + " (" + k.GetValue("CurrentBuild") + ")";
        }
        catch { return Environment.OSVersion.Version.ToString(); }
    }

    // Beklenmedik hata: error.log'a yazar, kullanıcıya kısa bir mesaj gösterir.
    static int hataGosterildi;
    static void HataYakala(Exception ex, bool olumcul)
    {
        string log = Path.Combine(VeriKlasoru, "error.log");
        try
        {
            File.AppendAllText(log, "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + Ad + " " + Surum
                + "  Windows " + WindowsSurumu() + (olumcul ? "  (kapandı)" : "") + "\r\n" + ex + "\r\n\r\n", Encoding.UTF8);
        }
        catch { }
        Kayit.Yaz("HATA: " + ex.Message);
        if (Interlocked.Exchange(ref hataGosterildi, 1) == 1) return;   // aynı anda birden çok mesaj kutusu açılmasın
        try
        {
            MessageBox.Show(L("Beklenmedik bir hata oldu" + (olumcul ? " ve program kapanacak." : ".")
                    + "\n\n" + ex.Message + "\n\nAyrıntılar şu dosyaya yazıldı:\n" + log + "\n\nSorunu bildirmek istersen bu dosyayı ekleyebilirsin:\n" + Depo + "/issues",
                              "An unexpected error occurred" + (olumcul ? " and the app will close." : ".")
                    + "\n\n" + ex.Message + "\n\nDetails were written to:\n" + log + "\n\nTo report the problem, you can attach this file:\n" + Depo + "/issues"),
                Ad, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { }
        Interlocked.Exchange(ref hataGosterildi, 0);
    }

    [STAThread]
    static void Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        // POST'larda "100-continue" beklemesi her istekte gereksiz gecikme ekler
        ServicePointManager.Expect100Continue = false;
        int li = Array.IndexOf(args, "--logo-yaz");
        if (li >= 0 && li + 1 < args.Length) { Logo.Yaz(args[li + 1]); return; }
        // Deneme: --bul-dene klasör kayıt.txt → klasördeki ekran resimlerini (png, ada göre sırayla) otomatik bulmaya verir,
        // bulunan bölgeyi ve o bölgeden okunan altyazıyı kayda yazar
        int bi = Array.IndexOf(args, "--bul-dene");
        if (bi >= 0 && bi + 2 < args.Length)
        {
            Kayit.Dosya = args[bi + 2];
            var ocr = EkranOkuyucu.Olustur(args.Length > bi + 3 ? args[bi + 3] : "en-US");
            var bul = new AltyaziBulucu();
            var dosyalar = Directory.GetFiles(args[bi + 1], "*.png"); Array.Sort(dosyalar);
            Rectangle kilitli = Rectangle.Empty;
            foreach (var d in dosyalar)
            {
                using (var ham = new Bitmap(d))
                using (var bmp = ham.Clone(new Rectangle(0, 0, ham.Width, ham.Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    var ekr = new Rectangle(0, 0, bmp.Width, bmp.Height);
                    int t0 = Environment.TickCount;
                    var r = Pencere.OtoTaraResim(bul, ocr, bmp, ekr);
                    Kayit.Yaz(Path.GetFileName(d) + ": tarama " + (Environment.TickCount - t0) + " ms" + (r.IsEmpty ? "" : ", bölge " + r));
                    if (!r.IsEmpty) kilitli = r;
                    if (!kilitli.IsEmpty)
                    {
                        using (var parca = bmp.Clone(kilitli, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                        {
                            byte[] b = null; EkranOkuyucu.Kopyala(parca, ref b); EkranOkuyucu.Maskele(b);
                            Kayit.Yaz("   bölgeden okunan: \"" + ocr.Oku(b, parca.Width, parca.Height, bul.OrtaX - kilitli.X, bul.OrtaTol) + "\"");
                        }
                    }
                }
            }
            return;
        }
        // Deneme: --oku-dene klasör x,y,w,h kayıt.txt → elle seçilmiş bölgeyle (genişletilerek) okur, metni ve kapladığı kutuyu yazar
        int oi = Array.IndexOf(args, "--oku-dene");
        if (oi >= 0 && oi + 3 < args.Length)
        {
            Kayit.Dosya = args[oi + 3];
            var ocr = EkranOkuyucu.Olustur("en-US");
            var p = args[oi + 2].Split(',');
            var r0 = new Rectangle(int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]));
            var dosyalar = Directory.GetFiles(args[oi + 1], "*.png"); Array.Sort(dosyalar);
            foreach (var d in dosyalar)
                using (var ham = new Bitmap(d))
                {
                    Rectangle cek;
                    var r = Pencere.Genislet(r0, new Rectangle(0, 0, ham.Width, ham.Height), out cek);
                    using (var parca = ham.Clone(r, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        byte[] b = null; EkranOkuyucu.Kopyala(parca, ref b); EkranOkuyucu.Maskele(b);
                        string m = ocr.Oku(b, parca.Width, parca.Height, -1, 0, cek);
                        var k = ocr.Kutu;
                        Kayit.Yaz(Path.GetFileName(d) + ": \"" + m + "\"  kutu y=" + (r.Y + k.Y) + ".." + (r.Y + k.Bottom) + " harf " + ocr.Yukseklik.ToString("0.0")
                                  + " → em Arial " + Pencere.SadeEmHesapla(new FontFamily("Arial"), 0, m, ocr.Yukseklik).ToString("0")
                                  + ", Segoe UI Semibold " + Pencere.SadeEmHesapla(new FontFamily("Segoe UI Semibold"), 0, m, ocr.Yukseklik).ToString("0")
                                  + " (eski " + Math.Round(ocr.Yukseklik * 1.12) + ")");
                    }
                }
            return;
        }
        // Deneme: --ceviri-dene girdi.txt çıktı.txt → her satırı altyazı çevirisinden geçirip yazar (yerel motor, en→hedef)
        int ci = Array.IndexOf(args, "--ceviri-dene");
        if (ci >= 0 && ci + 2 < args.Length)
        {
            // Ardışık satırlar ardışık altyazı sayılır (bağlam); boş satır bağlamı sıfırlar. --toplu: şarkı modu gibi hepsi birlikte.
            Servis.Opus = new OpusCeviri(ExeKlasoru);
            var cikti = new StringBuilder();
            int t0 = Environment.TickCount;
            Servis.Opus.Isit("en", "tr");
            cikti.Append("# model yükleme: ").Append(Environment.TickCount - t0).Append(" ms").Append(Servis.Opus.YuklemeHatasi != null ? " HATA: " + Servis.Opus.YuklemeHatasi : "").Append('\n');
            var satirlar = File.ReadAllLines(args[ci + 1], Encoding.UTF8);
            if (Array.IndexOf(args, "--toplu") >= 0)
            {
                var l = new List<string>(); foreach (var s in satirlar) if (s.Trim().Length > 0) l.Add(s.Trim());
                t0 = Environment.TickCount;
                var c = Servis.Cevir(l);
                cikti.Append("# toplu: ").Append(l.Count).Append(" satır, ").Append(Environment.TickCount - t0).Append(" ms\n");
                foreach (var s in l) cikti.Append(s).Append("\n   -> ").Append(c.ContainsKey(s) ? c[s] : "?").Append('\n');
            }
            else
            {
                string onceki = null, oncekiC = null;
                foreach (var s in satirlar)
                {
                    if (s.Trim().Length == 0) { onceki = null; cikti.Append('\n'); continue; }
                    string c; int t = Environment.TickCount;
                    try { c = Servis.CevirAltyazi(s, "en", onceki, oncekiC); } catch (Exception e) { c = "HATA: " + e.Message; }
                    bool bagli = Servis.SonServis.Contains("(");
                    cikti.Append(s).Append("\n   -> ").Append(c).Append("   [").Append(Environment.TickCount - t).Append(" ms").Append(bagli ? ", bağlamlı" : "").Append("]\n");
                    onceki = s; oncekiC = c;
                }
            }
            Servis.Opus.Dispose();
            File.WriteAllText(args[ci + 2], cikti.ToString(), new UTF8Encoding(false));
            return;
        }
        // Çökme yakalayıcı: arayüz hataları program kapanmadan bildirilir, diğer iş parçalarındakiler kayda geçer.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => HataYakala(e.Exception, false);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => { var ex = e.ExceptionObject as Exception; if (ex != null) HataYakala(ex, e.IsTerminating); };
        bool yeni;
        using (var mx = new Mutex(true, "Underline_TekKopya", out yeni))
        {
            if (!yeni && Array.IndexOf(args, "--onizleme") < 0) return;   // zaten açık
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Ad ve arayüz dili pencere kurulmadan önce belli olmalı (alanların ilk yazıları buna göre)
            Ayarlar.Yukle(VeriKlasoru);
            int pi = Array.IndexOf(args, "--pazar");
            AdBelirle(pi >= 0 && pi + 1 < args.Length ? args[pi + 1] : Ayarlar.Metin("Pazar", ""));
            ToolStripManager.Renderer = new KoyuCizici();
            Application.Run(new Pencere(args));
        }
    }
}
