using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ChaosLauncher
{
    public class ModpackManifest
    {
        public string version { get; set; } = "4.0";
        public string launcher_version { get; set; } = "3.0.0";
        public string launcher_min_version { get; set; } = "3.0.0";
        public string launcher_download_url { get; set; } = "https://raw.githubusercontent.com/yoranreis/chaos-server/main/ChaosLauncher.exe";
        public string title { get; set; } = "Chaos Server";
        public string subtitle { get; set; } = "";
        public string date { get; set; } = "";
        public string server_ip { get; set; } = "chaos.jogar.io";
        public string server_ping_host { get; set; } = "enx-cirion-36.enx.host";
        public int server_ping_port { get; set; } = 10171;
        public CommunityConfig community { get; set; }
        public List<ShaderEntry> shaders { get; set; } = new List<ShaderEntry>();
        public List<string> highlights { get; set; } = new List<string>();
        public List<PatchNote> patches { get; set; } = new List<PatchNote>();
        public List<FeaturedCategory> featured_categories { get; set; } = new List<FeaturedCategory>();
        public List<string> changelog { get; set; } = new List<string>();
        public List<string> remove { get; set; } = new List<string>();
        public List<ModEntry> mods { get; set; } = new List<ModEntry>();
    }

    public class CommunityConfig
    {
        public bool notice_enabled { get; set; }
        public string notice_tag { get; set; } = "AVISO";
        public string notice_text { get; set; } = "";
        public bool funding_enabled { get; set; }
        public string funding_title { get; set; } = "Servidor EnxadaHost";
        public int funding_paid { get; set; }
        public int funding_total { get; set; } = 4;
        public string funding_price { get; set; } = "R$ 15/pessoa";
        public string funding_pix { get; set; } = "";
    }

    public class ShaderEntry
    {
        public string id { get; set; }
        public string name { get; set; }
        public string tier { get; set; }
        public string tier_color { get; set; }
        public string recommended_gpu { get; set; }
        public string desc { get; set; }
        public string icon_url { get; set; }
        public string version { get; set; }
        public string filename { get; set; }
        public string url { get; set; }
        public long size { get; set; }
        public string sha1 { get; set; }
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
        public bool StrictModSync { get; set; } = true;
        public List<string> FavoriteWikiIds { get; set; } = new List<string>();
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
        public List<string> PlayerNames { get; set; } = new List<string>();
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
        public List<WikiRoadmap> roadmaps { get; set; } = new List<WikiRoadmap>();
        public List<WikiEntry> entries { get; set; } = new List<WikiEntry>();
    }

    public class WikiCategory
    {
        public string id { get; set; }
        public string name { get; set; }
        public string color { get; set; }
    }

    public class WikiRoadmap
    {
        public string id { get; set; }
        public string title { get; set; }
        public string subtitle { get; set; }
        public string badge { get; set; }
        public string color { get; set; }
        public string estimated_time { get; set; }
        public List<WikiRoadmapStep> steps { get; set; } = new List<WikiRoadmapStep>();
    }

    public class WikiRoadmapStep
    {
        public string title { get; set; }
        public string desc { get; set; }
        public List<string> related_mods { get; set; } = new List<string>();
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
        public string icon_url { get; set; }
        public string summary { get; set; }
        public List<string> getting_started { get; set; } = new List<string>();
        public List<WikiCraft> first_crafts { get; set; } = new List<WikiCraft>();
        public List<string> progression { get; set; } = new List<string>();
        public List<string> tips { get; set; } = new List<string>();
    }

    public class WikiListItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public WikiEntry Entry { get; set; }
        public string Name => Entry.name;
        public string Tagline => Entry.tagline;
        public string Difficulty => Entry.difficulty;
        public string Monogram => !string.IsNullOrEmpty(Entry.name) ? Entry.name.Substring(0, 1).ToUpperInvariant() : "M";
        public string CategoryName { get; set; }
        public Brush CategoryBrush { get; set; }
        public bool IsFeatured => Entry.featured;

        private bool _isFavorite;
        public bool IsFavorite
        {
            get => _isFavorite;
            set { _isFavorite = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite))); }
        }

        private BitmapImage _iconBitmap;
        public BitmapImage IconBitmap
        {
            get => _iconBitmap;
            set
            {
                _iconBitmap = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconBitmap)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasIcon)));
            }
        }
        public bool HasIcon => _iconBitmap != null;
    }
}
