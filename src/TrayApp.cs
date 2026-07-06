using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

// LG UltraFine input switcher -- system tray app.
// Reuses the IGCL raw-I2C VCP 0xF4 sidechannel approach validated in switch.exe:
// standard Windows DDC/CI can't reach this monitor's input-switch command, but
// IGCL's ctlI2CAccess lets us set the I2C source address to 0x50 (LG's private
// sidechannel) via the Offset field, where the standard Win32 DDC/CI stack cannot.
class TrayApp : Form
{
    const uint CTL_RESULT_SUCCESS = 0;
    const uint DDC_ADDR = 0x6E;
    const byte SRC_ADDR = 0x50;
    const int WM_HOTKEY = 0x0312;

    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8;

    [StructLayout(LayoutKind.Sequential)]
    struct CtlApplicationId
    {
        public uint Data1;
        public ushort Data2;
        public ushort Data3;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public byte[] Data4;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CtlInitArgs
    {
        public uint Size;
        public byte Version;
        public uint AppVersion;
        public uint flags;
        public uint SupportedVersion;
        public CtlApplicationId ApplicationUID;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CtlOsDisplayEncoderIdentifier
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] raw;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CtlDisplayTiming
    {
        public uint Size;
        public byte Version;
        public ulong PixelClock;
        public uint HActive, VActive, HTotal, VTotal, HBlank, VBlank, HSync, VSync;
        public float RefreshRate;
        public int SignalStandard;
        public byte VicId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CtlDisplayProperties
    {
        public uint Size;
        public byte Version;
        public CtlOsDisplayEncoderIdentifier Os_display_encoder_handle;
        public int Type;
        public int AttachedDisplayMuxType;
        public int ProtocolConverterOutput;
        public byte SupportedSpec_major, SupportedSpec_minor, SupportedSpec_revision;
        public uint SupportedOutputBPCFlags;
        public uint ProtocolConverterType;
        public uint DisplayConfigFlags;
        public uint FeatureEnabledFlags;
        public uint FeatureSupportedFlags;
        public uint AdvancedFeatureEnabledFlags;
        public uint AdvancedFeatureSupportedFlags;
        public CtlDisplayTiming Display_Timing_Info;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public uint[] ReservedFields;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CtlAdapterDisplayEncoderProperties
    {
        public uint Size;
        public byte Version;
        public CtlOsDisplayEncoderIdentifier Os_display_encoder_handle;
        public int Type;
        public byte IsOnBoardProtocolConverterOutputPresent;
        public byte SupportedSpec_major, SupportedSpec_minor, SupportedSpec_revision;
        public uint SupportedOutputBPCFlags;
        public uint EncoderConfigFlags;
        public uint FeatureSupportedFlags;
        public uint AdvancedFeatureSupportedFlags;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public uint[] ReservedFields;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CtlI2CAccessArgs
    {
        public uint Size;
        public byte Version;
        public uint DataSize;
        public uint Address;
        public int OpType;
        public uint Offset;
        public uint Flags;
        public ulong RAD;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] Data;
    }

    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlInit(ref CtlInitArgs pInitDesc, out IntPtr phAPIHandle);
    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlClose(IntPtr hAPIHandle);
    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlEnumerateDevices(IntPtr hAPIHandle, ref uint pCount, IntPtr[] phDevices);
    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlEnumerateDisplayOutputs(IntPtr hDeviceAdapter, ref uint pCount, IntPtr[] phDisplayOutputs);
    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlGetDisplayProperties(IntPtr hDisplayOutput, ref CtlDisplayProperties pProperties);
    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlGetAdaperDisplayEncoderProperties(IntPtr hDisplayOutput, ref CtlAdapterDisplayEncoderProperties pProperties);
    [DllImport("ControlLib.dll", CallingConvention = CallingConvention.Cdecl)]
    static extern int ctlI2CAccess(IntPtr hDisplayOutput, ref CtlI2CAccessArgs pI2cAccessArgs);

    IntPtr hAPI = IntPtr.Zero;
    NotifyIcon trayIcon;
    ContextMenuStrip menu;

    // config key -> (VCP value, hotkey string, hotkey id, which external display this targets)
    class InputBinding { public byte Value; public string Hotkey; public int HotkeyId; public int DisplayIndex; public string Label; }
    Dictionary<string, InputBinding> bindings = new Dictionary<string, InputBinding>(StringComparer.OrdinalIgnoreCase);
    string configPath;
    int nextHotkeyId = 1;

    struct DefaultBinding { public string Name; public byte Value; public string Hotkey; public DefaultBinding(string n, byte v, string h) { Name = n; Value = v; Hotkey = h; } }

    static readonly DefaultBinding[] Defaults = new DefaultBinding[]
    {
        new DefaultBinding("hdmi1", 0x90, "Ctrl+Alt+F1"),
        new DefaultBinding("hdmi2", 0x91, "Ctrl+Alt+F2"),
        new DefaultBinding("dp",    0xD0, "Ctrl+Alt+F3"),
        new DefaultBinding("usbc",  0xD2, "Ctrl+Alt+F4"),
    };

    TrayApp()
    {
        configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lg-switch-config.ini");
        LoadOrCreateConfig();

        ShowInTaskbar = false;
        WindowState = FormWindowState.Minimized;
        Load += (s, e) => Hide();

        int res = InitIgcl();
        if (res != (int)CTL_RESULT_SUCCESS)
        {
            MessageBox.Show("ctlInit failed: 0x" + res.ToString("X") + "\nIs the Intel graphics driver / IGCL runtime installed?", "LG Input Switch", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.Exit(1);
        }

        BuildTrayIcon();
        RegisterAllHotkeys();
    }

    void LoadOrCreateConfig()
    {
        if (!File.Exists(configPath))
        {
            using (var w = new StreamWriter(configPath))
            {
                w.WriteLine("; LG input switch config. key=hexvalue,hotkey (hotkey optional, e.g. Ctrl+Alt+F1)");
                w.WriteLine("; key is just a name (hdmi1, dp, ...) for a single monitor.");
                w.WriteLine("; With multiple monitors connected, prefix the key with the display index from");
                w.WriteLine("; 'switch.exe --list' or the tray menu's 'List displays', e.g.:");
                w.WriteLine(";   0.hdmi1=0x90,Ctrl+Alt+F1");
                w.WriteLine(";   1.hdmi1=0x90,Ctrl+Alt+F5");
                foreach (var d in Defaults)
                    w.WriteLine(d.Name + "=0x" + d.Value.ToString("X2") + "," + d.Hotkey);
            }
        }

        foreach (var line in File.ReadAllLines(configPath))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith(";") || trimmed.StartsWith("#")) continue;
            int eq = trimmed.IndexOf('=');
            if (eq < 0) continue;
            string key = trimmed.Substring(0, eq).Trim();
            string rest = trimmed.Substring(eq + 1).Trim();
            string[] parts = rest.Split(',');
            byte value;
            string valStr = parts[0].Trim();
            if (valStr.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) valStr = valStr.Substring(2);
            if (!byte.TryParse(valStr, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out value)) continue;
            string hotkey = parts.Length > 1 ? parts[1].Trim() : "";

            int displayIndex = 0;
            string label = key;
            int dot = key.IndexOf('.');
            if (dot > 0)
            {
                int parsedIndex;
                if (int.TryParse(key.Substring(0, dot), out parsedIndex))
                {
                    displayIndex = parsedIndex;
                    label = key.Substring(dot + 1);
                }
            }

            bindings[key] = new InputBinding { Value = value, Hotkey = hotkey, HotkeyId = 0, DisplayIndex = displayIndex, Label = label };
        }
    }

    int InitIgcl()
    {
        CtlInitArgs init = new CtlInitArgs();
        init.Size = (uint)Marshal.SizeOf(typeof(CtlInitArgs));
        init.AppVersion = (1u << 16) | 1u;
        init.ApplicationUID = new CtlApplicationId { Data4 = new byte[8] };
        return ctlInit(ref init, out hAPI);
    }

    static string TypeName(int t)
    {
        switch (t) { case 1: return "DisplayPort"; case 2: return "HDMI"; case 3: return "DVI"; case 4: return "MIPI"; case 5: return "CRT"; default: return "?"; }
    }

    List<IntPtr> EnumerateExternalDisplays()
    {
        var result = new List<IntPtr>();
        uint adapterCount = 0;
        ctlEnumerateDevices(hAPI, ref adapterCount, null);
        if (adapterCount == 0) return result;
        IntPtr[] adapters = new IntPtr[adapterCount];
        ctlEnumerateDevices(hAPI, ref adapterCount, adapters);

        foreach (var adapter in adapters)
        {
            uint dispCount = 0;
            ctlEnumerateDisplayOutputs(adapter, ref dispCount, null);
            if (dispCount == 0) continue;
            IntPtr[] displays = new IntPtr[dispCount];
            ctlEnumerateDisplayOutputs(adapter, ref dispCount, displays);

            foreach (var disp in displays)
            {
                var dprops = new CtlDisplayProperties();
                dprops.Size = (uint)Marshal.SizeOf(typeof(CtlDisplayProperties));
                dprops.Os_display_encoder_handle = new CtlOsDisplayEncoderIdentifier { raw = new byte[16] };
                dprops.Display_Timing_Info = new CtlDisplayTiming();
                dprops.ReservedFields = new uint[16];
                if (ctlGetDisplayProperties(disp, ref dprops) != CTL_RESULT_SUCCESS) continue;
                if ((dprops.DisplayConfigFlags & 0x2) == 0) continue;

                var eprops = new CtlAdapterDisplayEncoderProperties();
                eprops.Size = (uint)Marshal.SizeOf(typeof(CtlAdapterDisplayEncoderProperties));
                eprops.Os_display_encoder_handle = new CtlOsDisplayEncoderIdentifier { raw = new byte[16] };
                eprops.ReservedFields = new uint[16];
                if (ctlGetAdaperDisplayEncoderProperties(disp, ref eprops) != CTL_RESULT_SUCCESS) continue;
                if ((eprops.EncoderConfigFlags & 0x1) != 0) continue; // skip internal panel

                result.Add(disp);
            }
        }
        return result;
    }

    static byte Checksum(params byte[] bytes) { byte c = 0; foreach (var b in bytes) c ^= b; return c; }

    void SwitchInput(string key)
    {
        InputBinding b;
        if (!bindings.TryGetValue(key, out b)) return;

        var displays = EnumerateExternalDisplays();
        if (displays.Count == 0)
        {
            trayIcon.ShowBalloonTip(3000, "LG Input Switch", "No external display found.", ToolTipIcon.Warning);
            return;
        }
        if (b.DisplayIndex >= displays.Count)
        {
            trayIcon.ShowBalloonTip(3000, "LG Input Switch", "'" + key + "' targets display " + b.DisplayIndex + " but only " + displays.Count + " external display(s) are attached.", ToolTipIcon.Warning);
            return;
        }

        byte len = 0x84, opcode = 0x03, vcp = 0xF4, hi = 0x00, lo = b.Value;
        byte chk = Checksum((byte)DDC_ADDR, SRC_ADDR, len, opcode, vcp, hi, lo);
        var args = new CtlI2CAccessArgs();
        args.Size = (uint)Marshal.SizeOf(typeof(CtlI2CAccessArgs));
        args.OpType = 2;
        args.Address = DDC_ADDR;
        args.Offset = SRC_ADDR;
        args.DataSize = 6;
        args.Data = new byte[128];
        args.Data[0] = len; args.Data[1] = opcode; args.Data[2] = vcp; args.Data[3] = hi; args.Data[4] = lo; args.Data[5] = chk;

        int res = ctlI2CAccess(displays[b.DisplayIndex], ref args);
        if (res != CTL_RESULT_SUCCESS)
        {
            trayIcon.ShowBalloonTip(3000, "LG Input Switch", "Switch to " + key + " failed: 0x" + res.ToString("X"), ToolTipIcon.Error);
        }
        else
        {
            trayIcon.Text = "LG Input Switch (" + b.Label + " on display " + b.DisplayIndex + ")";
        }
    }

    void ShowDisplayList()
    {
        var displays = EnumerateExternalDisplays();
        if (displays.Count == 0)
        {
            MessageBox.Show("No attached external displays found.", "LG Input Switch");
            return;
        }
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < displays.Count; i++)
        {
            var eprops = new CtlAdapterDisplayEncoderProperties();
            eprops.Size = (uint)Marshal.SizeOf(typeof(CtlAdapterDisplayEncoderProperties));
            eprops.Os_display_encoder_handle = new CtlOsDisplayEncoderIdentifier { raw = new byte[16] };
            eprops.ReservedFields = new uint[16];
            ctlGetAdaperDisplayEncoderProperties(displays[i], ref eprops);
            sb.AppendLine("Display " + i + ": " + TypeName(eprops.Type));
        }
        sb.AppendLine();
        sb.AppendLine("Use these indices as a prefix in lg-switch-config.ini, e.g. \"1.hdmi1=0x90,Ctrl+Alt+F5\"");
        MessageBox.Show(sb.ToString(), "LG Input Switch - Attached Displays");
    }

