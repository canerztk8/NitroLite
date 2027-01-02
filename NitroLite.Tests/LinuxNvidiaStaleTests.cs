using NitroLite.Linux;
using NitroLite.Linux.Sysfs;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The <c>nvidia-smi</c> reader when the tool stops answering: an old temperature is not a temperature, and a tool
/// that keeps failing is asked less often. Fake runner, fake clock, in-memory sysfs; no process is started.
/// </summary>
public class LinuxNvidiaStaleTests
{
    private const string Device = "/sys/bus/pci/devices/0000:01:00.0";
    private const string Good = "NVIDIA GeForce RTX 4060 Laptop GPU, 90, 3, 500, 8188, 1200, 12.5";

    [Theory]
    [InlineData(9, "")]                                       // driver/library mismatch
    [InlineData(-1, "")]                                      // timed out, or the tool is gone
    [InlineData(0, "")]                                       // answered nothing
    [InlineData(0, "Unable to determine the device handle")]  // garbage
    [InlineData(0, "X, [N/A], 0, 0, 0, 0, 0")]                // the right shape without a temperature
    public async Task AReadingThatStopsBeingRefreshedIsReportedAbsent(int exitCode, string output)
    {
        var rig = new Rig();
        await rig.PollAsync();
        Assert.Equal(90, rig.Gpu.Latest()?.TemperatureC);

        rig.Runner.Answer = new CommandResult(exitCode, output, "");
        for (int i = 0; i < 30; i++) await rig.StepAsync(1);

        var sample = rig.Gpu.Latest();
        Assert.Equal(0, sample?.TemperatureC);
        Assert.Equal("NVIDIA GeForce RTX 4060 Laptop GPU", sample?.Name);
    }

