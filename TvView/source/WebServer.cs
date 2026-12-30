using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace TvView
{
    internal static class Clock
    {
        private static readonly Stopwatch watch = Stopwatch.StartNew();
        public static double NowMs => watch.Elapsed.TotalMilliseconds;
    }

    internal static class Text
    {
        public static string Of(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    // A small web server for the TV's browser: files and one open line (WebSocket) per page.
    // It has one thread per connection. Only computers of the home network are answered.
    internal sealed class WebServer
    {
        public readonly int Port;
        public Action<Request> OnRequest;
        public Action<Page> OnPageOpened;
        public Action<Page> OnPageClosed;
        public Action<Page, string> OnMessage;

        private readonly TcpListener listener;
        private readonly HashSet<TcpClient> connections = new();
        private volatile Page[] pages = Array.Empty<Page>();
        private volatile bool closed;

        public WebServer(int firstPort)
        {
            for (Port = firstPort; ; Port++)
            {
                try
                {
                    listener = new TcpListener(IPAddress.Any, Port);
                    listener.Start();
                    break;
                }
                catch (SocketException) when (Port < firstPort + 4)
                {
                    // Another copy of the game has this port.
                }
            }

            new Thread(Accept) { IsBackground = true, Name = "TvView server" }.Start();
        }

        public Page[] Pages => pages;

        public void Send(string json)
        {
            foreach (Page page in pages)
            {
                page.Send(json);
            }
        }

        public void Close()
        {
            closed = true;
            listener.Stop();
            lock (connections)
            {
                foreach (TcpClient connection in connections)
                {
                    connection.Close();
                }
            }
        }

        private void Accept()
        {
            while (!closed)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    new Thread(() => Serve(client)) { IsBackground = true, Name = "TvView connection" }.Start();
                }
                catch (Exception)
                {
                    if (!closed)
                    {
                        Thread.Sleep(50);
                    }
                }
            }
        }

        private static bool IsAtHome(IPAddress address)
        {
            byte[] b = address.MapToIPv4().GetAddressBytes();
            return b[0] is 127 or 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 169 && b[1] == 254);
        }

        private void Serve(TcpClient client)
        {
            lock (connections)
            {
                connections.Add(client);
            }

            try
            {
                if (closed || !IsAtHome(((IPEndPoint)client.Client.RemoteEndPoint).Address))
                {
                    return;
                }

                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                stream.ReadTimeout = 60000;
                while (!closed)
                {
                    Request request = Request.Read(stream);
                    if (request == null)
                    {
                        return;
                    }

                    if (string.Equals(request.Header("Upgrade"), "websocket", StringComparison.OrdinalIgnoreCase))
                    {
                        ServePage(client, stream, request);
                        return;
                    }

                    OnRequest(request);
                    if (!request.Answered)
                    {
                        request.Send(404, "text/plain", Encoding.UTF8.GetBytes("not found"));
                    }

                    if (!request.KeepAlive)
                    {
                        return;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // The other side has closed the connection.
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning($"TvView - request failed: {ex}");
            }
            finally
            {
                lock (connections)
                {
                    connections.Remove(client);
                }

                client.Close();
            }
        }

        private void ServePage(TcpClient client, NetworkStream stream, Request request)
        {
            using SHA1 sha1 = SHA1.Create();
            string accept = Convert.ToBase64String(sha1.ComputeHash(Encoding.ASCII.GetBytes(request.Header("Sec-WebSocket-Key") + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            byte[] answer = Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n");
            stream.Write(answer, 0, answer.Length);
            stream.WriteTimeout = 6000; // a TV that takes nothing for so long is gone
            stream.ReadTimeout = 15000; // the page says something every second

            Page page = new(stream, ((IPEndPoint)client.Client.RemoteEndPoint).Address.MapToIPv4().ToString());
            lock (connections)
            {
                pages = new List<Page>(pages) { page }.ToArray();
            }

            try
            {
                OnPageOpened(page);
                page.Read(text => OnMessage(page, text));
            }
            finally
            {
                page.Close();
                lock (connections)
                {
                    List<Page> left = new(pages);
                    left.Remove(page);
                    pages = left.ToArray();
                }

                OnPageClosed(page);
            }
        }
    }

    internal sealed class Request
    {
        public string Method;
        public string Path;
        public bool KeepAlive;
        public bool Answered;

        private readonly Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        private NetworkStream stream;

        public string Header(string name) => headers.TryGetValue(name, out string value) ? value : null;

        public static Request Read(NetworkStream stream)
        {
            MemoryStream head = new();
            int state = 0;
            while (state < 4)
            {
                int b = stream.ReadByte();
                if (b < 0 || head.Length > 16384)
                {
                    return null;
                }

                head.WriteByte((byte)b);
                state = b == (state % 2 == 0 ? '\r' : '\n') ? state + 1 : b == '\r' ? 1 : 0;
            }

            string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            string[] first = lines.Length > 0 ? lines[0].Split(' ') : Array.Empty<string>();
            if (first.Length < 3)
            {
                return null;
            }

            Request request = new() { Method = first[0], Path = first[1].Split('?')[0], stream = stream };
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    request.headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                }
            }

            request.KeepAlive = first[2] == "HTTP/1.1" && request.Method is "GET" or "HEAD"
                                && !string.Equals(request.Header("Connection"), "close", StringComparison.OrdinalIgnoreCase);
            return request;
        }

        private void SendHead(int status, string type, long length, string more = "")
        {
            string word = status switch { 200 => "OK", 206 => "Partial Content", 404 => "Not Found", 416 => "Range Not Satisfiable", _ => "Status" };
            byte[] head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {word}\r\nContent-Type: {type}\r\nContent-Length: {length}\r\nCache-Control: no-store\r\n{more}" +
                                                  $"Connection: {(KeepAlive ? "keep-alive" : "close")}\r\n\r\n");
            Answered = true;
            stream.Write(head, 0, head.Length);
        }

        public void Send(int status, string type, byte[] body)
        {
            SendHead(status, type, body.Length);
            if (Method != "HEAD")
            {
                stream.Write(body, 0, body.Length);
            }
        }

        // Video players ask for parts of a file.
        public void SendFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long from = 0;
            long to = file.Length - 1;
            string range = Header("Range");
            bool isPart = range != null && range.StartsWith("bytes=");
            if (isPart)
            {
                string[] ends = range.Substring(6).Split(',')[0].Split('-');
                if (ends[0].Trim().Length == 0)
                {
                    from = Math.Max(0, file.Length - long.Parse(ends[1]));
                }
                else
                {
                    from = long.Parse(ends[0]);
                    if (ends.Length > 1 && ends[1].Trim().Length > 0)
                    {
                        to = Math.Min(to, long.Parse(ends[1]));
                    }
                }

                if (from > to)
                {
                    SendHead(416, "text/plain", 0, $"Content-Range: bytes */{file.Length}\r\n");
                    return;
                }
            }

            SendHead(isPart ? 206 : 200, TypeOf(path), to - from + 1, "Accept-Ranges: bytes\r\n" + (isPart ? $"Content-Range: bytes {from}-{to}/{file.Length}\r\n" : ""));
            if (Method == "HEAD")
            {
                return;
            }

            file.Position = from;
            byte[] buffer = new byte[65536];
            for (long left = to - from + 1; left > 0;)
            {
                int n = file.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (n <= 0)
                {
                    throw new IOException("file became shorter");
                }

                stream.Write(buffer, 0, n);
                left -= n;
            }
        }

        private static string TypeOf(string path)
        {
            return System.IO.Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8",
                ".js" => "text/javascript; charset=utf-8",
                ".webm" => "video/webm",
                ".mp4" or ".m4v" => "video/mp4",
                ".mkv" => "video/x-matroska",
                ".avi" => "video/x-msvideo",
                ".mpg" or ".mpeg" => "video/mpeg",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".webp" => "image/webp",
                ".gif" => "image/gif",
                _ => "application/octet-stream",
            };
        }
    }

    // The open line to one page. Everything is sent by a thread of its own, so the game never waits for the TV.
    internal sealed class Page
    {
        private static int lastId;

        public readonly int Id = Interlocked.Increment(ref lastId);
        public readonly string Address;
        public volatile bool IsCast; // a TV shows the page through Google Cast
        public volatile bool HasSound; // the page may play sound (some browsers want a key press first)
        public volatile bool PlaysSong; // the page is playing the song itself
        public volatile string ReadyFor; // the start for which the page has the song ready
        public int PicturesUnderway;

        private readonly NetworkStream stream;
        private readonly Queue<(byte kind, byte[] data)> queue = new();
        private int soundInQueue;
        private bool closed;

        public Page(NetworkStream stream, string address)
        {
            this.stream = stream;
            Address = address;
            new Thread(Write) { IsBackground = true, Name = "TvView page" }.Start();
        }

        public void Send(string json) => Add(1, Encoding.UTF8.GetBytes(json));

        public void SendPicture(byte[] data)
        {
            Interlocked.Increment(ref PicturesUnderway);
            Add(2, data);
        }

        // When the line is far too slow, pieces are lost. The page notices that and asks for a new stream.
        public void SendSound(byte[] data)
        {
            lock (queue)
            {
                if (soundInQueue > 200)
                {
                    return;
                }

                soundInQueue++;
            }

            Add(3, data);
        }

        public void Close()
        {
            lock (queue)
            {
                closed = true;
                Monitor.PulseAll(queue);
            }

            stream.Close();
        }

        private void Add(byte kind, byte[] data)
        {
            lock (queue)
            {
                if (closed)
                {
                    return;
                }

                queue.Enqueue((kind, data));
                Monitor.Pulse(queue);
            }
        }

        private void Write()
        {
            byte[] head = new byte[10];
            try
            {
                while (true)
                {
                    byte kind;
                    byte[] data;
                    lock (queue)
                    {
                        while (queue.Count == 0 && !closed)
                        {
                            Monitor.Wait(queue);
                        }

                        if (closed)
                        {
                            return;
                        }

                        (kind, data) = queue.Dequeue();
                        if (kind == 3)
                        {
                            soundInQueue--;
                        }
                    }

                    int n;
                    head[0] = (byte)(kind switch { 1 => 0x81, 10 => 0x8A, _ => 0x82 });
                    if (data.Length < 126)
                    {
                        head[1] = (byte)data.Length;
                        n = 2;
                    }
                    else if (data.Length < 65536)
                    {
                        head[1] = 126;
                        head[2] = (byte)(data.Length >> 8);
                        head[3] = (byte)data.Length;
                        n = 4;
                    }
                    else
                    {
                        head[1] = 127;
                        for (int i = 0; i < 8; i++)
                        {
                            head[2 + i] = (byte)((long)data.Length >> (56 - 8 * i));
                        }

                        n = 10;
                    }

                    if (data.Length < 1400)
                    {
                        // one packet instead of two
                        byte[] whole = new byte[n + data.Length];
                        Buffer.BlockCopy(head, 0, whole, 0, n);
                        Buffer.BlockCopy(data, 0, whole, n, data.Length);
                        stream.Write(whole, 0, whole.Length);
                    }
                    else
                    {
                        stream.Write(head, 0, n);
                        stream.Write(data, 0, data.Length);
                    }
                }
            }
            catch (Exception)
            {
                Close();
            }
        }

        public void Read(Action<string> onText)
        {
            MemoryStream message = new();
            while (true)
            {
                byte[] head = ReadBytes(2);
                int code = head[0] & 15;
                long length = head[1] & 127;
                if (length >= 126)
                {
                    byte[] more = ReadBytes(length == 126 ? 2 : 8);
                    length = 0;
                    foreach (byte b in more)
                    {
                        length = (length << 8) | b;
                    }
                }

                if (length > 1 << 20)
                {
                    throw new IOException("message too long");
                }

                byte[] mask = (head[1] & 128) != 0 ? ReadBytes(4) : new byte[4];
                byte[] data = ReadBytes((int)length);
                for (int i = 0; i < data.Length; i++)
                {
                    data[i] ^= mask[i & 3];
                }

                switch (code)
                {
                    case 8:
                        return;
                    case 9:
                        Add(10, data);
                        break;
                    case 0:
                    case 1:
                        message.Write(data, 0, data.Length);
                        if ((head[0] & 128) != 0)
                        {
                            string text = Encoding.UTF8.GetString(message.ToArray());
                            message.SetLength(0);
                            onText(text);
                        }

                        break;
                }
            }
        }

        private byte[] ReadBytes(int count)
        {
            byte[] data = new byte[count];
            for (int done = 0; done < count;)
            {
                int n = stream.Read(data, done, count - done);
                if (n <= 0)
                {
                    throw new IOException("closed");
                }

                done += n;
            }

            return data;
        }
    }
}
