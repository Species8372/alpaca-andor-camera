using System.Runtime.InteropServices;
using System.Text;

namespace Zyla.AndorSdk3;

// Windows atcore.h: WINAPI, 32-bit AT_H and AT_BOOL, signed 64-bit AT_64.
// AT_WC is wchar_t; lengths are UTF-16 code units, not bytes.
internal static class NativeMethods
{
    private const string Dll = "atcore.dll";
    private const CallingConvention Api = CallingConvention.StdCall;
    internal const int SystemHandle = 1;
    private static string? boundPath;

    // Called under the session lock. P/Invoke caches entry points for the lifetime
    // of the assembly, so never switch runtimes or unload the module between opens.
    internal static void Bind(string directory)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("The Zyla driver requires a Windows x64 process.");

        string path = Path.GetFullPath(Path.Combine(directory, Dll));
        if (boundPath != null)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(path, boundPath))
                throw new InvalidOperationException($"SDK3 is already bound to {boundPath}.");
            return;
        }

        var assembly = typeof(NativeMethods).Assembly;
        var module = NativeLibrary.Load(path, assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
        NativeLibrary.SetDllImportResolver(assembly, (name, _, _) => name == Dll ? module : IntPtr.Zero);
        boundPath = path;
    }

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true)]
    internal static extern int AT_InitialiseLibrary();

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true)]
    internal static extern int AT_FinaliseLibrary();

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true)]
    internal static extern int AT_Open(int cameraIndex, out int handle);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true)]
    internal static extern int AT_Close(int handle);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_IsImplemented(int handle, string feature, out int value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_IsReadable(int handle, string feature, out int value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_IsWritable(int handle, string feature, out int value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_IsReadOnly(int handle, string feature, out int value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetBool(int handle, string feature, out int value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_SetInt(int handle, string feature, long value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetInt(int handle, string feature, out long value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetIntMin(int handle, string feature, out long value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetIntMax(int handle, string feature, out long value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_SetFloat(int handle, string feature, double value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetFloat(int handle, string feature, out double value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetFloatMin(int handle, string feature, out double value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetFloatMax(int handle, string feature, out double value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetStringMaxLength(int handle, string feature, out int length);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetString(int handle, string feature, [Out] StringBuilder value, int length);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetEnumIndex(int handle, string feature, out int index);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetEnumCount(int handle, string feature, out int count);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_GetEnumStringByIndex(int handle, string feature, int index,
        [Out] StringBuilder value, int length);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_IsEnumIndexImplemented(int handle, string feature, int index, out int value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_IsEnumIndexAvailable(int handle, string feature, int index, out int value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_SetBool(int handle, string feature, int value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_SetEnumIndex(int handle, string feature, int value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_SetEnumString(int handle, string feature, string value);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int AT_Command(int handle, string feature);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true)]
    internal static extern int AT_QueueBuffer(int handle, nint pointer, int size);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true)]
    internal static extern int AT_WaitBuffer(int handle, out nint pointer, out int size, uint timeoutMs);

    [DllImport(Dll, CallingConvention = Api, ExactSpelling = true)]
    internal static extern int AT_Flush(int handle);
}
