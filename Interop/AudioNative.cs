using System;
using System.Runtime.InteropServices;

namespace ScreenCurtain.Interop;

// =====================================================================================
//  Windows Core Audio (the "MMDevice" API), used only to mute / unmute the default
//  microphone and to read its name.
//
//  IMPORTANT: these are COM interfaces. The ORDER of the methods must match the Windows
//  headers exactly (mmdeviceapi.h, endpointvolume.h, propsys.h), because calls are made by
//  position, not by name. Methods we never call are still listed to keep the positions
//  right; methods after the last one we call are left out (that is allowed).
// =====================================================================================

/// <summary>Constants and helpers for the Core Audio interfaces below.</summary>
internal static class AudioNative
{
    /// <summary>EDataFlow.eCapture: recording devices (microphones).</summary>
    public const int eCapture = 1;

    /// <summary>ERole.eConsole: the default device for ordinary programs.</summary>
    public const int eConsole = 0;

    /// <summary>ERole.eCommunications: the default device for calls (Discord, Meet, Teams...).</summary>
    public const int eCommunications = 2;

    /// <summary>CLSCTX_ALL.</summary>
    public const int CLSCTX_ALL = 0x17;

    /// <summary>STGM_READ.</summary>
    public const int STGM_READ = 0;

    /// <summary>VARTYPE VT_LPWSTR: the PROPVARIANT holds a pointer to a zero-terminated Unicode string.</summary>
    public const ushort VT_LPWSTR = 31;

    /// <summary>PKEY_Device_FriendlyName, e.g. "Microphone (USB Audio Device)".</summary>
    public static PROPERTYKEY DeviceFriendlyName => new PROPERTYKEY
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    /// <summary>Frees whatever a PROPVARIANT points to (here: the string Windows allocated for us).</summary>
    [DllImport("ole32.dll")]
    public static extern int PropVariantClear(ref PROPVARIANT pvar);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PROPERTYKEY
{
    public Guid fmtid;
    public uint pid;
}

/// <summary>
/// PROPVARIANT: a 2-byte type tag, 6 reserved bytes, then a value area that is two pointers wide
/// (16 bytes in total in a 32-bit process, 24 bytes in a 64-bit process). For VT_LPWSTR the
/// string pointer is the first pointer-sized field.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PROPVARIANT
{
    public ushort vt;
    public ushort wReserved1;
    public ushort wReserved2;
    public ushort wReserved3;
    public IntPtr pointerValue;
    public IntPtr secondValue;
}

/// <summary>The COM class that lists audio devices (CLSID_MMDeviceEnumerator).</summary>
[ComImport]
[Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorComObject
{
}

[ComImport]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    // Slot 1 (never called; present only to keep the order).
    [PreserveSig]
    int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);

    // Slot 2.
    [PreserveSig]
    int GetDefaultAudioEndpoint(int dataFlow, int role, [MarshalAs(UnmanagedType.Interface)] out IMMDevice? ppEndpoint);
}

[ComImport]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    // Slot 1.
    [PreserveSig]
    int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);

    // Slot 2.
    [PreserveSig]
    int OpenPropertyStore(int stgmAccess, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? ppProperties);
}

[ComImport]
[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    // Slot 1 (never called).
    [PreserveSig]
    int GetCount(out uint cProps);

    // Slot 2 (never called).
    [PreserveSig]
    int GetAt(uint iProp, out PROPERTYKEY pkey);

    // Slot 3.
    [PreserveSig]
    int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
}

[ComImport]
[Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    // Slots 1-11 are never called; they are listed only to keep SetMute / GetMute in slots 12 and 13.
    [PreserveSig]
    int RegisterControlChangeNotify(IntPtr pNotify);

    [PreserveSig]
    int UnregisterControlChangeNotify(IntPtr pNotify);

    [PreserveSig]
    int GetChannelCount(out uint pnChannelCount);

    [PreserveSig]
    int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);

    [PreserveSig]
    int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);

    [PreserveSig]
    int GetMasterVolumeLevel(out float pfLevelDB);

    [PreserveSig]
    int GetMasterVolumeLevelScalar(out float pfLevel);

    [PreserveSig]
    int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);

    [PreserveSig]
    int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);

    [PreserveSig]
    int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);

    [PreserveSig]
    int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

    // Slot 12. Returns 0 (changed) or 1 (was already in that state); negative values are errors.
    [PreserveSig]
    int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);

    // Slot 13.
    [PreserveSig]
    int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
}
