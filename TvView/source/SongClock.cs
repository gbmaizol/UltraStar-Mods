using System;
using System.Collections.Generic;
using UnityEngine;

namespace TvView
{
    // How the clock of the game's mixer runs against the computer's clock. The mixer works in blocks of about 21 ms, so a reading in a frame of the
    // game is too coarse for another device to play along. The sound thread, however, knows exactly when each block is made. From the last 64 blocks
    // follows the average that the game itself would see over a long time, and that is what the microphones' delays were calibrated with.
    [RequireComponent(typeof(AudioSource))]
    internal sealed class MixerClock : MonoBehaviour
    {
        private const int size = 64;

        private readonly double[] madeAt = new double[size];
        private readonly double[] clock = new double[size];
        private readonly object gate = new();
        private long blocks;

        // The mixer's clock in ms, as a frame of the game sees it.
        public double Now => AudioSettings.dspTime * 1000;

        // Called on the sound thread for each block, also while scenes are loaded. The sound itself stays as it is: silence.
        private void OnAudioFilterRead(float[] data, int channels)
        {
            double now = Clock.NowMs;
            double mixer = AudioSettings.dspTime * 1000;
            lock (gate)
            {
                int i = (int)(blocks++ % size);
                madeAt[i] = now;
                clock[i] = mixer;
            }
        }

        // The average of "mixer's clock - computer's clock" over the last 1.4 seconds.
        public double Offset
        {
            get
            {
                lock (gate)
                {
                    if (blocks < 8)
                    {
                        return Now - Clock.NowMs;
                    }

                    int count = (int)Math.Min(blocks, size);
                    int first = (int)((blocks - count) % size);
                    double start = madeAt[first];
                    double sum = 0;
                    for (int k = 0; k < count - 1; k++)
                    {
                        int i = (first + k) % size;
                        int next = (i + 1) % size;
                        double from = madeAt[i] - start;
                        double to = madeAt[next] - start;
                        sum += (clock[next] - start) * (to - from) - (to * to - from * from) / 2; // until the next block a frame sees the end of this one
                    }

                    return sum / (madeAt[(first + count - 1) % size] - start);
                }
            }
        }
    }

    // Follows the position in the song. While it plays, the position keeps its distance from the mixer's clock.
    internal sealed class SongClock
    {
        private const double jump = 45;
        private const int enough = 5; // readings, until the TV is told about a new start

        private readonly List<double> distances = new();
        private double distance;
        private double lastPosition = double.NaN;
        private double lastMoveAt;
        private int count;
        private int far;
        private double sentAt;

        public int Epoch { get; private set; } // grows with every jump, pause and start
        public bool Runs { get; private set; }
        public double At { get; private set; }
        public double Position { get; private set; }
        public bool IsSettled => Runs && count >= 30; // just after a start the readings can be 30 ms off

        // Returns true when the TV should be told.
        public bool Read(double now, MixerClock mixer, double position, bool isPlaying)
        {
            bool moved = position != lastPosition;
            double before = lastPosition;
            lastPosition = position;
            if (moved)
            {
                lastMoveAt = now;
            }

            // The game says "playing" a little before the first sample is played.
            bool runs = isPlaying && !double.IsNaN(before) && (Runs ? now - lastMoveAt < 120 : moved);
            double reading = position - mixer.Now;
            bool isNew = runs != Runs;
            if (runs && !isNew)
            {
                far = Math.Abs(reading - distance) > jump ? far + 1 : 0;
                isNew = far >= 2;
            }
            else if (!runs && !isNew)
            {
                isNew = Math.Abs(position - Position) > 1;
            }

            Runs = runs;
            At = now;
            if (isNew)
            {
                Epoch++;
                far = 0;
                count = 0;
                distances.Clear();
            }

            if (runs)
            {
                if (far == 0)
                {
                    // Now and then a new block comes between the two readings. The middle value is not touched by that.
                    count++;
                    distances.Add(reading);
                    if (distances.Count > 60)
                    {
                        distances.RemoveAt(0);
                    }

                    List<double> sorted = new(distances);
                    sorted.Sort();
                    distance = sorted[sorted.Count / 2];
                }

                Position = now + mixer.Offset + distance;
            }
            else
            {
                Position = position;
            }

            if (runs ? count == enough && far == 0 || count > enough && now - sentAt > 250 : isNew || now - sentAt > 250)
            {
                sentAt = now;
                return true;
            }

            return false;
        }

        // A start that is still to come.
        public void Announce(double at, double position)
        {
            Epoch++;
            At = at;
            Position = position;
        }

        // How far the readings lie apart, for the log.
        public double Spread
        {
            get
            {
                List<double> sorted = new(distances);
                sorted.Sort();
                return sorted.Count == 0 ? 0 : sorted[sorted.Count * 9 / 10] - sorted[sorted.Count / 10];
            }
        }
    }
}
