using System.Reflection;
using UniRx;
using UnityEngine;

namespace TvView
{
    // Not a part of the TV view: it is here because the small mods that the game compiles itself can't reach private values.
    // The game drops every beat of a phone that lies before the last one that it got, and it does not put that number back after a jump back in the song.
    // So no phone was heard until the song had passed the old place again.
    public static class PhonesAfterJumpBack
    {
        private static readonly FieldInfo lastBeat = typeof(PlayerMicPitchTracker).GetField("lastAnalyzedBeatFromCompanionClient", BindingFlags.Instance | BindingFlags.NonPublic);

        public static void Repair(SongAudioPlayer song)
        {
            song.JumpBackEventStream.Subscribe(_ =>
            {
                foreach (PlayerMicPitchTracker singer in Object.FindObjectsByType<PlayerMicPitchTracker>(FindObjectsSortMode.None))
                {
                    lastBeat?.SetValue(singer, 0);
                }

                Debug.Log("TV View: the song jumped back, the phones are heard from the new place on");
            }).AddTo(song.gameObject);
        }
    }
}
