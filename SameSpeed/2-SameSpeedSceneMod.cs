using System;
using System.Collections.Generic;
using System.Linq;
using UniInject;
using UniRx;
using UnityEngine;
using UnityEngine.UIElements;

public class SameSpeedSceneMod : ISceneMod
{
    // The whole width stands for the time that 95 % of the song's lines don't exceed, but for 4 seconds at least.
    // The few longer lines fill the width as before. The mod "TV View" uses the same rule (Singing.cs, FullWidthInBeats).
    private const double MinFullWidthInMillis = 4000;
    private const double ShareOfLines = 0.95;

    [Inject]
    private UIDocument uiDocument;

    [Inject]
    private Settings settings;

    public void OnSceneEntered(SceneEnteredContext sceneEnteredContext)
    {
        if (sceneEnteredContext.Scene != EScene.SingScene
            || settings.NoteDisplayMode != ENoteDisplayMode.SentenceBySentence)
        {
            return;
        }

        SingSceneControl singSceneControl = sceneEnteredContext.SceneInjector.GetValueForInjectionKey<SingSceneControl>();
        // Must wait a frame for the UI to be fully initialized
        AwaitableUtils.ExecuteAfterDelayInFramesAsync(1, () => UseSameSpeed(singSceneControl));
    }

    private void UseSameSpeed(SingSceneControl singSceneControl)
    {
        List<PlayerControl> singers = singSceneControl.PlayerControls.ToList();
        double fullWidthInBeats = GetFullWidthInBeats(singSceneControl.SongMeta, singers.Select(it => it.Voice).Distinct());
        foreach (VisualElement row in uiDocument.rootVisualElement.Q("playerUiContainer").Query("playerUiRoot").ToList())
        {
            PlayerControl singer = row.userData as PlayerControl;
            if (singer != null)
            {
                UseSameSpeed(singer, row.Q("noteContainer"), fullWidthInBeats);
            }
        }
        Debug.Log($"{nameof(SameSpeedSceneMod)} - the whole width stands for {fullWidthInBeats * SongMetaBpmUtils.MillisPerBeat(singSceneControl.SongMeta):0} ms");
    }

    private static void UseSameSpeed(PlayerControl singer, VisualElement noteContainer, double fullWidthInBeats)
    {
        // The game places everything in percent of this width. So notes, sung line and stars move into a box, which is as wide as the line of the song is long.
        // Only the horizontal lines stay as they are.
        VisualElement box = new VisualElement();
        box.name = "sameSpeedBox";
        box.pickingMode = PickingMode.Ignore;
        box.style.position = new StyleEnum<Position>(Position.Absolute);
        box.style.top = new StyleLength(0f);
        box.style.height = Length.Percent(100);
        List<VisualElement> children = noteContainer.Children().Where(it => it.name != "noteLines").ToList();
        noteContainer.Add(box);
        children.ForEach(it => box.Add(it));

        SetWidth(box, singer.GetDisplaySentence(), fullWidthInBeats);
        singer.PlayerUiControl.NoteDisplayer.TargetNoteControlCreatedEventStream
            .Subscribe(evt => SetWidth(box, evt.TargetNoteControl.Note.Sentence, fullWidthInBeats));
    }

    private static void SetWidth(VisualElement box, Sentence sentence, double fullWidthInBeats)
    {
        double part = sentence == null ? 1 : Math.Min(1, Math.Max(1, sentence.MaxBeat - sentence.MinBeat) / fullWidthInBeats);
        box.style.width = Length.Percent((float)(100 * part));
        box.style.left = Length.Percent((float)(50 * (1 - part)));
    }

    private static double GetFullWidthInBeats(SongMeta song, IEnumerable<Voice> voices)
    {
        List<int> lengths = voices.SelectMany(it => it.Sentences).Where(it => it.Notes.Count > 0).Select(it => it.MaxBeat - it.MinBeat).OrderBy(it => it).ToList();
        int usual = lengths.Count == 0 ? 0 : lengths[(int)Math.Ceiling(ShareOfLines * lengths.Count) - 1];
        return Math.Max(usual, MinFullWidthInMillis / SongMetaBpmUtils.MillisPerBeat(song));
    }
}
