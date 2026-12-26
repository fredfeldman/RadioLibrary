using System.Runtime.InteropServices;

namespace RadioLibrary.Radio;

/// <summary>The C interface of SoapySDR 0.8. https://github.com/pothosware/SoapySDR</summary>
internal static class SoapyNative
{
    private const string Library = "SoapySDR";
    public const int Receive = 1;
    public const int TimedOut = -1, Overflow = -4;

    private static readonly object Lock = new();
    private static nint _handle;
    private static string? _folder;

    static SoapyNative() => NativeLibrary.SetDllImportResolver(typeof(SoapyNative).Assembly, (name, _, _) => name == Library ? Load() : 0);

    /// <summary>Where the library is, or null for the usual places.</summary>
    public static string? Folder
    {
        get => _folder;
        set
        {
            lock (Lock)
            {
                if (_handle != 0 && value != _folder) throw new InvalidOperationException("SoapySDR is in use already.");
                _folder = value;
            }
        }
    }

    private static nint Load()
    {
        lock (Lock)
        {
            if (_handle != 0) return _handle;
            string file = OperatingSystem.IsWindows() ? "SoapySDR.dll" : OperatingSystem.IsMacOS() ? "libSoapySDR.dylib" : "libSoapySDR.so.0.8";
            var places = _folder is not null ? [Path.Combine(_folder, file)] : new List<string> { file };
            if (_folder is null && OperatingSystem.IsWindows())
                places.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PothosSDR", "bin", file));
            foreach (string place in places)
                if (NativeLibrary.TryLoad(place, out _handle))
                {
                    LoadModules(Path.GetDirectoryName(place) ?? "");
                    return _handle;
                }
            throw new RadioException(_folder is null ? "SoapySDR is not installed, or not found." : $"There is no usable {file} in {_folder}.");
        }
    }

    /// <summary>
    /// SoapySDR looks for its drivers in the folder above its own. Programs that bring it along have them below it.
    /// </summary>
    private static unsafe void LoadModules(string folder)
    {
        string modules = Path.Combine(folder, "lib", "SoapySDR", "modules0.8");
        if (folder == "" || !Directory.Exists(modules)) return;
        var list = (delegate* unmanaged[Cdecl]<nuint*, nint>)NativeLibrary.GetExport(_handle, "SoapySDR_listModules");
        var clear = (delegate* unmanaged[Cdecl]<nint*, nuint, void>)NativeLibrary.GetExport(_handle, "SoapySDRStrings_clear");
        var load = (delegate* unmanaged[Cdecl]<nint, nint>)NativeLibrary.GetExport(_handle, "SoapySDR_loadModule");
        nuint count;
        nint found = list(&count);
        if (found != 0) clear(&found, count);
        if (count > 0) return;
        // Windows does not look there for what the drivers need. Last in the list, so that nothing else is replaced.
        if (OperatingSystem.IsWindows())
            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, Environment.GetEnvironmentVariable("PATH"), folder, modules));
        // The others there are what the drivers need. One that does not load is only missing in the list of radios.
        foreach (string file in Directory.GetFiles(modules).Where(f => Path.GetFileNameWithoutExtension(f).EndsWith("Support", StringComparison.OrdinalIgnoreCase)))
        {
            nint path = Marshal.StringToCoTaskMemUTF8(file);
            load(path);
            Marshal.FreeCoTaskMem(path);
        }
    }

    public static bool IsAvailable
    {
        get
        {
            try { return Load() != 0; }
            catch (RadioException) { return false; }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Kwargs { public nuint Size; public nint Keys, Values; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Range { public double Minimum, Maximum, Step; }

    [DllImport(Library)] public static extern nint SoapySDRDevice_lastError();
    [DllImport(Library)] public static extern int SoapySDRDevice_lastStatus();
    [DllImport(Library)] public static extern nint SoapySDRDevice_enumerateStrArgs([MarshalAs(UnmanagedType.LPUTF8Str)] string args, out nuint length);
    [DllImport(Library)] public static extern void SoapySDRKwargsList_clear(nint args, nuint length);
    [DllImport(Library)] public static extern nint SoapySDRDevice_makeStrArgs([MarshalAs(UnmanagedType.LPUTF8Str)] string args);
    [DllImport(Library)] public static extern int SoapySDRDevice_unmake(nint device);
    [DllImport(Library)] public static extern void SoapySDRStrings_clear(ref nint strings, nuint length);
    [DllImport(Library)] public static extern void SoapySDR_free(nint pointer);
    [DllImport(Library)] public static extern nint SoapySDRDevice_listAntennas(nint device, int direction, nuint channel, out nuint length);
    [DllImport(Library)] public static extern int SoapySDRDevice_setAntenna(nint device, int direction, nuint channel, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Library)] public static extern nint SoapySDRDevice_getSampleRateRange(nint device, int direction, nuint channel, out nuint length);
    [DllImport(Library)] public static extern int SoapySDRDevice_setSampleRate(nint device, int direction, nuint channel, double rate);
    [DllImport(Library)] public static extern double SoapySDRDevice_getSampleRate(nint device, int direction, nuint channel);
    [DllImport(Library)] public static extern int SoapySDRDevice_setFrequency(nint device, int direction, nuint channel, double frequency, nint args);
    [DllImport(Library)] [return: MarshalAs(UnmanagedType.I1)] public static extern bool SoapySDRDevice_hasGainMode(nint device, int direction, nuint channel);
    [DllImport(Library)] public static extern int SoapySDRDevice_setGainMode(nint device, int direction, nuint channel, [MarshalAs(UnmanagedType.I1)] bool automatic);
    [DllImport(Library)] public static extern Range SoapySDRDevice_getGainRange(nint device, int direction, nuint channel);
    [DllImport(Library)] public static extern int SoapySDRDevice_setGain(nint device, int direction, nuint channel, double value);
    [DllImport(Library)] public static extern nint SoapySDRDevice_setupStream(nint device, int direction, [MarshalAs(UnmanagedType.LPUTF8Str)] string format, nuint[] channels, nuint count, nint args);
    [DllImport(Library)] public static extern int SoapySDRDevice_closeStream(nint device, nint stream);
    [DllImport(Library)] public static extern int SoapySDRDevice_activateStream(nint device, nint stream, int flags, long time, nuint count);
    [DllImport(Library)] public static extern int SoapySDRDevice_deactivateStream(nint device, nint stream, int flags, long time);
    [DllImport(Library)] public static extern unsafe int SoapySDRDevice_readStream(nint device, nint stream, void** buffers, nuint count, out int flags, out long time, int timeoutUs);
    [DllImport(Library)] public static extern nint SoapySDR_errToStr(int error);

    public static string Text(nint pointer) => Marshal.PtrToStringUTF8(pointer) ?? "";

    public static void Check(int error, string what)
    {
        if (error == 0) return;
        string text = Text(SoapySDRDevice_lastError());
        throw new RadioException($"{what}: {(text != "" ? text : Text(SoapySDR_errToStr(error)))}");
    }

    public static string[] Strings(nint list, nuint length)
    {
        var strings = new string[(int)length];
        for (int i = 0; i < strings.Length; i++) strings[i] = Text(Marshal.ReadIntPtr(list, i * nint.Size));
        if (list != 0) SoapySDRStrings_clear(ref list, length);
        return strings;
    }
}
