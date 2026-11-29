// Underline — yeni çeviri motoru: OPUS-MT tc-big (Helsinki-NLP, CC-BY-4.0), internetsiz.
// Model ONNX biçiminde, Microsoft ONNX Runtime ile çalışır. ONNX Runtime'ın C arayüzü doğrudan çağrılır
// (ek .NET kütüphanesi gerekmez; eski derleyiciyle uyumlu).
//   translation\opus\<kaynak><hedef>\  encoder.onnx, decoder.onnx (birleşik, önbellekli), source.spm, target.spm, vocab.json, config.json
//   translation\runtime\onnxruntime.dll
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

// ---------- ONNX Runtime C arayüzü ----------
static unsafe class Ort
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string yol);
    [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true)] static extern IntPtr GetProcAddress(IntPtr m, string ad);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate IntPtr ApiBaseD();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate IntPtr GetApiD(uint surum);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)] public delegate IntPtr CreateEnvD(int seviye, string ad, out IntPtr env);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr OutPtrD(out IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr PtrIntD(IntPtr p, int n);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)] public delegate IntPtr CreateSessionD(IntPtr env, string yol, IntPtr ayar, out IntPtr oturum);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr RunD(IntPtr oturum, IntPtr runAyar, IntPtr[] girdiAdlari, IntPtr[] girdiler, UIntPtr girdiSayisi, IntPtr[] ciktiAdlari, UIntPtr ciktiSayisi, [In, Out] IntPtr[] ciktilar);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr CpuMemD(int ayiriciTuru, int belTuru, out IntPtr bilgi);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr CreateTensorD(IntPtr bilgi, IntPtr veri, UIntPtr bayt, long[] sekil, UIntPtr sekilUzunlugu, int tur, out IntPtr deger);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr PtrOutPtrD(IntPtr p, out IntPtr cikti);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr PtrOutSizeD(IntPtr p, out UIntPtr n);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr GetDimsD(IntPtr p, [Out] long[] boyutlar, UIntPtr n);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate void ReleaseD(IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr ErrMsgD(IntPtr durum);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr NameD(IntPtr oturum, UIntPtr i, IntPtr ayirici, out IntPtr ad);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr AllocFreeD(IntPtr ayirici, IntPtr p);

    // OrtApi yapısındaki sıra numaraları (onnxruntime_c_api.h, ORT_API_VERSION 1 ile başlayan, yalnızca sona eklenen liste)
    const int iCreateStatus = 0, iGetErrorCode = 1, iGetErrorMessage = 2, iCreateEnv = 3, iCreateSession = 7,
        iRun = 9, iCreateSessionOptions = 10, iSetSessionGraphOptimizationLevel = 23, iSetIntraOpNumThreads = 24,
        iSessionGetInputCount = 30, iSessionGetOutputCount = 31, iSessionGetInputName = 36, iSessionGetOutputName = 37,
        iCreateTensorWithDataAsOrtValue = 49, iGetTensorMutableData = 51, iGetDimensionsCount = 61, iGetDimensions = 62,
        iGetTensorTypeAndShape = 65, iCreateCpuMemoryInfo = 69, iAllocatorFree = 76, iGetAllocatorWithDefaultOptions = 78,
        iReleaseEnv = 92, iReleaseStatus = 93, iReleaseMemoryInfo = 94, iReleaseSession = 95, iReleaseValue = 96,
        iReleaseTensorTypeAndShapeInfo = 99, iReleaseSessionOptions = 100, iDisableCpuMemArena = 19, iAddSessionConfigEntry = 130;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] public delegate IntPtr PtrD(IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)] public delegate IntPtr ConfigD(IntPtr ayar, string anahtar, string deger);
    public static PtrD DisableCpuMemArena; public static ConfigD AddSessionConfigEntry;

    public static CreateEnvD CreateEnv; public static CreateSessionD CreateSession; public static RunD Run;
    public static OutPtrD CreateSessionOptions, GetAllocatorWithDefaultOptions; public static PtrIntD SetIntraOpNumThreads, SetGraphOpt;
    public static CpuMemD CreateCpuMemoryInfo; public static CreateTensorD CreateTensorWithData;
    public static PtrOutPtrD GetTensorMutableData, GetTensorTypeAndShape; public static PtrOutSizeD GetDimensionsCount, SessionGetInputCount, SessionGetOutputCount;
    public static GetDimsD GetDimensions; public static ReleaseD ReleaseEnv, ReleaseStatus, ReleaseMemoryInfo, ReleaseSession, ReleaseValue, ReleaseShape, ReleaseSessionOptions;
    public static ErrMsgD GetErrorMessage; public static NameD SessionGetInputName, SessionGetOutputName; public static AllocFreeD AllocatorFree;

    public static IntPtr Env, Bellek, Ayirici;
    static bool hazir;
    static readonly object kilit = new object();

    static T F<T>(IntPtr api, int i) where T : class
    {
        IntPtr p = Marshal.ReadIntPtr(api, i * IntPtr.Size);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
    }

    public static void Hazirla(string dll)
    {
        lock (kilit)
        {
            if (hazir) return;
            IntPtr m = LoadLibraryW(dll);
            if (m == IntPtr.Zero) throw new FileNotFoundException("ONNX Runtime yüklenemedi (hata " + Marshal.GetLastWin32Error() + "): " + dll);
            IntPtr f = GetProcAddress(m, "OrtGetApiBase");
            if (f == IntPtr.Zero) throw new EntryPointNotFoundException("OrtGetApiBase yok");
            IntPtr taban = ((ApiBaseD)Marshal.GetDelegateForFunctionPointer(f, typeof(ApiBaseD)))();
            var getApi = (GetApiD)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(taban, 0), typeof(GetApiD));
            IntPtr api = getApi(16);   // 1.16 ve sonrası; kullandığımız işlevler çok daha eski
            if (api == IntPtr.Zero) throw new NotSupportedException("ONNX Runtime sürümü çok eski");
            GetErrorMessage = F<ErrMsgD>(api, iGetErrorMessage);
            CreateEnv = F<CreateEnvD>(api, iCreateEnv);
            CreateSession = F<CreateSessionD>(api, iCreateSession);
            Run = F<RunD>(api, iRun);
            CreateSessionOptions = F<OutPtrD>(api, iCreateSessionOptions);
            SetGraphOpt = F<PtrIntD>(api, iSetSessionGraphOptimizationLevel);
            SetIntraOpNumThreads = F<PtrIntD>(api, iSetIntraOpNumThreads);
            SessionGetInputCount = F<PtrOutSizeD>(api, iSessionGetInputCount);
            SessionGetOutputCount = F<PtrOutSizeD>(api, iSessionGetOutputCount);
            SessionGetInputName = F<NameD>(api, iSessionGetInputName);
            SessionGetOutputName = F<NameD>(api, iSessionGetOutputName);
            CreateTensorWithData = F<CreateTensorD>(api, iCreateTensorWithDataAsOrtValue);
            GetTensorMutableData = F<PtrOutPtrD>(api, iGetTensorMutableData);
            GetDimensionsCount = F<PtrOutSizeD>(api, iGetDimensionsCount);
            GetDimensions = F<GetDimsD>(api, iGetDimensions);
            GetTensorTypeAndShape = F<PtrOutPtrD>(api, iGetTensorTypeAndShape);
            CreateCpuMemoryInfo = F<CpuMemD>(api, iCreateCpuMemoryInfo);
            AllocatorFree = F<AllocFreeD>(api, iAllocatorFree);
            GetAllocatorWithDefaultOptions = F<OutPtrD>(api, iGetAllocatorWithDefaultOptions);
            ReleaseEnv = F<ReleaseD>(api, iReleaseEnv);
            ReleaseStatus = F<ReleaseD>(api, iReleaseStatus);
            ReleaseMemoryInfo = F<ReleaseD>(api, iReleaseMemoryInfo);
            ReleaseSession = F<ReleaseD>(api, iReleaseSession);
            ReleaseValue = F<ReleaseD>(api, iReleaseValue);
            ReleaseShape = F<ReleaseD>(api, iReleaseTensorTypeAndShapeInfo);
            ReleaseSessionOptions = F<ReleaseD>(api, iReleaseSessionOptions);
            DisableCpuMemArena = F<PtrD>(api, iDisableCpuMemArena);
            AddSessionConfigEntry = F<ConfigD>(api, iAddSessionConfigEntry);

            Kontrol(CreateEnv(3 /* yalnızca hatalar */, "Underline", out Env));
            Kontrol(CreateCpuMemoryInfo(0 /* OrtDeviceAllocator */, 0 /* varsayılan */, out Bellek));
            Kontrol(GetAllocatorWithDefaultOptions(out Ayirici));
            hazir = true;
        }
    }

    public static void Kontrol(IntPtr durum)
    {
        if (durum == IntPtr.Zero) return;
        string m = Marshal.PtrToStringAnsi(GetErrorMessage(durum));
        ReleaseStatus(durum);
        throw new Exception("ONNX Runtime: " + m);
    }

    public static long[] Sekil(IntPtr deger)
    {
        IntPtr bilgi; Kontrol(GetTensorTypeAndShape(deger, out bilgi));
        try
        {
            UIntPtr n; Kontrol(GetDimensionsCount(bilgi, out n));
            var b = new long[(int)n];
            Kontrol(GetDimensions(bilgi, b, n));
            return b;
        }
        finally { ReleaseShape(bilgi); }
    }

    public static float* Veri(IntPtr deger)
    {
        IntPtr p; Kontrol(GetTensorMutableData(deger, out p));
        return (float*)p;
    }
}

