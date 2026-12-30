namespace Zyla.Alpaca.Server;

internal sealed class AlpacaException(int number, string message) : Exception(message)
{
    internal int Number { get; } = number;

    internal static AlpacaException NotImplemented(string member) =>
        new(0x400, $"{member} is not implemented.");
    internal static AlpacaException InvalidValue(string message) => new(0x401, message);
    internal static AlpacaException NotConnected() => new(0x407, "The camera is not connected.");
    internal static AlpacaException InvalidOperation(string message) => new(0x40B, message);
    internal static AlpacaException Driver(string message) => new(0x500, message);
}
