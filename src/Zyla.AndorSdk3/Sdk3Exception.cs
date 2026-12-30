namespace Zyla.AndorSdk3;

public sealed class Sdk3Exception : Exception
{
    public int Code { get; }
    public string Operation { get; }
    public string? Feature { get; }
    public int? Index { get; }

    private Sdk3Exception(int code, string operation, string? feature, int? index)
        : base($"{operation}({feature}{(index.HasValue ? $", {index}" : "")}): {Describe(code)} ({code})")
    {
        Code = code;
        Operation = operation;
        Feature = feature;
        Index = index;
    }

    internal static void Check(int code, string operation, string? feature = null, int? index = null)
    {
        if (code != 0)
            throw new Sdk3Exception(code, operation, feature, index);
    }

    // Names from atcore.h. Preserve the numeric result even for newer SDKs.
    private static string Describe(int code) => code switch
    {
        1 => "AT_ERR_NOTINITIALISED",
        2 => "AT_ERR_NOTIMPLEMENTED",
        3 => "AT_ERR_READONLY",
        4 => "AT_ERR_NOTREADABLE",
        5 => "AT_ERR_NOTWRITABLE",
        6 => "AT_ERR_OUTOFRANGE",
        7 => "AT_ERR_INDEXNOTAVAILABLE",
        8 => "AT_ERR_INDEXNOTIMPLEMENTED",
        9 => "AT_ERR_EXCEEDEDMAXSTRINGLENGTH",
        10 => "AT_ERR_CONNECTION",
        11 => "AT_ERR_NODATA",
        12 => "AT_ERR_INVALIDHANDLE",
        13 => "AT_ERR_TIMEDOUT",
        14 => "AT_ERR_BUFFERFULL",
        15 => "AT_ERR_INVALIDSIZE",
        16 => "AT_ERR_INVALIDALIGNMENT",
        17 => "AT_ERR_COMM",
        18 => "AT_ERR_STRINGNOTAVAILABLE",
        19 => "AT_ERR_STRINGNOTIMPLEMENTED",
        20 => "AT_ERR_NULL_FEATURE",
        21 => "AT_ERR_NULL_HANDLE",
        22 => "AT_ERR_NULL_IMPLEMENTED_VAR",
        23 => "AT_ERR_NULL_READABLE_VAR",
        24 => "AT_ERR_NULL_READONLY_VAR",
        25 => "AT_ERR_NULL_WRITABLE_VAR",
        26 => "AT_ERR_NULL_MINVALUE",
        27 => "AT_ERR_NULL_MAXVALUE",
        28 => "AT_ERR_NULL_VALUE",
        29 => "AT_ERR_NULL_STRING",
        30 => "AT_ERR_NULL_COUNT_VAR",
        31 => "AT_ERR_NULL_ISAVAILABLE_VAR",
        32 => "AT_ERR_NULL_MAXSTRINGLENGTH",
        33 => "AT_ERR_NULL_EVCALLBACK",
        34 => "AT_ERR_NULL_QUEUE_PTR",
        35 => "AT_ERR_NULL_WAIT_PTR",
        36 => "AT_ERR_NULL_PTRSIZE",
        37 => "AT_ERR_NOMEMORY",
        38 => "AT_ERR_DEVICEINUSE",
        100 => "AT_ERR_HARDWARE_OVERFLOW",
        _ => "Unknown SDK3 status"
    };
}
