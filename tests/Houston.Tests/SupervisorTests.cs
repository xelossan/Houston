using Houston.Core;

namespace Houston.Tests;

public class SupervisorTests {
    private static readonly DateTime T0 = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void DoesNothingUntilAsked()
    {
        var supervisor = new Supervisor();

        Assert.Equal(SupervisorAction.None, supervisor.Tick(At(0), running: false));
    }

    [Fact]
    public void StartsWhenAsked()
    {
        var supervisor = new Supervisor();
        supervisor.RequestStart();

        Assert.Equal(SupervisorAction.Start, supervisor.Tick(At(0), running: false));
    }

    [Fact]
    public void WaitsBetweenStarts()
    {
        var supervisor = new Supervisor();
        supervisor.RequestStart();
        supervisor.OnStarted(At(0));

        Assert.Equal(SupervisorAction.None, supervisor.Tick(At(2), running: false));
        Assert.Equal(SupervisorAction.Start, supervisor.Tick(At(5), running: false));
    }

    [Fact]
    public void RestartsAfterACrash()
    {
        var supervisor = new Supervisor();
        supervisor.RequestStart();
        supervisor.OnStarted(At(0));
        supervisor.Tick(At(1), running: true);

        supervisor.OnExited(unchecked((int) 0xC0000005), At(600));

        Assert.Equal(SupervisorAction.Start, supervisor.Tick(At(600), running: false));
    }

    [Fact]
    public void GivesUpWhenItKeepsCrashing()
    {
        var supervisor = new Supervisor();
        supervisor.RequestStart();

        var t = 0.0;
        for (var i = 0; i < Supervisor.MaxStartsInWindow; i++) {
            Assert.Equal(SupervisorAction.Start, supervisor.Tick(At(t), running: false));
            supervisor.OnStarted(At(t));
            supervisor.Tick(At(t + 1), running: true);
            supervisor.OnExited(1, At(t + 2));
            t += 10;
        }

        Assert.Equal(SupervisorAction.GaveUp, supervisor.Tick(At(t), running: false));
        Assert.False(supervisor.WantRunning);
        Assert.Equal(SupervisorAction.None, supervisor.Tick(At(t + 60), running: false));
    }

    [Fact]
    public void ACleanExitThatRespawnsIsARestart()
    {
        var supervisor = new Supervisor();
        supervisor.RequestStart();
        supervisor.OnStarted(At(0));
        supervisor.Tick(At(1), running: true);

        supervisor.OnExited(0, At(100));
        Assert.Equal(SupervisorAction.None, supervisor.Tick(At(102), running: false));
        Assert.Equal(SupervisorAction.None, supervisor.Tick(At(104), running: true));

        Assert.True(supervisor.WantRunning);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Supervisor.ShutdownInProgress)]
    public void ACleanExitWithoutRespawnIsLeftStopped(int exitCode)
    {
        var supervisor = new Supervisor();
        supervisor.RequestStart();
        supervisor.OnStarted(At(0));
        supervisor.Tick(At(1), running: true);

        supervisor.OnExited(exitCode, At(100));

        Assert.Equal(SupervisorAction.None, supervisor.Tick(At(104), running: false));
        Assert.Equal(SupervisorAction.QuitOnItsOwn, supervisor.Tick(At(109), running: false));
        Assert.False(supervisor.WantRunning);
    }

    [Fact]
    public void AdoptsAnInstanceStartedElsewhere()
    {
        var supervisor = new Supervisor();

        supervisor.Tick(At(0), running: true);

        Assert.True(supervisor.WantRunning);
    }

    [Fact]
    public void DoesNotAdoptTheInstanceBeingStopped()
    {
        var supervisor = new Supervisor();
        supervisor.RequestStart();
        supervisor.Tick(At(0), running: true);

        supervisor.RequestStop(At(10));
        supervisor.Tick(At(12), running: true);
        Assert.False(supervisor.WantRunning);

        supervisor.OnExited(0, At(14));
        Assert.Equal(SupervisorAction.None, supervisor.Tick(At(30), running: false));
    }

    [Fact]
    public void AStartRequestClearsTheCrashHistory()
    {
        var supervisor = new Supervisor();
        supervisor.RequestStart();
        for (var i = 0; i < Supervisor.MaxStartsInWindow; i++) supervisor.OnStarted(At(i * 6));
        Assert.Equal(SupervisorAction.GaveUp, supervisor.Tick(At(30), running: false));

        supervisor.RequestStart();

        Assert.Equal(SupervisorAction.Start, supervisor.Tick(At(31), running: false));
    }
}