// Yönetilmeyen bellekte tensör (ONNX Runtime'a verilen girdiler)
unsafe class OrtTensor : IDisposable
{
    public IntPtr Deger; IntPtr bellek;
    public OrtTensor(long[] veri, long[] sekil) { Kur(veri.Length * 8, sekil, 7); Marshal.Copy(veri, 0, bellek, veri.Length); }
    public OrtTensor(float[] veri, long[] sekil) { Kur(veri.Length * 4, sekil, 1); Marshal.Copy(veri, 0, bellek, veri.Length); }
    public OrtTensor(bool deger) { Kur(1, new long[] { 1 }, 9); Marshal.WriteByte(bellek, deger ? (byte)1 : (byte)0); }
    public static OrtTensor Bos(long[] sekil) { var t = new OrtTensor(); t.Kur(0, sekil, 1); return t; }
    OrtTensor() { }
    void Kur(int bayt, long[] sekil, int tur)
    {
        bellek = Marshal.AllocHGlobal(Math.Max(bayt, 16));
        Ort.Kontrol(Ort.CreateTensorWithData(Ort.Bellek, bellek, (UIntPtr)bayt, sekil, (UIntPtr)sekil.Length, tur, out Deger));
    }
    public void Dispose()
    {
        if (Deger != IntPtr.Zero) { Ort.ReleaseValue(Deger); Deger = IntPtr.Zero; }
        if (bellek != IntPtr.Zero) { Marshal.FreeHGlobal(bellek); bellek = IntPtr.Zero; }
    }
}

