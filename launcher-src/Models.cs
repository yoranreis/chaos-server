using System.Collections.Generic;
using System.Windows.Media;

namespace ChaosLauncher
{
    public class ModpackManifest
    {
        public string version { get; set; } = "4.0";
        public string launcher_min_version { get; set; } = "2.0.0";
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

    public class ModEntry
    {
        public string filename { get; set; }
        public string url { get; set; }
        public string sha256 { get; set; }
        public long size { get; set; }
        public string source { get; set; }
    }

    public class LauncherConfig
    {
        public string ModsPath { get; set; } = "";
        public string TLauncherPath { get; set; } = "";
        public int MaxParallelDownloads { get; set; } = 5;
    }

    public class SyncPlan
    {
        public List<ModEntry> ToDownload { get; set; } = new List<ModEntry>();
        public List<string> ToRemove { get; set; } = new List<string>();
        public int UpToDateCount { get; set; }
        public int TotalManagedCount { get; set; }
        public long TotalDownloadBytes { get; set; }
        public bool IsFullInstall { get; set; }
        public bool IsUpToDate => ToDownload.Count == 0 && ToRemove.Count == 0;
    }

    public class ModRowItem
    {
        public string DisplayName { get; set; }
        public string Filename { get; set; }
        public string CategoryName { get; set; }
        public string CategoryColor { get; set; }
        public string SizeText { get; set; }
        public string StatusText { get; set; }
        public bool IsInstalled { get; set; }
        public string WikiId { get; set; }
    }

    public class ServerPingResult
    {
        public bool Online { get; set; }
        public int PlayersOnline { get; set; }
        public int PlayersMax { get; set; }
        public int LatencyMs { get; set; }
    }

    public class ActivityLogItem
    {
        public string Timestamp { get; set; }
        public string Tag { get; set; }
        public string Message { get; set; }
        public Brush TagBg { get; set; }
        public Brush TagFg { get; set; }
    }

    // ==================== WIKI MODELS ====================
    public class WikiDocument
    {
        public string version { get; set; } = "4.0";
        public string updated_at { get; set; } = "";
        public int total_mods { get; set; }
        public int playable_guides { get; set; }
        public List<WikiCategory> categories { get; set; } = new List<WikiCategory>();
        public List<WikiEntry> entries { get; set; } = new List<WikiEntry>();
    }

    public class WikiCategory
    {
        public string id { get; set; }
        public string name { get; set; }
        public string color { get; set; }
    }

    public class WikiCraft
    {
        public string item { get; set; }
        public string jei { get; set; }
        public string desc { get; set; }
    }

    public class WikiEntry
    {
        public string id { get; set; }
        public string jar { get; set; }
        public string name { get; set; }
        public string tagline { get; set; }
        public string category { get; set; }
        public string difficulty { get; set; }
        public bool featured { get; set; }
        public bool is_library { get; set; }
        public string jei { get; set; }
        public string summary { get; set; }
        public List<string> getting_started { get; set; } = new List<string>();
        public List<WikiCraft> first_crafts { get; set; } = new List<WikiCraft>();
        public List<string> progression { get; set; } = new List<string>();
        public List<string> tips { get; set; } = new List<string>();
    }

    public class WikiListItem
    {
        public WikiEntry Entry { get; set; }
        public string Name => Entry.name;
        public string Tagline => Entry.tagline;
        public string Difficulty => Entry.difficulty;
        public string CategoryName { get; set; }
        public Brush CategoryBrush { get; set; }
        public bool IsFeatured => Entry.featured;
        public bool HasDeepGuide => (Entry.first_crafts != null && Entry.first_crafts.Count > 0) || (Entry.getting_started != null && Entry.getting_started.Count > 1);
    }
}
