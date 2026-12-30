using Zyla.AndorSdk3;
using Zyla.Core;

namespace Zyla.Alpaca.Server;

public sealed class SdkCameraFactory(AlpacaSettings settings) : ICameraFactory
{
    public CameraController Open() => AndorSdk3Session.OpenCamera(settings.SdkDirectory, settings.Serial);
}
