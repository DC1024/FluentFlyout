using FluentFlyoutWPF.Classes.Services;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public class SingleInstanceActivationTests
{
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
