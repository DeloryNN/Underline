// Underline installer / uninstaller.
// The same source builds two programs (see package.ps1):
//   Underline-Setup-x.y.z.exe  — has the app files embedded as the "payload.zip" resource → installs
//   uninstall.exe              — no payload → removes the installation it sits in
// Per-user install: no administrator rights needed. Default folder: %LOCALAPPDATA%\Programs\Underline
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// Version attributes and BuildInfo.Version come from a small file that package.ps1 writes,
// so the installer always carries the same version as Underline.exe.
[assembly: AssemblyProduct("Underline")]

static class Setup
{
    public const string Version = BuildInfo.Version;
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Underline";

    public static readonly bool Tr = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr";
    public static string L(string tr, string en) { return Tr ? tr : en; }
    public static string AppName { get { return Tr ? "Underline Çeviri" : "Underline Translate"; } }

    // Amethyst theme (same colors as the app's default theme)
    public static readonly Color Back = Color.FromArgb(0x1A, 0x12, 0x20);
    public static readonly Color Panel = Color.FromArgb(0x2C, 0x20, 0x36);
    public static readonly Color Text = Color.FromArgb(0xF3, 0xEC, 0xF7);
    public static readonly Color Accent = Color.FromArgb(0xF0, 0xA6, 0xFC);
    public static readonly Color Muted = Color.FromArgb(0x8E, 0x7F, 0x99);

    public static string DefaultDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Underline"); } }
    public static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Underline.lnk"); } }
    public static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Underline.lnk"); } }
    public static string SettingsDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Underline"); } }

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool quiet = Array.IndexOf(args, "/S") >= 0 || Array.IndexOf(args, "/quiet") >= 0;
        bool hasPayload = Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") != null;
        try
        {
            if (hasPayload)
            {
                if (quiet)   // silent install: Setup.exe /S [/D=folder]
                {
                    string dir = DefaultDir;
                    foreach (var a in args) if (a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)) dir = a.Substring(3);
                    Install(dir, false, null);
                    return 0;
                }
                int pv = Array.IndexOf(args, "/preview");   // development: /preview window.png [done]
                if (pv >= 0 && pv + 1 < args.Length)
                {
                    using (var f = new InstallForm())
                    {
                        f.Show(); Application.DoEvents();
                        if (Array.IndexOf(args, "done") >= 0) f.ShowDoneForPreview();
                        Application.DoEvents();
                        using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(args[pv + 1]); }
                    }
                    return 0;
                }
                Application.Run(new InstallForm());
            }
            else
            {
                string dir = Path.GetDirectoryName(Application.ExecutablePath);
                if (!quiet)
                {
                    var r = MessageBox.Show(L(AppName + " bilgisayardan kaldırılsın mı?", "Remove " + AppName + " from this computer?"),
                                            AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r != DialogResult.Yes) return 1;
                }
                bool removeSettings = false;
                if (!quiet && Directory.Exists(SettingsDir))
                    removeSettings = MessageBox.Show(L("Ayarlar ve önbellek de silinsin mi?\n(Tekrar kurarsan ayarların geri gelmesini istiyorsan Hayır de.)",
                                                       "Also delete your settings and cache?\n(Choose No to keep them for a later reinstall.)"),
                                                     AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                Uninstall(dir, removeSettings);
                if (!quiet) MessageBox.Show(L(AppName + " kaldırıldı.", AppName + " has been removed."), AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return 0;
        }
        catch (Exception ex)
        {
            if (!quiet) MessageBox.Show(L("Bir hata oldu:\n\n", "An error occurred:\n\n") + ex.Message, AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }
    }

    // ---------------- Install ----------------
    public static void Install(string dir, bool desktopLink, Action<int> progress)
    {
        dir = Path.GetFullPath(dir);
        StopRunning(dir);
        // Update: the translation folder is fully replaced by the payload, so files of an older engine
        // (translateLocally + Firefox models in 1.0.0) do not stay behind
        string tr = Path.Combine(dir, "translation");
        if (Directory.Exists(tr) && File.Exists(Path.Combine(dir, "Underline.exe")))   // only inside an existing Underline install
            for (int i = 0; i < 6; i++) { try { Directory.Delete(tr, true); break; } catch { Thread.Sleep(500); } }
        RemoveEngineCopies();
        Directory.CreateDirectory(dir);
        long total = 0;
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        using (var zip = new ZipArchive(s, ZipArchiveMode.Read))
        {
            long all = 0, done = 0;
            foreach (var e in zip.Entries) all += e.Length;
            var buf = new byte[1 << 16];
            foreach (var e in zip.Entries)
            {
                // Entries are "Underline/<path>"; drop the top folder
                string rel = e.FullName.Replace('/', '\\');
                int i = rel.IndexOf('\\');
                if (i >= 0) rel = rel.Substring(i + 1);
                if (rel.Length == 0 || rel.EndsWith("\\")) continue;
                string target = Path.GetFullPath(Path.Combine(dir, rel));
                if (!target.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) continue;   // never write outside the folder
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var src = e.Open())
                using (var dst = File.Create(target))
                {
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        dst.Write(buf, 0, n);
                        done += n;
                        if (progress != null && all > 0) progress((int)(done * 100 / all));
                    }
                }
                total += e.Length;
            }
        }

        string exe = Path.Combine(dir, "Underline.exe");
        string uninstaller = Path.Combine(dir, "uninstall.exe");
        CreateLink(StartMenuLink, exe, dir);
        if (desktopLink) CreateLink(DesktopLink, exe, dir);   // unchecked: an existing shortcut is left as it is

        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Version);
            k.SetValue("Publisher", "Underline");
            k.SetValue("DisplayIcon", exe);
            k.SetValue("InstallLocation", dir);
            k.SetValue("UninstallString", "\"" + uninstaller + "\"");
            k.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /S");
            k.SetValue("URLInfoAbout", "https://github.com/DeloryNN/underline");
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            k.SetValue("EstimatedSize", (int)(total / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    static void CreateLink(string link, string target, string workDir)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link));
        var t = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(t);
        try
        {
            dynamic l = shell.CreateShortcut(link);
            l.TargetPath = target;
            l.WorkingDirectory = workDir;
            l.IconLocation = target + ",0";
            l.Description = AppName;
            l.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }

    // Close Underline and its translation engine if they run from this folder
    static void StopRunning(string dir)
    {
        foreach (var name in new[] { "Underline", "translateLocally" })
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (p.MainModule.FileName.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(3000); }
                }
                catch { }
            }
    }

    // ---------------- Uninstall ----------------
    static void Uninstall(string dir, bool removeSettings)
    {
        StopRunning(dir);
        foreach (var l in new[] { StartMenuLink, DesktopLink }) try { if (File.Exists(l)) File.Delete(l); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        RemoveEngineCopies();
        if (removeSettings) try { Directory.Delete(SettingsDir, true); } catch { }

        // Delete the program files. Only files we know about, then the folder if it is empty.
        foreach (var rel in new[] { "Underline.exe", "README.md", "LICENSE", "THIRD-PARTY-NOTICES.txt", "settings.ini", "error.log" })
            try { File.Delete(Path.Combine(dir, rel)); } catch { }
        foreach (var sub in new[] { "translation", "cache" })
            try { if (Directory.Exists(Path.Combine(dir, sub))) Directory.Delete(Path.Combine(dir, sub), true); } catch { }
        // uninstall.exe is running, so it removes itself (and the empty folder) a moment after it exits
        string me = Application.ExecutablePath;
        string cmd = "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + me + "\" & rmdir \"" + dir + "\"";
        Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
    }

    // Copies of the translation models that Underline 1.0.0 made for translateLocally
    static void RemoveEngineCopies()
    {
        try
        {
            string tl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "translateLocally");
            if (Directory.Exists(tl))
            {
                foreach (var d in Directory.GetDirectories(tl, "underline-*"))
                    for (int i = 0; i < 6; i++)   // a just-closed engine may still hold the files for a moment
                    {
                        try { Directory.Delete(d, true); break; } catch { Thread.Sleep(500); }
                    }
                if (Directory.GetFileSystemEntries(tl).Length == 0) Directory.Delete(tl);
            }
        }
        catch { }
    }
}

