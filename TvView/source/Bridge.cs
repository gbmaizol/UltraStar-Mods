using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace TvView
{
    // Joins the game, which has one main thread, and the pages, which have threads of their own.
    internal sealed class Bridge : MonoBehaviour
    {
        public TvViewModSettings Settings { get; private set; }
        public Settings GameSettings { get; private set; }
        public SoundFiles SoundFiles { get; private set; }
        public WebServer Server { get; private set; }
        public MixerClock Mixer { get; private set; }

        private readonly ConcurrentQueue<Action> work = new();
        private MenuPicture picture;
        private SoundTap tap;
        private LiveSound live;
        private volatile bool wantsNewLive;
        private AudioListener listener;
        private Singing singing;
        private SingSceneControl waitingFor;
        private SingSceneData heldSong; // the song that waits at its start for the TV
        private SongSelectSceneControl songList;
        private SongMeta chosenSong;
        private double chosenAt;
        private double singsSince;
        private EScene scene = EScene.LoadingScene;
        private string mode = "menu"; // what the TV shows: the game's picture, or while singing its own
        private string source = "live"; // what the TV plays: the game's live sound or the song's file
        private string webFolder;
        private string logPath;
        private readonly object logGate = new();
        private float nextSearch;
        private RecordingOptionsSceneControl recordingPage;
        private float nextPageSearch;

        public static Bridge Create(ModObjectContext context, TvViewModSettings settings, Settings gameSettings)
        {
            GameObject gameObject = new("TvView");
            DontDestroyOnLoad(gameObject);
            Bridge bridge = gameObject.AddComponent<Bridge>();
            bridge.Begin(context, settings, gameSettings);
            return bridge;
        }

        private void Begin(ModObjectContext context, TvViewModSettings settings, Settings gameSettings)
        {
            Settings = settings;
            GameSettings = gameSettings;
            webFolder = Path.Combine(context.ModFolder, "web");
            string dataFolder = context.ModPersistentDataFolder;
            Directory.CreateDirectory(dataFolder);
            logPath = Path.Combine(dataFolder, "tv.log");
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 500000)
            {
                File.Delete(logPath + ".old");
                File.Move(logPath, logPath + ".old");
            }

            string silence = Path.Combine(webFolder, "awake.webm");
            SoundFiles = new SoundFiles(Path.Combine(dataFolder, "sounds"), silence) { Finished = () => NextFrame(() => singing?.ChooseSound()), Log = Log };
            live = new LiveSound(silence) { OnPiece = SendLiveSound, Log = Log };
            Mixer = gameObject.AddComponent<MixerClock>();
            picture = gameObject.AddComponent<MenuPicture>();
            picture.Bridge = this;
            Server = new WebServer(settings.port)
            {
                OnRequest = Answer,
                OnMessage = Hear,
                OnPageOpened = page => NextFrame(() => Welcome(page)),
                OnPageClosed = page => Log($"page {page.Id} closed"),
            };
            Log($"game started, address {Address}");
        }

        public void End()
        {
            Server.Close();
            singing?.EndWait();
            singing?.Close();
            singing = null;
            live.End();
            SoundFiles.Stop();
            if (tap != null)
            {
                Destroy(tap);
            }

            Destroy(gameObject);
        }

        private void OnApplicationQuit()
        {
            tap = null; // a silent laptop stays silent until the game is gone
            CloseOnTvs().Wait(3000);
            End();
        }

        // The Cast app on a TV does not notice that the game ends. It would go on showing the page.
        public Task CloseOnTvs()
        {
            return Task.WhenAll(Server.Pages.Where(it => it.IsCast).Select(it => it.Address).Distinct().Select(address => Task.Run(() =>
            {
                try
                {
                    Cast.Stop(new Cast.Tv { Address = address, Port = 8009 });
                    Log($"cast: the page is closed on {address}");
                }
                catch (Exception ex)
                {
                    Log($"cast: {ex.GetBaseException()}");
                }
            })));
        }

        public string Address => $"{LocalAddress()}:{Server.Port}";

        // The address in the home network, also when a VPN is on.
        private static string LocalAddress()
        {
            try
            {
                foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    IPInterfaceProperties properties = network.GetIPProperties();
                    UnicastIPAddressInformation address = properties.UnicastAddresses.FirstOrDefault(it => it.Address.AddressFamily == AddressFamily.InterNetwork);
                    if (address != null && properties.GatewayAddresses.Any(it => it.Address.AddressFamily == AddressFamily.InterNetwork && !it.Address.Equals(IPAddress.Any)))
                    {
                        return address.Address.ToString();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"TvView - network cards not readable: {ex.Message}");
            }

            return IpAddressUtils.GetLocalIpAddress().ToString();
        }

        public void NextFrame(Action action)
        {
            work.Enqueue(action);
        }

        public void Log(string text)
        {
            try
            {
                lock (logGate)
                {
                    File.AppendAllText(logPath, $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} {text}\n");
                }
            }
            catch (IOException)
            {
                // A log line is not worth a disturbance.
            }
        }

        public void Send(string message)
        {
            Server.Send(message);
        }

        public bool HasRoomForPicture()
        {
            return Server.Pages.Any(it => it.PicturesUnderway < 2);
        }

        public void SendPicture(byte[] message)
        {
            foreach (Page page in Server.Pages)
            {
                if (page.PicturesUnderway < 2)
                {
                    page.SendPicture(message);
                }
            }
        }

        private void SendLiveSound(byte[] piece)
        {
            foreach (Page page in Server.Pages)
            {
                if (page.HasSound)
                {
                    page.SendSound(piece);
                }
            }
        }

        private string SettingsMessage()
        {
            return JsonConvert.SerializeObject(new { t = "settings", from = Settings.soundFrom, delay = Settings.tvSoundDelayInMillis, words = Settings.wordsEarlierInMillis });
        }

        private string ModeMessage() => $"{{\"t\":\"mode\",\"m\":\"{mode}\",\"from\":\"{source}\"}}";

        public void SettingsChanged()
        {
            Send(SettingsMessage());
            singing?.ChooseSound();
            picture.Again();
        }

        // A new page gets the whole state.
        private void Welcome(Page page)
        {
            page.Send(SettingsMessage());
            singing?.SendAll(page);
            page.Send(ModeMessage());
            picture.Again();
        }

        // Called on the thread of the page.
        private void Hear(Page page, string text)
        {
            double now = Clock.NowMs;
            JObject message = JObject.Parse(text);
            switch ((string)message["t"])
            {
                case "ping":
                    page.Send($"{{\"t\":\"pong\",\"c\":{Text.Of((double)message["c"])},\"s\":{Text.Of(now)}}}");
                    break;
                case "shown":
                    System.Threading.Interlocked.Decrement(ref page.PicturesUnderway);
                    break;
                case "state":
                    bool hadSound = page.HasSound;
                    page.HasSound = (bool)message["sound"];
                    wantsNewLive |= page.HasSound && !hadSound;
                    page.PlaysSong = (bool)message["plays"];
                    break;
                case "ready":
                    page.ReadyFor = $"{message["song"]}/{message["n"]}";
                    break;
                case "delay":
                    int delay = (int)message["v"];
                    NextFrame(() => Settings.Set(() => Settings.tvSoundDelayInMillis = Mathf.Clamp(delay, -500, 1000)));
                    break;
                case "words":
                    int words = (int)message["v"];
                    NextFrame(() => Settings.Set(() => Settings.wordsEarlierInMillis = Mathf.Clamp(words, -500, 500)));
                    break;
                case "live": // the stream has got stuck there
                    wantsNewLive = true;
                    break;
                case "hello":
                    page.IsCast = ((string)message["agent"] ?? "").Contains("CrKey");
                    goto default;
                default:
                    Log($"page {page.Id} ({page.Address}): {(text.Length > 2000 ? text.Substring(0, 2000) : text)}");
                    break;
            }
        }

        // Called on the thread of the connection.
        private void Answer(Request request)
        {
            string[] part = request.Path.Trim('/').Split('/');
            Singing song = singing;
            switch (part[0])
            {
                case "":
                    request.SendFile(Path.Combine(webFolder, "index.html"));
                    return;
                case "tv.js":
                case "awake.webm":
                    request.SendFile(Path.Combine(webFolder, part[0]));
                    return;
                case "song" when part.Length == 2:
                    request.SendFile(SoundFiles.Find(part[1]));
                    return;
            }

            if (song == null || part.Length < 2 || part[1] != song.Id)
            {
                return;
            }

            switch (part[0])
            {
                case "picture":
                    request.SendFile(song.PicturePath);
                    break;
                case "face" when part.Length == 3 && int.TryParse(part[2], out int singer) && singer >= 0 && singer < song.Faces.Count:
                    request.SendFile(song.Faces[singer]);
                    break;
            }
        }

        public void EnterScene(EScene newScene, SingSceneControl singScene, SingSceneData songData, SongSelectSceneControl selectScene)
        {
            scene = newScene;
            singing?.Close();
            singing = null;
            waitingFor = singScene;
            songList = selectScene;
            nextSearch = 0;
            if (heldSong != null)
            {
                heldSong.StartPaused = false; // the same data serve again when a song begins again
                heldSong = null;
            }

            // The TV needs a moment before it can play a song. So the game waits at the start of the song, otherwise the TV would miss the beginning.
            // (A medley fades in slowly, and an online game has its own way to begin.)
            if (songData is { StartPaused: false, IsMedley: false } && !Settings.IsTvSilent() && Server.Pages.Any(it => it.HasSound)
                && CommonOnlineMultiplayer.OnlineMultiplayerManager.Instance is not { IsOnlineGame: true })
            {
                heldSong = songData;
                heldSong.StartPaused = true;
            }
        }

        // Every TV has the song ready at this place.
        public bool IsReady(string start) => Server.Pages.All(it => !it.HasSound || it.ReadyFor == start);

        // Here the sound stays on the laptop alone: "Calibrate" on the recording page and the song editor listen to it.
        // All pages of the settings belong to one scene, so the page itself is looked for.
        private bool IsForLaptop()
        {
            if (scene == EScene.OptionsScene && recordingPage == null && Time.unscaledTime >= nextPageSearch)
            {
                nextPageSearch = Time.unscaledTime + 0.25f;
                recordingPage = FindAnyObjectByType<RecordingOptionsSceneControl>();
            }

            return scene == EScene.SongEditorScene || recordingPage != null;
        }

        private void Update()
        {
            for (int count = work.Count; count > 0 && work.TryDequeue(out Action action); count--)
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }

            if (waitingFor != null && waitingFor.SongMeta != null && waitingFor.PlayerControls.Count > 0)
            {
                SingSceneControl singScene = waitingFor;
                waitingFor = null;
                try
                {
                    singing = new Singing(this, singScene, heldSong != null);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    if (heldSong != null)
                    {
                        heldSong.StartPaused = false; // then the song simply begins
                    }
                }
            }

            singing?.Update();
            Page[] pages = Server.Pages;
            PrepareSound(pages);
            string newMode = singing is { IsPaused: false, IsPlayable: true } ? "sing" : "menu";
            string newSource = waitingFor != null || singing is { IsPlayable: true } ? "song" : "live";
            if (newMode != mode || newSource != source)
            {
                mode = newMode;
                source = newSource;
                singsSince = Clock.NowMs;
                Send(ModeMessage());
                picture.Again();
            }

            picture.Film = mode == "sing" ? singing?.Film : null;
            picture.Wanted = pages.Length > 0 && (mode == "menu" || picture.Film != null);
            UpdateSound(pages);
        }

        // Making the sound file takes about two seconds, so it is begun as soon as somebody stays on a song in the list. Then the pages fetch it, and
        // the song need not wait long for a TV when it begins.
        private void PrepareSound(Page[] pages)
        {
            SongMeta song = songList != null && pages.Length > 0 && !Settings.IsTvSilent() ? songList.SelectedSong : null;
            if (song != chosenSong)
            {
                chosenSong = song;
                chosenAt = Clock.NowMs;
            }
            else if (song != null && chosenAt > 0 && Clock.NowMs - chosenAt > 1000)
            {
                string file = Singing.FindSound(this, song, out bool hasFailed);
                chosenAt = file == null && !hasFailed ? Clock.NowMs - 500 : 0; // while it is being made, look again after half a second
                if (file != null)
                {
                    Send(JsonConvert.SerializeObject(new { t = "soon", url = Singing.UrlOf(file) }));
                }
            }
        }

        private void UpdateSound(Page[] pages)
        {
            if (listener == null || !listener.isActiveAndEnabled)
            {
                if (Time.unscaledTime < nextSearch)
                {
                    return;
                }

                nextSearch = Time.unscaledTime + 0.5f;
                if (tap != null)
                {
                    Destroy(tap);
                }

                listener = FindObjectsByType<AudioListener>(FindObjectsSortMode.None).FirstOrDefault(it => it.isActiveAndEnabled);
                if (listener == null)
                {
                    return;
                }

                tap = listener.gameObject.AddComponent<SoundTap>();
                tap.OnBlock = live.Add;
            }

            bool isForLaptop = IsForLaptop();
            bool hasSound = !Settings.IsTvSilent() && pages.Any(it => it.HasSound);
            tap.Live = hasSound && source == "live";
            tap.LiveIsSilent = isForLaptop;
            StreamLiveSound();
            // At the start of a song and after a pause the TV needs a moment. The laptop stays silent meanwhile, but not for ever.
            if (singing is { IsWaiting: true })
            {
                singsSince = Clock.NowMs;
            }

            bool isHeard = mode == "menu" || pages.Any(it => it.PlaysSong) || Clock.NowMs - singsSince < 6000;
            tap.Silent = hasSound && !isForLaptop && Settings.soundFrom == "tv" && isHeard;
        }

        private void StreamLiveSound()
        {
            if (!tap.Live)
            {
                live.End();
            }
            else if ((!live.IsRunning || wantsNewLive) && (live.BegunAt == 0 || Clock.NowMs - live.BegunAt > 1500))
            {
                wantsNewLive = false;
                try
                {
                    live.Begin(AudioSettings.outputSampleRate);
                }
                catch (Exception ex)
                {
                    Log($"no live sound: {ex.Message}");
                }
            }
        }
    }
}
