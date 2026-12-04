using Houston.Core;

namespace Houston.Tests;

public class ConfFileTests {
    [Fact]
    public void ReadsKeysIgnoringCommentsAndBlanks()
    {
        var conf = ConfFile.Parse("# comment\n\ncontroller = disabled\n  keyboard=disabled  \nnot a setting\n");

        Assert.Equal("disabled", conf.Get("controller"));
        Assert.Equal("disabled", conf.Get("keyboard"));
        Assert.Null(conf.Get("port"));
        Assert.Equal(2, conf.Entries.Count());
    }

    [Fact]
    public void ValueKeepsEverythingAfterTheFirstEquals()
    {
        var conf = ConfFile.Parse("""server_cmd = [{"cmd":"a=b","elevated":false}]""");

        Assert.Equal("""[{"cmd":"a=b","elevated":false}]""", conf.Get("server_cmd"));
    }

    [Fact]
    public void LaterLineWins()
    {
        var conf = ConfFile.Parse("port = 1\nport = 2\n");

        Assert.Equal("2", conf.Get("port"));
    }

    [Fact]
    public void SetReplacesInPlaceAndDropsDuplicates()
    {
        var conf = ConfFile.Parse("a = 1\nport = 1\nb = 2\nport = 2\n");

        conf.Set("port", "48989");

        Assert.Equal("a = 1\nport = 48989\nb = 2\n", conf.ToString());
    }

    [Fact]
    public void SetAppendsAMissingKey()
    {
        var conf = ConfFile.Parse("a = 1\n");

        conf.Set("port", "48989");

        Assert.Equal("a = 1\nport = 48989\n", conf.ToString());
    }

    [Fact]
    public void KeepsWindowsLineEndings()
    {
        var conf = ConfFile.Parse("a = 1\r\nb = 2\r\n");

        conf.Remove("a");

        Assert.Equal("b = 2\r\n", conf.ToString());
    }

    [Fact]
    public void UnchangedFileRoundTrips()
    {
        const string text = "controller = disabled\nforward_rumble = disabled\nkeyboard = disabled\nserver_cmd = [{\"cmd\":\"bubbles.scr\"}]\n";

        Assert.Equal(text, ConfFile.Parse(text).ToString());
    }
}
