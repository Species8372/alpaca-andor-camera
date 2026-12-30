using System.Text;
using static Zyla.AndorSdk3.NativeMethods;
using static Zyla.AndorSdk3.Sdk3Exception;

namespace Zyla.AndorSdk3;

/// <summary>One camera and one SDK3 lifetime per process. Always use a using scope.</summary>
public sealed partial class AndorSdk3Session : IDisposable
{
    // One SDK lifetime at a time. Keep even a failed queue rooted until successful teardown.
    private static readonly Lock Gate = new();
    private static bool active;
    private static CaptureQueue? pendingBuffers;
    private static ContinuousStream? pendingStream;
    private readonly int handle;
    private bool disposed;

    private AndorSdk3Session(int handle) => this.handle = handle;

    public static AndorSdk3Session Open(string sdkDirectory, string? expectedSerial, int cameraIndex = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sdkDirectory);
        ArgumentOutOfRangeException.ThrowIfNegative(cameraIndex);

        lock (Gate)
        {
            if (active)
                throw new InvalidOperationException("An SDK3 session is already open.");

            Bind(sdkDirectory);
            Check(AT_InitialiseLibrary(), nameof(AT_InitialiseLibrary));
            int? opened = null;
            try
            {
                Check(AT_GetInt(SystemHandle, "DeviceCount", out long count), nameof(AT_GetInt), "DeviceCount");
                if (cameraIndex >= count)
                    throw new InvalidOperationException($"SDK3 found {count} devices; cannot open index {cameraIndex}.");

                Check(AT_Open(cameraIndex, out int camera), nameof(AT_Open));
                opened = camera;
                string serial = GetString(camera, "SerialNumber");
                if (!string.IsNullOrWhiteSpace(expectedSerial) && serial != expectedSerial)
                    throw new InvalidOperationException($"Camera {cameraIndex} is {serial}, expected {expectedSerial}.");

                var session = new AndorSdk3Session(camera);
                active = true;
                return session;
            }
            catch (Exception failure)
            {
                try { Release(opened); }
                catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (disposed) return;
            disposed = true;
            Release(handle);
            pendingBuffers = null;
            pendingStream = null;
            active = false;
        }
    }

    private static void Release(int? camera)
    {
        int close = 0;
        int finalise;
        try { if (camera.HasValue) close = AT_Close(camera.Value); }
        finally { finalise = AT_FinaliseLibrary(); }
        Check(close, nameof(AT_Close));
        Check(finalise, nameof(AT_FinaliseLibrary));
    }

    public string SoftwareVersion
    {
        get
        {
            lock (Gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                return GetString(SystemHandle, "SoftwareVersion");
            }
        }
    }

    public bool IsImplemented(string name) => ToBoolean(Read<int>(name, AT_IsImplemented));
    public bool IsReadable(string name) => ToBoolean(Read<int>(name, AT_IsReadable));
    public bool IsWritable(string name) => ToBoolean(Read<int>(name, AT_IsWritable));
    public bool IsReadOnly(string name) => ToBoolean(Read<int>(name, AT_IsReadOnly));
    public bool ReadBoolean(string name) => ToBoolean(Read<int>(name, AT_GetBool));
    public long ReadInteger(string name) => Read<long>(name, AT_GetInt);
    public long ReadIntegerMin(string name) => Read<long>(name, AT_GetIntMin);
    public long ReadIntegerMax(string name) => Read<long>(name, AT_GetIntMax);
    public double ReadFloat(string name) => Read<double>(name, AT_GetFloat);
    public double ReadFloatMin(string name) => Read<double>(name, AT_GetFloatMin);
    public double ReadFloatMax(string name) => Read<double>(name, AT_GetFloatMax);
    public int ReadEnumIndex(string name) => Read<int>(name, AT_GetEnumIndex);
    public int ReadEnumCount(string name) => Read<int>(name, AT_GetEnumCount);

    public bool IsEnumIndexAvailable(string name, int index) => ReadFlag(name, index, AT_IsEnumIndexAvailable);
    public bool IsEnumIndexImplemented(string name, int index) => ReadFlag(name, index, AT_IsEnumIndexImplemented);

    public string ReadString(string name)
    {
        lock (Gate)
        {
            Validate(name);
            return GetString(handle, name);
        }
    }

    public string ReadEnumLabel(string name, int index)
    {
        lock (Gate)
        {
            Validate(name);
            // There is no enum label length query. Retry only an explicit length error.
            for (int capacity = 256; ; capacity *= 2)
            {
                var label = new StringBuilder(capacity);
                int rc = AT_GetEnumStringByIndex(handle, name, index, label, capacity);
                if (rc == 9 && capacity < 65536) continue;
                Check(rc, nameof(AT_GetEnumStringByIndex), name, index);
                return label.ToString();
            }
        }
    }

    private static string GetString(int camera, string name)
    {
        Check(AT_GetStringMaxLength(camera, name, out int length), nameof(AT_GetStringMaxLength), name);
        var text = new StringBuilder(StringCapacity(length));
        Check(AT_GetString(camera, name, text, text.Capacity), nameof(AT_GetString), name);
        return text.ToString();
    }

    private delegate int Getter<T>(int camera, string name, out T value);
    private delegate int IndexFlag(int camera, string name, int index, out int value);

    private T Read<T>(string name, Getter<T> getter)
    {
        lock (Gate)
        {
            Validate(name);
            Check(getter(handle, name, out T value), getter.Method.Name, name);
            return value;
        }
    }

    private bool ReadFlag(string name, int index, IndexFlag getter)
    {
        lock (Gate)
        {
            Validate(name);
            Check(getter(handle, name, index, out int value), getter.Method.Name, name, index);
            return ToBoolean(value);
        }
    }

    private void Validate(string name)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('\0')) throw new ArgumentException("Embedded NUL in feature name.", nameof(name));
    }

    internal static bool ToBoolean(int value) => value switch
    {
        0 => false,
        1 => true,
        _ => throw new InvalidDataException($"Invalid AT_BOOL value: {value}.")
    };

    // Defensive allocation ceiling, not a claim about the camera's maximum.
    internal static int StringCapacity(int length) => length is > 0 and <= 65536
        ? length + 1
        : throw new InvalidDataException($"Invalid SDK3 string length: {length}.");
}
