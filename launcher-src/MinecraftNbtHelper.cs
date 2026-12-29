using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ChaosLauncher
{
    /// <summary>
    /// Leitor/gravador NBT puro (uncompressed) para injetar 'Chaos Server (chaos.jogar.io)' em .minecraft/servers.dat com segurança.
    /// </summary>
    public static class MinecraftNbtHelper
    {
        private const byte TAG_End = 0;
        private const byte TAG_Byte = 1;
        private const byte TAG_Short = 2;
        private const byte TAG_Int = 3;
        private const byte TAG_Long = 4;
        private const byte TAG_Float = 5;
        private const byte TAG_Double = 6;
        private const byte TAG_Byte_Array = 7;
        private const byte TAG_String = 8;
        private const byte TAG_List = 9;
        private const byte TAG_Compound = 10;
        private const byte TAG_Int_Array = 11;
        private const byte TAG_Long_Array = 12;

        public static string GetServersDatPath(string modsPath)
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string mcRoot = Path.Combine(appData, ".minecraft");
            // Profile dir may have its own servers.dat or share .minecraft/servers.dat
            try
            {
                string profDir = Path.GetDirectoryName(modsPath);
                if (!string.IsNullOrEmpty(profDir))
                {
                    string profServers = Path.Combine(profDir, "servers.dat");
                    if (File.Exists(profServers)) return profServers;
                }
            }
            catch { }
            return Path.Combine(mcRoot, "servers.dat");
        }

        public static bool EnsureServerInList(string modsPath, string serverName, string serverIp, out string statusMessage)
        {
            try
            {
                string targetPath = GetServersDatPath(modsPath);
                string dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var entries = new List<Dictionary<string, object>>();

                if (File.Exists(targetPath))
                {
                    byte[] raw = File.ReadAllBytes(targetPath);
                    if (raw.Length > 4 && raw[0] == TAG_Compound)
                    {
                        using (var ms = new MemoryStream(raw))
                        {
                            var root = ReadNamedCompound(ms);
                            if (root != null && root.TryGetValue("servers", out var srvObj) && srvObj is List<object> list)
                            {
                                foreach (var item in list)
                                {
                                    if (item is Dictionary<string, object> d)
                                        entries.Add(d);
                                }
                            }
                        }
                    }

                    // Check if already present
                    foreach (var d in entries)
                    {
                        if (d.TryGetValue("ip", out var ipObj) && ipObj is string existingIp)
                        {
                            if (existingIp.IndexOf(serverIp, StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                statusMessage = $"Servidor '{serverIp}' já está salvo no Multiplayer.";
                                return false;
                            }
                        }
                    }

                    // Backup before writing
                    try { File.Copy(targetPath, targetPath + ".bak", true); } catch { }
                }

                // Prepend Chaos Server at index 0
                var chaosEntry = new Dictionary<string, object>
                {
                    ["name"] = serverName,
                    ["ip"] = serverIp,
                    ["acceptTextures"] = (byte)1
                };
                entries.Insert(0, chaosEntry);

                // Write clean uncompressed servers.dat
                using (var ms = new MemoryStream())
                {
                    ms.WriteByte(TAG_Compound);
                    WriteNbtString(ms, ""); // root name empty

                    ms.WriteByte(TAG_List);
                    WriteNbtString(ms, "servers");
                    ms.WriteByte(TAG_Compound);
                    WriteIntBE(ms, entries.Count);

                    foreach (var d in entries)
                    {
                        WriteCompoundPayload(ms, d);
                    }

                    ms.WriteByte(TAG_End); // close root compound
                    File.WriteAllBytes(targetPath, ms.ToArray());
                }

                statusMessage = $"Servidor '{serverName}' ({serverIp}) adicionado ao topo do Multiplayer!";
                return true;
            }
            catch (Exception ex)
            {
                statusMessage = "Não foi possível editar servers.dat: " + ex.Message;
                return false;
            }
        }

        private static Dictionary<string, object> ReadNamedCompound(Stream s)
        {
            int tag = s.ReadByte();
            if (tag != TAG_Compound) return null;
            ReadNbtString(s); // root name
            return ReadCompoundPayload(s);
        }

        private static Dictionary<string, object> ReadCompoundPayload(Stream s)
        {
            var dict = new Dictionary<string, object>();
            while (true)
            {
                int type = s.ReadByte();
                if (type <= 0) break;
                string name = ReadNbtString(s);
                dict[name] = ReadTagPayload(s, (byte)type);
            }
            return dict;
        }

        private static object ReadTagPayload(Stream s, byte type)
        {
            switch (type)
            {
                case TAG_Byte: return (byte)s.ReadByte();
                case TAG_Short: return ReadShortBE(s);
                case TAG_Int: return ReadIntBE(s);
                case TAG_Long: return ReadLongBE(s);
                case TAG_Float: return ReadBytes(s, 4);
                case TAG_Double: return ReadBytes(s, 8);
                case TAG_Byte_Array:
                    int bl = ReadIntBE(s);
                    return ReadBytes(s, bl);
                case TAG_String: return ReadNbtString(s);
                case TAG_List:
                    byte elemType = (byte)s.ReadByte();
                    int count = ReadIntBE(s);
                    var list = new List<object>(Math.Max(0, count));
                    for (int i = 0; i < count; i++) list.Add(ReadTagPayload(s, elemType));
                    return list;
                case TAG_Compound: return ReadCompoundPayload(s);
                case TAG_Int_Array:
                    int il = ReadIntBE(s);
                    return ReadBytes(s, il * 4);
                case TAG_Long_Array:
                    int ll = ReadIntBE(s);
                    return ReadBytes(s, ll * 8);
                default:
                    throw new InvalidDataException("Tag NBT desconhecida: " + type);
            }
        }

        private static void WriteCompoundPayload(Stream s, Dictionary<string, object> dict)
        {
            foreach (var kv in dict)
            {
                if (kv.Value is string str)
                {
                    s.WriteByte(TAG_String);
                    WriteNbtString(s, kv.Key);
                    WriteNbtString(s, str);
                }
                else if (kv.Value is byte b)
                {
                    s.WriteByte(TAG_Byte);
                    WriteNbtString(s, kv.Key);
                    s.WriteByte(b);
                }
                else if (kv.Value is int iv)
                {
                    s.WriteByte(TAG_Int);
                    WriteNbtString(s, kv.Key);
                    WriteIntBE(s, iv);
                }
            }
            s.WriteByte(TAG_End);
        }

        private static byte[] ReadBytes(Stream s, int n)
        {
            byte[] buf = new byte[n];
            int off = 0;
            while (off < n)
            {
                int r = s.Read(buf, off, n - off);
                if (r <= 0) break;
                off += r;
            }
            return buf;
        }

        private static short ReadShortBE(Stream s)
        {
            byte[] b = ReadBytes(s, 2);
            return (short)((b[0] << 8) | b[1]);
        }

        private static int ReadIntBE(Stream s)
        {
            byte[] b = ReadBytes(s, 4);
            return (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
        }

        private static long ReadLongBE(Stream s)
        {
            byte[] b = ReadBytes(s, 8);
            long v = 0;
            for (int i = 0; i < 8; i++) v = (v << 8) | b[i];
            return v;
        }

        private static string ReadNbtString(Stream s)
        {
            int len = (ushort)ReadShortBE(s);
            if (len == 0) return "";
            return Encoding.UTF8.GetString(ReadBytes(s, len));
        }

        private static void WriteIntBE(Stream s, int v)
        {
            s.WriteByte((byte)((v >> 24) & 0xFF));
            s.WriteByte((byte)((v >> 16) & 0xFF));
            s.WriteByte((byte)((v >> 8) & 0xFF));
            s.WriteByte((byte)(v & 0xFF));
        }

        private static void WriteNbtString(Stream s, string str)
        {
            byte[] b = Encoding.UTF8.GetBytes(str ?? "");
            s.WriteByte((byte)((b.Length >> 8) & 0xFF));
            s.WriteByte((byte)(b.Length & 0xFF));
            s.Write(b, 0, b.Length);
        }
    }
}