class OrtOturum : IDisposable
{
    public IntPtr S;
    public readonly string[] Girdiler, Ciktilar;
    readonly Dictionary<string, IntPtr> adlar = new Dictionary<string, IntPtr>();

    public OrtOturum(string yol, int is_parcacigi)
    {
        IntPtr ayar; Ort.Kontrol(Ort.CreateSessionOptions(out ayar));
        try
        {
            Ort.Kontrol(Ort.SetIntraOpNumThreads(ayar, is_parcacigi));
            Ort.Kontrol(Ort.SetGraphOpt(ayar, 99 /* hepsi */));
            // İş bitince iş parçacıkları boşa dönerek beklemesin (varsayılan açık; altyazılar arası boşta CPU yakıyordu,
            // 2026-11-29). Deneme için UNDERLINE_ORT_SPIN ortam değişkeniyle eski davranış.
            if (Environment.GetEnvironmentVariable("UNDERLINE_ORT_SPIN") == null)
            {
                Ort.Kontrol(Ort.AddSessionConfigEntry(ayar, "session.intra_op.allow_spinning", "0"));
                Ort.Kontrol(Ort.AddSessionConfigEntry(ayar, "session.inter_op.allow_spinning", "0"));
            }
            // Bellek tasarrufu (prepacking + bellek havuzu kapalı): ~180 MB az ama çeviri ~%80 yavaş (ölçüldü,
            // 2026-11-29) → varsayılan kapalı; UNDERLINE_ORT_AZ ortam değişkeniyle açılır.
            if (Environment.GetEnvironmentVariable("UNDERLINE_ORT_AZ") != null)
            {
                Ort.Kontrol(Ort.DisableCpuMemArena(ayar));
                Ort.Kontrol(Ort.AddSessionConfigEntry(ayar, "session.disable_prepacking", "1"));
            }
            Ort.Kontrol(Ort.CreateSession(Ort.Env, yol, ayar, out S));
        }
        finally { Ort.ReleaseSessionOptions(ayar); }
        UIntPtr n;
        Ort.Kontrol(Ort.SessionGetInputCount(S, out n)); Girdiler = new string[(int)n];
        for (int i = 0; i < Girdiler.Length; i++) { IntPtr p; Ort.Kontrol(Ort.SessionGetInputName(S, (UIntPtr)i, Ort.Ayirici, out p)); Girdiler[i] = Marshal.PtrToStringAnsi(p); Ort.AllocatorFree(Ort.Ayirici, p); }
        Ort.Kontrol(Ort.SessionGetOutputCount(S, out n)); Ciktilar = new string[(int)n];
        for (int i = 0; i < Ciktilar.Length; i++) { IntPtr p; Ort.Kontrol(Ort.SessionGetOutputName(S, (UIntPtr)i, Ort.Ayirici, out p)); Ciktilar[i] = Marshal.PtrToStringAnsi(p); Ort.AllocatorFree(Ort.Ayirici, p); }
    }

