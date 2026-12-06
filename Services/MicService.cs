using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ScreenCurtain.Interop;

namespace ScreenCurtain.Services;

/// <summary>
/// Mutes and unmutes the default microphone through the Windows audio system (the same switch
/// as the mute button in Windows' sound settings, so it works for Discord, Meet and every other
/// program at once). The default microphone is looked up fresh on every call because the user
/// can plug in a headset or change the default device at any time.
/// </summary>
public sealed class MicService : IMicService, IDisposable
{
    // Windows has two "default microphone" roles: one for ordinary programs and one for calls.
    // They are usually the same device, but when they differ both must be muted.
    private static readonly int[] Roles = { AudioNative.eConsole, AudioNative.eCommunications };

    private readonly AppServices _services;
    private bool _failureLogged;

    public MicService(AppServices services)
    {
        _services = services;
    }

    public bool IsAvailable
    {
        get
        {
            try
            {
                bool found = false;
                ForEachDefaultMicrophone((_, _) => found = true);
                return found;
            }
            catch (Exception ex)
            {
                LogFailureOnce("Could not look for a microphone.", ex);
                return false;
            }
        }
    }

    public string DeviceName
    {
        get
        {
            try
            {
                string name = "";
                ForEachDefaultMicrophone((device, _) =>
                {
                    if (name.Length == 0)
                    {
                        name = ReadFriendlyName(device);
                    }
                });
                return name;
            }
            catch (Exception ex)
            {
                LogFailureOnce("Could not read the microphone name.", ex);
                return "";
            }
        }
    }

    public bool? IsMuted
    {
        get
        {
            try
            {
                int found = 0;
                int muted = 0;
                ForEachDefaultMicrophone((_, volume) =>
                {
                    if (volume.GetMute(out bool isMuted) >= 0)
                    {
                        found++;
                        if (isMuted)
                        {
                            muted++;
                        }
                    }
                });

                // "Muted" only when every default microphone is muted: if one is still live, say so.
                return found == 0 ? null : muted == found;
            }
            catch (Exception ex)
            {
                LogFailureOnce("Could not read the microphone mute state.", ex);
                return null;
            }
        }
    }

    public bool SetMuted(bool muted)
    {
        try
        {
            int found = 0;
            int succeeded = 0;
            ForEachDefaultMicrophone((_, volume) =>
            {
                found++;
                Guid noEventContext = Guid.Empty;

                // 0 = changed, 1 = was already in that state; negative = failed.
                int result = volume.SetMute(muted, ref noEventContext);
                if (result >= 0)
                {
                    succeeded++;
                }
                else
                {
                    Log.Warn($"Windows refused to {(muted ? "mute" : "unmute")} a microphone (code 0x{result:X8}).");
                }
            });

            bool ok = found > 0 && succeeded == found;
            if (ok)
            {
                Log.Info(muted ? "Microphone muted." : "Microphone unmuted.");
            }
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not {(muted ? "mute" : "unmute")} the microphone.", ex);
            return false;
        }
    }

    public void Dispose()
    {
        // Nothing to release: no audio objects are kept between calls.
        // (Un-muting when the curtain lifts is the curtain engine's job.)
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Runs <paramref name="action"/> for the default microphone of each role (once or twice) and
    /// releases every Windows audio object afterwards. Does nothing when there is no microphone.
    /// </summary>
    private static void ForEachDefaultMicrophone(Action<IMMDevice, IAudioEndpointVolume> action)
    {
        object? enumeratorObject = null;
        try
        {
            enumeratorObject = new MMDeviceEnumeratorComObject();
            if (enumeratorObject is not IMMDeviceEnumerator enumerator)
            {
                return;
            }

            foreach (int role in Roles)
            {
                IMMDevice? device = null;
                object? volumeObject = null;
                try
                {
                    int result = enumerator.GetDefaultAudioEndpoint(AudioNative.eCapture, role, out device);
                    if (result < 0 || device is null)
                    {
                        continue; // no microphone for this role
                    }

                    Guid volumeInterfaceId = typeof(IAudioEndpointVolume).GUID;
                    result = device.Activate(ref volumeInterfaceId, AudioNative.CLSCTX_ALL, IntPtr.Zero, out volumeObject);
                    if (result < 0 || volumeObject is not IAudioEndpointVolume volume)
                    {
                        continue;
                    }

                    action(device, volume);
                }
                finally
                {
                    Release(volumeObject);
                    Release(device);
                }
            }
        }
        finally
        {
            Release(enumeratorObject);
        }
    }

    /// <summary>The name Windows shows for the device, e.g. "Microphone (USB Audio Device)".</summary>
    private static string ReadFriendlyName(IMMDevice device)
    {
        const string fallback = "Default microphone";

        IPropertyStore? store = null;
        try
        {
            int result = device.OpenPropertyStore(AudioNative.STGM_READ, out store);
            if (result < 0 || store is null)
            {
                return fallback;
            }

            PROPERTYKEY key = AudioNative.DeviceFriendlyName;
            result = store.GetValue(ref key, out PROPVARIANT value);
            if (result < 0)
            {
                return fallback;
            }

            try
            {
                if (value.vt == AudioNative.VT_LPWSTR && value.pointerValue != IntPtr.Zero)
                {
                    string? name = Marshal.PtrToStringUni(value.pointerValue);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        return name;
                    }
                }
            }
            finally
            {
                AudioNative.PropVariantClear(ref value); // frees the string Windows allocated
            }

            return fallback;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the microphone name: {ex.Message}");
            return fallback;
        }
        finally
        {
            Release(store);
        }
    }

    private static void Release(object? comObject)
    {
        try
        {
            if (comObject is not null && Marshal.IsComObject(comObject))
            {
                Marshal.ReleaseComObject(comObject);
            }
        }
        catch
        {
            // Releasing is best effort; the garbage collector cleans up whatever is left.
        }
    }

    private void LogFailureOnce(string message, Exception ex)
    {
        // These getters can be asked many times (the dashboard shows them): do not flood the log.
        if (_failureLogged)
        {
            return;
        }
        _failureLogged = true;
        Log.Error(message, ex);
    }
}