// ---------------- Install window ----------------
class InstallForm : Form
{
    readonly TextBox dirBox;
    readonly CheckBox desktop, launch;
    readonly Button installBtn, browseBtn, cancelBtn;
    readonly ProgressBar bar;
    readonly Label status;
    bool finished;

    public InstallForm()
    {
        Text = Setup.L(Setup.AppName + " Kurulumu", Setup.AppName + " Setup");
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(500, 330);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Setup.Back; ForeColor = Setup.Text;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        var logo = new PictureBox { Bounds = new Rectangle(24, 22, 56, 56), SizeMode = PictureBoxSizeMode.Zoom };
        try { using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("underline.ico")) logo.Image = new Icon(s, 64, 64).ToBitmap(); } catch { }
        var title = new Label { Text = Setup.AppName, Font = new Font("Segoe UI Semibold", 16f), ForeColor = Setup.Accent, AutoSize = false, Bounds = new Rectangle(92, 20, 390, 34) };
        var sub = new Label
        {
            Text = Setup.L("Sürüm " + Setup.Version + " · Şarkı sözü ve altyazı çevirisi", "Version " + Setup.Version + " · Lyrics and subtitle translation"),
            ForeColor = Setup.Muted, AutoSize = false, Bounds = new Rectangle(94, 54, 390, 22)
        };

