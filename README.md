# UltraStar Mods

Eight mods for the karaoke game [UltraStar Play](https://github.com/UltraStar-Deluxe/Play). I made them for singing with several people at once, with phones as microphones and the lyrics on a TV.

![The page on the TV: five test singers, each with a row of their own, and the words below](five-singers.jpg)

| Mod | What it does |
| --- | --- |
| [One Row Per Singer](OneRowPerSinger) | With four or more singers, everybody gets a whole row, with picture, name and score at its left end. Without it the game splits the screen into columns. |
| [Same Speed](SameSpeed) | A short line takes only a part of the width, so all lines of a song run at the same speed. Without it the game stretches every line over the whole screen. |
| [Own Phone](OwnPhone) | A phone always goes to the singer whose name it carries. New phones also hear soft singing (their volume threshold starts at 1 % instead of 5 %). |
| [Score So Far](ScoreSoFar) | If you leave a song with Escape, the score page counts what you won out of what could be won until then, not out of the whole song. |
| [Score Time](ScoreTime) | Shows when a score was made, below the song and beside every high score. |
| [Voice Types](VoiceTypes) | Shows on every picture in the song list whether a woman or a man sings, and the voice type. It reads this from the tags of the song. |
| [Latin Search](LatinSearch) | Finds songs in other alphabets when you type in Latin letters: "ishchu tebya" finds "Ищу тебя". On Linux it also makes typing in the song list work. |
| [TV View](TvView) | Shows the game on a TV. The TV plays the song and draws lines and words itself, so they are sharp and in step with the sound. |

## Installing

1. Download this repository and copy the folders of the mods you want into the game's folder for mods. On Linux this is `~/.config/unity3d/ultrastar/UltraStar Play/Mods`. On Windows it should be `%USERPROFILE%\AppData\LocalLow\ultrastar\UltraStar Play\Mods`.
2. Start the game again and switch the mods on in Settings > Mods.

I use them with version 1.7.1-beta1 of the game on Linux. I have not tried them on Windows or macOS. A new version of the game can break them; then switch the broken one off.

## TV View

Press the Cast icon beside the gear on the main menu. Choose a TV with Google Cast, or open the address that is shown there in the TV's own browser. A TV that has just been switched on can take a few minutes until it accepts anything. Choose it once, and the game keeps trying for up to ten minutes.

While somebody sings, only a clock, the sung notes and the pictures of the music video go to the TV. The TV does the rest itself. In the song list and the menus it shows the game's picture. If the difficulty in the song list is set to "No Scores", the TV hides the points and ratings too. When the game closes, it tells a TV with Google Cast to close the page.

The sound comes from the TV or from the computer, for example from a loudspeaker on a cable. The options of the mod also set the size and the speed of the music video, the quality of the sound and the size of the picture in the menus.

It needs:

- `ffmpeg`
- `avahi-browse` for finding TVs with Google Cast (in Debian and Ubuntu it is in the package `avahi-utils`)
- port 6790 open in the firewall for your home network. The page answers only private network addresses, but it has no password.

I have tried it with an LG TV. If its sound is not in step with the computer's, choose "Both" for "The sound comes from", press the left or right arrow on the TV's remote until you hear no echo, and choose "TV" again. The up and down arrows move the lines and words.

`TvView.dll` is built from `TvView/source` with `TvView/build.sh`. The other mods are compiled by the game itself.

## Tags and Latin names

Voice Types reads the tags in the text file of a song:

```
#TAGS:Sung by a woman, Voice: mezzo-soprano
```

It knows "Sung by a man", "Sung by a woman", "Sung by both", "No singer", and "Voice:" with soprano, mezzo-soprano, alto, tenor, baritone or bass. The filter in the song list finds songs by the same tags.

Latin Search reads Cyrillic letters itself. Other scripts need the name in Latin letters at the end of the comment line. If there are two usual ways of writing it, put " / " between them.

```
#COMMENT:[Latin artist: Otsuka Ai] [Latin title: Sakuranbo]
```

If "Lyrics" is ticked under "Search In", it also finds the words of songs in Cyrillic.

## Licence

[MIT](LICENSE), the same as the game. You may use, change and share the mods.

## Thanks

One Row Per Singer started from "Single Column Sing Layout", a mod that comes with the game; the [licence of the game](OneRowPerSinger/LICENSE-UltraStarPlay.txt) lies beside it. I wrote all of this with the help of Claude Code.
