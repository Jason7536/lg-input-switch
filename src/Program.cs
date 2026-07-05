using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

// LG UltraFine input switcher via Intel IGCL raw I2C access.
//
// Standard Windows DDC/CI (SetVCPFeature) can't reach this monitor's input-switch
// command: LG UltraFine monitors expose input switching as VCP 0xF4 on a manufacturer
// sidechannel that must be addressed with I2C source address 0x50 instead of the
// standard 0x51 (see https://github.com/rockowitz/ddcutil/wiki/Switching-input-source-on-LG-monitors).
// IGCL's ctlI2CAccess lets us set that source address directly via the Offset field,
// which the standard Win32 DDC/CI stack does not expose.
class Program
{
    const uint CTL_RESULT_SUCCESS = 0;
    const uint DDC_ADDR = 0x6E;  // standard DDC/CI monitor I2C address (0x37 << 1)
    const byte SRC_ADDR = 0x50;  // LG input-switch sidechannel source address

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
        public int OpType; // 1=READ, 2=WRITE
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

    class ExternalDisplay
    {
        public IntPtr Handle;
        public string TypeName;
    }

    static string TypeName(int t)
    {
        switch (t)
        {
            case 0: return "INVALID";
            case 1: return "DisplayPort";
            case 2: return "HDMI";
            case 3: return "DVI";
            case 4: return "MIPI";
            case 5: return "CRT";
            default: return "UNKNOWN(" + t + ")";
        }
    }

