using VoiceDive.Platform.Windows;

namespace VoiceDive.App.Tests;

public sealed class VoiceFilterTests
{
    private sealed class Gate(bool allow) : IVoiceprintVerifier
    {
        public bool Enrolled => true;
        public async ValueTask<bool> AcceptAsync(ReadOnlyMemory<float> window, CancellationToken token)
        {
            await Task.Yield();
            Assert.Equal(.2f, window.Span[0]);
            token.ThrowIfCancellationRequested();
            return allow;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyMatchingTranscriptsReachThePlannerAndAudioIsCleared(bool pass)
    {
        float[] samples = [.2f, -.4f];
        var result = await AgentController.VerifyAsync(new Gate(pass), "打开记事本", samples, default);
        Assert.Equal(!pass, result.Rejected);
        Assert.Equal(pass ? "打开记事本" : null, result.Text);
        Assert.All(samples, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public async Task CancellationCannotReleaseATranscriptAndStillClearsTheWindow()
    {
        float[] samples = [.2f, -.4f];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AgentController.VerifyAsync(new Gate(true), "打开记事本", samples, new(true)));
        Assert.All(samples, sample => Assert.Equal(0f, sample));
    }
}
