using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommonOnlineMultiplayer;
using Newtonsoft.Json;
using UniRx;
using UnityEngine;

namespace TvView
{
    // One song that is being sung: what the TV has to know to play and draw it itself.
    internal sealed class Singing
    {
        private static int lastId;

        public readonly string Id = (++lastId).ToString();
        public readonly List<string> Faces = new();
        public string PicturePath { get; private set; }

        private readonly Bridge bridge;
        private readonly SingSceneControl scene;
        private readonly SongAudioPlayer player;
        private readonly SongMeta song;
        private readonly SongClock clock = new();
        private readonly List<IDisposable> subscriptions = new();
        private readonly List<PlayerControl> players;
        private readonly Dictionary<RecordedNote, int> noteIds = new();
        private readonly Dictionary<int, (int beat, string message)> notes = new();
        private readonly string songMessage;
        private string soundMessage;
        private string pictureMessage;
        private string volumeMessage;
        private string clockMessage;
        private int toldEpoch;
        private double toldAt;
        private double toldPosition;
        private bool toldRuns;
        private float volume = -1;
        private string soundPath;
        private bool soundFailed;
        private bool isCompared;
        private bool isExact; // the shift is no longer a guess
        private double shift; // in ms: what the game plays at second 20 lies in the sound file at second 20 + shift
        private double end;
        private string filmMessage;
        private bool closed;

        // At its start the song waits until the TV is ready. Then both get the same moment to begin, a little ahead.
        private const double longestWait = 8000; // ms
        private const double notice = 600; // ms from telling the TV until the song begins: its player needs 300, the rest is for the network
        private const double calm = 60; // ms without a stumble until the TV is told: the game loads a song in one go, for up to a second
        private const double longestMeasurement = 500; // ms: how long the start waits for the exact shift, which takes about 250 when a song is new
        private static double startLag = 90; // ms from "play" until the game's song moves (learned)
        private double waitsSince;
        private double beginsAt; // the moment that was told, until the game's clock runs
        private (double at, double position) begun; // the same, until the game's clock is exact and shows how well the moment was met
        private bool isAtRest;
        private double readyAt; // since when the TV is ready
        private double stumbledAt; // while it loads, the game would miss the moment
        private bool hasSaidSo;

        public bool IsWaiting => waitsSince > 0;

        public Singing(Bridge bridge, SingSceneControl scene, bool waits)
        {
            waitsSince = waits ? Clock.NowMs : 0;
            this.bridge = bridge;
            this.scene = scene;
            player = scene.songAudioPlayer;
            song = scene.SongMeta;
            players = scene.PlayerControls.ToList();
            songMessage = Describe();
            bridge.Send(songMessage);
            Follow();
            FindPicture();
            ChooseSound();
        }

        public bool IsPaused => scene == null || scene.IsPaused && !IsWaiting;

        // Without readable sound, or at another speed, the TV gets the game's picture and live sound instead.
        public bool IsPlayable => !soundFailed && (!player.IsFullyLoaded || Math.Abs(player.PlaybackSpeed - 1) < 0.001);

        private static string Color(Color32 it) => $"rgba({it.r},{it.g},{it.b},{Text.Of(it.a / 255.0)})";