    IntPtr Ad(string s)
    {
        IntPtr p;
        if (!adlar.TryGetValue(s, out p)) { p = Marshal.StringToHGlobalAnsi(s); adlar[s] = p; }
        return p;
    }

    // Tüm çıktıları üretir; dönen değerler Ciktilar sırasında, çağıran ReleaseValue ile bırakır.
    public IntPtr[] Calistir(Dictionary<string, IntPtr> girdi)
    {
        var gAd = new IntPtr[Girdiler.Length]; var gDeger = new IntPtr[Girdiler.Length];
        for (int i = 0; i < Girdiler.Length; i++)
        {
            IntPtr d;
            if (!girdi.TryGetValue(Girdiler[i], out d)) throw new ArgumentException("eksik girdi: " + Girdiler[i]);
            gAd[i] = Ad(Girdiler[i]); gDeger[i] = d;
        }
        var cAd = new IntPtr[Ciktilar.Length]; var c = new IntPtr[Ciktilar.Length];
        for (int i = 0; i < Ciktilar.Length; i++) cAd[i] = Ad(Ciktilar[i]);
        Ort.Kontrol(Ort.Run(S, IntPtr.Zero, gAd, gDeger, (UIntPtr)gAd.Length, cAd, (UIntPtr)cAd.Length, c));
        return c;
    }

    public void Dispose()
    {
        if (S != IntPtr.Zero) { Ort.ReleaseSession(S); S = IntPtr.Zero; }
        foreach (var p in adlar.Values) Marshal.FreeHGlobal(p);
        adlar.Clear();
    }
}

// ---------- SentencePiece (unigram) parçalayıcı: .spm dosyasını okur, Viterbi ile en olası parçalara böler ----------
class Spm
{
    readonly Dictionary<string, float> skor = new Dictionary<string, float>();
    int enUzun = 1; float enDusuk = 0;

    public Spm(string yol)
    {
        var b = File.ReadAllBytes(yol);
        int i = 0;
        while (i < b.Length)
        {
            ulong anahtar = Varint(b, ref i);
            int alan = (int)(anahtar >> 3), tur = (int)(anahtar & 7);
            if (alan == 1 && tur == 2)
            {
                int uz = (int)Varint(b, ref i), son = i + uz;
                string parca = null; float sk = 0; int ptur = 1;
                while (i < son)
                {
                    ulong a2 = Varint(b, ref i);
                    int f2 = (int)(a2 >> 3), t2 = (int)(a2 & 7);
                    if (f2 == 1 && t2 == 2) { int u = (int)Varint(b, ref i); parca = Encoding.UTF8.GetString(b, i, u); i += u; }
                    else if (f2 == 2 && t2 == 5) { sk = BitConverter.ToSingle(b, i); i += 4; }
                    else if (f2 == 3 && t2 == 0) ptur = (int)Varint(b, ref i);
                    else Atla(b, ref i, t2);
                }
                i = son;
                if (parca != null && (ptur == 1 || ptur == 4))   // normal ve kullanıcı tanımlı parçalar
                {
                    skor[parca] = ptur == 4 ? 0 : sk;
                    if (parca.Length > enUzun) enUzun = parca.Length;
                    if (sk < enDusuk) enDusuk = sk;
                }
            }
            else Atla(b, ref i, tur);
        }
        if (skor.Count == 0) throw new InvalidDataException("SentencePiece modeli okunamadı: " + yol);
    }

    static ulong Varint(byte[] b, ref int i)
    {
        ulong v = 0; int k = 0;
        while (true) { byte x = b[i++]; v |= (ulong)(x & 0x7F) << k; if ((x & 0x80) == 0) return v; k += 7; }
    }
    static void Atla(byte[] b, ref int i, int tur)
    {
        if (tur == 0) Varint(b, ref i);
        else if (tur == 1) i += 8;
        else if (tur == 2) { int u = (int)Varint(b, ref i); i += u; }
        else if (tur == 5) i += 4;
        else throw new InvalidDataException("bilinmeyen protobuf türü " + tur);
    }

