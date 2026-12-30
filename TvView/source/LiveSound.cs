using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace TvView
{
    // The game's sound in the menus as a stream, like a web radio's, because that is a form in which every TV plays it. ffmpeg packs it.
    // The TV hears it about a second late, which does not matter there.
    internal sealed class LiveSound
    {
        private sealed class Run
        {
            public int Number;
            public Process Process;
            public readonly BlockingCollection<byte[]> Blocks = new(300);
            public int Rate;
            public double Since; // when the first block came
            public long Frames; // made so far
            public double Least = double.MaxValue; // the smallest delay (ms) among the last blocks; a single block may come late
            public double Missing; // ms
            public int Count;
        }

        private readonly string picture;
        private int lastNumber;
        private volatile Run run;

        public LiveSound(string picture)
        {
            this.picture = picture;
        }

        public Action<byte[]> OnPiece; // called on a thread of its own
        public Action<string> Log;

        public bool IsRunning => run != null;
        public double BegunAt { get; private set; }

        // Begins a new stream. Pages play a stream from its beginning, so a new page needs a new one.
        public void Begin(int rate)
        {
            End();
            BegunAt = Clock.NowMs;
            Run mine = new() { Number = ++lastNumber, Rate = rate };
            mine.Process = Tool.Start("ffmpeg", $"-v error -probesize 32 -analyzeduration 0 -f s16le -ar {rate} -ac 2 -i pipe:0 -stream_loop -1 -i {Tool.Quote(picture)} -map 1:v:0 -map 0:a:0 " +
                                                "-c:v copy -c:a libopus -b:a 128k -cluster_time_limit 100 -live 1 -flush_packets 1 -f webm pipe:1", true);
            run = mine;
            new Thread(() => Write(mine)) { IsBackground = true, Name = "TvView live in" }.Start();
            new Thread(() => Read(mine)) { IsBackground = true, Name = "TvView live out" }.Start();
        }

        // Called on the sound thread, which must never wait.
        public void Add(byte[] block)
        {
            Run mine = run;
            if (mine != null && !mine.Blocks.IsAddingCompleted)
            {
                mine.Blocks.TryAdd(KeepPace(mine, block));
            }
        }

        // The game's mixer now and then begins a block too late, altogether about three seconds in a quarter of an hour, and by that the TV's stock of
        // sound would run out. As long as time is missing, each block is drawn out by half a hundredth, which nobody hears.
        private static byte[] KeepPace(Run mine, byte[] block)
        {
            const int extra = 5;
            int frames = block.Length / 4;
            double now = Clock.NowMs;
            if (mine.Count == 0)
            {
                mine.Since = now;
            }

            mine.Least = Math.Min(mine.Least, now - mine.Since - mine.Frames * 1000.0 / mine.Rate);
            if (++mine.Count % 50 == 0)
            {
                mine.Missing = mine.Least;
                mine.Least = double.MaxValue;
            }

            if (mine.Missing > 5)
            {
                mine.Missing -= extra * 1000.0 / mine.Rate;
                block = Draw(block, frames, frames + extra);
                frames += extra;
            }

            mine.Frames += frames;
            return block;
        }

        private static byte[] Draw(byte[] block, int from, int to)
        {
            byte[] longer = new byte[to * 4];
            for (int i = 0; i < to; i++)
            {
                double place = i * (from - 1.0) / (to - 1);
                int first = Math.Min((int)place, from - 2);
                double part = place - first;
                for (int side = 0; side < 4; side += 2)
                {
                    int value = (int)Math.Round(BitConverter.ToInt16(block, first * 4 + side) * (1 - part) + BitConverter.ToInt16(block, first * 4 + 4 + side) * part);
                    longer[i * 4 + side] = (byte)value;
                    longer[i * 4 + side + 1] = (byte)(value >> 8);
                }
            }

            return longer;
        }

        public void End()
        {
            Run mine = run;
            run = null;
            if (mine != null)
            {
                mine.Blocks.CompleteAdding();
                Tool.End(mine.Process);
            }
        }

        private void Write(Run mine)
        {
            try
            {
                Stream stream = mine.Process.StandardInput.BaseStream;
                foreach (byte[] block in mine.Blocks.GetConsumingEnumerable())
                {
                    stream.Write(block, 0, block.Length);
                    stream.Flush();
                }
            }
            catch (Exception ex)
            {
                if (run == mine)
                {
                    Log?.Invoke($"live sound {mine.Number} ended: {ex.Message}");
                }
            }
        }

        private void Read(Run mine)
        {
            byte[] buffer = new byte[65536];
            try
            {
                Stream stream = mine.Process.StandardOutput.BaseStream;
                for (int index = 0, n; run == mine && (n = stream.Read(buffer, 0, buffer.Length)) > 0; index++)
                {
                    byte[] piece = new byte[12 + n];
                    piece[0] = 3;
                    BitConverter.GetBytes(mine.Number).CopyTo(piece, 4);
                    BitConverter.GetBytes(index).CopyTo(piece, 8); // so that a page notices a lost piece
                    Buffer.BlockCopy(buffer, 0, piece, 12, n);
                    OnPiece?.Invoke(piece);
                }
            }
            catch (Exception)
            {
                // The stream was ended.
            }

            if (run == mine)
            {
                run = null;
            }
        }
    }
}