        private string Describe()
        {
            List<Voice> voices = players.Select(it => it.Voice).Distinct().OrderBy(it => it.Id).ToList();
            double firstBeatMs = SongMetaBpmUtils.BeatsToMillis(song, 0);
            return JsonConvert.SerializeObject(new
            {
                t = "song",
                id = Id,
                title = song.Title,
                artist = song.Artist,
                gap = firstBeatMs,
                beat = SongMetaBpmUtils.BeatsToMillis(song, 1) - firstBeatMs,
                start = song.StartInMillis,
                waits = IsWaiting,
                scores = bridge.GameSettings.ScoreMode != EScoreMode.None,
                golden = Color(ThemeManager.Instance.GetGoldenColor()),
                lines = bridge.GameSettings.NoteDisplayLineCount,
                words = bridge.GameSettings.ShowLyricsOnNotes,
                full = FullWidthInBeats(voices),
                voices = voices.Select(voice => SongMetaUtils.GetSortedSentences(voice).Select(line => new
                {
                    a = line.MinBeat,
                    b = line.MaxBeat,
                    e = line.ExtendedMaxBeat,
                    k = line.LinebreakBeat,
                    n = SortedNotes(line).Select(note => new object[] { note.StartBeat, note.Length, note.MidiNote, note.Text, (int)note.Type }),
                })),
                kinds = Enum.GetNames(typeof(ENoteType)),
                players = players.Select((it, i) => new
                {
                    name = it.PlayerProfile.Name,
                    voice = voices.IndexOf(it.Voice),
                    color = it.MicProfile != null ? Color(it.MicProfile.Color) : null,
                    bar = Color(CommonOnlineMultiplayerUtils.GetPlayerColor(it.PlayerProfile, it.MicProfile)),
                    delay = it.MicProfile?.DelayInMillis ?? 0,
                    face = AddFace(it.PlayerProfile) ? $"/face/{Id}/{i}" : null,
                }),
            });
        }

        // The time that the whole width of the page stands for, with the rule of the mod "Same Speed". Without that mod it is 0: every line is stretched over the whole width.
        private double FullWidthInBeats(List<Voice> voices)
        {
            if (!bridge.GameSettings.EnabledMods.Contains("SameSpeed")) return 0;
            List<int> lengths = voices.SelectMany(it => it.Sentences).Where(it => it.Notes.Count > 0).Select(it => it.MaxBeat - it.MinBeat).OrderBy(it => it).ToList();
            int usual = lengths.Count == 0 ? 0 : lengths[(int)Math.Ceiling(0.95 * lengths.Count) - 1];
            return Math.Max(usual, 4000 / SongMetaBpmUtils.MillisPerBeat(song));
        }

        private static List<Note> SortedNotes(Sentence line) => line.Notes.OrderBy(it => it.StartBeat).ToList();

        private bool AddFace(PlayerProfile profile)
        {
            string found = null;
            try
            {
                string path = PlayerProfileImageManager.Instance.GetFinalPlayerProfileImagePath(profile);
                if (!string.IsNullOrEmpty(path))
                {
                    string end = PathUtils.NormalizePath(path);
                    found = File.Exists(path) ? path : PlayerProfileImageManager.Instance.GetAbsolutePlayerProfileImagePaths().FirstOrDefault(it => PathUtils.NormalizePath(it).EndsWith(end));
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"TvView - no picture for a singer: {ex.Message}");
            }

            Faces.Add(found);
            return found != null;
        }