    public List<string> Parcala(string metin)
    {
        string s = Regex.Replace(metin.Normalize(NormalizationForm.FormKC), @"\s+", " ").Trim();
        var l = new List<string>();
        if (s.Length == 0) return l;
        s = "▁" + s.Replace(' ', '▁');
        int n = s.Length;
        var iyi = new float[n + 1]; var geri = new int[n + 1];
        for (int k = 1; k <= n; k++) iyi[k] = float.NegativeInfinity;
        float bilinmez = enDusuk - 10;
        for (int i = 0; i < n; i++)
        {
            if (float.IsNegativeInfinity(iyi[i])) continue;
            bool tekVar = false;
            for (int L = 1; L <= enUzun && i + L <= n; L++)
            {
                float sk;
                if (!skor.TryGetValue(s.Substring(i, L), out sk)) continue;
                if (L == 1) tekVar = true;
                if (iyi[i] + sk > iyi[i + L]) { iyi[i + L] = iyi[i] + sk; geri[i + L] = i; }
            }
            if (!tekVar && iyi[i] + bilinmez > iyi[i + 1]) { iyi[i + 1] = iyi[i] + bilinmez; geri[i + 1] = i; }
        }
        for (int k = n; k > 0; k = geri[k]) l.Add(s.Substring(geri[k], k - geri[k]));
        l.Reverse();
        return l;
    }
}

// ---------- Bir çeviri yönü (ör. en→tr) ----------
unsafe class OpusModel : IDisposable
{
    readonly Spm kaynakSpm, hedefSpm;
    readonly Dictionary<string, int> sozluk = new Dictionary<string, int>();
    readonly string[] parcalar;
    readonly int eos, pad, unk, baslangic, katman, kafa, kafaBoyu, sozlukBoyu;
    readonly OrtOturum enc, dec;
    readonly int[] encHarita, decHarita, decIdler;   // gerçek kimlik → sıkıştırılmış (-1: yok); sıkıştırılmış → gerçek. null: tam sözlük
    public readonly string Yon;

    static int[] KimlikOku(JavaScriptSerializer js, string yol)
    {
        var a = js.DeserializeObject(File.ReadAllText(yol)) as object[];
        var l = new int[a.Length];
        for (int i = 0; i < a.Length; i++) l[i] = Convert.ToInt32(a[i]);
        return l;
    }
    static int[] Harita(JavaScriptSerializer js, string yol, int n, int[] idler)
    {
        if (idler == null) idler = KimlikOku(js, yol);
        var h = new int[n];
        for (int i = 0; i < n; i++) h[i] = -1;
        for (int i = 0; i < idler.Length; i++) h[idler[i]] = i;
        return h;
    }
    int Enc(int id) { if (encHarita == null) return id; int c = encHarita[id]; return c >= 0 ? c : encHarita[unk]; }
    int Dec(int id) { if (decHarita == null) return id; int c = decHarita[id]; return c >= 0 ? c : decHarita[unk]; }