        var dirLabel = new Label { Text = Setup.L("Kurulacak klasör:", "Install folder:"), AutoSize = false, Bounds = new Rectangle(24, 102, 452, 22) };
        dirBox = new TextBox { Text = Setup.DefaultDir, Bounds = new Rectangle(24, 126, 352, 26), BackColor = Setup.Panel, ForeColor = Setup.Text, BorderStyle = BorderStyle.FixedSingle };
        browseBtn = MakeButton(Setup.L("Değiştir…", "Browse…"), new Rectangle(384, 124, 92, 30), false);
        browseBtn.Click += (s, e) =>
        {
            using (var d = new FolderBrowserDialog { Description = Setup.L("Underline'ın kurulacağı klasörü seç", "Choose where to install Underline"), SelectedPath = dirBox.Text })
                if (d.ShowDialog(this) == DialogResult.OK)
                    dirBox.Text = Path.GetFileName(d.SelectedPath).Equals("Underline", StringComparison.OrdinalIgnoreCase) ? d.SelectedPath : Path.Combine(d.SelectedPath, "Underline");
        };

        desktop = new CheckBox { Text = Setup.L("Masaüstüne kısayol koy", "Create a desktop shortcut"), Checked = true, AutoSize = false, Bounds = new Rectangle(24, 166, 452, 24) };
        launch = new CheckBox { Text = Setup.L("Kurulum bitince Underline'ı aç", "Open Underline when finished"), Checked = true, AutoSize = false, Bounds = new Rectangle(24, 192, 452, 24) };
        var note = new Label
        {
            Text = Setup.L("Yönetici izni gerekmez. Ayarlar → Uygulamalar'dan kaldırılabilir.",
                           "No administrator rights needed. Remove it any time from Settings → Apps."),
            ForeColor = Setup.Muted, AutoSize = false, Bounds = new Rectangle(24, 222, 452, 22), Font = new Font("Segoe UI", 8.5f)
        };

        bar = new ProgressBar { Bounds = new Rectangle(24, 252, 452, 10), Visible = false };
        status = new Label { AutoSize = false, Bounds = new Rectangle(24, 266, 452, 20), ForeColor = Setup.Muted };

        installBtn = MakeButton(Setup.L("Kur", "Install"), new Rectangle(276, 288, 100, 32), true);
        cancelBtn = MakeButton(Setup.L("Vazgeç", "Cancel"), new Rectangle(384, 288, 92, 32), false);
        installBtn.Click += (s, e) => { if (finished) Finish(); else StartInstall(); };
        cancelBtn.Click += (s, e) => Close();
        AcceptButton = installBtn; CancelButton = cancelBtn;

        Controls.AddRange(new Control[] { logo, title, sub, dirLabel, dirBox, browseBtn, desktop, launch, note, bar, status, installBtn, cancelBtn });
        Shown += (s, e) => installBtn.Focus();
    }

    static Button MakeButton(string text, Rectangle r, bool primary)
    {
        var b = new Button { Text = text, Bounds = r, FlatStyle = FlatStyle.Flat, BackColor = primary ? Setup.Accent : Setup.Panel, ForeColor = primary ? Setup.Back : Setup.Text };
        b.FlatAppearance.BorderColor = primary ? Setup.Accent : Setup.Muted;
        if (primary) b.Font = new Font("Segoe UI Semibold", 9.5f);
        return b;
    }

    void StartInstall()
    {
        string dir = dirBox.Text.Trim();
        try { dir = Path.GetFullPath(dir); }
        catch { MessageBox.Show(this, Setup.L("Klasör yolu geçersiz.", "The folder path is not valid."), Text); return; }
        installBtn.Enabled = browseBtn.Enabled = cancelBtn.Enabled = dirBox.Enabled = desktop.Enabled = false;
        bar.Visible = true;
        status.Text = Setup.L("Kuruluyor…", "Installing…");
        bool link = desktop.Checked;
        var t = new Thread(() =>
        {
            Exception err = null;
            try { Setup.Install(dir, link, p => BeginInvoke((Action)(() => bar.Value = Math.Min(100, p)))); }
            catch (Exception ex) { err = ex; }
            BeginInvoke((Action)(() => Done(dir, err)));
        }) { IsBackground = true };
        t.Start();
    }

    public void ShowDoneForPreview()
    {
        installBtn.Enabled = browseBtn.Enabled = cancelBtn.Enabled = dirBox.Enabled = desktop.Enabled = false;
        bar.Visible = true;
        Done(dirBox.Text, null);
    }

    string installedDir;
    void Done(string dir, Exception err)
    {
        if (err != null)
        {
            bar.Visible = false;
            status.Text = "";
            MessageBox.Show(this, Setup.L("Kurulum tamamlanamadı:\n\n", "Setup could not finish:\n\n") + err.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            installBtn.Enabled = browseBtn.Enabled = cancelBtn.Enabled = dirBox.Enabled = desktop.Enabled = true;
            return;
        }
        installedDir = dir;
        finished = true;
        bar.Value = 100;
        status.Text = Setup.L("Kurulum tamamlandı.", "Installation complete.");
        status.ForeColor = Setup.Accent;
        installBtn.Text = Setup.L("Bitir", "Finish");
        installBtn.Enabled = true;
        installBtn.Focus();
    }

    void Finish()
    {
        if (launch.Checked)
            try { Process.Start(new ProcessStartInfo(Path.Combine(installedDir, "Underline.exe")) { WorkingDirectory = installedDir }); } catch { }
        Close();
    }
}