        private void Follow()
        {
            Dictionary<Sentence, int> lineIndexes = new();
            Dictionary<Note, int> noteIndexes = new();
            foreach (Voice voice in players.Select(it => it.Voice).Distinct())
            {
                List<Sentence> lines = SongMetaUtils.GetSortedSentences(voice);
                for (int i = 0; i < lines.Count; i++)
                {
                    lineIndexes[lines[i]] = i;
                    List<Note> sorted = SortedNotes(lines[i]);
                    for (int k = 0; k < sorted.Count; k++)
                    {
                        noteIndexes[sorted[k]] = k;
                    }
                }
            }

            for (int i = 0; i < players.Count; i++)
            {
                int index = i;
                PlayerControl it = players[i];

                void Sung(RecordedNote note)
                {
                    if (note.TargetSentence == null || !lineIndexes.TryGetValue(note.TargetSentence, out int line))
                    {
                        return;
                    }

                    if (!noteIds.TryGetValue(note, out int id))
                    {
                        noteIds[note] = id = noteIds.Count;
                    }

                    int target = note.TargetNote != null && noteIndexes.TryGetValue(note.TargetNote, out int found) ? found : -1;
                    int midi = note.TargetNote != null
                        ? MidiUtils.GetMidiNoteOnOctaveOfTargetMidiNote(note.RoundedMidiNote, note.TargetNote.MidiNote)
                        : note.RecordedMidiNote;
                    string message = $"{{\"t\":\"note\",\"song\":\"{Id}\",\"p\":{index},\"i\":{id},\"l\":{line},\"a\":{note.StartBeat},\"b\":{note.EndBeat},\"m\":{midi},\"n\":{target}}}";
                    notes[id] = (note.StartBeat, message);
                    bridge.Send(message);
                }

                subscriptions.Add(it.PlayerNoteRecorder.RecordedNoteStartedEventStream.Subscribe(evt => Sung(evt.RecordedNote)));
                subscriptions.Add(it.PlayerNoteRecorder.RecordedNoteContinuedEventStream.Subscribe(evt => Sung(evt.RecordedNote)));
                subscriptions.Add(it.PlayerScoreControl.ScoreChangedEventStream.Subscribe(evt => bridge.Send(Score(index, evt.TotalScore))));
                subscriptions.Add(it.PlayerPerformanceAssessmentControl.NoteAssessedEventStream.Subscribe(evt =>
                {
                    if (evt.IsPerfect && noteIndexes.TryGetValue(evt.Note, out int note) && evt.Note.Sentence != null && lineIndexes.TryGetValue(evt.Note.Sentence, out int line))
                    {
                        bridge.Send($"{{\"t\":\"star\",\"song\":\"{Id}\",\"p\":{index},\"l\":{line},\"n\":{note}}}");
                    }
                }));
                subscriptions.Add(it.PlayerPerformanceAssessmentControl.SentenceAssessedEventStream.Subscribe(evt =>
                {
                    SentenceRating rating = evt.SentenceRating;
                    if (rating != null && rating.PercentageThreshold > SentenceRating.notBad.PercentageThreshold)
                    {
                        ThemeManager.Instance.GetSentenceRatingColors().TryGetValue(rating.EnumValue, out Color32 color);
                        bridge.Send(JsonConvert.SerializeObject(new { t = "rating", song = Id, p = index, text = rating.Translation.Value, color = Color(color), perfect = evt.IsPerfect }));
                    }
                }));
            }
        }

        private string Score(int index, int score) => $"{{\"t\":\"score\",\"song\":\"{Id}\",\"p\":{index},\"v\":{score}}}";

        private async void FindPicture()
        {
            try
            {
                string found = await SongMediaUriResolverManager.Instance.ResolveBackgroundOrCoverUriAsync(song);
                if (closed || string.IsNullOrEmpty(found))
                {
                    return;
                }

                bool isWeb = found.StartsWith("http");
                PicturePath = isWeb ? null : LocalPath(found);
                pictureMessage = JsonConvert.SerializeObject(new { t = "picture", song = Id, url = isWeb ? found : $"/picture/{Id}" });
                bridge.Send(pictureMessage);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"TvView - no background picture: {ex.Message}");
            }
        }

        private static string LocalPath(string uri)
        {
            return uri != null && uri.StartsWith("file:") ? new Uri(uri).LocalPath : uri;
        }

        // The music video as the game shows it, or null while there is none.
        public Texture Film
        {
            get
            {
                SongVideoPlayer it = scene != null ? scene.songVideoPlayer : null;
                return bridge.Settings.videoLines != "picture" && it != null && it.IsPlaying && !it.IsWaitingForVideoGap() ? it.videoPlayer.targetTexture : null;
            }
        }

        // The file with the song's sound for the TV, or null as long as it is being made.
        public static string FindSound(Bridge bridge, SongMeta song, out bool failed)
        {
            string path = LocalPath(SongMediaUriResolverManager.Instance.ResolveAudioUri(song));
            failed = string.IsNullOrEmpty(path) || !File.Exists(path);
            return failed ? null : bridge.SoundFiles.Get(path, bridge.Settings.sound, out failed);
        }

        public static string UrlOf(string file) => $"/song/{Path.GetFileName(file)}";

