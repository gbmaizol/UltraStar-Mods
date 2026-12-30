using System;
using System.Collections.Generic;
using System.Linq;
using UniInject;
using UnityEngine;
using UnityEngine.UIElements;

public class OneRowPerSingerSceneMod : ISceneMod
{
    // The bars are 1/7 of a row high ("Few" lines in the game's own menu), because a row is low with so many singers.
    private const int MaxLineCount = 7;

    [Inject]
    private UIDocument uiDocument;

    [Inject]
    private Settings settings;

    public void OnSceneEntered(SceneEnteredContext sceneEnteredContext)
    {
        if (sceneEnteredContext.Scene != EScene.SingScene)
        {
            return;
        }

        // Up to 3 singers the game uses rows by itself. From 4 on it makes sqrt(singers) columns (SingSceneControl.PreparePlayerUiLayout).
        int singers = SceneNavigator.GetSceneDataOrThrow<SingSceneData>().SingScenePlayerData.SelectedPlayerProfiles.Count;
        if (singers <= 3)
        {
            return;
        }

        // Must wait a frame for the UI to be fully initialized
        AwaitableUtils.ExecuteAfterDelayInFramesAsync(1, () => UseRows());
    }

    private void UseRows()
    {
        VisualElement root = uiDocument.rootVisualElement;
        VisualElement container = root.Q("playerUiContainer");
        List<VisualElement> rows = container.Query("playerUiRoot").ToList();
        List<VisualElement> columns = container.Children().Where(it => it.Q("playerUiRoot") != null).ToList();
        List<VisualElement> infos = root.Query("playerInfoContainer").ToList();

        container.style.flexDirection = FlexDirection.Column;
        foreach (VisualElement row in rows)
        {
            container.Add(row);

            // The same height for everybody, whatever is inside
            row.style.flexBasis = new StyleLength(0f);
            row.style.paddingTop = new StyleLength(3f);
            row.style.paddingBottom = new StyleLength(3f);

            // Picture, name and score from the lower edge of the screen to the left of the singer's own bars
            row.RemoveFromClassList("singScenePlayerUiSmall");
            VisualElement info = infos.FirstOrDefault(it => it.userData != null && it.userData == row.userData);
            VisualElement place = row.Q("PlayerInfoUi");
            if (info != null && place != null)
            {
                place.Add(info);
                place.style.width = new StyleLength(190f);
                place.style.flexShrink = new StyleFloat(0f);
            }

            PlayerControl singer = row.userData as PlayerControl;
            if (singer != null && settings.NoteDisplayMode == ENoteDisplayMode.SentenceBySentence)
            {
                int lineCount = settings.NoteDisplayLineCount;
                singer.PlayerUiControl.NoteDisplayer.SetLineCount(lineCount <= 0 ? MaxLineCount : Math.Min(lineCount, MaxLineCount));
            }
        }
        columns.ForEach(column => column.RemoveFromHierarchy());
        Debug.Log($"{nameof(OneRowPerSingerSceneMod)} - {rows.Count} rows, {columns.Count} columns removed");
    }
}
