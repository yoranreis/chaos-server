using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ChaosLauncher
{
    /// <summary>
    /// Faz Minecraft Server List Ping (SLP 1.7+) via TCP puro para mostrar online/jogadores/ping em tempo real.
    /// </summary>
    public static class ServerPinger
    {
        public static async Task<ServerPingResult> PingAsync(string host, int port, int timeoutMs = 3500)
        {
            var result = new ServerPingResult { Online = false };
            try
            {
                using (var client = new TcpClient())
                {
                    var sw = Stopwatch.StartNew();
                    var connectTask = client.ConnectAsync(host, port);
                    if (await Task.WhenAny(connectTask, Task.Delay(timeoutMs)) != connectTask || !client.Connected)
                        return result;

                    sw.Stop();
                    result.LatencyMs = (int)Math.Max(1, sw.ElapsedMilliseconds);

                    client.ReceiveTimeout = timeoutMs;
                    client.SendTimeout = timeoutMs;
                    using (var stream = client.GetStream())
                    {
                        // 1. Handshake packet (Packet ID 0x00, Protocol 767 = 1.21.1, NextState = 1)
                        var handshake = new MemoryStream();
                        WriteVarInt(handshake, 0x00);
                        WriteVarInt(handshake, 767);
                        WriteString(handshake, host);
                        handshake.WriteByte((byte)((port >> 8) & 0xFF));
                        handshake.WriteByte((byte)(port & 0xFF));
                        WriteVarInt(handshake, 1);
                        await SendPacketAsync(stream, handshake.ToArray());

                        // 2. Status Request (Packet ID 0x00)
                        await SendPacketAsync(stream, new byte[] { 0x00 });

                        // 3. Read Status Response
                        int packetLen = ReadVarInt(stream);
                        if (packetLen <= 0 || packetLen > 262144) return result;

                        int packetId = ReadVarInt(stream);
                        if (packetId != 0x00) return result;

                        int jsonLen = ReadVarInt(stream);
                        if (jsonLen <= 0 || jsonLen > 262144) return result;

                        byte[] jsonBuf = new byte[jsonLen];
                        int read = 0;
                        while (read < jsonLen)
                        {
                            int r = await stream.ReadAsync(jsonBuf, read, jsonLen - read);
                            if (r <= 0) break;
                            read += r;
                        }

                        string json = Encoding.UTF8.GetString(jsonBuf, 0, read);
                        result.Online = true;

                        var mMax = Regex.Match(json, "\"max\"\\s*:\\s*(\\d+)");
                        var mOnline = Regex.Match(json, "\"online\"\\s*:\\s*(\\d+)");
                        if (mMax.Success) result.PlayersMax = int.Parse(mMax.Groups[1].Value);
                        if (mOnline.Success) result.PlayersOnline = int.Parse(mOnline.Groups[1].Value);

                        // Extract online player names from players.sample
                        var mSample = Regex.Match(json, "\"sample\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
                        if (mSample.Success)
                        {
                            var nameMatches = Regex.Matches(mSample.Groups[1].Value, "\"name\"\\s*:\\s*\"([^\"]+)\"");
                            foreach (Match nm in nameMatches)
                            {
                                string pName = nm.Groups[1].Value.Trim();
                                if (!string.IsNullOrEmpty(pName) && !pName.StartsWith("§") && !result.PlayerNames.Contains(pName))
                                    result.PlayerNames.Add(pName);
                            }
                        }
                    }
                }
            }
            catch
            {
                result.Online = false;
            }
            return result;
        }

        private static async Task SendPacketAsync(NetworkStream stream, byte[] payload)
        {
            var framed = new MemoryStream();
            WriteVarInt(framed, payload.Length);
            framed.Write(payload, 0, payload.Length);
            byte[] buf = framed.ToArray();
            await stream.WriteAsync(buf, 0, buf.Length);
            await stream.FlushAsync();
        }

        private static void WriteVarInt(Stream s, int value)
        {
            uint u = (uint)value;
            while ((u & ~0x7Fu) != 0)
            {
                s.WriteByte((byte)((u & 0x7Fu) | 0x80u));
                u >>= 7;
            }
            s.WriteByte((byte)u);
        }

        private static void WriteString(Stream s, string str)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(str);
            WriteVarInt(s, bytes.Length);
            s.Write(bytes, 0, bytes.Length);
        }

        private static int ReadVarInt(Stream s)
        {
            int numRead = 0;
            int result = 0;
            while (true)
            {
                int b = s.ReadByte();
                if (b < 0) return -1;
                result |= (b & 0x7F) << (7 * numRead);
                numRead++;
                if (numRead > 5) return -1;
                if ((b & 0x80) == 0) break;
            }
            return result;
        }
    }
}
