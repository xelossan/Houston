using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Houston.Core;

namespace Houston.Services;

internal static class Network {
    /// <summary>The address other devices on the local network reach this PC at, or null.</summary>
    public static string? LanAddress()
    {
        try {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                            // a device's USB tethering has a gateway too, but reaches only that device
                            && !UsbNetwork.IsTethering(n))
                .Select(n => n.GetIPProperties())
                // the adapter with a default gateway is the one on the real network, not a virtual switch
                .OrderByDescending(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .SelectMany(p => p.UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address) && !a.Address.ToString().StartsWith("169.254."))
                .Select(a => a.Address.ToString())
                .FirstOrDefault();
        }
        catch (NetworkInformationException) {
            return null;
        }
    }

    /// <summary>How Artemis is told the PC: the address, and the port unless it is Apollo's default.</summary>
    public static string WithPort(string host, int port) => port == Ports.Default ? host : $"{host}:{port}";

    /// <summary>Whether something already listens on any of the ports an instance at <paramref name="port"/> would use.</summary>
    public static bool PortsFree(int port)
    {
        try {
            var properties = IPGlobalProperties.GetIPGlobalProperties();
            var tcp = properties.GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
            var udp = properties.GetActiveUdpListeners().Select(e => e.Port).ToHashSet();
            return !Ports.Tcp(port).Any(tcp.Contains) && !Ports.Udp(port).Any(udp.Contains);
        }
        catch (NetworkInformationException) {
            return true;
        }
    }
}
