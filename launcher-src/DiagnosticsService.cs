using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ChaosLauncher
{
    public class PcDiagnosticReport
    {
        public int TotalRamGb { get; set; }
        public int RecommendedRamMb { get; set; }
        public int TLauncherRamMb { get; set; } // 0 if unknown
        public bool IsMinecraftRunning { get; set; }
        public bool ProfileExists { get; set; }
        public string ProfileName { get; set; }
        public string SummaryColorHex { get; set; }
        public string SummaryText { get; set; }
    }

    public static class DiagnosticsService
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX() { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        public static bool IsMinecraftRunning()
        {
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        string name = p.ProcessName.ToLowerInvariant();
                        if (name == "javaw" || name == "java")
                        {
                            string title = p.MainWindowTitle ?? "";
                            if (title.IndexOf("Minecraft", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                title.IndexOf("NeoForge", StringComparison.OrdinalIgnoreCase) >= 0)
                                return true;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        public static PcDiagnosticReport RunDiagnostics(string modsPath)
        {
            var r = new PcDiagnosticReport();

            // 1. System RAM
            try
            {
                var mem = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(mem))
                    r.TotalRamGb = (int)Math.Round(mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0));
            }
            catch { r.TotalRamGb = 0; }

            if (r.TotalRamGb >= 24) r.RecommendedRamMb = 10240;
            else if (r.TotalRamGb >= 16) r.RecommendedRamMb = 8192;
            else if (r.TotalRamGb >= 12) r.RecommendedRamMb = 7168;
            else r.RecommendedRamMb = 6144;

            // 2. Read TLauncher allocated RAM if present
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string tlProps = Path.Combine(appData, ".tlauncher", "tlauncher-2.0.properties");
                if (File.Exists(tlProps))
                {
                    foreach (var line in File.ReadAllLines(tlProps))
                    {
                        if (line.StartsWith("minecraft.memory=", StringComparison.OrdinalIgnoreCase))
                        {
                            if (int.TryParse(line.Substring("minecraft.memory=".Length).Trim(), out int mb))
                                r.TLauncherRamMb = mb;
                            break;
                        }
                    }
                }
            }
            catch { }

            // 3. Minecraft running?
            r.IsMinecraftRunning = IsMinecraftRunning();

            // 4. Profile exists?
            try
            {
                string profDir = Path.GetDirectoryName(modsPath);
                r.ProfileName = Path.GetFileName(profDir ?? "modpackdusguri");
                r.ProfileExists = !string.IsNullOrEmpty(profDir) && Directory.Exists(profDir) &&
                                  Directory.GetFiles(profDir, "*.json").Length > 0;
            }
            catch { }

            // Build concise verdict
            if (r.IsMinecraftRunning)
            {
                r.SummaryColorHex = "#F59E0B";
                r.SummaryText = "Minecraft está aberto — feche o jogo antes de atualizar mods.";
            }
            else if (r.TLauncherRamMb > 0 && r.TLauncherRamMb < 6144)
            {
                r.SummaryColorHex = "#F59E0B";
                r.SummaryText = $"TLauncher está com {r.TLauncherRamMb / 1024.0:F1} GB de RAM — recomendamos {r.RecommendedRamMb / 1024} GB para 309 mods!";
            }
            else
            {
                r.SummaryColorHex = "#00E5B8";
                string ramInfo = r.TotalRamGb > 0 ? $"PC com {r.TotalRamGb} GB RAM" : "Sistema OK";
                string tlInfo = r.TLauncherRamMb > 0 ? $" • TLauncher: {r.TLauncherRamMb / 1024.0:F1} GB" : $" • Recomendado: {r.RecommendedRamMb / 1024} GB";
                r.SummaryText = $"{ramInfo}{tlInfo} • Tudo pronto para jogar!";
            }

            return r;
        }
    }
}