    static System.Collections.Generic.List<ExternalDisplay> EnumerateExternalDisplays(IntPtr hAPI)
    {
        var result = new System.Collections.Generic.List<ExternalDisplay>();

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
                bool attached = (dprops.DisplayConfigFlags & 0x2) != 0; // CTL_DISPLAY_CONFIG_FLAG_DISPLAY_ATTACHED
                if (!attached) continue;

                var eprops = new CtlAdapterDisplayEncoderProperties();
                eprops.Size = (uint)Marshal.SizeOf(typeof(CtlAdapterDisplayEncoderProperties));
                eprops.Os_display_encoder_handle = new CtlOsDisplayEncoderIdentifier { raw = new byte[16] };
                eprops.ReservedFields = new uint[16];
                if (ctlGetAdaperDisplayEncoderProperties(disp, ref eprops) != CTL_RESULT_SUCCESS) continue;
                bool isInternal = (eprops.EncoderConfigFlags & 0x1) != 0; // CTL_ENCODER_CONFIG_FLAG_INTERNAL_DISPLAY
                if (isInternal) continue;

                result.Add(new ExternalDisplay { Handle = disp, TypeName = TypeName(eprops.Type) });
            }
        }
        return result;
    }

    static byte Checksum(params byte[] bytes)
    {
        byte c = 0;
        foreach (var b in bytes) c ^= b;
        return c;
    }

    static int SetVcpF4(IntPtr hDisplay, byte value)
    {
        byte len = 0x84, opcode = 0x03, vcp = 0xF4, hi = 0x00, lo = value;
        byte chk = Checksum((byte)DDC_ADDR, SRC_ADDR, len, opcode, vcp, hi, lo);

        var args = new CtlI2CAccessArgs();
        args.Size = (uint)Marshal.SizeOf(typeof(CtlI2CAccessArgs));
        args.OpType = 2; // WRITE
        args.Address = DDC_ADDR;
        args.Offset = SRC_ADDR;
        args.DataSize = 6;
        args.Data = new byte[128];
        args.Data[0] = len; args.Data[1] = opcode; args.Data[2] = vcp;
        args.Data[3] = hi; args.Data[4] = lo; args.Data[5] = chk;

        return ctlI2CAccess(hDisplay, ref args);
    }

    static bool IsAdministrator()
    {
        using (var identity = WindowsIdentity.GetCurrent())
        {
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    static readonly System.Collections.Generic.Dictionary<string, byte> InputMap =
        new System.Collections.Generic.Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
    {
        { "hdmi1", 0x90 },
        { "hdmi2", 0x91 },
        { "dp",    0xD0 },  // unverified on this exact panel, per ddcutil's LG table (DisplayPort1)
        { "dp2",   0xD1 },  // unverified
        { "usbc",  0xD2 },  // unverified
        { "auto",  0x00 },
    };

    static void PrintUsage()
    {
        Console.WriteLine("Usage: switch.exe <input> [--display N] [--list]");
        Console.WriteLine("  <input>: hdmi1 | hdmi2 | dp | dp2 | usbc | auto | 0xNN (raw VCP 0xF4 value)");
        Console.WriteLine("  --list : list attached external displays and exit (no admin needed)");
        Console.WriteLine("  --display N : pick external display index N (default 0) if multiple are attached");
        Console.WriteLine();
        Console.WriteLine("Confirmed on this LG UltraFine unit: hdmi1=0x90, hdmi2=0x91.");
        Console.WriteLine("dp/dp2/usbc values are best-effort guesses from ddcutil's LG documentation and");
        Console.WriteLine("may differ on this specific panel -- verify visually before relying on them.");
    }

    static int Main(string[] args)
    {
        if (args.Length == 0 || Array.IndexOf(args, "-h") >= 0 || Array.IndexOf(args, "--help") >= 0)
        {
            PrintUsage();
            return 1;
        }

        bool listOnly = Array.IndexOf(args, "--list") >= 0;
        int displayIndex = 0;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--display", StringComparison.OrdinalIgnoreCase))
            {
                displayIndex = int.Parse(args[i + 1]);
            }
        }

        if (!listOnly)
        {
            string inputArg = args[0];
            byte value;
            if (!InputMap.TryGetValue(inputArg, out value))
            {
                if (inputArg.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    value = Convert.ToByte(inputArg.Substring(2), 16);
                }
                else
                {
                    Console.WriteLine("Unknown input '" + inputArg + "'.");
                    PrintUsage();
                    return 1;
                }
            }

            if (!IsAdministrator())
            {
                // Writing over ctlI2CAccess requires admin privileges (IGCL header requirement).
                // Re-launch ourselves elevated via UAC and pass through the same arguments.
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = Process.GetCurrentProcess().MainModule.FileName,
                        Arguments = string.Join(" ", args),
                        UseShellExecute = true,
                        Verb = "runas",
                    };
                    var p = Process.Start(psi);
                    p.WaitForExit();
                    return p.ExitCode;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    Console.WriteLine("Elevation was cancelled. Writing VCP 0xF4 requires administrator privileges.");
                    return 1;
                }
            }
        }

        CtlInitArgs init = new CtlInitArgs();
        init.Size = (uint)Marshal.SizeOf(typeof(CtlInitArgs));
        init.AppVersion = (1u << 16) | 1u;
        init.ApplicationUID = new CtlApplicationId { Data4 = new byte[8] };

        IntPtr hAPI;
        int res = ctlInit(ref init, out hAPI);
        if (res != CTL_RESULT_SUCCESS)
        {
            Console.WriteLine("ctlInit failed: 0x" + res.ToString("X"));
            return 1;
        }

        try
        {
            var externalDisplays = EnumerateExternalDisplays(hAPI);
            if (listOnly)
            {
                if (externalDisplays.Count == 0) { Console.WriteLine("No attached external displays found."); return 0; }
                for (int i = 0; i < externalDisplays.Count; i++)
                    Console.WriteLine("[" + i + "] " + externalDisplays[i].TypeName + " handle=" + externalDisplays[i].Handle);
                return 0;
            }

            if (externalDisplays.Count == 0)
            {
                Console.WriteLine("No attached external displays found.");
                return 1;
            }
            if (displayIndex >= externalDisplays.Count)
            {
                Console.WriteLine("--display " + displayIndex + " out of range (only " + externalDisplays.Count + " external display(s) attached).");
                return 1;
            }

            byte value = InputMap.ContainsKey(args[0]) ? InputMap[args[0]] : Convert.ToByte(args[0].Substring(2), 16);
            IntPtr hDisplay = externalDisplays[displayIndex].Handle;

            int wres = SetVcpF4(hDisplay, value);
            if (wres != CTL_RESULT_SUCCESS)
            {
                Console.WriteLine("SetVCP 0xF4 write failed: 0x" + wres.ToString("X"));
                return 1;
            }
            Console.WriteLine("Sent input-switch command (VCP 0xF4 = 0x" + value.ToString("X2") + "). This sidechannel does not confirm success -- check the screen.");
            return 0;
        }
        finally
        {
            ctlClose(hAPI);
        }
    }
}
