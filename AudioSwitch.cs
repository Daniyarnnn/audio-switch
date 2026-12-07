// AudioSwitch — переключение вывода звука между двумя устройствами по горячей клавише.
// Горячая клавиша и устройства настраиваются в AudioSwitch.ini (создаётся рядом с exe).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// ================= Core Audio COM =================
enum EDataFlow { eRender, eCapture, eAll }
enum ERole { eConsole, eMultimedia, eCommunications }

[StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
[StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(EDataFlow flow, int mask, out IMMDeviceCollection devs);
    [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice dev);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice dev);
}
[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out int n);
    [PreserveSig] int Item(int i, out IMMDevice dev);
}
[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore ps);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out int state);
}
[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyStore
{
    [PreserveSig] int GetCount(out int c);
    [PreserveSig] int GetAt(int i, out PROPERTYKEY k);
    [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
}
// Недокументированный, но стабильный интерфейс (Win7–Win11) — им пользуются все переключатели звука
[ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat(); [PreserveSig] int GetDeviceFormat(); [PreserveSig] int ResetDeviceFormat();
    [PreserveSig] int SetDeviceFormat(); [PreserveSig] int GetProcessingPeriod(); [PreserveSig] int SetProcessingPeriod();
    [PreserveSig] int GetShareMode(); [PreserveSig] int SetShareMode(); [PreserveSig] int GetPropertyValue();
    [PreserveSig] int SetPropertyValue();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, ERole role);
}
[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }
[ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfigCo { }

class AudioDev { public string Id, Name; }

static class Audio
{
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT v);
    static PROPERTYKEY FriendlyName = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

    static IMMDeviceEnumerator En() { return (IMMDeviceEnumerator)new MMDeviceEnumeratorCo(); }

    static string NameOf(IMMDevice d)
    {
        IPropertyStore ps;
        if (d.OpenPropertyStore(0, out ps) != 0) return "?";
        PROPVARIANT v;
        if (ps.GetValue(ref FriendlyName, out v) != 0) return "?";
        string s = v.vt == 31 ? Marshal.PtrToStringUni(v.p) : "?";
        PropVariantClear(ref v);
        return s;
    }

    public static List<AudioDev> List()
    {
        var list = new List<AudioDev>();
        IMMDeviceCollection col;
        if (En().EnumAudioEndpoints(EDataFlow.eRender, 1 /*ACTIVE*/, out col) != 0) return list;
        int n; col.GetCount(out n);
        for (int i = 0; i < n; i++)
        {
            IMMDevice d; col.Item(i, out d);
            string id; d.GetId(out id);
            list.Add(new AudioDev { Id = id, Name = NameOf(d) });
        }
        return list;
    }

    public static string CurrentId()
    {
        IMMDevice d;
        if (En().GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out d) != 0) return null;
        string id; d.GetId(out id);
        return id;
    }

    public static void SetDefault(string id)
    {
        var pc = (IPolicyConfig)new PolicyConfigCo();
        pc.SetDefaultEndpoint(id, ERole.eConsole);
        pc.SetDefaultEndpoint(id, ERole.eMultimedia);
        pc.SetDefaultEndpoint(id, ERole.eCommunications);
    }
}

