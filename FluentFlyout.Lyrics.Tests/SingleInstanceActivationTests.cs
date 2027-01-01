using FluentFlyoutWPF.Classes.Services;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public class SingleInstanceActivationTests
{
    [Fact]
    public async Task SimultaneousColdLaunchesElectExactlyOneOwnerAndAllowRestart()
    {
        string name = "FluentFlyout-test-" + Guid.NewGuid();
        using var barrier = new Barrier(4);
        bool Launch()
        {
            Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
            using var activation = new SingleInstanceActivation(name);
            // Hold the mutex until all contenders have finished their non-blocking attempt.
            Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
            return activation.IsPrimary;
        }

        var launches = Enumerable.Range(0, barrier.ParticipantCount)
            .Select(_ => Task.Factory.StartNew(Launch, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        Assert.Single(await Task.WhenAll(launches), primary => primary);
        using var next = new SingleInstanceActivation(name);
        Assert.True(next.IsPrimary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SecondaryExitBeforeListenerPreservesManualRequestOnly(bool minimized)
    {
        string name = "FluentFlyout-test-" + Guid.NewGuid();
        using (var primary = new SingleInstanceActivation(name))
        {
            Assert.True(primary.IsPrimary);
            Exception? error = null;
            var secondaryThread = new Thread(() =>
            {
                try
                {
                    using var secondary = new SingleInstanceActivation(name);
                    Assert.False(secondary.IsPrimary);
                    secondary.SignalExistingInstance(minimized);
                }
                catch (Exception ex) { error = ex; }
            });
            secondaryThread.Start();
            Assert.True(secondaryThread.Join(TimeSpan.FromSeconds(5)));
            Assert.Null(error);
            using var notified = new AutoResetEvent(false);
            primary.Listen(() => notified.Set());
            Assert.Equal(!minimized, notified.WaitOne(minimized ? 200 : 5000));
        }
        using var nextLaunch = new SingleInstanceActivation(name);
        Assert.True(nextLaunch.IsPrimary);
    }
}
