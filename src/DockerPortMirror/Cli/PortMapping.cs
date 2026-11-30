using System.Globalization;

namespace DockerPortMirror.Cli;

internal static class PortMapping
{
    public const string PortSyntax = "decimal port numbers from 1 to 65535, without leading zeros";

    public static bool TryParsePort(string? value, out int port) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port)
        && port is >= 1 and <= 65535
        && value == port.ToString(CultureInfo.InvariantCulture);
}
