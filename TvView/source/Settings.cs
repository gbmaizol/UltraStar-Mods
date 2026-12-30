using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UniInject;
using UnityEngine;
using UnityEngine.UIElements;

// Everything that can be chosen. The game keeps the public fields as JSON in the mod's data folder.
public class TvViewModSettings : IModSettings
{
    public string videoLines = "480"; // 720, 480, 360, 240, picture
    public string videoPerSecond = "10"; // 5, 10, 15, 25
    public string sound = "best"; // best, medium, small
    public string menuPicture = "best"; // best, good, small
    public string soundFrom = "tv"; // tv, laptop, both
    public int tvSoundDelayInMillis;
    public int wordsEarlierInMillis;
    public string lastTv = "";
    public int port = 6790;

    [Inject] private ModObjectContext context;

    // A method, because the game copies every property of this class and stumbles over one that can't be set.
    internal bool IsTvSilent() => soundFrom == "laptop"; // a loudspeaker on the laptop's cable, say: then no song has to wait for the TV's sound

    internal Action Changed;
    internal Func<string> Address;
    internal Action ShowDialog;

    public List<IModSettingControl> GetModSettingControls()
    {
        return new List<IModSettingControl>
        {
            new TvView.TextControl(() => $"Address for the TV's browser: {Address?.Invoke()}"),
            new ButtonModSettingControl("Show on the TV ...", _ => ShowDialog?.Invoke()),
            new TvView.ChoiceControl("Music video while singing", () => videoLines, it => Set(() => videoLines = it),
                ("720", "720 lines"), ("480", "480 lines"), ("360", "360 lines"), ("240", "240 lines"), ("picture", "Still picture")),
            new TvView.ChoiceControl("Pictures of the music video per second", () => videoPerSecond, it => Set(() => videoPerSecond = it),
                ("5", "5"), ("10", "10"), ("15", "15"), ("25", "25")),
            new TvView.ChoiceControl("Sound while singing", () => sound, it => Set(() => sound = it),
                ("best", "Best (160 kbit/s)"), ("medium", "Medium (96 kbit/s)"), ("small", "Small (48 kbit/s, mono)")),
            new TvView.ChoiceControl("Picture in song list and menus", () => menuPicture, it => Set(() => menuPicture = it),
                ("best", "Best (as in the game)"), ("good", "Good (720 lines)"), ("small", "Small (540 lines)")),
            new TvView.ChoiceControl("The sound comes from", () => soundFrom, it => Set(() => soundFrom = it),
                ("tv", "TV"), ("laptop", "Laptop"), ("both", "Both")),
            new IntModSettingControl(() => tvSoundDelayInMillis, it => Set(() => tvSoundDelayInMillis = Mathf.Clamp(it, -500, 1000)))
                { Label = "Sound delay of the TV (ms)" },
            new IntModSettingControl(() => wordsEarlierInMillis, it => Set(() => wordsEarlierInMillis = Mathf.Clamp(it, -500, 500)))
                { Label = "Lines and words earlier (ms)" },
        };
    }

    internal void Set(Action change)
    {
        change();
        Save();
        Changed?.Invoke();
    }

    // The game itself writes this file only when it is closed.
    private void Save()
    {
        try
        {
            Directory.CreateDirectory(context.ModPersistentDataFolder);
            File.WriteAllText(Path.Combine(context.ModPersistentDataFolder, "modsettings.json"), JsonConverter.ToJson(this, true));
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"TvView - settings not saved: {ex.Message}");
        }
    }
}

namespace TvView
{
    internal sealed class ChoiceControl : IModSettingControl
    {
        private readonly string label;
        private readonly Func<string> get;
        private readonly Action<string> set;
        private readonly (string value, string text)[] choices;

        public ChoiceControl(string label, Func<string> get, Action<string> set, params (string value, string text)[] choices)
        {
            this.label = label;
            this.get = get;
            this.set = set;
            this.choices = choices;
        }

        public VisualElement CreateVisualElement()
        {
            DropdownField field = new() { label = label, choices = choices.Select(it => it.text).ToList() };
            field.SetValueWithoutNotify(choices.FirstOrDefault(it => it.value == get()).text ?? choices[0].text);
            field.RegisterValueChangedCallback(evt => set(choices.First(it => it.text == evt.newValue).value));
            return field;
        }
    }

    internal sealed class TextControl : IModSettingControl
    {
        private readonly Func<string> text;

        public TextControl(Func<string> text)
        {
            this.text = text;
        }

        public VisualElement CreateVisualElement()
        {
            return new Label(text()) { style = { whiteSpace = WhiteSpace.Normal } };
        }
    }
}