        public void ChooseSound()
        {
            if (closed)
            {
                return;
            }

            string path = null;
            if (bridge.Settings.IsTvSilent())
            {
                soundPath = null; // a silent TV needs no file
                soundFailed = false;
            }
            else
            {
                path = FindSound(bridge, song, out soundFailed);
            }

            if (path != null && path != soundPath)
            {
                soundPath = path;
                isCompared = false;
                double? known = SoundShift.Known(path);
                isExact = known != null;
                shift = known ?? SoundShift.Guess(song.Audio);
            }

            TellSound();
        }

        private void TellSound()
        {
            string url = soundPath == null ? null : UrlOf(soundPath);
            string message = JsonConvert.SerializeObject(new { t = "sound", song = Id, url, lead = SoundFiles.LeadInMillis, shift = Math.Round(shift, 2), end });
            if (message != soundMessage)
            {
                soundMessage = message;
                bridge.Send(message);
            }
        }

        // Finds out how far the game's sound and the file are apart.
        private void Compare()
        {
            AudioSource source = player.CurrentAudioSupportProvider switch
            {
                AudioSourceAudioSupportProvider it => it.audioSource,
                FfmpegAudioSupportProvider it => it.audioSource,
                _ => null,
            };
            AudioClip clip = source != null ? source.clip : null;
            string text = $"song {Id}: {song.Artist} - {song.Title}, {Text.Of(player.DurationInMillis / 1000)} s, {players.Count} singers";
            if (clip == null)
            {
                isExact = true;
                bridge.Log($"{text}, not compared");
                return;
            }

            string path = soundPath;
            int rate = clip.frequency;
            SoundShift.Measure(clip, path, (ms, likeness) => bridge.NextFrame(() =>
            {
                bridge.Log($"{text}, {rate} Hz, the file is shifted by {Text.Of(ms)} ms{(isExact ? " (known)" : "")}, likeness {Text.Of(likeness)}");
                if (path != soundPath)
                {
                    return;
                }

                isExact = true;
                if (likeness > 0.8)
                {
                    SoundShift.Keep(path, ms);
                    if (!closed)
                    {
                        shift = ms;
                        TellSound();
                    }
                }
            }));
        }

        // Once per frame.
        public void Update()
        {
            if (scene == null)
            {
                return;
            }

            if (player.IsFullyLoaded)
            {
                if (end == 0)
                {
                    end = Math.Round(song.EndInMillis > 0 ? Math.Min(song.EndInMillis, player.DurationInMillis) : player.DurationInMillis);
                    TellSound();
                }

                if (!isCompared && soundPath != null)
                {
                    isCompared = true;
                    Compare();
                }
            }

            string film = $"{{\"t\":\"film\",\"song\":\"{Id}\",\"on\":{(Film != null ? "true" : "false")}}}";
            if (film != filmMessage)
            {
                filmMessage = film;
                bridge.Send(film);
            }

            double now = Clock.NowMs;
            bool hasNews = clock.Read(now, bridge.Mixer, player.PositionInMillisExact, player.IsPlaying && !scene.IsPaused);
            if (beginsAt > 0 && !clock.Runs && now < beginsAt + 1000)
            {
                hasNews = false; // the TV knows already when the song begins
            }

            if (hasNews)
            {
                double expected = toldPosition + (toldRuns ? clock.At - toldAt : 0);
                bool jumpedBack = clock.Epoch != toldEpoch && clock.Position < expected - 100;
                if (beginsAt > 0)
                {
                    begun = (toldAt, toldPosition);
                    beginsAt = 0;
                }

                if (jumpedBack)
                {
                    // Jumped back: the game forgets what was sung after this point, and so does the TV.
                    double beat = SongMetaBpmUtils.MillisToBeats(song, clock.Position);
                    foreach (int id in notes.Where(it => it.Value.beat >= beat).Select(it => it.Key).ToList())
                    {
                        notes.Remove(id);
                    }
                }

                TellClock(clock.Runs);
            }

            if (begun.at > 0 && clock.IsSettled)
            {
                double late = begun.position + clock.At - begun.at - clock.Position;
                bridge.Log($"song {Id} began {Text.Of(late)} ms later than told, reckoned with {Text.Of(startLag)}");
                startLag = Math.Clamp(startLag + (Math.Abs(late) < 300 ? late * 0.7 : 0), 0, 300);
                begun = default;
            }

            if (IsWaiting)
            {
                Wait(now);
            }

            float newVolume = Mathf.Round(player.VolumeFactor * AudioListener.volume * 1000) / 1000;
            if (newVolume != volume)
            {
                volume = newVolume;
                volumeMessage = $"{{\"t\":\"volume\",\"song\":\"{Id}\",\"v\":{Text.Of(volume)}}}";
                bridge.Send(volumeMessage);
            }
        }

