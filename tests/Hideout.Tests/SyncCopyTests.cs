using Hideout.Core;

namespace Hideout.Tests;

public class SyncCopyTests
{
    private sealed class Silent : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) { await Task.Delay(Timeout.Infinite, token); return 0; }
    }

    [Fact]
    public async Task Grosse_Dateien_melden_Zwischenstaende_und_kommen_vollstaendig_an()
    {
        var data = new byte[21 << 20];
        new Random(4).NextBytes(data);
        var steps = new List<long>();
        using var target = new MemoryStream();
        await HideoutClient.Copy(new MemoryStream(data), target, TimeSpan.FromSeconds(5), default, steps.Add);
        Assert.Equal(data, target.ToArray());
        Assert.True(steps.Count is >= 4 and <= 6, $"{steps.Count} Meldungen"); Assert.Equal(steps.Order(), steps);
    }

    [Fact]
    public async Task Stille_Verbindung_endet_mit_Meldung_und_Abbruch_bleibt_Abbruch()
    {
        await Assert.ThrowsAsync<HideoutException>(() => HideoutClient.Copy(new Silent(), new MemoryStream(), TimeSpan.FromMilliseconds(50), default));
        using var stop = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HideoutClient.Copy(new Silent(), new MemoryStream(), TimeSpan.FromSeconds(30), stop.Token));
    }
}