// ================= Всплывающее окошко =================
class Osd : Form
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    string glyph = "", title = "", sub = "";
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 30 };
    int ticks;
    readonly float s;

    public Osd(float scale)
    {
        s = scale;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(32, 32, 32);
        DoubleBuffered = true;
        Size = new Size((int)(330 * s), (int)(72 * s));
        timer.Tick += (o, e) =>
        {
            ticks++;
            if (ticks > 45) // ~1.4 с показываем, потом плавно гасим
            {
                Opacity -= 0.08;
                if (Opacity <= 0.05) { timer.Stop(); Hide(); }
            }
        };
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/ | 0x8 /*TOPMOST*/ | 0x20 /*TRANSPARENT (клики насквозь)*/;
            return cp;
        }
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); // скруглённые углы Win11
    }

    public void Popup(string g, string t, string subtitle)
    {
        glyph = g; title = t; sub = subtitle;
        var wa = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Bottom - Height - (int)(60 * s));
        Opacity = 0.96; ticks = 0;
        if (!Visible) Show();
        Invalidate();
        timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var pen = new Pen(Color.FromArgb(70, 70, 70))) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        using (var fg = new Font(App.IconFont, 26 * s, GraphicsUnit.Pixel))
        using (var accent = new SolidBrush(Color.FromArgb(96, 205, 255)))
            g.DrawString(glyph, fg, accent, 18 * s, (Height - 30 * s) / 2);
        using (var ft = new Font("Segoe UI Semibold", 17 * s, GraphicsUnit.Pixel))
            g.DrawString(title, ft, Brushes.White, 64 * s, 13 * s);
        using (var fs = new Font("Segoe UI", 12.5f * s, GraphicsUnit.Pixel))
        using (var gray = new SolidBrush(Color.FromArgb(170, 170, 170)))
        {
            var rect = new RectangleF(64 * s, 38 * s, Width - 74 * s, 20 * s);
            g.DrawString(sub, fs, gray, rect, new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        }
    }
}

// ================= Горячая клавиша =================
class HotkeyWindow : NativeWindow
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    public event Action Pressed;
    public HotkeyWindow() { CreateHandle(new CreateParams()); }
    public bool Register(uint mods, uint vk) { return RegisterHotKey(Handle, 1, mods | 0x4000 /*NOREPEAT*/, vk); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && Pressed != null) Pressed();
        base.WndProc(ref m);
    }
}

