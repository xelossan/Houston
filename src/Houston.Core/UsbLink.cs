using System.Net;
using System.Net.Sockets;

namespace Houston.Core;

/// <summary>
/// An instance reached only through a device's USB tethering: the PC keeps a fixed address on that
/// USB network, and the firewall keeps the instance's ports closed on every other address.
/// </summary>
public static class UsbLink {
    private const uint LoopbackFirst = 0x7F000000; // 127.0.0.0
    private const uint LoopbackLast = 0x7FFFFFFF;  // 127.255.255.255

    /// <summary>Every IPv6 address but :: and ::1.</summary>
    private const string AllIPv6 = "::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff";

    /// <summary>The ports of an instance at <paramref name="port"/>, as a firewall rule takes them.</summary>
    public static string PortRange(int port) => $"{port - Ports.Below}-{port + Ports.Above}";

    /// <summary>
    /// The local addresses on which the instance's ports are closed, as a firewall rule takes them:
    /// all of them but the PC's address on the USB network and loopback (the web UIs).
    /// Closing by local address rather than by network adapter also holds for adapters that come later.
    /// </summary>
    public static string BlockedLocalAddresses(IPAddress usbAddress)
    {
        if (usbAddress.AddressFamily != AddressFamily.InterNetwork) throw new ArgumentException("An IPv4 address is needed.", nameof(usbAddress));

        var usb = ToUInt(usbAddress);
        var ranges = new List<(uint First, uint Last)>();
        foreach (var (first, last) in new[] { (0u, LoopbackFirst - 1), (LoopbackLast + 1, uint.MaxValue) }) {
            if (usb < first || usb > last) {
                ranges.Add((first, last));
                continue;
            }

            if (usb > first) ranges.Add((first, usb - 1));
            if (usb < last) ranges.Add((usb + 1, last));
        }

        return string.Join(",", ranges.Select(r => r.First == r.Last ? ToText(r.First) : $"{ToText(r.First)}-{ToText(r.Last)}").Append(AllIPv6));
    }

    /// <summary>Whether two IPv4 addresses are on the same network of the given prefix length.</summary>
    public static bool SameNetwork(IPAddress a, IPAddress b, int prefixLength)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork || b.AddressFamily != AddressFamily.InterNetwork) return false;

        var mask = Mask(prefixLength);
        return (ToUInt(a) & mask) == (ToUInt(b) & mask);
    }

    /// <summary>The subnet mask of a prefix length, e.g. 255.255.255.0 for 24.</summary>
    public static IPAddress SubnetMask(int prefixLength) => FromUInt(Mask(prefixLength));

    private static uint Mask(int prefixLength) => prefixLength switch {
        <= 0 => 0,
        >= 32 => uint.MaxValue,
        _ => uint.MaxValue << (32 - prefixLength)
    };

    private static uint ToUInt(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return (uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8 | bytes[3];
    }

    private static IPAddress FromUInt(uint value) => new([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

    private static string ToText(uint value) => FromUInt(value).ToString();
}
