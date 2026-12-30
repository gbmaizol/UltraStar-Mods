using System;
using System.Collections.Generic;
using System.Linq;
using UniInject;
using UnityEngine;
using UnityEngine.UIElements;

public class ScoreTimeSceneMod : ISceneMod
{
    // The game's compiler for mods does not know System.Globalization, and the month must not follow the language of the computer
    private static readonly string[] months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };

    [Inject]
    private UIDocument uiDocument;

    [Inject]
    private Statistics statistics;

    public void OnSceneEntered(SceneEnteredContext sceneEnteredContext)
    {
        if (sceneEnteredContext.Scene != EScene.SingingResultsScene)
        {
            return;
        }

        // Must wait a frame for the UI to be fully initialized
        SingingResultsSceneData sceneData = SceneNavigator.GetSceneDataOrThrow<SingingResultsSceneData>();
        AwaitableUtils.ExecuteAfterDelayInFramesAsync(1, () => ShowTimes(sceneData));
    }

    private void ShowTimes(SingingResultsSceneData sceneData)
    {
        VisualElement root = uiDocument.rootVisualElement;
        List<HighScoreEntry> scores = GetScores(sceneData.SongMetas.LastOrDefault());

        // The page also opens from the song list, for the high scores only. Then nobody has just sung.
        bool justSung = !(sceneData.lastSceneData is SongSelectSceneData);
        Label title = root.Q<Label>("titleLabel");
        Label artist = root.Q<Label>("artistLabel");
        if (justSung && title != null && artist != null)
        {
            Label time = new Label(ToText(GetTimeOfNewScore(scores)));
            time.name = "scoreTimeLabel";
            artist.GetClasses().ToList().ForEach(it => time.AddToClassList(it));
            time.style.fontSize = 14;
            time.style.color = title.resolvedStyle.color;
            artist.parent.Insert(artist.parent.IndexOf(artist) + 1, time);
        }

        // The game fills this list when it is opened, and again for every other difficulty
        VisualElement list = root.Q("highscoreEntryList");
        Label difficulty = root.Q<Label>("currentDifficultyLabel");
        if (list != null && difficulty != null)
        {
            list.schedule.Execute(() => ShowTimesInList(list, scores.Where(it => Translation.Get(it.Difficulty).Value == difficulty.text).ToList())).Every(50);
        }
    }

    private List<HighScoreEntry> GetScores(SongMeta songMeta)
    {
        SongStatistics songStatistics = songMeta == null ? null : StatisticsUtils.GetLocalSongStatistics(statistics, songMeta);
        return songStatistics == null || songStatistics.HighScoreRecord == null || songStatistics.HighScoreRecord.HighScoreEntries == null
            ? new List<HighScoreEntry>()
            : songStatistics.HighScoreRecord.HighScoreEntries.ToList();
    }

    // The game stores a score just before this page opens. It stores none if the song was left before its last note.
    private static DateTime GetTimeOfNewScore(List<HighScoreEntry> scores)
    {
        DateTime now = DateTime.Now;
        DateTime newest = scores.Select(it => ToLocal(it.DateTime)).DefaultIfEmpty(DateTime.MinValue).Max();
        return now - newest < TimeSpan.FromSeconds(20) ? newest : now;
    }

    private static void ShowTimesInList(VisualElement list, List<HighScoreEntry> scores)
    {
        List<VisualElement> rows = list.Query("highscoreEntryUiRoot").ToList();
        List<object> shown = rows.Select(row => row.userData).Where(it => it != null).ToList();
        foreach (VisualElement row in rows.Where(it => it.userData == null))
        {
            HighScoreEntry score = scores.FirstOrDefault(it => !shown.Contains(it)
                && it.PlayerName == row.Q<Label>("playerNameLabel").text
                && it.Score.ToString() == row.Q<Label>("scoreLabel").text);
            if (score != null)
            {
                row.userData = score;
                shown.Add(score);
                row.Q<Label>("dateLabel").text = ToText(ToLocal(score.DateTime));
            }
        }
    }

    private static DateTime ToLocal(DateTime time)
    {
        return time.Kind == DateTimeKind.Utc ? time.ToLocalTime() : time;
    }

    private static string ToText(DateTime time)
    {
        return $"{time.Year}{months[time.Month - 1]}{time.Day:00} - {time.Hour:00}:{time.Minute:00}:{time.Second:00}";
    }
}
