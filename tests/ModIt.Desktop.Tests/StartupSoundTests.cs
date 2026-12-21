using ModIt.Desktop.Services;

namespace ModIt.Desktop.Tests;

/// <summary>The startup sound: built in as a proper WAV Windows can play, copied to the data folder, and the setting remembered.</summary>
public sealed class StartupSoundTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "modit-tests", "sound-" + Guid.NewGuid().ToString("N")[..10]);

    public void Dispose()
    {
        if (Directory.Exists(_home))
        {
            Directory.Delete(_home, recursive: true);
        }
    }

    [Fact]
    public void TheBuiltInSound_IsA16Bit48kHzStereoWav_OfAFewSeconds()
    {
        var wav = StartupSound.Bytes();
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(1, BitConverter.ToInt16(wav, 20)); // PCM
        Assert.Equal(2, BitConverter.ToInt16(wav, 22)); // stereo
        Assert.Equal(48000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));
        var seconds = BitConverter.ToInt32(wav, 40) / (48000.0 * 4);
        Assert.InRange(seconds, 2.0, 4.5);

        // Never clipped: no sample at full scale.
        var peak = 0;
        for (var i = 44; i + 1 < wav.Length; i += 2)
        {
            peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(wav, i)));
        }

        Assert.InRange(peak, 1000, 32000);
    }

    [Fact]
    public void ItIsCopiedToTheDataFolder_AndReplacedWhenDifferent()
    {
        var path = StartupSound.SoundFile(_home);
        Assert.Equal(StartupSound.Bytes(), File.ReadAllBytes(path));

        File.WriteAllBytes(path, new byte[StartupSound.Bytes().Length]); // same size, other content (e.g. an older sound)
        StartupSound.SoundFile(_home);
        Assert.Equal(StartupSound.Bytes(), File.ReadAllBytes(path));
    }

    [Fact]
    public void ItPlaysByDefault_AndCanBeTurnedOff()
    {
        Directory.CreateDirectory(_home);
        Assert.True(StartupSound.Preferences(_home).PlayAtStart);
        StartupSound.Save(_home, new SoundPreferences(PlayAtStart: false));
        Assert.False(StartupSound.Preferences(_home).PlayAtStart);
    }
}
