using Zyla.Core;

namespace Zyla.Alpaca.Server;

public interface ICameraFactory
{
    CameraController Open();
}
