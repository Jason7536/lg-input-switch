using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

// Read-only diagnostic tool: lists attached external displays and probes VCP 0x10 / 0xF4
// with both the standard I2C source address (0x51) and LG's private sidechannel (0x50).
// Does not write anything that could visibly change monitor state except the transient
// "Get VCP Feature" request bytes required to read a reply (no SetVCP is issued here).
// Build: csc /nologo /platform:x64 /out:Diagnose.exe Diagnose.cs
// Run elevated -- ctlI2CAccess needs admin rights even for these read-style requests.
class Diagnose
{
    const uint CTL_RESULT_SUCCESS = 0;
    const uint DDC_ADDR = 0x6E;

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

    static string TypeName(int t)
    {
        switch (t) { case 1: return "DisplayPort"; case 2: return "HDMI"; case 3: return "DVI"; case 4: return "MIPI"; case 5: return "CRT"; default: return "UNKNOWN(" + t + ")"; }
    }

    static List<IntPtr> EnumerateExternalDisplays(IntPtr hAPI)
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
                if ((dprops.DisplayConfigFlags & 0x2) == 0) continue; // not attached

                var eprops = new CtlAdapterDisplayEncoderProperties();
                eprops.Size = (uint)Marshal.SizeOf(typeof(CtlAdapterDisplayEncoderProperties));
                eprops.Os_display_encoder_handle = new CtlOsDisplayEncoderIdentifier { raw = new byte[16] };
                eprops.ReservedFields = new uint[16];
                if (ctlGetAdaperDisplayEncoderProperties(disp, ref eprops) != CTL_RESULT_SUCCESS) continue;
                if ((eprops.EncoderConfigFlags & 0x1) != 0) continue; // internal panel

                Console.WriteLine("External display found: Type=" + TypeName(eprops.Type) + " handle=" + disp);
                result.Add(disp);
            }
        }
        return result;
    }

    static byte Checksum(params byte[] bytes) { byte c = 0; foreach (var b in bytes) c ^= b; return c; }

    static void TryGetVcp(IntPtr hDisplay, byte srcAddr, byte vcp, string label)
    {
        Console.WriteLine("--- " + label + " (src=0x" + srcAddr.ToString("X2") + ", vcp=0x" + vcp.ToString("X2") + ") ---");

        byte len = 0x82, opcode = 0x01;
        byte chk = Checksum((byte)DDC_ADDR, srcAddr, len, opcode, vcp);

        var wargs = new CtlI2CAccessArgs();
        wargs.Size = (uint)Marshal.SizeOf(typeof(CtlI2CAccessArgs));
        wargs.OpType = 2; // WRITE (the Get-VCP request itself is sent as a write)
        wargs.Address = DDC_ADDR;
        wargs.Offset = srcAddr;
        wargs.DataSize = 4;
        wargs.Data = new byte[128];
        wargs.Data[0] = len; wargs.Data[1] = opcode; wargs.Data[2] = vcp; wargs.Data[3] = chk;
        int wres = ctlI2CAccess(hDisplay, ref wargs);
        Console.WriteLine("  WRITE -> 0x" + wres.ToString("X"));

        System.Threading.Thread.Sleep(200);

        var rargs = new CtlI2CAccessArgs();
        rargs.Size = (uint)Marshal.SizeOf(typeof(CtlI2CAccessArgs));
        rargs.OpType = 1; // READ
        rargs.Address = DDC_ADDR;
        rargs.Offset = srcAddr;
        rargs.DataSize = 11;
        rargs.Data = new byte[128];
        int rres = ctlI2CAccess(hDisplay, ref rargs);

        Console.Write("  READ -> 0x" + rres.ToString("X") + "  bytes: ");
        for (int i = 0; i < 11; i++) Console.Write(rargs.Data[i].ToString("X2") + " ");
        Console.WriteLine();
    }

    static void Main()
    {
        CtlInitArgs init = new CtlInitArgs();
        init.Size = (uint)Marshal.SizeOf(typeof(CtlInitArgs));
        init.AppVersion = (1u << 16) | 1u;
        init.ApplicationUID = new CtlApplicationId { Data4 = new byte[8] };

        IntPtr hAPI;
        int res = ctlInit(ref init, out hAPI);
        Console.WriteLine("ctlInit -> 0x" + res.ToString("X"));
        if (res != CTL_RESULT_SUCCESS) return;

        var displays = EnumerateExternalDisplays(hAPI);
        if (displays.Count == 0) { Console.WriteLine("No attached external displays found."); ctlClose(hAPI); return; }

        foreach (var hDisplay in displays)
        {
            Console.WriteLine("=== Display handle " + hDisplay + " ===");
            TryGetVcp(hDisplay, 0x51, 0x10, "Sanity check: brightness VCP 0x10, standard source 0x51");
            TryGetVcp(hDisplay, 0x51, 0xF4, "VCP 0xF4, standard source 0x51");
            TryGetVcp(hDisplay, 0x50, 0xF4, "VCP 0xF4, LG sidechannel source 0x50 (NAKs are expected here -- see README)");
        }

        ctlClose(hAPI);
    }
}