    [Theory]
    [InlineData(1)] // window open or overlay on
    [InlineData(5)] // tray
    public async Task AToolThatAnswersNeverLeavesAGap(int tickSeconds)
    {
        var rig = new Rig();
        await rig.PollAsync();

        for (int i = 0; i < 200; i++)
        {
            await rig.StepAsync(tickSeconds);
            Assert.Equal(90, rig.Gpu.Latest()?.TemperatureC);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task OneFailedQueryDoesNotBlankTheReading(int tickSeconds)
    {
        var rig = new Rig();
        await rig.PollAsync();

        rig.Runner.FailOnRun = 2;
        for (int elapsed = 0; elapsed < 60; elapsed += tickSeconds)
        {
            await rig.StepAsync(tickSeconds);
            Assert.Equal(90, rig.Gpu.Latest()?.TemperatureC);
        }

        Assert.True(rig.Runner.Runs > 2);
    }

    [Fact]
    public async Task AToolThatKeepsFailingIsAskedLessOftenUntilItAnswers()
    {
        var rig = new Rig();
        rig.Runner.Answer = new CommandResult(9, "", "NVML mismatch");

        for (int i = 0; i < 3600; i++) await rig.StepAsync(1);
        Assert.InRange(rig.Runner.Runs, 60, 65);

        // The second hour is the settled rate: one a minute.
        int before = rig.Runner.Runs;
        for (int i = 0; i < 3600; i++) await rig.StepAsync(1);
        Assert.InRange(rig.Runner.Runs - before, 59, 61);

        // It comes back: noticed within the longest wait, and the normal rate returns at once.
        rig.Runner.Answer = new CommandResult(0, Good, "");
        for (int i = 0; i < 61; i++) await rig.StepAsync(1);
        Assert.Equal(90, rig.Gpu.Latest()?.TemperatureC);

        before = rig.Runner.Runs;
        for (int i = 0; i < 80; i++) await rig.StepAsync(1);
        Assert.InRange(rig.Runner.Runs - before, 8, 11);
    }

    [Fact]
    public async Task ACardThatWakesIsAskedAtOnceWhateverFailedBeforeItSlept()
    {
        var rig = new Rig();
        await rig.PollAsync();
        rig.Runner.Answer = new CommandResult(9, "", "NVML mismatch");
        for (int i = 0; i < 570; i++) await rig.StepAsync(1);

        rig.Fs.WithFile(Device + "/power/runtime_status", "suspended\n");
        await rig.StepAsync(1);
        rig.Fs.WithFile(Device + "/power/runtime_status", "active\n");
        rig.Runner.Answer = new CommandResult(0, Good, "");

        // No longer than the normal interval between two queries.
        for (int i = 0; i < 9; i++) await rig.StepAsync(1);

        Assert.Equal(90, rig.Gpu.Latest()?.TemperatureC);
    }

    [Fact]
    public async Task SettingTheWallClockBackDoesNotKeepAnOldReadingAlive()
    {
        var rig = new Rig();
        await rig.PollAsync();
        rig.Runner.Answer = new CommandResult(9, "", "NVML mismatch");

        rig.Clock.Sleep(TimeSpan.FromHours(-1));
        for (int i = 0; i < 30; i++) await rig.StepAsync(1);

        Assert.Equal(0, rig.Gpu.Latest()?.TemperatureC);
    }

    [Fact]
    public async Task ASleptThroughGapAgesTheReadingAndAsksAgainAtOnce()
    {
        var rig = new Rig();
        await rig.PollAsync();
        int before = rig.Runner.Runs;

        // The monotonic clock stands still while a Linux machine sleeps; only the wall clock moves.
        rig.Clock.Sleep(TimeSpan.FromHours(1));

        Assert.Equal(0, rig.Gpu.Latest()?.TemperatureC);
        await rig.Gpu.Pending;
        Assert.Equal(before + 1, rig.Runner.Runs);
        Assert.Equal(90, rig.Gpu.Latest()?.TemperatureC);
    }

    [Fact]
    public async Task AHungQueryLeavesNoReadingAndStartsNoSecondProcess()
    {
        var rig = new Rig();
        await rig.PollAsync();

        using var release = new ManualResetEventSlim();
        rig.Runner.Hold = release;
        try
        {
            for (int i = 0; i < 60; i++)
            {
                rig.Clock.Advance(TimeSpan.FromSeconds(1));
                rig.Gpu.Latest();
            }

            Assert.Equal(0, rig.Gpu.Latest()?.TemperatureC);
        }
        finally
        {
            release.Set();
        }

        await rig.Gpu.Pending;
        Assert.Equal(2, rig.Runner.Runs);
    }

    [Fact]
    public void AMissingToolIsNeverStarted()
    {
        var runner = new Runner { Installed = false };
        var gpu = new LinuxNvidiaGpu(Rig.Card(), runner);

        Assert.False(gpu.IsAvailable);
        Assert.Null(gpu.Latest());
        Assert.Equal(0, runner.Runs);
    }

    internal sealed class Rig
    {
        public Rig()
        {
            Gpu = new LinuxNvidiaGpu(Fs, Runner, Clock);
        }

        public InMemorySysfsFileSystem Fs { get; } = Card();
        public Runner Runner { get; } = new();
        public Clock Clock { get; } = new();
        public LinuxNvidiaGpu Gpu { get; }

        public static InMemorySysfsFileSystem Card()
        {
            var fs = new InMemorySysfsFileSystem();
            fs.WithFile(Device + "/vendor", "0x10de\n");
            fs.WithFile(Device + "/class", "0x030000\n");
            fs.WithFile(Device + "/power/runtime_status", "active\n");
            return fs;
        }

        public async Task PollAsync()
        {
            Gpu.Latest();
            await Gpu.Pending;
        }

        public Task StepAsync(int seconds)
        {
            Clock.Advance(TimeSpan.FromSeconds(seconds));
            return PollAsync();
        }
    }

    internal sealed class Clock : TimeProvider
    {
        private long _monotonic = TimeSpan.TicksPerDay;
        private DateTimeOffset _wall = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _monotonic;
        public override DateTimeOffset GetUtcNow() => _wall;

        public void Advance(TimeSpan by)
        {
            _monotonic += by.Ticks;
            _wall += by;
        }

        public void Sleep(TimeSpan by) => _wall += by;
    }

    internal sealed class Runner : ICommandRunner
    {
        private int _runs;

        public CommandResult Answer { get; set; } = new(0, Good, "");
        public ManualResetEventSlim? Hold { get; set; }
        public int FailOnRun { get; set; }
        public bool Installed { get; set; } = true;
        public int Runs => Volatile.Read(ref _runs);

        public string? Find(string name) => Installed ? "/usr/bin/" + name : null;

        public CommandResult Run(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            int run = Interlocked.Increment(ref _runs);
            Hold?.Wait(TimeSpan.FromSeconds(10));
            return run == FailOnRun ? CommandResult.NotRun("nvidia-smi timed out.") : Answer;
        }
    }
}
