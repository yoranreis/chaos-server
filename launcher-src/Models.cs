using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace ChaosLauncher
{
    public class ModEntry
    {
        public string filename { get; set; }
        public string url { get; set; }
        public string sha256 { get; set; }
        public long size { get; set; }
        public string source { get; set; }
    }

    public class PatchNote
    {
        public string version { get; set; }
        public string date { get; set; }
        public string title { get; set; }
        public List<string> items { get; set; } = new List<string>();
    }

    public class FeaturedCategory
    {
        public string name { get; set; }
        public string color { get; set; }
        public string mods { get; set; }
    }

    public class ModpackManifest
    {
        public string version { get; set; } = "4.0";
        public string launcher_min_version { get; set; } = "1.0.0";
        public string title { get; set; } = "Chaos Server";
        public string subtitle { get; set; } = "";
        public string date { get; set; } = "";
        public string server_ip { get; set; } = "chaos.jogar.io";
        public string server_ping_host { get; set; } = "enx-cirion-36.enx.host";
        public int server_ping_port { get; set; } = 10171;
        public List<string> highlights { get; set; } = new List<string>();
        public List<PatchNote> patches { get; set; } = new List<PatchNote>();
        public List<FeaturedCategory> featured_categories { get; set; } = new List<FeaturedCategory>();
        public List<string> changelog { get; set; } = new List<string>();
        public List<string> remove { get; set; } = new List<string>();
        public List<ModEntry> mods { get; set; } = new List<ModEntry>();
    }

    public class LauncherConfig
    {
        public string ModsPath { get; set; } = "";
        public string TLauncherPath { get; set; } = "";
        public string InstalledVersion { get; set; } = "";
        public int MaxParallelDownloads { get; set; } = 5;
    }

    public class SyncPlan
    {
        public List<ModEntry> ToDownload { get; set; } = new List<ModEntry>();
        public List<string> ToRemove { get; set; } = new List<string>();
        public int UpToDateCount { get; set; }
        public long TotalDownloadBytes { get; set; }
        public int TotalManagedCount { get; set; }
        public bool IsFullInstall { get; set; }
    }

    public class ModRowItem
    {
        public string Filename { get; set; }
        public string DisplayName { get; set; }
        public string SizeText { get; set; }
        public string StatusText { get; set; }
        public string StatusColor { get; set; }
        public string SourceLabel { get; set; }
    }

    public class ServerPingResult
    {
        public bool Online { get; set; }
        public int PlayersOnline { get; set; }
        public int PlayersMax { get; set; }
        public int LatencyMs { get; set; }
    }
}