// ================= Приложение =================
static class App
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    public static string IconFont = "Segoe MDL2 Assets";
    const string GHead = "", GSpeak = "";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static string iniPath;
    static Dictionary<string, string> cfg = new Dictionary<string, string>();
    static NotifyIcon tray;
    static Osd osd;
    static IntPtr lastIcon;
    static string shownId;

    [STAThread]
    static void Main()
    {
        bool created;
        using (new Mutex(true, "AudioSwitch_SingleInstance", out created))
        {
            if (!created) return;
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            foreach (var f in new InstalledFontCollection().Families)
                if (f.Name == "Segoe Fluent Icons") IconFont = f.Name;

            float scale;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            osd = new Osd(scale);

            iniPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "AudioSwitch.ini");
            LoadConfig();

            tray = new NotifyIcon { Visible = true, ContextMenuStrip = new ContextMenuStrip() };
            tray.ContextMenuStrip.Opening += (o, e) => BuildMenu();
            tray.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left || e.Button == MouseButtons.Middle) Toggle(); };
            BuildMenu();

            var hk = new HotkeyWindow();
            hk.Pressed += Toggle;
            uint mods, vk;
            string hkText = cfg["Hotkey"];
            if (!ParseHotkey(hkText, out mods, out vk) || !hk.Register(mods, vk))
                tray.ShowBalloonTip(4000, "AudioSwitch", "Не удалось занять сочетание " + hkText +
                    ". Оно занято другой программой или записано неверно — поменяйте Hotkey в AudioSwitch.ini.", ToolTipIcon.Warning);

            var poll = new System.Windows.Forms.Timer { Interval = 2000 };
            poll.Tick += (o, e) => RefreshTray();
            poll.Start();
            RefreshTray();

            Application.Run();
            tray.Visible = false;
        }
    }

    // ---------- конфиг ----------
    static void LoadConfig()
    {
        cfg["Hotkey"] = "Ctrl+Alt+S";
        cfg["Label1"] = "Колонка"; cfg["Device1"] = "Динамики (Realtek(R) Audio)"; cfg["Id1"] = "";
        cfg["Label2"] = "Наушники"; cfg["Device2"] = "1 - A24FAA-RG (AMD High Definition Audio Device)"; cfg["Id2"] = "";
        if (File.Exists(iniPath))
            foreach (var line in File.ReadAllLines(iniPath, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i > 0 && !line.StartsWith(";")) cfg[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
        SaveConfig();
    }

    static void SaveConfig()
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AudioSwitch — настройки. После правки перезапустите программу.");
        sb.AppendLine("; Hotkey: модификаторы Ctrl, Alt, Shift, Win + клавиша (S, F9, Oemtilde, ...)");
        sb.AppendLine("Hotkey=" + cfg["Hotkey"]);
        sb.AppendLine();
        sb.AppendLine("; Устройства удобнее выбирать в меню по правому клику на иконке");
        foreach (var n in new[] { "1", "2" })
        {
            sb.AppendLine("Label" + n + "=" + cfg["Label" + n]);
            sb.AppendLine("Device" + n + "=" + cfg["Device" + n]);
            sb.AppendLine("Id" + n + "=" + cfg["Id" + n]);
        }
        try { File.WriteAllText(iniPath, sb.ToString(), new UTF8Encoding(true)); } catch { }
    }

    // Ищем устройство: сначала по Id, потом по точному имени, потом по вхождению
    static AudioDev Resolve(string n, List<AudioDev> devs)
    {
        string id = cfg["Id" + n], name = cfg["Device" + n];
        foreach (var d in devs) if (d.Id == id) return d;
        foreach (var d in devs) if (d.Name == name) { Remember(n, d); return d; }
        foreach (var d in devs) if (name.Length > 0 && d.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) { Remember(n, d); return d; }
        return null;
    }
    static void Remember(string n, AudioDev d)
    {
        if (cfg["Id" + n] == d.Id && cfg["Device" + n] == d.Name) return;
        cfg["Id" + n] = d.Id; cfg["Device" + n] = d.Name; SaveConfig();
    }

    // ---------- действия ----------
    static void Toggle()
    {
        try
        {
            var devs = Audio.List();
            var a = Resolve("1", devs);
            var b = Resolve("2", devs);
            string cur = Audio.CurrentId();
            string n = (a != null && cur == a.Id) ? "2" : "1";
            var target = n == "1" ? a : b;
            if (target == null)
            {
                osd.Popup("", cfg["Label" + n] + " не найдено", "Устройство отключено? Выберите его в меню иконки.");
                return;
            }
            SwitchTo(target, n);
        }
        catch (Exception ex) { osd.Popup("", "Ошибка", ex.Message); }
    }

    static void SwitchTo(AudioDev d, string n)
    {
        Audio.SetDefault(d.Id);
        string label = n != null ? cfg["Label" + n] : d.Name;
        osd.Popup(n == "2" ? GHead : GSpeak, label, d.Name);
        RefreshTray();
    }

    static string SlotOf(string id, List<AudioDev> devs)
    {
        var a = Resolve("1", devs); if (a != null && a.Id == id) return "1";
        var b = Resolve("2", devs); if (b != null && b.Id == id) return "2";
        return null;
    }

    static void RefreshTray()
    {
        try
        {
            string cur = Audio.CurrentId();
            if (cur == shownId && tray.Icon != null) return;
            shownId = cur;
            var devs = Audio.List();
            string n = SlotOf(cur, devs);
            string name = "?";
            foreach (var d in devs) if (d.Id == cur) name = d.Name;

            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            using (var f = new Font(IconFont, 26, GraphicsUnit.Pixel))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                string glyph = n == "2" ? GHead : GSpeak;
                var sz = g.MeasureString(glyph, f);
                g.DrawString(glyph, f, Brushes.White, (32 - sz.Width) / 2 + 1, (32 - sz.Height) / 2 + 1);
                IntPtr h = bmp.GetHicon();
                tray.Icon = Icon.FromHandle(h);
                if (lastIcon != IntPtr.Zero) DestroyIcon(lastIcon);
                lastIcon = h;
            }
            string tip = (n != null ? cfg["Label" + n] + ": " : "") + name;
            tip += "\n" + cfg["Hotkey"] + " — переключить";
            tray.Text = tip.Length > 127 ? tip.Substring(0, 127) : tip;
        }
        catch { }
    }

    static void BuildMenu()
    {
        var m = tray.ContextMenuStrip;
        m.Items.Clear();
        m.Items.Add("Переключить  (" + cfg["Hotkey"] + ")", null, (o, e) => Toggle());
        m.Items.Add(new ToolStripSeparator());

        List<AudioDev> devs;
        try { devs = Audio.List(); } catch { devs = new List<AudioDev>(); }
        string cur = null; try { cur = Audio.CurrentId(); } catch { }

        foreach (var d in devs)
        {
            var dev = d;
            var it = new ToolStripMenuItem(d.Name) { Checked = d.Id == cur };
            it.Click += (o, e) => SwitchTo(dev, SlotOf(dev.Id, devs));
            m.Items.Add(it);
        }
        m.Items.Add(new ToolStripSeparator());

        foreach (var n in new[] { "1", "2" })
        {
            var slot = n;
            var chosen = Resolve(n, devs);
            var sub = new ToolStripMenuItem("Устройство «" + cfg["Label" + n] + "»");
            foreach (var d in devs)
            {
                var dev = d;
                var it = new ToolStripMenuItem(d.Name) { Checked = chosen != null && chosen.Id == d.Id };
                it.Click += (o, e) => { Remember(slot, dev); shownId = null; RefreshTray(); };
                sub.DropDownItems.Add(it);
            }
            m.Items.Add(sub);
        }

        var auto = new ToolStripMenuItem("Запускать вместе с Windows") { Checked = IsAutostart() };
        auto.Click += (o, e) => SetAutostart(!IsAutostart());
        m.Items.Add(auto);
        m.Items.Add("Открыть настройки (ini)", null, (o, e) => { try { System.Diagnostics.Process.Start("notepad.exe", "\"" + iniPath + "\""); } catch { } });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Выход", null, (o, e) => { tray.Visible = false; Application.Exit(); });
    }

    // ---------- хоткей ----------
    static bool ParseHotkey(string s, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        foreach (var raw in s.Split('+'))
        {
            string p = raw.Trim();
            switch (p.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= 2; break;
                case "alt": mods |= 1; break;
                case "shift": mods |= 4; break;
                case "win": mods |= 8; break;
                default:
                    Keys k;
                    if (p.Length == 1 && char.IsDigit(p[0])) p = "D" + p;
                    if (!Enum.TryParse(p, true, out k)) return false;
                    vk = (uint)k; break;
            }
        }
        return vk != 0;
    }

    // ---------- автозапуск ----------
    // Автозапуск через ярлык в папке «Автозагрузка» — раздел Run в реестре на этом ПК не срабатывает
    static string StartupLink
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "AudioSwitch.lnk"); }
    }
    static bool IsAutostart() { return File.Exists(StartupLink); }
    static void SetAutostart(bool on)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            if (k != null) k.DeleteValue("AudioSwitch", false); // убираем старую запись из реестра
        if (!on) { if (File.Exists(StartupLink)) File.Delete(StartupLink); return; }
        var flags = System.Reflection.BindingFlags.InvokeMethod;
        var set = System.Reflection.BindingFlags.SetProperty;
        var t = Type.GetTypeFromProgID("WScript.Shell");
        object sh = Activator.CreateInstance(t);
        object lnk = t.InvokeMember("CreateShortcut", flags, null, sh, new object[] { StartupLink });
        var lt = lnk.GetType();
        lt.InvokeMember("TargetPath", set, null, lnk, new object[] { Application.ExecutablePath });
        lt.InvokeMember("WorkingDirectory", set, null, lnk, new object[] { Path.GetDirectoryName(Application.ExecutablePath) });
        lt.InvokeMember("Save", flags, null, lnk, null);
    }
}
