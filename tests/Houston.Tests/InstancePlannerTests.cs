using Houston.Core;

namespace Houston.Tests;

public class InstancePlannerTests {
    private const string ConfigDirectory = "C:\\Program Files\\Apollo\\config";

    [Fact]
    public void RecognisesConfigsOfAdditionalInstances()
    {
        Assert.True(InstancePlanner.IsExtraConfig("sunshine_2.conf"));
        Assert.True(InstancePlanner.IsExtraConfig("Sunshine_Tablet.CONF"));
        Assert.False(InstancePlanner.IsExtraConfig("sunshine.conf"));
        Assert.False(InstancePlanner.IsExtraConfig("sunshine_state_2.json"));
    }

    [Theory]
    [InlineData(true, "sunshine.conf", 47989, "localhost")]
    [InlineData(false, "sunshine_2.conf", 48989, "127.0.0.2")]
    [InlineData(false, "sunshine_3.conf", 49989, "127.0.0.3")]
    [InlineData(false, "sunshine_tablet.conf", 48989, "127.0.1.49")]
    [InlineData(false, "sunshine_300.conf", 48989, "127.0.1.49")]
    public void EveryInstanceGetsAWebHostOfItsOwn(bool isMain, string fileName, int port, string expected)
    {
        Assert.Equal(expected, InstancePlanner.WebHost(isMain, fileName, port));
    }

    [Fact]
    public void NextNumberFillsTheFirstGap()
    {
        Assert.Equal(2, InstancePlanner.NextNumber([]));
        Assert.Equal(3, InstancePlanner.NextNumber(["sunshine_2.conf", "sunshine_tablet.conf"]));
        Assert.Equal(3, InstancePlanner.NextNumber(["sunshine_2.conf", "sunshine_4.conf"]));
    }

    [Fact]
    public void SuggestsAThousandAboveTheDefaultPerInstance()
    {
        Assert.Equal(48989, InstancePlanner.SuggestPort(2, [47989]));
        Assert.Equal(49989, InstancePlanner.SuggestPort(3, [47989, 48989]));
    }

    [Fact]
    public void SkipsPortsWhoseRangeOverlapsAnotherInstance()
    {
        // an instance someone set up by hand at 48980 overlaps 48989's range
        Assert.Equal(49989, InstancePlanner.SuggestPort(2, [47989, 48980]));
    }

    [Fact]
    public void SkipsPortsInUse()
    {
        Assert.Equal(49989, InstancePlanner.SuggestPort(2, [47989], port => port != 48989));
    }

    [Fact]
    public void FallsBackBelowThePreferredPort()
    {
        // instance 5 would prefer 51989, which is taken; 48989 is free again
        Assert.Equal(48989, InstancePlanner.SuggestPort(5, [47989, 49989, 50989], port => port < 51000));
    }

    [Theory]
    [InlineData(47989, 48015, true)]
    [InlineData(47989, 48016, false)]
    [InlineData(48989, 48963, true)]
    [InlineData(48989, 48962, false)]
    public void PortRangesOverlapWithin26(int a, int b, bool overlap)
    {
        Assert.Equal(overlap, Ports.Overlap(a, b));
    }

    [Fact]
    public void MainFilesDefaultToApollosOwn()
    {
        var files = MainFiles.Of(ConfFile.Parse("controller = disabled\n"), ConfigDirectory);

        Assert.Equal(ConfigDirectory + "\\sunshine_state.json", files.State);
        Assert.Equal(ConfigDirectory + "\\sunshine_state.json", files.Credentials);
        Assert.Equal(ConfigDirectory + "\\apps.json", files.Apps);
        Assert.Equal(ConfigDirectory + "\\sunshine.log", files.Log);
    }

    [Fact]
    public void CredentialsFollowAMovedStateFile()
    {
        var files = MainFiles.Of(ConfFile.Parse("file_state = state.json\n"), ConfigDirectory);

        Assert.Equal(ConfigDirectory + "\\state.json", files.Credentials);
    }

    [Fact]
    public void AbsolutePathsStayAsTheyAre()
    {
        var files = MainFiles.Of(ConfFile.Parse("file_apps = D:\\apollo\\apps.json\n"), ConfigDirectory);

        Assert.Equal("D:\\apollo\\apps.json", files.Apps);
    }

    [Fact]
    public void NewConfigCopiesSettingsButNotIdentity()
    {
        var main = ConfFile.Parse("controller = disabled\nport = 47989\nsunshine_name = PC\nkeyboard = disabled\nfile_state = sunshine_state.json\n");
        var files = InstanceFiles.For(ConfigDirectory, 2);

        var conf = InstancePlanner.CreateConfig(main, " Tablet ", 48989, files, MainFiles.Of(main, ConfigDirectory), ownApps: true, streamAudio: true);

        Assert.Equal("disabled", conf.Get("controller"));
        Assert.Equal("disabled", conf.Get("keyboard"));
        Assert.Equal("Tablet", conf.Get("sunshine_name"));
        Assert.Equal("48989", conf.Get("port"));
        Assert.Equal(ConfigDirectory + "\\sunshine_state_2.json", conf.Get("file_state"));
        Assert.Equal(ConfigDirectory + "\\sunshine_state.json", conf.Get("credentials_file"));
        Assert.Equal(ConfigDirectory + "\\sunshine_2.log", conf.Get("log_path"));
        Assert.Equal(ConfigDirectory + "\\apps_2.json", conf.Get("file_apps"));
        Assert.Single(conf.Entries, e => e.Key == "port");
    }

    [Fact]
    public void NewConfigCanShareTheAppList()
    {
        var main = ConfFile.Parse("");
        var conf = InstancePlanner.CreateConfig(main, "Tablet", 48989, InstanceFiles.For(ConfigDirectory, 2), MainFiles.Of(main, ConfigDirectory), ownApps: false, streamAudio: true);

        Assert.Equal(ConfigDirectory + "\\apps.json", conf.Get("file_apps"));
    }

    [Fact]
    public void AScreenOnlyInstanceStreamsNoAudio()
    {
        var main = ConfFile.Parse("controller = disabled\n");
        var conf = InstancePlanner.CreateConfig(main, "Tablet", 48989, InstanceFiles.For(ConfigDirectory, 2), MainFiles.Of(main, ConfigDirectory), ownApps: true, streamAudio: false);

        Assert.Equal("disabled", conf.Get("stream_audio"));
        Assert.False(InstancePlanner.StreamsAudio(conf));
    }

    [Fact]
    public void AudioCanBeTurnedBackOnForOneInstance()
    {
        var main = ConfFile.Parse("stream_audio = disabled\n");
        var conf = InstancePlanner.CreateConfig(main, "Tablet", 48989, InstanceFiles.For(ConfigDirectory, 2), MainFiles.Of(main, ConfigDirectory), ownApps: true, streamAudio: true);

        Assert.Null(conf.Get("stream_audio"));
        Assert.True(InstancePlanner.StreamsAudio(conf));
        Assert.False(InstancePlanner.StreamsAudio(main));
    }
}