    public OpusModel(string klasor, string yon)
    {
        Yon = yon;
        var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var cfg = js.DeserializeObject(File.ReadAllText(Path.Combine(klasor, "config.json"))) as Dictionary<string, object>;
        Func<string, int, int> sayi = (k, v) => cfg.ContainsKey(k) && cfg[k] != null ? Convert.ToInt32(cfg[k]) : v;
        eos = sayi("eos_token_id", 0); pad = sayi("pad_token_id", 0); baslangic = sayi("decoder_start_token_id", pad);
        katman = sayi("decoder_layers", 6); kafa = sayi("decoder_attention_heads", 8); kafaBoyu = sayi("d_model", 512) / kafa;
        sozlukBoyu = sayi("vocab_size", 0);
        var voc = js.DeserializeObject(File.ReadAllText(Path.Combine(klasor, "vocab.json"), Encoding.UTF8)) as Dictionary<string, object>;
        int enBuyuk = 0;
        foreach (var kv in voc) { int id = Convert.ToInt32(kv.Value); sozluk[kv.Key] = id; if (id > enBuyuk) enBuyuk = id; }
        parcalar = new string[Math.Max(enBuyuk + 1, sozlukBoyu)];
        foreach (var kv in sozluk) parcalar[kv.Value] = kv.Key;
        if (!sozluk.TryGetValue("<unk>", out unk)) unk = 1;
        // Küçültülmüş sözlük (tools\trim-vocab.py): modeller yalnızca kendi tarafının parçalarını bilir, kimlikler sıkıştırılır
        string ei = Path.Combine(klasor, "encoder_ids.json"), di = Path.Combine(klasor, "decoder_ids.json");
        if (File.Exists(ei) && File.Exists(di))
        {
            int n = parcalar.Length;
            encHarita = Harita(js, ei, n, null);
            decIdler = KimlikOku(js, di);
            decHarita = Harita(js, null, n, decIdler);
            if (encHarita[unk] < 0 || decHarita[eos] < 0 || decHarita[pad] < 0 || decHarita[baslangic] < 0) throw new InvalidDataException("küçük sözlük eksik: " + klasor);
        }
        kaynakSpm = new Spm(Path.Combine(klasor, "source.spm"));
        hedefSpm = new Spm(Path.Combine(klasor, "target.spm"));
        // 2 iş parçacığı en hızlısı (4 çekirdekli i5'te ölçüldü, 2026-11-29: 13 altyazı 4 → 2,2 sn, 2 → 1,0 sn, 1 → 1,2 sn;
        // küçük matrislerde çekirdekler arası eşgüdüm zaman yiyor). Ayrıca oyun vb. için işlemciyi az meşgul eder.
        int ip = Math.Max(1, Math.Min(2, Environment.ProcessorCount));
        string ipAyar = Environment.GetEnvironmentVariable("UNDERLINE_ORT_IP");   // deneme: iş parçacığı sayısı
        if (ipAyar != null) ip = int.Parse(ipAyar);
        enc = new OrtOturum(Path.Combine(klasor, "encoder.onnx"), ip);
        dec = new OrtOturum(Path.Combine(klasor, "decoder.onnx"), ip);
    }

    int[] Kodla(Spm spm, string metin, bool sonEk)
    {
        var l = new List<int>();
        foreach (var p in spm.Parcala(metin)) { int id; l.Add(sozluk.TryGetValue(p, out id) ? id : unk); }
        if (sonEk) l.Add(eos);
        return l.ToArray();
    }

    string Coz(List<int> idler, int bas)
    {
        var sb = new StringBuilder();
        for (int i = bas; i < idler.Count; i++)
        {
            int id = idler[i];
            if (id == eos || id == pad || id == unk || id < 0 || id >= parcalar.Length || parcalar[id] == null) continue;
            sb.Append(parcalar[id]);
        }
        return Regex.Replace(sb.ToString().Replace('▁', ' '), @"\s+", " ").Trim();
    }

    // Toplu çeviri (satırlar birlikte kodlanır; şarkı sözleri için hızlı)
    public List<string> Cevir(List<string> metinler)
    {
        var kod = new List<int[]>();
        foreach (var m in metinler) kod.Add(Kodla(kaynakSpm, m, true));
        var cikti = Uret(kod, null);
        var l = new List<string>();
        foreach (var c in cikti) l.Add(Coz(c, 0));
        return l;
    }

