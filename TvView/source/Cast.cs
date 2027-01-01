using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TvView
{
    // Finds TVs with Google Cast and lets them open the page. The small Cast app "DashCast" does nothing else than showing an address.
    internal static class Cast
    {
        private const string app = "84912283";
        private const string toConnection = "urn:x-cast:com.google.cast.tp.connection";
        private const string toHeartbeat = "urn:x-cast:com.google.cast.tp.heartbeat";
        private const string toReceiver = "urn:x-cast:com.google.cast.receiver";
        private const string toApp = "urn:x-cast:com.madmod.dashcast";

        internal sealed class Tv
        {
            public string Name;
            public string Address;
            public int Port;
        }

        // The TV has understood the order, but it does not want to open the page.
        internal sealed class RefusedException : IOException
        {
            public RefusedException(string reason) : base($"The TV refuses the page ({reason}).")
            {
            }
        }

        // Whether the TV would accept an order now. It can be on the list of TVs without that: for minutes after it was switched on, and for a while after it was
        // switched off.
        public static bool Accepts(Tv tv)
        {
            try
            {
                using Line line = new(tv, default, 3000);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Takes about a second. avahi-browse belongs to the system; it already knows the devices of the network.
        public static List<Tv> Find()
        {
            Dictionary<string, Tv> result = new();
            Process process = Tool.Start("avahi-browse", "-rptk _googlecast._tcp");
            process.WaitForExit(6000);
            Tool.End(process);
            foreach (string line in process.StandardOutput.ReadToEnd().Split('\n'))
            {
                // =;wlp0s20f3;IPv4;name;type;domain;host;address;port;"key=value" "key=value"
                string[] part = line.Split(new[] { ';' }, 10);
                if (part.Length < 10 || part[0] != "=" || !IPAddress.TryParse(part[7], out IPAddress address) || address.AddressFamily != AddressFamily.InterNetwork
                    || !int.TryParse(part[8], out int port))
                {
                    continue;
                }

                string name = part[9].Split('"').FirstOrDefault(it => it.StartsWith("fn="))?.Substring(3);
                result[part[7]] = new Tv { Name = string.IsNullOrEmpty(name) ? part[7] : Unescape(name), Address = part[7], Port = port };
            }

            return result.Values.OrderBy(it => it.Name).ToList();
        }

        // avahi writes special characters as \ddd (one number per byte)
        private static string Unescape(string text)
        {
            MemoryStream bytes = new();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 3 < text.Length && int.TryParse(text.Substring(i + 1, 3), out int code) && code < 256)
                {
                    bytes.WriteByte((byte)code);
                    i += 3;
                }
                else if (text[i] == '\\' && i + 1 < text.Length)
                {
                    bytes.WriteByte((byte)text[++i]);
                }
                else
                {
                    byte[] one = Encoding.UTF8.GetBytes(text[i].ToString());
                    bytes.Write(one, 0, one.Length);
                }
            }

            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        // "begins" is called each time just before the TV is told to start the app.
        public static void Open(Tv tv, string url, CancellationToken stop, Action begins)
        {
            Stop(tv, true, stop); // the page of the last time has taken the place of the app's own page, and it would not hear of an address
            for (int i = 0; i < 3; i++) // now and then an LG does not hear it the first time
            {
                using Line line = new(tv, stop); // a new one each time, because after a time limit the encrypted line is of no more use
                begins();
                line.Send("receiver-0", toReceiver, new { type = "LAUNCH", appId = app, requestId = 10 + i });
                JToken running = line.WaitForApp(10000);
                if (running != null)
                {
                    string session = (string)running["transportId"];
                    line.Send(session, toConnection, new { type = "CONNECT" });
                    line.Send(session, toApp, new { url, force = true, reload = false, reload_time = 0 });
                    line.Listen(2500, _ => false); // the page of the app needs a moment until it has read the address
                    return;
                }
            }

            throw new IOException("The TV did not start the page.");
        }

        public static void Stop(Tv tv, bool opensAgain = false, CancellationToken stop = default)
        {
            using Line line = new(tv, stop);
            JToken running = null;
            line.Send("receiver-0", toReceiver, new { type = "GET_STATUS", requestId = 1 });
            line.Listen(5000, message => HasState(message, out running));
            if (running != null)
            {
                line.Send("receiver-0", toReceiver, new { type = "STOP", sessionId = (string)running["sessionId"], requestId = 2 });
                line.Listen(5000, message => HasState(message, out JToken left) && left == null);
                if (opensAgain)
                {
                    line.Listen(1500, _ => false); // before that an LG would not start anything new
                }
            }
        }

        // Before its state a TV may send a short message whose "status" is only a word, such as USER_ALLOWED.
        private static bool HasState(JObject message, out JToken running)
        {
            JObject state = message["status"] as JObject;
            running = (state?["applications"] as JArray)?.FirstOrDefault(it => (string)it["appId"] == app && it["transportId"] != null);
            return state != null;
        }

        private sealed class Line : IDisposable
        {
            private readonly TcpClient client = new();
            private readonly SslStream stream;
            private readonly CancellationTokenRegistration end;

            // "stop" ends at once whatever the line is waiting for.
            public Line(Tv tv, CancellationToken stop = default, int millis = 5000)
            {
                end = stop.Register(client.Close);
                try
                {
                    if (!client.ConnectAsync(tv.Address, tv.Port).Wait(millis, stop))
                    {
                        throw new IOException("The TV does not answer.");
                    }

                    client.NoDelay = true;
                    client.ReceiveTimeout = millis;
                    client.SendTimeout = millis;
                    // every Cast device has a certificate that it has made itself
                    stream = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
                    stream.AuthenticateAsClient(tv.Address, null, SslProtocols.Tls12, false);
                    Send("receiver-0", toConnection, new { type = "CONNECT" });
                }
                catch (Exception)
                {
                    Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                end.Dispose();
                try
                {
                    stream?.Dispose();
                }
                catch (Exception)
                {
                    // The line was broken already.
                }

                client.Close();
            }

            public void Send(string to, string about, object message)
            {
                MemoryStream body = new();
                body.WriteByte(0x08);
                body.WriteByte(0);
                Field(body, 2, "sender-0");
                Field(body, 3, to);
                Field(body, 4, about);
                body.WriteByte(0x28);
                body.WriteByte(0);
                Field(body, 6, JsonConvert.SerializeObject(message));
                byte[] data = body.ToArray();
                byte[] whole = new byte[data.Length + 4];
                for (int i = 0; i < 4; i++)
                {
                    whole[i] = (byte)(data.Length >> (24 - 8 * i));
                }

                data.CopyTo(whole, 4);
                stream.Write(whole, 0, whole.Length);
                stream.Flush();
            }

            private static void Field(Stream target, int number, string text)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                target.WriteByte((byte)((number << 3) | 2));
                int length = bytes.Length;
                for (; length > 127; length >>= 7)
                {
                    target.WriteByte((byte)(length & 127 | 128));
                }

                target.WriteByte((byte)length);
                target.Write(bytes, 0, bytes.Length);
            }

            public JToken WaitForApp(int millis)
            {
                JToken found = null;
                Listen(millis, message =>
                {
                    if ((string)message["type"] == "LAUNCH_ERROR")
                    {
                        throw new RefusedException((string)message["reason"]);
                    }

                    return HasState(message, out found) && found != null;
                });
                return found;
            }

            // Reads messages until one of them is the wanted one or the time is over.
            public void Listen(int millis, Func<JObject, bool> isWanted)
            {
                double until = Clock.NowMs + millis;
                while (true)
                {
                    int left = (int)(until - Clock.NowMs);
                    if (left <= 0)
                    {
                        return;
                    }

                    stream.ReadTimeout = Math.Max(1, left);
                    byte[] data;
                    try
                    {
                        byte[] head = Read(4);
                        data = Read((head[0] << 24) | (head[1] << 16) | (head[2] << 8) | head[3]);
                    }
                    catch (Exception ex) when (IsTimeOver(ex))
                    {
                        return; // nothing more came in this time
                    }

                    (string about, string from, string text) = Parse(data);
                    if (string.IsNullOrEmpty(text) || text[0] != '{')
                    {
                        continue;
                    }

                    JObject message = JObject.Parse(text);
                    if ((string)message["type"] == "PING")
                    {
                        Send(from ?? "receiver-0", toHeartbeat, new { type = "PONG" });
                    }
                    else if (isWanted(message))
                    {
                        return;
                    }
                }
            }

            // The encrypted stream wraps the error of the socket in one or two others.
            private static bool IsTimeOver(Exception ex)
            {
                while (ex != null && ex is not SocketException)
                {
                    ex = ex.InnerException;
                }

                return ex is SocketException { SocketErrorCode: SocketError.TimedOut or SocketError.WouldBlock };
            }

            private byte[] Read(int count)
            {
                if (count is < 0 or > 1 << 20)
                {
                    throw new IOException("unexpected answer");
                }

                byte[] data = new byte[count];
                for (int done = 0; done < count;)
                {
                    int n = stream.Read(data, done, count - done);
                    if (n <= 0)
                    {
                        throw new IOException("The TV has closed the connection.");
                    }

                    done += n;
                }

                return data;
            }

            private static (string about, string from, string text) Parse(byte[] data)
            {
                string about = null;
                string from = null;
                string text = null;
                int i = 0;

                int Number()
                {
                    int value = 0;
                    for (int shift = 0; i < data.Length; shift += 7)
                    {
                        byte b = data[i++];
                        value |= (b & 127) << shift;
                        if (b < 128)
                        {
                            break;
                        }
                    }

                    return value;
                }

                while (i < data.Length)
                {
                    int key = Number();
                    int value = Number();
                    if ((key & 7) != 2)
                    {
                        continue;
                    }

                    string content = Encoding.UTF8.GetString(data, i, Math.Min(value, data.Length - i));
                    i += value;
                    switch (key >> 3)
                    {
                        case 2: from = content; break;
                        case 4: about = content; break;
                        case 6: text = content; break;
                    }
                }

                return (about, from, text);
            }
        }
    }
}
