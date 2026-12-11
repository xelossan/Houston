using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Houston.Core;
using Microsoft.Win32;

namespace Houston.Services;

/// <summary>A network adapter of a device's USB tethering, as Windows sees it now.</summary>
internal sealed record UsbAdapter(string Id, string Name, string Description, bool Up, int? Index, bool Dhcp, IPAddress? Address, int PrefixLength, IPAddress? Device);

/// <summary>
/// The network adapters that phones and tablets add for USB tethering, and the fixed address the PC
/// keeps on them. A device gives the PC a different address every time tethering is turned on, so
/// Artemis would lose track of it; with the address set by hand it stays the same.
/// </summary>
internal static partial class UsbNetwork {
    [GeneratedRegex(@"Remote NDIS|RNDIS|\bNCM\b|UsbNcm|Apple Mobile Device Ethernet", RegexOptions.IgnoreCase)]
    private static partial Regex TetheringAdapter();

    public static bool IsTethering(NetworkInterface adapter) => TetheringAdapter().IsMatch(adapter.Description);

    /// <summary>The USB tethering adapters present now, connected or not.</summary>
    public static List<UsbAdapter> Adapters()
    {
        try {
            return NetworkInterface.GetAllNetworkInterfaces().Where(IsTethering).Select(Describe).ToList();
        }
        catch (NetworkInformationException e) {
            Log.Write("Listing network adapters failed", e);
            return [];
        }
    }

    public static UsbAdapter? Find(string id) => Adapters().FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

    private static UsbAdapter Describe(NetworkInterface adapter)
    {
        var properties = adapter.GetIPProperties();

        int? index = null;
        var dhcp = false;
        try {
            var ipv4 = properties.GetIPv4Properties();
            index = ipv4.Index;
            dhcp = ipv4.IsDhcpEnabled;
        }
        catch (NetworkInformationException) {
            // no IPv4 on this adapter
        }

        var unicast = properties.UnicastAddresses
            .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal));

        // the device hands out the addresses and routes through itself
        var device = properties.DhcpServerAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                     ?? properties.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

        return new UsbAdapter(adapter.Id, adapter.Name, adapter.Description, adapter.OperationalStatus == OperationalStatus.Up, index, dhcp,
            unicast?.Address, unicast?.PrefixLength ?? 24, device);
    }

    /// <summary>
    /// Sets a fixed address on the adapter, without a gateway: the PC reaches the device on it, but
    /// does not send its internet traffic through the device.
    /// </summary>
    public static void Pin(UsbAdapter adapter, string address, int prefixLength)
    {
        var index = adapter.Index ?? throw new InvalidOperationException($"{adapter.Name} has no IPv4.");
        Netsh("interface", "ipv4", "set", "address", $"name={index}", "source=static", $"address={address}",
            $"mask={UsbLink.SubnetMask(prefixLength)}", "gateway=none");
    }

    /// <summary>Lets the adapter take its address from the device again.</summary>
    public static void Unpin(string id)
    {
        if (Find(id) is { Index: { } index }) {
            Netsh("interface", "ipv4", "set", "address", $"name={index}", "source=dhcp");
            return;
        }

        // not plugged in: Windows reads this the next time the adapter comes
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{id}", writable: true);
        key?.SetValue("EnableDHCP", 1, RegistryValueKind.DWord);
    }

    /// <summary>
    /// Lets the adapter take an address from the device again and waits for one, to learn the
    /// network the device uses now. Returns the adapter with its new address, or null if none came.
    /// </summary>
    public static async Task<UsbAdapter?> Relearn(string id, TimeSpan timeout)
    {
        Unpin(id);

        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until) {
            await Task.Delay(500);
            if (Find(id) is { Dhcp: true, Address: not null, Device: not null } adapter) return adapter;
        }

        return null;
    }

    /// <summary>Whether the device answers on its USB address.</summary>
    public static async Task<bool> Answers(string device)
    {
        if (!IPAddress.TryParse(device, out var address)) return false;

        try {
            using var ping = new Ping();
            return (await ping.SendPingAsync(address, 1000)).Status == IPStatus.Success;
        }
        catch (PingException) {
            return false;
        }
    }

    private static void Netsh(params string[] arguments)
    {
        var info = new ProcessStartInfo("netsh.exe") {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Oem(),
            StandardErrorEncoding = Oem()
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("netsh did not start.");
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(30_000)) {
            process.Kill();
            throw new InvalidOperationException("netsh did not finish.");
        }

        if (process.ExitCode != 0) {
            var message = string.Join(" ", new[] { output, error.Result }.Select(t => t.Trim()).Where(t => t.Length > 0));
            throw new InvalidOperationException(message.Length > 0 ? message : $"netsh failed with code {process.ExitCode}.");
        }
    }

    private static Encoding Oem()
    {
        try {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (Exception) {
            return Encoding.UTF8;
        }
    }
}
