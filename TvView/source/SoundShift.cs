using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace TvView
{
    // The game plays an mp3 file some hundredths of a second later than other programs do, because it keeps the silence that the encoder has put
    // before the music. The words follow the game, so the TV has to know the difference. It is measured by laying the game's samples over the file's.
    internal static class SoundShift
    {
        private const double seconds = 1.5;
        private const double before = 0.12;
        private const double after = 0.08;
        private const int step = 16;

        // Right for most mp3 files, and used until the measurement is ready.
        public static double Guess(string song) => song.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? -47 : 0;

        // The measured difference is kept beside the sound file. Then the next start of the song need not wait for it.
        public static double? Known(string file) => File.Exists($"{file}.shift") && double.TryParse(File.ReadAllText($"{file}.shift"), NumberStyles.Float, CultureInfo.InvariantCulture, out double ms) ? ms : null;

        public static void Keep(string file, double ms) => File.WriteAllText($"{file}.shift", Text.Of(ms));

        // Calls back with the difference in ms (what the game plays at second 20 lies in the file at 20 s + difference) and how alike both are (0 to 1).
        public static void Measure(AudioClip clip, string file, Action<double, double> done)
        {
            int rate = clip.frequency;
            int frames = (int)(seconds * rate);
            float[] part = new float[frames * clip.channels];
            float[] game = null;
            double place = 0;
            double loudest = 0;
            foreach (double it in new[] { 3.0, 15, 30, 45, 60, 75 })
            {
                if (it + seconds + 0.5 > (double)clip.samples / rate || !clip.GetData(part, (int)(it * rate)))
                {
                    continue;
                }

                float[] mono = new float[frames];
                double power = 0;
                for (int i = 0, k = 0; i < frames; i++)
                {
                    for (int channel = 0; channel < clip.channels; channel++, k++)
                    {
                        mono[i] += part[k];
                    }

                    power += mono[i] * mono[i];
                }

                if (power > loudest)
                {
                    (loudest, game, place) = (power, mono, it);
                }
            }

            if (game == null)
            {
                done(0, 0);
                return;
            }

            Task.Run(() =>
            {
                try
                {
                    float[] decoded = Decode(file, SoundFiles.LeadInMillis / 1000.0 + place - before, seconds + before + after, rate);
                    int best = 0;
                    double likeness = -1;
                    for (int lag = 0; lag + frames <= decoded.Length; lag++)
                    {
                        double product = 0;
                        double sum = 1e-9;
                        for (int i = 0; i < frames; i += step)
                        {
                            float value = decoded[lag + i];
                            product += value * game[i];
                            sum += value * value;
                        }

                        double found = product / Math.Sqrt(sum * loudest / step);
                        if (found > likeness)
                        {
                            (likeness, best) = (found, lag);
                        }
                    }

                    done(((double)best / rate - before) * 1000, likeness);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"TvView - sound not compared: {ex.Message}");
                    done(0, 0);
                }
            });
        }

        private static float[] Decode(string file, double from, double length, int rate)
        {
            using System.Diagnostics.Process process = Tool.Start("ffmpeg", $"-nostdin -v error -ss {Text.Of(from)} -t {Text.Of(length)} -i {Tool.Quote(file)} -map 0:a:0 -ac 1 -ar {rate} -f s16le -");
            using MemoryStream bytes = new();
            process.StandardOutput.BaseStream.CopyTo(bytes);
            process.WaitForExit();
            short[] samples = new short[bytes.Length / 2];
            Buffer.BlockCopy(bytes.GetBuffer(), 0, samples, 0, samples.Length * 2);
            return Array.ConvertAll(samples, it => it / 32768f);
        }
    }
}