        private void TellClock(bool runs)
        {
            (toldEpoch, toldAt, toldPosition, toldRuns) = (clock.Epoch, clock.At, clock.Position, runs);
            clockMessage = $"{{\"t\":\"clock\",\"song\":\"{Id}\",\"n\":{clock.Epoch},\"at\":{Text.Of(clock.At)},\"pos\":{Text.Of(clock.Position)},\"runs\":{(runs ? "true" : "false")},\"wait\":{(IsWaiting && !runs ? "true" : "false")}}}";
            bridge.Send(clockMessage);
        }

        private void Wait(double now)
        {
            bool isTooLong = now - waitsSince > longestWait;
            if (!player.IsFullyLoaded)
            {
                return;
            }

            if (!scene.IsPaused)
            {
                // The game plays a song for a moment before it puts it to rest. If it plays again after that, somebody does not want to wait.
                if (isAtRest || isTooLong)
                {
                    waitsSince = 0;
                }

                return;
            }

            isAtRest = true;
            if (Time.unscaledDeltaTime > 0.1f)
            {
                stumbledAt = now;
            }

            if (!bridge.IsReady($"{Id}/{clock.Epoch}"))
            {
                readyAt = 0;
            }
            else if (readyAt == 0)
            {
                readyAt = now;
            }

            if (beginsAt > 0)
            {
                if (now + Time.unscaledDeltaTime * 500 >= beginsAt - startLag) // the nearest frame
                {
                    EndWait();
                }
            }
            else if (readyAt > 0 && (now - stumbledAt > (isExact ? calm : longestMeasurement) || now - readyAt > 1500) || !IsPlayable || isTooLong)
            {
                bridge.Log($"song {Id} waited {Text.Of(now - waitsSince)} ms for the TV{(readyAt > 0 ? "" : ", which was not ready")}, last stumble {Text.Of(now - stumbledAt)} ms ago, frame {Text.Of(Time.unscaledDeltaTime * 1000)} ms");
                beginsAt = now + notice;
                clock.Announce(beginsAt, clock.Position);
                TellClock(true);
            }
            else if (!hasSaidSo && now - waitsSince > 2500)
            {
                hasSaidSo = true;
                NotificationManager.CreateNotification(Translation.Of("Waiting for the TV ..."));
            }
        }

        public void EndWait()
        {
            if (IsWaiting && scene != null)
            {
                waitsSince = 0;
                scene.Unpause();
            }
        }

        // For a page that opens in the middle of the song.
        public void SendAll(Page page)
        {
            foreach (string message in new[] { songMessage, pictureMessage, soundMessage, volumeMessage, filmMessage }.Concat(notes.Values.Select(it => it.message)).Append(clockMessage))
            {
                if (message != null)
                {
                    page.Send(message);
                }
            }

            for (int i = 0; i < players.Count; i++)
            {
                page.Send(Score(i, players[i].PlayerScoreControl.TotalScore));
            }
        }

        public void Close()
        {
            closed = true;
            bridge.Log($"song {Id} ended at {Text.Of(clock.Position / 1000)} s, clock spread {Text.Of(clock.Spread)} ms");
            subscriptions.ForEach(it => it.Dispose());
        }
    }
}
