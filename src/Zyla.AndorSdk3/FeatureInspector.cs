namespace Zyla.AndorSdk3;

/// <summary>Read-only SDK3 feature queries. This list is not an assertion of camera support.</summary>
public sealed class FeatureInspector(AndorSdk3Session camera)
{
    // SDK3 v3.15 Appendix A, metadata §4.4 and the local Probe2 observations.
    private enum Kind { Text, Integer, Float, Boolean, Enumeration, Command }

    private static readonly Dictionary<Kind, string[]> Catalog = new()
    {
        [Kind.Text] = [
            "CameraModel", "CameraName", "CameraFamily", "SerialNumber", "FirmwareVersion",
            "MicrocodeVersion", "InterfaceType", "SensorType", "SensorModel", "ControllerID"
        ],
        [Kind.Integer] = [
            "SensorWidth", "SensorHeight", "AOIWidth", "AOIHeight", "AOILeft", "AOITop",
            "AOIHBin", "AOIVBin", "AOIStride", "ImageSizeBytes", "FrameCount", "AccumulateCount",
            "Baseline", "ExposedPixelHeight", "TimestampClock", "TimestampClockFrequency",
            "BufferOverflowEvent", "EventsMissedEvent", "ExposureStartEvent", "ExposureEndEvent",
            "RowNExposureStartEvent", "RowNExposureEndEvent", "LUTIndex", "LUTValue",
            "MultitrackCount", "MultitrackEnd", "MultitrackSelector", "MultitrackStart"
        ],
        [Kind.Float] = [
            "PixelWidth", "PixelHeight", "BytesPerPixel", "ExposureTime", "FrameRate", "ReadoutTime",
            "RowReadTime", "MaxInterfaceTransferRate", "LineScanSpeed", "ExternalTriggerDelay",
            "ShutterTransferTime", "SensorTemperature", "TargetSensorTemperature", "FanSpeedRPM"
        ],
        [Kind.Boolean] = [
            "CameraAcquiring", "CameraPresent", "FullAOIControl", "VerticallyCentreAOI",
            "FastAOIFrameRateEnable", "Overlap", "RollingShutterGlobalClear", "SensorCooling",
            "SpuriousNoiseFilter", "StaticBlemishCorrection", "EventEnable", "IOInvert",
            "MetadataEnable", "MetadataTimestamp", "MetadataFrame", "MetadataFrameInfo",
            "AlternatingReadoutDirection", "ScanSpeedControlEnable", "MultitrackBinned"
        ],
        [Kind.Enumeration] = [
            "AOIBinning", "AOILayout", "PixelEncoding", "BitDepth", "PixelReadoutRate",
            "SimplePreAmpGainControl", "PreAmpGainControl", "SensorReadoutMode",
            "ElectronicShutteringMode", "ShutterOutputMode", "CycleMode", "TriggerMode",
            "TemperatureControl", "TemperatureStatus", "FanSpeed", "EventSelector", "IOSelector",
            "AuxiliaryOutSource", "AuxOutSourceTwo"
        ],
        [Kind.Command] = ["AcquisitionStart", "AcquisitionStop", "SoftwareTrigger", "TimestampClockReset"]
    };

    public sealed record QueryError(string Operation, string? Feature, int? Index, int Code, string Message);
    public List<QueryError> Errors { get; } = [];

    public Dictionary<string, Dictionary<string, object?>> Inspect()
    {
        var features = new Dictionary<string, Dictionary<string, object?>>();
        foreach (var (kind, names) in Catalog)
            foreach (string name in names)
                features.Add(name, InspectOne(name, kind));
        return features;
    }

    private Dictionary<string, object?> InspectOne(string name, Kind kind)
    {
        var result = new Dictionary<string, object?>
        {
            ["Type"] = kind.ToString(),
            ["Implemented"] = Query(() => camera.IsImplemented(name))
        };
        if (result["Implemented"] is not true) return result;

        result["ReadOnly"] = Query(() => camera.IsReadOnly(name));
        result["Writable"] = Query(() => camera.IsWritable(name));
        result["Readable"] = Query(() => camera.IsReadable(name));
        if (result["Readable"] is not true || kind == Kind.Command) return result;

        switch (kind)
        {
            case Kind.Text:
                result["Value"] = Query(() => camera.ReadString(name));
                break;
            case Kind.Boolean:
                result["Value"] = Query(() => camera.ReadBoolean(name));
                break;
            case Kind.Integer:
                result["Value"] = Query(() => camera.ReadInteger(name));
                result["Min"] = Query(() => camera.ReadIntegerMin(name));
                result["Max"] = Query(() => camera.ReadIntegerMax(name));
                break;
            case Kind.Float:
                result["Value"] = Query(() => camera.ReadFloat(name));
                result["Min"] = Query(() => camera.ReadFloatMin(name));
                result["Max"] = Query(() => camera.ReadFloatMax(name));
                break;
            case Kind.Enumeration:
                result["CurrentIndex"] = Query(() => camera.ReadEnumIndex(name));
                result["Count"] = Query(() => camera.ReadEnumCount(name));
                if (result["Count"] is not int count) break;
                if (count is < 0 or > 65536)
                    throw new InvalidDataException($"Invalid {name} enum count: {count}");
                var options = Enumerable.Range(0, count).Select(index => new Dictionary<string, object?>
                {
                    ["Index"] = index,
                    ["Label"] = Query(() => camera.ReadEnumLabel(name, index)),
                    ["Implemented"] = Query(() => camera.IsEnumIndexImplemented(name, index)),
                    ["Available"] = Query(() => camera.IsEnumIndexAvailable(name, index))
                }).ToArray();
                result["Options"] = options;
                if (result["CurrentIndex"] is int current)
                    result["Value"] = options.ElementAtOrDefault(current)?["Label"];
                break;
        }
        return result;
    }

    // Keep partial results, e.g. if only an unavailable enum label fails.
    private object? Query(Func<object> read)
    {
        try { return read(); }
        catch (Sdk3Exception error)
        {
            Errors.Add(new(error.Operation, error.Feature, error.Index, error.Code, error.Message));
            return null;
        }
    }
}
