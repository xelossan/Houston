using System.Net;
using Houston.Core;

namespace Houston.Services;

/// <summary>
/// Closes an instance's ports on every address but the PC's USB one, so that a device reaches it
/// only through its USB cable. Artemis tries the address it finds on the network first; once that
/// does not answer, it goes to the USB address it was given. Block rules take precedence over the
/// rule that lets Apollo in.
/// </summary>
internal static class Firewall {
    private const string Group = "Houston";
    private const int Inbound = 1;
    private const int Block = 0;
    private const int AllProfiles = 0x7FFFFFFF;
    private static readonly (string Name, int Number)[] Protocols = [("TCP", 6), ("UDP", 17)];

    private static string RuleName(string fileName, string protocol) => $"Houston: {fileName} only through USB ({protocol})";

    /// <summary>Closes the ports of the instance at <paramref name="port"/> on every address but <paramref name="usbAddress"/>.</summary>
    public static void Restrict(string fileName, string instanceName, int port, IPAddress usbAddress)
    {
        var policy = Policy();
        var addresses = UsbLink.BlockedLocalAddresses(usbAddress);
        foreach (var (protocol, number) in Protocols) {
            var name = RuleName(fileName, protocol);
            Remove(policy, name);

            dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", throwOnError: true)!)!;
            rule.Name = name;
            rule.Description = $"Apollo instance \"{instanceName}\" ({fileName}) answers only at {usbAddress}, the PC's address on a device's USB tethering. Set by Houston.";
            rule.Grouping = Group;
            rule.Direction = Inbound;
            rule.Action = Block;
            rule.Protocol = number;
            rule.LocalPorts = UsbLink.PortRange(port);
            rule.LocalAddresses = addresses;
            rule.Profiles = AllProfiles;
            rule.Enabled = true;
            policy.Rules.Add(rule);
        }
    }

    /// <summary>Opens the instance's ports on every address again.</summary>
    public static void Lift(string fileName)
    {
        var policy = Policy();
        foreach (var (protocol, _) in Protocols) Remove(policy, RuleName(fileName, protocol));
    }

    private static dynamic Policy() => Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!)!;

    private static void Remove(dynamic policy, string name)
    {
        // Remove takes away one rule of that name; there might be more
        for (var i = 0; i < 16 && Exists(policy, name); i++) policy.Rules.Remove(name);
    }

    private static bool Exists(dynamic policy, string name)
    {
        try {
            _ = policy.Rules.Item(name);
            return true;
        }
        catch (Exception) {
            // no rule of that name: Item fails with "file not found"
            return false;
        }
    }
}
