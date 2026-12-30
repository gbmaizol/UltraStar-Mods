using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TvView
{
    // The songs' sound in the one form that every TV plays: an ordinary video file with a black picture. ffmpeg makes it in the background,
    // about two seconds for a song, and it is kept for the next time.
    internal sealed class SoundFiles
    {
        // Silence before the song. In it the TV's player warms up, and there it rests during a long pause.
        public const int LeadInMillis = 6000;
        private const long maxBytes = 400L * 1024 * 1024; // some 80 songs

        private readonly string folder;
        private readonly string picture;
        private readonly HashSet<string> failed = new();
        private readonly object gate = new();
        private string wanted;
        private Process worker;
        private int count;

        public SoundFiles(string folder, string picture)
        {
            this.folder = folder;
            this.picture = picture;
        }

        // Both are called on a worker thread.
        public Action Finished;
        public Action<string> Log;

        // The file, or null as long as it is being made or if it cannot be made.
        public string Get(string song, string size, out bool hasFailed)
        {
            FileInfo info = new(song);
            using SHA1 sha1 = SHA1.Create();
            string key = BitConverter.ToString(sha1.ComputeHash(Encoding.UTF8.GetBytes($"{song}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{LeadInMillis}"))).Replace("-", "").Substring(0, 16);
            string copy = Path.Combine(folder, $"{key}-{size}.webm");
            hasFailed = false;
            if (File.Exists(copy))
            {
                File.SetLastAccessTimeUtc(copy, DateTime.UtcNow);
                return copy;
            }

            lock (gate)
            {
                hasFailed = failed.Contains(copy);
                if (hasFailed || wanted == copy)
                {
                    return null;
                }

                wanted = copy;
                Tool.End(worker);
                worker = null;
            }

            new Thread(() => Make(song, copy, size)) { IsBackground = true, Name = "TvView sound" }.Start();
            return null;
        }

        // The file with this name, for a page that asks for it.
        public string Find(string name) => Regex.IsMatch(name, "^[0-9A-F]{16}-(best|medium|small)\\.webm$") ? Path.Combine(folder, name) : null;

        public void Stop()
        {
            lock (gate)
            {
                wanted = null;
                Tool.End(worker);
                worker = null;
            }
        }

        private void Make(string song, string copy, string size)
        {
            string part = $"{copy}.{Interlocked.Increment(ref count)}.part";
            double begun = Clock.NowMs;
            try
            {
                Directory.CreateDirectory(folder);
                string quality = size switch { "small" => "-b:a 48k -ac 1", "medium" => "-b:a 96k -ac 2", _ => "-b:a 160k -ac 2" };
                Process process;
                lock (gate)
                {
                    if (wanted != copy)
                    {
                        return;
                    }

                    process = worker = Tool.Start("nice", $"-n 10 ffmpeg -nostdin -y -v error -stream_loop -1 -i {Tool.Quote(picture)} -i {Tool.Quote(song)} -map 0:v:0 -map 1:a:0 -c:v copy " +
                                                          $"-af adelay={LeadInMillis}:all=1 -c:a libopus {quality} -shortest -cues_to_front 1 -f webm {Tool.Quote(part)}");
                }

                process.WaitForExit();
                lock (gate)
                {
                    if (worker != process)
                    {
                        return; // somebody has gone on to another song
                    }

                    wanted = null;
                    worker = null;
                    if (process.ExitCode != 0 || !File.Exists(part))
                    {
                        failed.Add(copy);
                        Log?.Invoke($"no sound file of '{song}' (ffmpeg: {process.ExitCode})");
                    }
                    else
                    {
                        File.Delete(copy);
                        File.Move(part, copy);
                        Log?.Invoke($"sound of '{Path.GetFileNameWithoutExtension(song)}' made in {Text.Of((Clock.NowMs - begun) / 1000)} s");
                    }
                }

                RemoveOldest();
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    failed.Add(copy);
                    wanted = wanted == copy ? null : wanted;
                }

                Log?.Invoke($"no sound file of '{song}': {ex.Message}");
            }
            finally
            {
                if (File.Exists(part))
                {
                    File.Delete(part);
                }
            }

            Finished?.Invoke();
        }

        private void RemoveOldest()
        {
            long sum = 0;
            foreach (FileInfo file in new DirectoryInfo(folder).GetFiles("*.webm").OrderByDescending(it => it.LastAccessTimeUtc))
            {
                sum += file.Length;
                if (sum > maxBytes)
                {
                    file.Delete();
                    File.Delete($"{file.FullName}.shift");
                }
            }
        }
    }
}
