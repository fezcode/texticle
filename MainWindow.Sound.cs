using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace Texticle;

/// <summary>
/// The ambient sound player at the foot of the sidebar: play starts the last mix, the chevron opens the mixer
/// (rain, snow, wind and city, plus overall volume). The mix is saved with the preferences; playback always starts
/// paused when Texticle opens.
/// </summary>
public sealed partial class MainWindow
{
    private const string PlayShape = "M7 4 19 12 7 20Z";
    private const string PauseShape = "M7 5h3v14H7z M14 5h3v14h-3z";
    private const string ChevronUp = "M18 15 12 9 6 15";
    private const string ChevronDown = "M6 9 12 15 18 9";
    private static readonly double[] DefaultSound = [0.6, 0, 0.3, 0, 0.7];

    /// <summary>Rain, snow, wind, city and overall volume, each from 0 to 1.</summary>
    private double[] soundLevels = (double[])DefaultSound.Clone();
    private bool soundMixerOpen;
    private bool loadingSound;
    private AmbientPlayer? ambient;
    private ToggleMenuFlyoutItem soundItem = null!;
    private readonly DispatcherTimer soundSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer soundReleaseTimer = new() { Interval = TimeSpan.FromSeconds(1.2) };

    private Slider[] SoundSliders => [RainSlider, SnowSlider, WindSlider, CitySlider, VolumeSlider];

    private void ConfigureSound()
    {
        ambient = new AmbientPlayer(act => DispatcherQueue.TryEnqueue(() => act()));
        ambient.Failed += message => { Note("Sound stopped: " + message); UpdateSoundBar(); };
        loadingSound = true;
        var sliders = SoundSliders;
        for (int i = 0; i < sliders.Length; i++) sliders[i].Value = Math.Round(soundLevels[i] * 100);
        loadingSound = false;
        ApplySoundLevels();
        Mixer.Visibility = soundMixerOpen ? Visibility.Visible : Visibility.Collapsed;
        soundSaveTimer.Tick += (_, _) => { soundSaveTimer.Stop(); SavePreferences(); };
        soundReleaseTimer.Tick += (_, _) =>
        {
            ambient?.Release();
            if (ambient is not { Open: true, Playing: false }) soundReleaseTimer.Stop();
        };
        Closed += (_, _) => { soundSaveTimer.Stop(); soundReleaseTimer.Stop(); ambient?.Dispose(); };
        UpdateSoundBar();
    }

    private static double[] ReadSoundLevels(double[]? saved) =>
        saved is { Length: 5 } && saved.All(double.IsFinite) ? saved.Select(v => Math.Clamp(v, 0, 1)).ToArray() : (double[])DefaultSound.Clone();

    private void ApplySoundLevels()
    {
        if (ambient == null) return;
        foreach (var sound in Enum.GetValues<Ambient>()) ambient.SetLevel(sound, soundLevels[(int)sound]);
        ambient.SetVolume(soundLevels[4]);
    }

    private void MixChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (loadingSound || ambient == null) return;
        int index = Array.IndexOf(SoundSliders, (Slider)sender);
        if (index < 0) return;
        soundLevels[index] = e.NewValue / 100;
        ApplySoundLevels();
        UpdateSoundBar();
        soundSaveTimer.Stop(); soundSaveTimer.Start();
    }

    private async void SoundClick(object sender, RoutedEventArgs e) => await ToggleSound();

    private async Task ToggleSound()
    {
        if (ambient == null) return;
        if (ambient.Playing)
        {
            ambient.Pause();
            soundReleaseTimer.Stop(); soundReleaseTimer.Start();
        }
        else
        {
            if (soundLevels.Take(4).All(v => v == 0))
            {
                // Nothing in the mix: start from the default blend rather than playing silence.
                loadingSound = true;
                for (int i = 0; i < 4; i++) { soundLevels[i] = DefaultSound[i]; SoundSliders[i].Value = DefaultSound[i] * 100; }
                loadingSound = false;
                ApplySoundLevels();
                SavePreferences();
            }
            if (soundLevels[4] == 0) { soundLevels[4] = DefaultSound[4]; loadingSound = true; VolumeSlider.Value = DefaultSound[4] * 100; loadingSound = false; ApplySoundLevels(); }
            soundReleaseTimer.Stop();
            var playing = ambient.Play();
            UpdateSoundBar();
            await playing;
        }
        UpdateSoundBar();
        PublishMenus();
    }

    private void MixerClick(object sender, RoutedEventArgs e)
    {
        soundMixerOpen = !soundMixerOpen;
        Mixer.Visibility = soundMixerOpen ? Visibility.Visible : Visibility.Collapsed;
        UpdateSoundBar();
        SavePreferences();
    }

    private void UpdateSoundBar()
    {
        bool playing = ambient?.Playing == true;
        SoundGlyph.Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), playing ? PauseShape : PlayShape);
        MixerGlyph.Data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), soundMixerOpen ? ChevronDown : ChevronUp);
        string action = playing ? "Pause ambient sound" : "Play ambient sound";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SoundButton, action);
        ToolTipService.SetToolTip(SoundButton, action);
        string mixer = soundMixerOpen ? "Hide sound mix" : "Show sound mix";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MixerButton, mixer);
        ToolTipService.SetToolTip(MixerButton, mixer);

        string[] names = ["Rain", "Snow", "Wind", "City"];
        var heard = names.Where((_, i) => soundLevels[i] > 0).ToArray();
        SoundLabel.Text = heard.Length == 0 ? "Ambient sound" : string.Join(" · ", heard);
        SoundLabel.Opacity = playing ? 1 : 0.75;
        if (soundItem != null) soundItem.IsChecked = playing;
    }
}
