using StoryPlatform.Application.Features.ReadingSessions;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

public sealed class StorytellingPreferenceModelsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"conversationEnabled\":\"yes\",\"voiceInputMode\":\"Shout\",\"bedtimeMode\":7}")]
    public void Settings_MissingOrCorrupt_FallBackToDefaults(string? json)
    {
        Assert.Equal(StorytellingSettings.Default, StorytellingSettings.Parse(json));
    }

    [Fact]
    public void Settings_RoundTrip_AndDefaultsSerializeAsNull()
    {
        var settings = new StorytellingSettings(false, StorytellingVoiceInputMode.PushToTalk, true);

        Assert.Equal(settings, StorytellingSettings.Parse(settings.ToJson()));
        Assert.Null(StorytellingSettings.Default.ToJson());
        Assert.Equal(new StorytellingSettings(BedtimeMode: true),
            StorytellingSettings.Parse("{\"bedtimeMode\":true,\"futureFlag\":true}"));
    }

    [Theory]
    [InlineData(StorytellingVoiceInputMode.Off, false, false)]
    [InlineData(StorytellingVoiceInputMode.WindowOnly, true, false)]
    [InlineData(StorytellingVoiceInputMode.PushToTalk, false, true)]
    [InlineData(StorytellingVoiceInputMode.WindowAndPushToTalk, true, true)]
    [InlineData(StorytellingVoiceInputMode.HandsFree, true, true)]
    public void Settings_VoiceModeDecidesWhichTurnMayUseTheMicrophone(
        StorytellingVoiceInputMode mode, bool storyteller, bool child)
    {
        var settings = new StorytellingSettings(VoiceInputMode: mode);

        Assert.Equal(storyteller, settings.AllowsVoice(StorytellingInitiators.Storyteller));
        Assert.Equal(child, settings.AllowsVoice(StorytellingInitiators.Child));
    }

    [Theory]
    [InlineData("{\"playbackRate\":0.5}", null)]
    [InlineData("{\"playbackRate\":1.5}", null)]
    [InlineData("{\"playbackRate\":0.93}", 0.95)]
    [InlineData("{\"playbackRate\":1.2}", 1.2)]
    [InlineData("{\"playbackRate\":\"fast\"}", null)]
    public void Preferences_RateOutsideRangeIsIgnoredAndInRangeIsSnapped(string json, double? expected)
    {
        Assert.Equal(expected, StorytellingPreferences.Parse(json).PlaybackRate);
    }

    [Fact]
    public void Preferences_RoundTrip_AndDefaultsSerializeAsNull()
    {
        var preferences = new StorytellingPreferences(0.85, true);

        Assert.Equal(preferences, StorytellingPreferences.Parse(preferences.ToJson()));
        Assert.Null(new StorytellingPreferences().ToJson());
        Assert.Equal(new StorytellingPreferences(), StorytellingPreferences.Parse("{broken"));
    }

    [Theory]
    [InlineData(0.8, true, 0.8)]
    [InlineData(1.05, false, 1.05)]
    [InlineData(1.05, true, 1.0)]
    public void Preferences_EffectiveRate(double rate, bool bedtime, double expected)
    {
        Assert.Equal(expected, new StorytellingPreferences(rate).EffectiveRate(bedtime));
    }

    [Fact]
    public void Preferences_EffectiveRateWithoutChoice_IsNormalOrBedtime()
    {
        Assert.Equal(1.0, new StorytellingPreferences().EffectiveRate(false));
        Assert.Equal(0.9, new StorytellingPreferences().EffectiveRate(true));
    }

    [Theory]
    [InlineData(0.79, false)]
    [InlineData(1.21, false)]
    [InlineData(double.NaN, false)]
    [InlineData(1.12, true)]
    public void Preferences_TryNormalizeRate(double value, bool ok)
    {
        Assert.Equal(ok, StorytellingPreferences.TryNormalizeRate(value, out var rate));
        if (ok) Assert.Equal(1.1, rate);
    }
}
