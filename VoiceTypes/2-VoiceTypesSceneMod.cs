using System;
using System.Collections.Generic;
using System.Linq;
using UniInject;
using UniRx;
using UnityEngine;
using UnityEngine.UIElements;

public class VoiceTypesSceneMod : ISceneMod
{
    private const string BadgeName = "voiceTypesBadge";

    // Voice types as in the tags, and the symbol of who has such a voice
    private static readonly Dictionary<string, string> voiceTypeToIcon = new Dictionary<string, string>
    {
        { "soprano", "female" },
        { "mezzo-soprano", "female" },
        { "alto", "female" },
        { "tenor", "male" },
        { "baritone", "male" },
        { "bass", "male" },
    };

    [Inject]
    private SongMetaManager songMetaManager;

    public void OnSceneEntered(SceneEnteredContext sceneEnteredContext)
    {
        if (sceneEnteredContext.Scene != EScene.SongSelectScene)
        {
            return;
        }

        SongRouletteControl songList = UnityEngine.Object.FindFirstObjectByType<SongRouletteControl>();
        if (songList == null)
        {
            Debug.LogWarning($"{nameof(VoiceTypesSceneMod)} - no song list found");
            return;
        }

        songList.EntryControls.ToList().ForEach(tile => ShowVoices(tile));
        songList.CreatedSongSelectEntryControlEventStream
            .Subscribe(tile => ShowVoices(tile))
            .AddTo(songList.gameObject);
        songMetaManager.ReloadedSongMetaEventStream
            .Subscribe(_ => songList.EntryControls.ToList().ForEach(tile => ShowVoices(tile)))
            .AddTo(songList.gameObject);
    }

    private static void ShowVoices(SongSelectEntryControl tile)
    {
        VisualElement picture = tile.VisualElement == null ? null : tile.VisualElement.Q("songImageOuter");
        if (picture == null)
        {
            return;
        }

        // The game uses the same tile again for other songs
        VisualElement badge = picture.Q(BadgeName);
        if (badge == null)
        {
            badge = CreateBadge();
            picture.Add(badge);
        }
        badge.Clear();

        SongSelectSongEntry songEntry = tile.SongSelectEntry as SongSelectSongEntry;
        List<KeyValuePair<string, string>> rows = songEntry == null || songEntry.SongMeta == null
            ? new List<KeyValuePair<string, string>>()
            : GetIconsAndTexts(songEntry.SongMeta.Tag);
        rows.ForEach(row => badge.Add(CreateRow(row.Key, row.Value)));
        badge.style.display = rows.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
    }

    private static List<KeyValuePair<string, string>> GetIconsAndTexts(string tagLine)
    {
        List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>();
        List<string> tags = (tagLine ?? "").Split(',').Select(it => it.Trim().ToLowerInvariant()).ToList();
        List<string> voiceTypes = tags
            .Where(it => it.StartsWith("voice:"))
            .Select(it => it.Substring("voice:".Length).Trim())
            .Where(it => voiceTypeToIcon.ContainsKey(it))
            .ToList();

        if (tags.Contains("no singer"))
        {
            // Only instruments: the voices that the tune suits
            rows.Add(new KeyValuePair<string, string>("music_note", voiceTypes.Count > 0 ? ToTitle(string.Join(", ", voiceTypes)) : "No singer"));
        }
        else if (voiceTypes.Count > 0)
        {
            voiceTypes.ForEach(it => rows.Add(new KeyValuePair<string, string>(voiceTypeToIcon[it], ToTitle(it))));
        }
        else
        {
            if (tags.Contains("sung by a woman") || tags.Contains("sung by both"))
            {
                rows.Add(new KeyValuePair<string, string>("female", "Woman"));
            }
            if (tags.Contains("sung by a man") || tags.Contains("sung by both"))
            {
                rows.Add(new KeyValuePair<string, string>("male", "Man"));
            }
        }
        return rows;
    }

    private static string ToTitle(string text)
    {
        return text.Substring(0, 1).ToUpperInvariant() + text.Substring(1);
    }

    private static VisualElement CreateBadge()
    {
        VisualElement badge = new VisualElement();
        badge.name = BadgeName;
        badge.pickingMode = PickingMode.Ignore;
        badge.style.position = Position.Absolute;
        badge.style.left = 4;
        badge.style.bottom = 4;
        badge.style.paddingLeft = 5;
        badge.style.paddingRight = 8;
        badge.style.paddingTop = 1;
        badge.style.paddingBottom = 1;
        badge.style.backgroundColor = new Color(0, 0, 0, 0.7f);
        badge.style.borderTopLeftRadius = 8;
        badge.style.borderTopRightRadius = 8;
        badge.style.borderBottomLeftRadius = 8;
        badge.style.borderBottomRightRadius = 8;
        return badge;
    }

    private static VisualElement CreateRow(string icon, string text)
    {
        VisualElement row = new VisualElement();
        row.pickingMode = PickingMode.Ignore;
        row.style.flexDirection = FlexDirection.Row;
        row.style.alignItems = Align.Center;

        MaterialIcon symbol = new MaterialIcon();
        symbol.Icon = icon;
        symbol.pickingMode = PickingMode.Ignore;
        symbol.style.fontSize = 18;
        symbol.style.color = Color.white;
        symbol.style.marginRight = 3;
        row.Add(symbol);

        Label label = new Label(text);
        label.pickingMode = PickingMode.Ignore;
        label.AddToClassList("smallFont");
        label.style.color = Color.white;
        row.Add(label);
        return row;
    }
}
