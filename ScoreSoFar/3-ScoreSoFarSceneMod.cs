using System;
using System.Collections.Generic;
using System.Linq;
using UniInject;
using UniRx;
using UnityEngine;

// The game divides the points of a song that was left in its middle by the points of the whole song, so half of a perfect song gives only 5000.
// This divides them by the points that could be won until then. A song that was sung to its last note is left alone, and so are the records.
public class ScoreSoFarSceneMod : ISceneMod
{
    [Inject]
    private SceneNavigator sceneNavigator;

    public void OnSceneEntered(SceneEnteredContext sceneEnteredContext)
    {
        if (sceneEnteredContext.Scene != EScene.SingScene)
        {
            return;
        }

        SingSceneControl song = sceneEnteredContext.SceneInjector.GetValueForInjectionKey<SingSceneControl>();
        SingSceneData songData = sceneEnteredContext.SceneInjector.GetValueForInjectionKey<SingSceneData>();
        SingSceneFinisher finisher = sceneEnteredContext.SceneInjector.GetValueForInjectionKey<SingSceneFinisher>();
        SingSceneMedleyControl medley = sceneEnteredContext.SceneInjector.GetValueForInjectionKey<SingSceneMedleyControl>();

        // The game creates the singers a moment after this
        List<ScoreSoFarSinger> singers = new List<ScoreSoFarSinger>();
        AwaitableUtils.ExecuteAfterDelayInFramesAsync(1, () => singers.AddRange(song.PlayerControls.Select(it => new ScoreSoFarSinger(it, medley))));

        sceneNavigator.BeforeSceneChangeEventStream.Subscribe(evt =>
        {
            SingingResultsSceneData results = evt.SceneData as SingingResultsSceneData;
            if (evt.NextScene == EScene.SingingResultsScene && results != null && !finisher.IsSongFinished && !IsAfterLastNote(song))
            {
                ShowScoreSoFar(song, songData, results, singers);
            }
        }).AddTo(song.gameObject);
    }

    // From here on the game counts a song as sung, and stores its score
    private static bool IsAfterLastNote(SingSceneControl song)
    {
        return song.PlayerControls.All(it => it.GetLastNoteInSong() == null || song.CurrentBeat >= it.GetLastNoteInSong().EndBeat);
    }

    private static void ShowScoreSoFar(SingSceneControl song, SingSceneData songData, SingingResultsSceneData results, List<ScoreSoFarSinger> singers)
    {
        List<SingingResultsPlayerScore> scores = new List<SingingResultsPlayerScore>();
        foreach (ScoreSoFarSinger singer in singers)
        {
            PlayerProfile profile = singer.Control.PlayerProfile;
            double[] won = singer.GetWon();
            double possible = singer.GetPossible(song.SongMeta, song.PositionInMillis);

            // The earlier songs of a medley were sung to their end
            List<ISingingResultsPlayerScore> earlier;
            if (songData.IsMedley && songData.PlayerProfileToScoreDataMap.TryGetValue(profile, out earlier))
            {
                won[0] += earlier.Sum(it => it.NormalNotesTotalScore);
                won[1] += earlier.Sum(it => it.GoldenNotesTotalScore);
                won[2] += earlier.Sum(it => it.PerfectSentenceBonusTotalScore);
                possible += PlayerScoreControl.maxScore * earlier.Count;
            }

            ISingingResultsPlayerScore whole = singer.Control.PlayerScoreControl.PlayerScore;
            SingingResultsPlayerScore score = ToScore(won, possible, whole.ModTotalScore);
            scores.Add(score);
            Debug.Log("Score So Far: " + profile.Name + " won " + Math.Round(won.Sum()) + " of " + Math.Round(possible) + " points until "
                + Math.Round(song.PositionInMillis / 1000, 1) + " s: " + ((ISingingResultsPlayerScore)score).TotalScore + " instead of " + whole.TotalScore);
        }

        if (song.IsCommonScore && results.PlayerProfiles.Count == 1 && scores.Count > 0)
        {
            SingingResultsPlayerScore common = new SingingResultsPlayerScore();
            common.NormalNotesTotalScore = (int)scores.Average(it => it.NormalNotesTotalScore);
            common.GoldenNotesTotalScore = (int)scores.Average(it => it.GoldenNotesTotalScore);
            common.PerfectSentenceBonusTotalScore = (int)scores.Average(it => it.PerfectSentenceBonusTotalScore);
            common.ModTotalScore = (int)scores.Average(it => it.ModTotalScore);
            results.AddPlayerScores(results.PlayerProfiles[0], common);
            return;
        }

        for (int i = 0; i < singers.Count; i++)
        {
            results.AddPlayerScores(singers[i].Control.PlayerProfile, scores[i]);
        }
    }

    private static SingingResultsPlayerScore ToScore(double[] won, double possible, int modScore)
    {
        double factor = possible <= 0 ? 0 : PlayerScoreControl.maxScore / possible;
        int total = (int)Math.Min(PlayerScoreControl.maxScore, Math.Round(factor * won.Sum()));
        int[] parts = won.Select(it => (int)(factor * it)).ToArray();
        parts[Array.IndexOf(won, won.Max())] += total - parts.Sum();

        SingingResultsPlayerScore score = new SingingResultsPlayerScore();
        score.NormalNotesTotalScore = parts[0];
        score.GoldenNotesTotalScore = parts[1];
        score.PerfectSentenceBonusTotalScore = parts[2];
        score.ModTotalScore = modScore;
        return score;
    }
}