    void BuildTrayIcon()
    {
        menu = new ContextMenuStrip();
        PopulateMenuItems();

        trayIcon = new NotifyIcon();
        trayIcon.Icon = SystemIcons.Application;
        trayIcon.Text = "LG Input Switch";
        trayIcon.ContextMenuStrip = menu;
        trayIcon.Visible = true;
        trayIcon.DoubleClick += (s, e) => menu.Show(Cursor.Position);
    }

    void RebuildMenuItems()
    {
        menu.Items.Clear();
        PopulateMenuItems();
    }

    void PopulateMenuItems()
    {
        bool multiDisplay = false;
        foreach (var b in bindings.Values) if (b.DisplayIndex != 0) { multiDisplay = true; break; }

        foreach (var key in bindings.Keys)
        {
            string capturedKey = key;
            var b = bindings[key];
            string text = b.Label.ToUpperInvariant() + (multiDisplay ? " (display " + b.DisplayIndex + ")" : "");
            if (b.Hotkey.Length > 0) text += "\t" + b.Hotkey;
            var item = new ToolStripMenuItem(text);
            item.Click += (s, e) => SwitchInput(capturedKey);
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        var list = new ToolStripMenuItem("List displays");
        list.Click += (s, e) => ShowDisplayList();
        menu.Items.Add(list);
        var reload = new ToolStripMenuItem("Reload config");
        reload.Click += (s, e) => { UnregisterAllHotkeys(); bindings.Clear(); LoadOrCreateConfig(); RebuildMenuItems(); RegisterAllHotkeys(); };
        menu.Items.Add(reload);
        var edit = new ToolStripMenuItem("Edit config file...");
        edit.Click += (s, e) => Process.Start("notepad.exe", configPath);
        menu.Items.Add(edit);
        menu.Items.Add(new ToolStripSeparator());
        var exit = new ToolStripMenuItem("Exit");
        exit.Click += (s, e) => { UnregisterAllHotkeys(); ctlClose(hAPI); Application.Exit(); };
        menu.Items.Add(exit);
    }

    bool ParseHotkey(string spec, out uint modifiers, out uint vk)
    {
        modifiers = 0; vk = 0;
        if (string.IsNullOrEmpty(spec)) return false;
        var parts = spec.Split('+');
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].Trim().ToLowerInvariant())
            {
                case "ctrl": case "control": modifiers |= MOD_CONTROL; break;
                case "alt": modifiers |= MOD_ALT; break;
                case "shift": modifiers |= MOD_SHIFT; break;
                case "win": modifiers |= MOD_WIN; break;
            }
        }
        Keys key;
        if (!Enum.TryParse(parts[parts.Length - 1].Trim(), true, out key)) return false;
        vk = (uint)key;
        return true;
    }

    void RegisterAllHotkeys()
    {
        foreach (var kv in bindings)
        {
            uint mods, vk;
            if (ParseHotkey(kv.Value.Hotkey, out mods, out vk))
            {
                int id = nextHotkeyId++;
                if (RegisterHotKey(this.Handle, id, mods, vk))
                {
                    kv.Value.HotkeyId = id;
                    hotkeyIdToName[id] = kv.Key;
                }
            }
        }
    }

    void UnregisterAllHotkeys()
    {
        foreach (var id in hotkeyIdToName.Keys)
            UnregisterHotKey(this.Handle, id);
        hotkeyIdToName.Clear();
    }

    Dictionary<int, string> hotkeyIdToName = new Dictionary<int, string>();

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY)
        {
            int id = m.WParam.ToInt32();
            string name;
            if (hotkeyIdToName.TryGetValue(id, out name)) SwitchInput(name);
        }
        base.WndProc(ref m);
    }

    protected override void SetVisibleCore(bool value)
    {
        base.SetVisibleCore(false); // never actually show the form window
    }

    static bool IsAdministrator()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    [STAThread]
    static void Main()
    {
        if (!IsAdministrator())
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = Process.GetCurrentProcess().MainModule.FileName,
                    UseShellExecute = true,
                    Verb = "runas",
                };
                Process.Start(psi);
            }
            catch (System.ComponentModel.Win32Exception) { /* user declined elevation */ }
            return;
        }

        Application.EnableVisualStyles();
        Application.Run(new TrayApp());
    }
}