    // Açgözlü (greedy) çözümleme, önbellekli birleşik decoder ile. onEk: çıktının zorunlu başlangıcı (şu an kullanılmıyor;
    // bölünmüş cümlelerde denendi, ilk yarı yanlışsa devamı da bozuluyordu).
    List<List<int>> Uret(List<int[]> kaynaklar, int[] onEk)
    {
        int B = kaynaklar.Count, S = 0;
        foreach (var k in kaynaklar) S = Math.Max(S, k.Length);
        var ids = new long[B * S]; var maske = new long[B * S];
        for (int b = 0; b < B; b++)
            for (int t = 0; t < S; t++)
            {
                bool var = t < kaynaklar[b].Length;
                ids[b * S + t] = Enc(var ? kaynaklar[b][t] : pad); maske[b * S + t] = var ? 1 : 0;
            }
        var sonuc = new List<List<int>>();
        for (int b = 0; b < B; b++) { var l = new List<int>(); if (onEk != null) l.AddRange(onEk); sonuc.Add(l); }

        var serbest = new List<IntPtr>();       // bırakılacak ORT çıktıları
        var tensorler = new List<OrtTensor>();
        try
        {
            var tIds = new OrtTensor(ids, new long[] { B, S }); tensorler.Add(tIds);
            var tMaske = new OrtTensor(maske, new long[] { B, S }); tensorler.Add(tMaske);
            var eg = new Dictionary<string, IntPtr>();
            foreach (var ad in enc.Girdiler) eg[ad] = ad.Contains("mask") ? tMaske.Deger : tIds.Deger;
            var eCikti = enc.Calistir(eg);
            foreach (var x in eCikti) serbest.Add(x);
            IntPtr gizli = eCikti[0];

            var bosGecmis = OrtTensor.Bos(new long[] { B, kafa, 0, kafaBoyu }); tensorler.Add(bosGecmis);
            var dg = new Dictionary<string, IntPtr>();
            dg["encoder_attention_mask"] = tMaske.Deger; dg["attention_mask"] = tMaske.Deger;
            dg["encoder_hidden_states"] = gizli;
            var gecmis = new Dictionary<string, IntPtr>();   // past_key_values.* → değer
            var kodlayiciGecmis = new Dictionary<string, IntPtr>();
            foreach (var ad in dec.Girdiler) if (ad.StartsWith("past_key_values")) gecmis[ad] = bosGecmis.Deger;

            int enFazla = Math.Min(256, S * 2 + 16) + (onEk != null ? onEk.Length : 0);
            var bitti = new bool[B];
            int adim = 0; long[] girdi;
            // ilk adım: başlangıç + (varsa) zorunlu ön ek
            int T0 = 1 + (onEk != null ? onEk.Length : 0);
            girdi = new long[B * T0];
            for (int b = 0; b < B; b++) { girdi[b * T0] = Dec(baslangic); for (int j = 1; j < T0; j++) girdi[b * T0 + j] = Dec(onEk[j - 1]); }
            int T = T0;
            var oncekiCikti = new List<IntPtr>();
            while (true)
            {
                var tGirdi = new OrtTensor(girdi, new long[] { B, T });
                var tDal = new OrtTensor(adim > 0);
                IntPtr[] c;
                try
                {
                    dg["input_ids"] = tGirdi.Deger; dg["use_cache_branch"] = tDal.Deger;
                    foreach (var kv in gecmis) dg[kv.Key] = kv.Value;
                    c = dec.Calistir(dg);
                }
                finally { tGirdi.Dispose(); tDal.Dispose(); }

                // önceki adımın decoder geçmişi artık gereksiz
                foreach (var x in oncekiCikti) Ort.ReleaseValue(x);
                oncekiCikti.Clear();

                IntPtr logit = IntPtr.Zero;
                for (int i = 0; i < c.Length; i++)
                {
                    string ad = dec.Ciktilar[i];
                    if (ad == "logits") { logit = c[i]; continue; }
                    string gAd = ad.Replace("present", "past_key_values");
                    if (ad.Contains(".encoder."))
                    {
                        if (adim == 0) { kodlayiciGecmis[gAd] = c[i]; serbest.Add(c[i]); gecmis[gAd] = c[i]; }
                        else oncekiCikti.Add(c[i]);   // ilk adımdakiler kullanılır
                    }
                    else { gecmis[gAd] = c[i]; oncekiCikti.Add(c[i]); }
                }
                var sk = Ort.Sekil(logit);
                int V = (int)sk[2], TT = (int)sk[1];
                float* lp = Ort.Veri(logit);
                girdi = new long[B];
                bool hepsi = true;
                int padC = Dec(pad);
                for (int b = 0; b < B; b++)
                {
                    if (bitti[b]) { girdi[b] = padC; continue; }
                    float* r = lp + ((long)b * TT + (TT - 1)) * V;
                    int enIyi = 0; float ed = float.NegativeInfinity;
                    for (int v = 0; v < V; v++) { if (v == padC) continue; if (r[v] > ed) { ed = r[v]; enIyi = v; } }
                    if (decIdler != null) enIyi = decIdler[enIyi];   // gerçek kimlik
                    var l = sonuc[b];
                    // takılma koruması: aynı parça 4 kez üst üste → bitir
                    if (l.Count >= 3 && l[l.Count - 1] == enIyi && l[l.Count - 2] == enIyi && l[l.Count - 3] == enIyi) enIyi = eos;
                    if (enIyi == eos || l.Count >= enFazla) bitti[b] = true;
                    else { l.Add(enIyi); hepsi = false; }
                    girdi[b] = Dec(enIyi);
                }
                Ort.ReleaseValue(logit);
                adim++; T = 1;
                if (hepsi) break;
            }
            foreach (var x in oncekiCikti) Ort.ReleaseValue(x);
        }
        finally
        {
            foreach (var x in serbest) Ort.ReleaseValue(x);
            foreach (var t in tensorler) t.Dispose();
        }
        return sonuc;
    }

    public void Dispose() { enc.Dispose(); dec.Dispose(); }
}

