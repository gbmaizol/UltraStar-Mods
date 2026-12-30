using System;
using System.Collections.Generic;
using System.Linq;
using UniInject;
using UniRx;
using UnityEngine;

public class LatinSearchSceneMod : ISceneMod
{
    // Where two ways of writing the same name differ, both become the same: ishchu tebya, ishu tebja. The "ou" at the end is for Japanese.
    private static readonly string[] spellings =
    {
        "shch", "s", "sch", "s", "tch", "k", "sh", "s", "ch", "k", "zh", "i", "kh", "h", "gh", "g", "ts", "z", "tz", "z", "ph", "f", "c", "k", "x", "ks", "w", "v",
        "iia", "a", "iiu", "u", "yu", "u", "ya", "a", "yo", "o", "io", "o", "ye", "e", "ju", "u", "ja", "a", "jo", "o", "je", "e", "iu", "u", "ia", "a", "y", "i", "j", "i", "ou", "o",
    };

    // Letters with a sign above them come here without it: й as и, ё as е.
    private static readonly Dictionary<char, string> cyrillic = new Dictionary<char, string>
    {
        { 'а', "a" }, { 'б', "b" }, { 'в', "v" }, { 'г', "g" }, { 'д', "d" }, { 'е', "e" }, { 'ж', "zh" }, { 'з', "z" }, { 'и', "i" }, { 'к', "k" }, { 'л', "l" },
        { 'м', "m" }, { 'н', "n" }, { 'о', "o" }, { 'п', "p" }, { 'р', "r" }, { 'с', "s" }, { 'т', "t" }, { 'у', "u" }, { 'ф', "f" }, { 'х', "kh" }, { 'ц', "ts" },
        { 'ч', "ch" }, { 'ш', "sh" }, { 'щ', "shch" }, { 'ъ', "" }, { 'ы', "y" }, { 'ь', "" }, { 'э', "e" }, { 'ю', "yu" }, { 'я', "ya" },
        { 'і', "i" }, { 'є', "ye" }, { 'ґ', "g" }, { 'ј', "j" }, { 'љ', "lj" }, { 'њ', "nj" }, { 'ћ', "c" }, { 'ђ', "dj" }, { 'џ', "dz" },
    };

    // Latin letters that look like Cyrillic ones but sound different. They turn up in the middle of Russian words: the c in cмотри
    private static readonly Dictionary<char, char> lookAlikes = new Dictionary<char, char>
    {
        { 'c', 'с' }, { 'p', 'р' }, { 'x', 'х' }, { 'y', 'у' }, { 'b', 'в' }, { 'h', 'н' },
    };

    [Inject]
    private Settings settings;

    // Songs that carry searched words in their tags for the moment -> their own tags
    private static readonly Dictionary<SongMeta, string> songToOwnTags = new Dictionary<SongMeta, string>();

    // Songs -> the keys of their names and lyrics, only of what is not in Latin letters
    private static readonly Dictionary<SongMeta, string> songToNames = new Dictionary<SongMeta, string>();
    private static readonly Dictionary<SongMeta, string> songToLyrics = new Dictionary<SongMeta, string>();

    private static IDisposable textInput;
    private static IDisposable reading;

    public void OnSceneEntered(SceneEnteredContext sceneEnteredContext)
    {
        // The tags must be the song's own ones everywhere else. The song editor saves them, and it may change the names and lyrics.
        Unmark();
        songToNames.Clear();
        songToLyrics.Clear();
        if (reading != null)
        {
            reading.Dispose();
        }

        // On Linux typed letters only arrive while the text input is on, and every text field that loses the focus switches it off again. A change
        // only takes effect with the next key or click. So it stays on in all scenes, or the first letter typed in the song list would be lost.
        if (textInput == null)
        {
            textInput = Observable.EveryUpdate()
                .Where(_ => Input.imeCompositionMode != IMECompositionMode.On)
                .Subscribe(_ => Input.imeCompositionMode = IMECompositionMode.On);
        }

        if (sceneEnteredContext.Scene != EScene.SongSelectScene)
        {
            return;
        }

        // The game looks for every typed word in artist, title and tags, and in the lyrics if they are ticked under "Search In", half a second after
        // the last key or tick. Until then the words that fit the name or the lyrics in Latin letters are put into the tags.
        SongSearchControl search = sceneEnteredContext.SceneInjector.GetValueForInjectionKey<SongSearchControl>();
        search.SearchChangedEventStream.Subscribe(_ => Mark(search.GetRawSearchText(), settings.SearchProperties.Contains(ESearchProperty.Lyrics)));

        // One song per frame, or the first typed letter would have to wait until the lyrics of all songs are read
        List<SongMeta> songs = SongMetaManager.Instance.GetSongMetas().ToList();
        reading = Observable.EveryUpdate().Take(songs.Count)
            .Where(_ => settings.SearchProperties.Contains(ESearchProperty.Lyrics))
            .Subscribe(n => GetLyrics(songs[(int)n]));

        // Typing without the search field jumps to a song. The mod gets its turn after the game's own search.
        SongRouletteControl list = sceneEnteredContext.SceneInjector.GetValueForInjectionKey<SongRouletteControl>();
        sceneEnteredContext.SceneInjector.GetValueForInjectionKey<SongSelectSceneInputControl>().FuzzySearchText
            .Subscribe(text => AwaitableUtils.ExecuteAfterDelayInFramesAsync(1, () => JumpTo(list, text)));
    }

    private static void Unmark()
    {
        songToOwnTags.ToList().ForEach(it => it.Key.Tag = it.Value);
        songToOwnTags.Clear();
    }

