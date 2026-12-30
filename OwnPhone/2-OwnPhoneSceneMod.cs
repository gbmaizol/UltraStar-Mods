using System;
using System.Collections.Generic;
using System.Linq;
using UniInject;
using UnityEngine;
using UnityEngine.UIElements;

// The game gives a phone that connects to any selected singer without a microphone, also when the phone carries another singer's name,
// and it does not give it to a singer who has another microphone, for example the one of the last time.
// So this looks ten times per second whether every selected singer has the phone with their own name.
// It also makes every new phone listen to soft singing.
public class OwnPhoneSceneMod : ISceneMod
{
    // The app ignores every piece of sound that stays below this percentage of the full level. A new phone starts with the game's 5 percent,
    // but the app records without automatic level, and normal singing only reaches 7 to 10 percent there. So two thirds of the notes left no line.
    private const int LimitOfTheGame = 5;
    private const int LimitForSoftSinging = 1;

    // What was chosen by hand in the microphone dialog since the game was started: name of the singer -> microphone
    private static readonly Dictionary<string, MicProfile> chosen = new Dictionary<string, MicProfile>();

    [Inject]
    private UIDocument uiDocument;

    [Inject]
    private Settings settings;

    [Inject]
    private ServerSideCompanionClientManager clients;

    private readonly HashSet<SongSelectPlayerEntryControl> known = new HashSet<SongSelectPlayerEntryControl>();

    public void OnSceneEntered(SceneEnteredContext sceneEnteredContext)
    {
        if (sceneEnteredContext.Scene != EScene.SongSelectScene)
        {
            return;
        }

        // Hung on the list of the singers, because the root of the window stays when the page changes
        known.Clear();
        SongSelectPlayerListControl list = UnityEngine.Object.FindFirstObjectByType<SongSelectPlayerListControl>();
        VisualElement place = uiDocument.rootVisualElement.Q("playerList");
        if (list == null || place == null)
        {
            Debug.LogWarning("Own Phone: no list of singers found");
            return;
        }
        place.schedule.Execute(() => HandOut(list.PlayerEntryControls.Where(it => it.CanSelectMic).ToList())).Every(100);
    }

    private void HandOut(List<SongSelectPlayerEntryControl> singers)
    {
        singers.Where(it => known.Add(it)).ToList().ForEach(it => NoticeChoice(it));

        // The phone gets this number at the start of every song. Any other number than the game's was chosen by hand and stays.
        foreach (MicProfile phone in settings.MicProfiles.Where(it => IsPhone(it) && it.NoiseSuppression == LimitOfTheGame))
        {
            phone.NoiseSuppression = LimitForSoftSinging;
            Debug.Log("Own Phone: the phone '" + phone.Name + "' hears from " + LimitForSoftSinging + " % of the full level on, not from " + LimitOfTheGame + " %");
        }

        List<MicProfile> phones = settings.MicProfiles.Where(it => it.IsInputFromConnectedClient && it.IsEnabled && it.IsConnected(clients)).ToList();
        foreach (SongSelectPlayerEntryControl singer in singers.Where(it => it.IsSelected.Value && !HasOwn(it) && !IsChosen(it)))
        {
            MicProfile own = phones.FirstOrDefault(it => IsNamedLike(it, singer));
            SongSelectPlayerEntryControl owner = own == null ? null : singers.FirstOrDefault(it => own.Equals(it.MicProfile));
            if (own != null && (owner == null || !IsChosen(owner)))
            {
                if (owner != null)
                {
                    owner.MicProfile = null;
                }
                Give(singer, own);
            }
            else if (own == null && IsPhone(singer.MicProfile) && singers.Any(it => IsNamedLike(singer.MicProfile, it)))
            {
                // Somebody else's phone. Without this the song would begin with it; now the game says that a microphone is missing.
                Give(singer, null);
            }
        }
    }

    private static void Give(SongSelectPlayerEntryControl singer, MicProfile mic)
    {
        Debug.Log("Own Phone: " + singer.PlayerProfile.Name + " gets " + (mic == null ? "no microphone" : "the phone '" + mic.Name + "'")
            + " instead of " + (singer.MicProfile == null ? "none" : "'" + singer.MicProfile.Name + "'"));
        singer.MicProfile = mic;
    }

    private static void NoticeChoice(SongSelectPlayerEntryControl singer)
    {
        Action<MicProfile> then = singer.OnMicProfileSelected;
        singer.OnMicProfileSelected = mic =>
        {
            chosen.Where(it => mic.Equals(it.Value)).Select(it => it.Key).ToList().ForEach(it => chosen.Remove(it));
            chosen[singer.PlayerProfile.Name] = mic;
            Debug.Log("Own Phone: " + singer.PlayerProfile.Name + " chose '" + mic.Name + "'");
            if (then != null)
            {
                then(mic);
            }
        };
    }

    private static bool IsChosen(SongSelectPlayerEntryControl singer)
    {
        MicProfile mic;
        return singer.MicProfile != null && chosen.TryGetValue(singer.PlayerProfile.Name, out mic) && singer.MicProfile.Equals(mic);
    }

    private static bool HasOwn(SongSelectPlayerEntryControl singer)
    {
        return IsPhone(singer.MicProfile) && IsNamedLike(singer.MicProfile, singer);
    }

    private static bool IsPhone(MicProfile mic)
    {
        return mic != null && mic.IsInputFromConnectedClient;
    }

    private static bool IsNamedLike(MicProfile mic, SongSelectPlayerEntryControl singer)
    {
        return string.Equals(mic.Name.Trim(), singer.PlayerProfile.Name.Trim(), StringComparison.InvariantCultureIgnoreCase);
    }
}