// ---------- Motor: yönleri bulur, modeli ilk kullanımda yükler ----------
class OpusCeviri : IDisposable
{
    readonly string dll;
    readonly Dictionary<string, string> yonler = new Dictionary<string, string>();   // "entr" → klasör
    readonly Dictionary<string, OpusModel> yuklu = new Dictionary<string, OpusModel>();
    readonly object kilit = new object();
    public string YuklemeHatasi;

    public OpusCeviri(string exeKlasoru)
    {
        dll = Path.Combine(exeKlasoru, @"translation\runtime\onnxruntime.dll");
        string kok = Path.Combine(exeKlasoru, @"translation\opus");
        if (File.Exists(dll) && Directory.Exists(kok))
            foreach (var d in Directory.GetDirectories(kok))
            {
                string ad = Path.GetFileName(d).ToLowerInvariant();
                if (ad.Length == 4 && File.Exists(Path.Combine(d, "encoder.onnx")) && File.Exists(Path.Combine(d, "decoder.onnx"))) yonler[ad] = d;
            }
    }

    public bool Var { get { return yonler.Count > 0; } }
    public bool Destekler(string kaynak, string hedef) { return kaynak != null && hedef != null && yonler.ContainsKey(kaynak + hedef); }
    public List<string> Diller()
    {
        var l = new List<string>();
        foreach (var y in yonler.Keys) foreach (var k in new[] { y.Substring(0, 2), y.Substring(2) }) if (!l.Contains(k)) l.Add(k);
        l.Sort();
        return l;
    }

    OpusModel Model(string kaynak, string hedef)
    {
        string y = kaynak + hedef, klasor;
        if (!yonler.TryGetValue(y, out klasor)) throw new NotSupportedException(kaynak + "→" + hedef + " için çeviri modeli yok");
        OpusModel m;
        if (yuklu.TryGetValue(y, out m)) return m;
        int t = Environment.TickCount;
        Ort.Hazirla(dll);
        m = new OpusModel(klasor, y);
        yuklu[y] = m;
        Kayit.Yaz("OPUS-MT " + y + " yüklendi (" + (Environment.TickCount - t) + " ms)");
        return m;
    }

    // Modeli önceden yükler (ilk çeviri beklemesin)
    public void Isit(string kaynak, string hedef)
    {
        try { lock (kilit) Model(kaynak, hedef).Cevir(new List<string> { "Hello." }); }
        catch (Exception e) { YuklemeHatasi = e.Message; Kayit.Yaz("OPUS-MT yüklenemedi: " + e.Message); }
    }

    // Altyazıda aynı cümle sık sık yeniden okunup çevriliyordu (OCR oynaması, bağlamlı çeviri, tekrar eden altyazı):
    // son çeviriler bellekte tutulur, aynısı gelince model çalıştırılmaz.
    readonly Dictionary<string, string> onbellek = new Dictionary<string, string>();
    readonly Queue<string> onbellekSira = new Queue<string>();
    const int OnbellekBoyu = 500;

    public string Cevir(string metin, string kaynak, string hedef)
    {
        string anahtar = kaynak + ">" + hedef + "\u0001" + metin;
        lock (kilit)
        {
            string c;
            if (onbellek.TryGetValue(anahtar, out c)) return c;
            c = Model(kaynak, hedef).Cevir(new List<string> { metin })[0];
            onbellek[anahtar] = c; onbellekSira.Enqueue(anahtar);
            if (onbellekSira.Count > OnbellekBoyu) onbellek.Remove(onbellekSira.Dequeue());
            return c;
        }
    }

    public List<string> CevirToplu(List<string> metinler, string kaynak, string hedef)
    {
        var sonuc = new string[metinler.Count];
        lock (kilit)
        {
            var m = Model(kaynak, hedef);
            // Benzer uzunluktakiler birlikte (dolgu az olsun), 8'erli gruplar
            var sira = new List<int>();
            for (int i = 0; i < metinler.Count; i++) sira.Add(i);
            sira.Sort((a, b) => metinler[a].Length.CompareTo(metinler[b].Length));
            for (int g = 0; g < sira.Count; g += 8)
            {
                var grup = new List<string>();
                for (int j = g; j < Math.Min(g + 8, sira.Count); j++) grup.Add(metinler[sira[j]]);
                var c = m.Cevir(grup);
                for (int j = 0; j < c.Count; j++) sonuc[sira[g + j]] = c[j];
            }
        }
        return new List<string>(sonuc);
    }

    public void Dispose()
    {
        lock (kilit) { foreach (var m in yuklu.Values) m.Dispose(); yuklu.Clear(); }
    }
}
