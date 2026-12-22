using System.IO;
using System.Net.Sockets;
using System.Text;
using NitroLite.Linux;
using Xunit;
using static NitroLite.Tests.LinuxHelperTests;

namespace NitroLite.Tests;

/// <summary>
/// L2: a one-shot <c>NitroLite --fan max|custom</c> on Linux goes through the root helper, which hands a manual fan
/// back to the firmware when its client goes away. Protocol 2 lets such a write ask to be left in place, as the Windows
/// helper does for the same command; the window and an MCP session keep the hand-back. These tests set the
/// process-wide <see cref="LinuxHelperClient.LeaveFansOnDisconnect"/> and reset it in a finally; the assembly already
/// runs its tests one at a time (TestIsolation.cs), and the collection keeps them so if that ever changes.
/// </summary>
[Collection("LinuxHelperLeaveFans")]
public class LinuxHelperLeaveFansTests
{
    [Fact]
    public async Task AOneShotFanWrite_StaysAfterTheCommandExits_AndAfterTheHelperStops()
    {
        var root = AsRoot();
        var (listener, socketPath) = Listen();
        using (listener)
        using (var server = new LinuxHelperServer(listener, Policy(Machine()), root, new Allow(), TimeSpan.FromSeconds(30)))
        {
            using var stop = new CancellationTokenSource();
            var serving = server.RunAsync(stop.Token);
            try
            {
                LinuxHelperClient.LeaveFansOnDisconnect = true;
                var command = new LinuxHelperClient(socketPath);
                Assert.True(command.SupportsLeavingFans);
                Assert.True(command.Write(Pwm1Enable, "1").Ok);
                Assert.True(command.Write(Pwm1, "255").Ok);

                command.Dispose(); // the --fan command exits
                await Task.Delay(300);
                Assert.Equal("1", root.Peek(Pwm1Enable)?.Trim());
            }
            finally
            {
                LinuxHelperClient.LeaveFansOnDisconnect = false;
                await stop.CancelAsync();
                await serving;
                File.Delete(socketPath);
            }

            // The helper's own exit (idle, or systemctl stop) hands back only the fans it still owns.
            Assert.Equal("1", root.Peek(Pwm1Enable)?.Trim());
        }
    }

    [Fact]
    public async Task AWindowThatStillOwnsTheFan_StillHandsItBackWhenItGoes()
    {
        var root = AsRoot();
        var (listener, socketPath) = Listen();
        using (listener)
        using (var server = new LinuxHelperServer(listener, Policy(Machine()), root, new Allow(), TimeSpan.FromSeconds(30)))
        {
            using var stop = new CancellationTokenSource();
            var serving = server.RunAsync(stop.Token);
            try
            {
                var window = new LinuxHelperClient(socketPath);
                Assert.True(window.Write(Pwm1Enable, "1").Ok);

                LinuxHelperClient.LeaveFansOnDisconnect = true;
                var command = new LinuxHelperClient(socketPath);
                Assert.True(command.Write(Pwm1Enable, "1").Ok);
                LinuxHelperClient.LeaveFansOnDisconnect = false;
                command.Dispose();
                await Task.Delay(300);
                Assert.Equal("1", root.Peek(Pwm1Enable)?.Trim());

                window.Dispose(); // the window crashed: its fan goes back to the firmware
                await Phase3Fakes.WaitUntilAsync(() => root.Peek(Pwm1Enable)?.Trim() == "2", 20000);
                Assert.Equal("2", root.Peek(Pwm1Enable)?.Trim());
            }
            finally
            {
                LinuxHelperClient.LeaveFansOnDisconnect = false;
                await stop.CancelAsync();
                await serving;
                File.Delete(socketPath);
            }
        }
    }

    [Fact]
    public async Task AFanTheCommandOwned_ThenLeft_StaysAfterTheHelperStops()
    {
        var root = AsRoot();
        var (listener, socketPath) = Listen();
        using (listener)
        using (var server = new LinuxHelperServer(listener, Policy(Machine()), root, new Allow(), TimeSpan.FromSeconds(30)))
        {
            using var stop = new CancellationTokenSource();
            var serving = server.RunAsync(stop.Token);
            try
            {
                var command = new LinuxHelperClient(socketPath);
                Assert.True(command.Write(Pwm1Enable, "1").Ok); // owned, as an ordinary write

                LinuxHelperClient.LeaveFansOnDisconnect = true;
                Assert.True(command.Write(Pwm1Enable, "1").Ok); // then left
                LinuxHelperClient.LeaveFansOnDisconnect = false;

                command.Dispose();
                await Task.Delay(300);
                Assert.Equal("1", root.Peek(Pwm1Enable)?.Trim());
            }
            finally
            {
                LinuxHelperClient.LeaveFansOnDisconnect = false;
                await stop.CancelAsync();
                await serving;
                File.Delete(socketPath);
            }

            Assert.Equal("1", root.Peek(Pwm1Enable)?.Trim()); // not taken back on the helper's own exit
        }
    }

    [Theory]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("false")]
    public async Task OnlyALiteralTrue_LeavesTheFan(string leave)
    {
        var root = AsRoot();
        var (listener, socketPath) = Listen();
        using (listener)
        using (var server = new LinuxHelperServer(listener, Policy(Machine()), root, new Allow(), TimeSpan.FromSeconds(30)))
        {
            using var stop = new CancellationTokenSource();
            var serving = server.RunAsync(stop.Token);
            try
            {
                using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
                {
                    socket.Connect(new UnixDomainSocketEndPoint(socketPath));
                    socket.ReceiveTimeout = 20000;
                    socket.Send(Encoding.UTF8.GetBytes(
                        $"{{\"op\":\"write\",\"path\":\"{Pwm1Enable}\",\"value\":\"1\",\"leaveFans\":{leave}}}\n"));
                    var buffer = new byte[256];
                    var read = socket.Receive(buffer);
                    Assert.Contains("\"ok\":true", Encoding.UTF8.GetString(buffer, 0, read));
                }

                await Phase3Fakes.WaitUntilAsync(() => root.Peek(Pwm1Enable)?.Trim() == "2", 20000);
                Assert.Equal("2", root.Peek(Pwm1Enable)?.Trim());
            }
            finally
            {
                await stop.CancelAsync();
                await serving;
                File.Delete(socketPath);
            }
        }
    }

    [Theory]
    [InlineData("{\"ok\":true,\"version\":1,\"paths\":[]}")]
    [InlineData("{\"ok\":true,\"paths\":[]}")]
    public async Task AHelperFromBeforeProtocolTwo_IsReportedAsUnableToLeaveTheFan(string answer)
    {
        var (listener, socketPath) = Listen();
        using (listener)
        {
            var serving = Task.Run(() =>
            {
                using var peer = listener.Accept();
                var buffer = new byte[256];
                try
                {
                    while (peer.Receive(buffer) > 0) peer.Send(Encoding.UTF8.GetBytes(answer + "\n"));
                }
                catch (SocketException)
                {
                    // The client closed its end.
                }
            });

            try
            {
                using var client = new LinuxHelperClient(socketPath);
                Assert.False(client.SupportsLeavingFans);
            }
            finally
            {
                await serving.WaitAsync(TimeSpan.FromSeconds(5));
                File.Delete(socketPath);
            }
        }
    }
}

[CollectionDefinition("LinuxHelperLeaveFans", DisableParallelization = true)]
public class LinuxHelperLeaveFansGroup { }
