using Houston.Core;

namespace Houston.Tests;

public class CommandLineTests {
    [Fact]
    public void SplitsQuotedPaths()
    {
        var args = CommandLine.Split("\"C:\\Program Files\\Apollo\\sunshine.exe\" \"C:\\Program Files\\Apollo\\config\\sunshine_2.conf\"");

        Assert.Equal(["C:\\Program Files\\Apollo\\sunshine.exe", "C:\\Program Files\\Apollo\\config\\sunshine_2.conf"], args);
    }

    [Fact]
    public void ProgramNameKeepsBackslashesBeforeAQuote()
    {
        var args = CommandLine.Split("\"C:\\dir\\\" next");

        Assert.Equal(["C:\\dir\\", "next"], args);
    }

    [Theory]
    [InlineData("a\\\\\\\"b", "a\\\"b")] // a\\\"b -> a\"b
    [InlineData("a\\\\b", "a\\\\b")] // backslashes without a quote are literal
    [InlineData("\\\"quoted\\\"", "\"quoted\"")]
    [InlineData("\"a \"\"b\"\" c\"", "a \"b\" c")]
    public void FollowsTheRuntimeEscapingRules(string argument, string expected)
    {
        var args = CommandLine.Split("prog " + argument);

        Assert.Equal(expected, args[1]);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("C:\\Program Files\\Apollo\\config\\sunshine_2.conf")]
    [InlineData("ends with backslash\\")]
    [InlineData("has \"quotes\" inside")]
    [InlineData("")]
    public void QuoteRoundTrips(string argument)
    {
        var args = CommandLine.Split("prog " + CommandLine.Quote(argument));

        Assert.Equal(argument, args.Count > 1 ? args[1] : "");
    }

    [Fact]
    public void FindsTheConfigFileOfAnInstance()
    {
        var config = CommandLine.ConfigFile("\"C:\\Program Files\\Apollo\\sunshine.exe\" \"C:\\Program Files\\Apollo\\config\\sunshine_2.conf\"", "C:\\Program Files\\Apollo");

        Assert.Equal("C:\\Program Files\\Apollo\\config\\sunshine_2.conf", config);
    }

    [Fact]
    public void ResolvesARelativeConfigFile()
    {
        var config = CommandLine.ConfigFile("sunshine.exe config\\sunshine_3.conf", "C:\\Program Files\\Apollo");

        Assert.Equal("C:\\Program Files\\Apollo\\config\\sunshine_3.conf", config);
    }

    [Fact]
    public void TheServiceInstanceNamesNoConfigFile()
    {
        Assert.Null(CommandLine.ConfigFile("Sunshine.exe", "C:\\Program Files\\Apollo"));
    }
}