    private static void Mark(string text, bool inLyrics)
    {
        Unmark();
        Dictionary<string, string> wordToKey = (text ?? "").Split(' ').Distinct().Where(it => GetKey(it) != "").ToDictionary(it => it, it => GetKey(it));
        if (wordToKey.Count == 0)
        {
            return;
        }

        foreach (SongMeta song in SongMetaManager.Instance.GetSongMetas())
        {
            string names = GetNames(song);
            string lyrics = inLyrics ? GetLyrics(song) : "";
            string[] found = wordToKey.Where(it => IsFound(names, it.Value) || lyrics.Contains(" " + it.Value)).Select(it => it.Key).ToArray();
            if (found.Length > 0)
            {
                songToOwnTags[song] = song.Tag;
                song.Tag = song.Tag + ", " + string.Join(" ", found);
            }
        }
    }

    // A word must begin a word of the names. A longer one may also stand inside, or be written together: rozoviyflamingo
    private static bool IsFound(string names, string word)
    {
        return names.Contains(" " + word) || word.Length > 3 && names.Replace(" ", "").Contains(word.Replace(" ", ""));
    }

    private static string GetNames(SongMeta song)
    {
        if (!songToNames.ContainsKey(song))
        {
            songToNames[song] = " " + GetKey(GetLatin(song, "artist") + " " + GetLatin(song, "title")) + GetCyrillicKey(song.Artist + " " + song.Title, true);
        }
        return songToNames[song];
    }

    private static string GetLyrics(SongMeta song)
    {
        if (!songToLyrics.ContainsKey(song))
        {
            songToLyrics[song] = GetCyrillicKey(string.Join(" ", song.Voices.Select(it => SongMetaUtils.GetLyrics(it, true)).ToArray()), false);
        }
        return songToLyrics[song];
    }

    // Nothing if there are no Cyrillic letters. Of the lyrics only the words with such letters are needed, the game itself finds the others.
    private static string GetCyrillicKey(string text, bool allWords)
    {
        char[] letters = text.Normalize().ToLowerInvariant().Where(it => it != '\'' && it != '’').Select(it => char.IsLetterOrDigit(it) ? it : ' ').ToArray();
        string[] words = new string(letters).Split(' ');
        if (!words.Any(it => IsCyrillic(it)))
        {
            return "";
        }

        string read = string.Join(" ", words
            .Where(word => allWords || IsCyrillic(word))
            .Select(word => IsCyrillic(word) ? new string(word.Select(it => lookAlikes.ContainsKey(it) ? lookAlikes[it] : it).ToArray()) : word)
            .ToArray());
        // Two letters are typed in two ways: daleko and dalyoko, serdtse and serdce
        return " " + GetKey(read + " " + read.Replace("ё", "йо").Replace("ц", "c"));
    }

    private static bool IsCyrillic(string word)
    {
        return word.Any(it => it >= 'Ѐ' && it <= 'ӿ');
    }

    private static void JumpTo(SongRouletteControl list, string text)
    {
        string plain = text.Replace(" ", "");
        string searched = GetKey(text).Replace(" ", "");
        SongSelectSongEntry selected = list.SelectedEntry as SongSelectSongEntry;
        if (searched.Length < 2
            || selected != null && (StringUtils.ContainsIgnoreCaseAndDiacritics(selected.SongMeta.Artist.Replace(" ", ""), plain)
                                    || StringUtils.ContainsIgnoreCaseAndDiacritics(selected.SongMeta.Title.Replace(" ", ""), plain)))
        {
            return;
        }

        // The same order as in the game: titles that begin with the text, artists that begin with it, then names that contain it.
        SongSelectEntry entry = list.Find(it => GetKeyOf(it, "title").StartsWith(searched));
        entry = entry != null ? entry : list.Find(it => GetKeyOf(it, "artist").StartsWith(searched));
        list.SelectEntry(entry != null ? entry : list.Find(it => GetKeyOf(it, "artist").Contains(searched) || GetKeyOf(it, "title").Contains(searched)));
    }

    private static string GetKeyOf(SongSelectEntry entry, string name)
    {
        SongSelectSongEntry songEntry = entry as SongSelectSongEntry;
        SongMeta song = songEntry == null ? null : songEntry.SongMeta;
        return song == null ? "" : (GetKey(GetLatin(song, name)) + GetCyrillicKey(name == "title" ? song.Title : song.Artist, true)).Replace(" ", "");
    }

    // The mod reads Cyrillic letters itself, but Japanese needs a dictionary. So these names must stand at the end of the song's comment line:
    // "... [Latin title: Natsumatsuri]"
    private static string GetLatin(SongMeta song, string name)
    {
        string comment = song.GetAdditionalHeaderEntry("comment");
        string mark = "[Latin " + name + ": ";
        int start = comment.IndexOf(mark, StringComparison.Ordinal);
        int end = start < 0 ? -1 : comment.IndexOf(']', start);
        return end < 0 ? "" : comment.Substring(start + mark.Length, end - start - mark.Length);
    }

    private static string GetKey(string text)
    {
        string key = StringUtils.RemoveDiacritics(text.ToLowerInvariant()).Replace("'", "");
        key = string.Join("", key.Select(it => cyrillic.ContainsKey(it) ? cyrillic[it] : it >= 'a' && it <= 'z' || it >= '0' && it <= '9' ? it.ToString() : " ").ToArray());
        for (int i = 0; i < spellings.Length; i += 2)
        {
            key = key.Replace(spellings[i], spellings[i + 1]);
        }
        key = string.Join(" ", key.Split(' ').Where(it => it != "").ToArray());
        return new string(key.Where((it, i) => i == 0 || it != key[i - 1]).ToArray());
    }
}
