using System.Net;
using Houston.Core;

namespace Houston.Tests;

public class UsbLinkTests {
    [Fact]
    public void ClosesEveryAddressButTheUsbOneAndLoopback()
    {
        Assert.Equal(
            "0.0.0.0-10.177.30.96,10.177.30.98-126.255.255.255,128.0.0.0-255.255.255.255,::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff",
            UsbLink.BlockedLocalAddresses(IPAddress.Parse("10.177.30.97")));
    }

    [Fact]
    public void ClosesAddressesAboveLoopbackToo()
    {
        Assert.Equal(
            "0.0.0.0-126.255.255.255,128.0.0.0-192.168.42.168,192.168.42.170-255.255.255.255,::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff",
            UsbLink.BlockedLocalAddresses(IPAddress.Parse("192.168.42.169")));
    }

    [Fact]
    public void HandlesAddressesAtTheEdgeOfARange()
    {
        Assert.StartsWith("0.0.0.1-126.255.255.255,", UsbLink.BlockedLocalAddresses(IPAddress.Parse("0.0.0.0")));
        Assert.StartsWith("0.0.0.0-126.255.255.255,128.0.0.1-255.255.255.255,", UsbLink.BlockedLocalAddresses(IPAddress.Parse("128.0.0.0")));
        Assert.StartsWith("0.0.0.0-126.255.255.255,128.0.0.0-255.255.255.254,", UsbLink.BlockedLocalAddresses(IPAddress.Parse("255.255.255.255")));
    }

    [Fact]
    public void PortRangeCoversEveryPortOfTheInstance()
    {
        Assert.Equal("47984-48010", UsbLink.PortRange(47989));
        Assert.Equal("49984-50010", UsbLink.PortRange(49989));
    }

    [Theory]
    [InlineData("10.177.30.97", "10.177.30.118", 24, true)]
    [InlineData("10.177.30.97", "10.177.31.118", 24, false)]
    [InlineData("10.177.30.97", "10.177.31.118", 16, true)]
    [InlineData("192.168.42.169", "10.177.30.97", 24, false)]
    public void TellsWhetherTwoAddressesShareANetwork(string a, string b, int prefix, bool expected)
    {
        Assert.Equal(expected, UsbLink.SameNetwork(IPAddress.Parse(a), IPAddress.Parse(b), prefix));
    }

    [Fact]
    public void SubnetMaskOfAPrefix()
    {
        Assert.Equal("255.255.255.0", UsbLink.SubnetMask(24).ToString());
        Assert.Equal("255.255.240.0", UsbLink.SubnetMask(20).ToString());
    }

    [Fact]
    public void SettingsKeepOnlyTheUsbAdaptersInUse()
    {
        var settings = new HoustonSettings();
        settings.For("sunshine_3.conf").UsbAdapter = "{e8196c2b-f4c7-45b3-8f71-6d103dfbbaf7}";
        settings.UsbAdapters["{E8196C2B-F4C7-45B3-8F71-6D103DFBBAF7}"] = new UsbAdapterSettings { Id = "{E8196C2B-F4C7-45B3-8F71-6D103DFBBAF7}", Address = "192.168.42.169" };
        settings.UsbAdapters["{06D09580-CBA0-41F5-BBE6-63278B946161}"] = new UsbAdapterSettings { Id = "{06D09580-CBA0-41F5-BBE6-63278B946161}", Address = "10.177.30.97" };

        Assert.Equal("192.168.42.169", settings.UsbOf("sunshine_3.conf")?.Address);
        Assert.Null(settings.UsbOf("sunshine_2.conf"));

        var dropped = Assert.Single(settings.DropUnusedUsbAdapters());
        Assert.Equal("10.177.30.97", dropped.Address);
        Assert.Single(settings.UsbAdapters);
    }

    [Fact]
    public void SettingsRoundTripWithUsbAdapters()
    {
        var path = Path.Combine(Path.GetTempPath(), $"houston-{Guid.NewGuid():N}.json");
        try {
            var store = new SettingsStore(path);
            var settings = new HoustonSettings();
            settings.For("*service").UsbAdapter = "{06D09580-CBA0-41F5-BBE6-63278B946161}";
            settings.UsbAdapters["{06D09580-CBA0-41F5-BBE6-63278B946161}"] = new UsbAdapterSettings {
                Id = "{06D09580-CBA0-41F5-BBE6-63278B946161}", Name = "TCL USB", Address = "10.177.30.97", PrefixLength = 24, Device = "10.177.30.53"
            };
            store.Save(settings);

            var loaded = store.Load();
            Assert.Equal("10.177.30.53", loaded.UsbOf("*service")?.Device);
            Assert.False(loaded.Instances["*service"].AutoStart);
        }
        finally {
            File.Delete(path);
        }
    }
}
