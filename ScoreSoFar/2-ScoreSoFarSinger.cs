using System;
using System.Collections.Generic;
using System.Linq;
using UniRx;

// Counts for one singer what could be won and what was won, note by note and line by line, with the game's own rules:
// 9000 points for the notes (a beat of a golden note counts twice) and 1000 for perfect lines, of which 20 are enough.
public class ScoreSoFarSinger
{
    private const int TypicalPhoneTimeInMillis = 1000;

    public PlayerControl Control { get; private set; }

    // Notes and lines that the microphone has heard to their end -> right beats, perfect or not
    private readonly Dictionary<Note, int> notes = new Dictionary<Note, int>();
    private readonly Dictionary<Sentence, bool> lines = new Dictionary<Sentence, bool>();

    private readonly double pointsPerBeat;
    private readonly double pointsPerLine;

    public ScoreSoFarSinger(PlayerControl control, SingSceneMedleyControl medley)
    {
        Control = control;
        List<Note> all = control.GetSortedNotesInVoice().Where(it => medley.IsNoteInMedleyRange(it)).ToList();
        pointsPerBeat = 9000.0 / Math.Max(1, all.Sum(it => Weight(it) * it.Length));
        pointsPerLine = 1000.0 / Math.Max(1, Math.Min(20, control.GetSortedSentencesInVoice().Count));

        // After a jump back in the song the same notes and lines come again
        control.PlayerPerformanceAssessmentControl.NoteAssessedEventStream.Subscribe(evt =>
        {
            notes.Keys.Where(it => it.StartBeat >= evt.Note.StartBeat).ToList().ForEach(it => notes.Remove(it));
            notes[evt.Note] = evt.CorrectlySungBeats.Count;
        });
        control.PlayerPerformanceAssessmentControl.SentenceAssessedEventStream.Subscribe(evt =>
        {
            lines.Keys.Where(it => it.MinBeat >= evt.Sentence.MinBeat).ToList().ForEach(it => lines.Remove(it));
            lines[evt.Sentence] = evt.IsPerfect;
        });
    }

    // Points for normal notes, golden notes and perfect lines
    public double[] GetWon()
    {
        return new double[]
        {
            pointsPerBeat * notes.Where(it => IsHeard(it.Key.EndBeat) && it.Key.IsNormal).Sum(it => it.Value),
            pointsPerBeat * notes.Where(it => IsHeard(it.Key.EndBeat) && it.Key.IsGolden).Sum(it => 2 * it.Value),
            Math.Min(1000, pointsPerLine * lines.Count(it => IsHeard(it.Key.MaxBeat) && it.Value)),
        };
    }

    // Counts what the microphone has heard to its end. The last moment before Escape was still on its way from the phone, so it counts for nobody.
    // If the phone was lost, the notes that passed since then count as well. Notes that were jumped over do not.
    public double GetPossible(SongMeta song, double positionInMillis)
    {
        PlayerMicPitchTracker mic = Control.PlayerMicPitchTracker;
        double lateBeat = SongMetaBpmUtils.MillisToBeats(song, positionInMillis - TypicalPhoneTimeInMillis - (Control.MicProfile == null ? 0 : Control.MicProfile.DelayInMillis));
        List<Note> possibleNotes = Control.GetSortedNotesInVoice().Where(it => IsHeard(it.EndBeat) && notes.ContainsKey(it)
            || mic.RecordingSentence != null && it.StartBeat >= mic.BeatToAnalyze && it.EndBeat <= lateBeat).ToList();
        int possibleLines = Control.GetSortedSentencesInVoice().Count(line => line.Notes.Any(it => Weight(it) > 0) && (IsHeard(line.MaxBeat) && lines.ContainsKey(line)
            || mic.RecordingSentence != null && line.MinBeat >= mic.BeatToAnalyze && line.MaxBeat <= lateBeat));
        return pointsPerBeat * possibleNotes.Sum(it => Weight(it) * it.Length) + Math.Min(1000, pointsPerLine * possibleLines);
    }

    // After a jump back, what lies behind the new position does not count any more
    private bool IsHeard(int endBeat)
    {
        PlayerMicPitchTracker mic = Control.PlayerMicPitchTracker;
        return mic.RecordingSentence == null || endBeat <= mic.BeatToAnalyze;
    }

    private static int Weight(Note note)
    {
        return note.IsGolden ? 2 : note.IsNormal ? 1 : 0;
    }
}
