using System;
using System.IO;
using System.IO.Compression;

namespace ChaosLauncher
{
    /// <summary>
    /// Backup e Restauração 1-clique de Waypoints/Mapa do Xaero, Controles (options.txt) e Lista de Servidores.
    /// </summary>
    public static class BackupService
    {
        public static string CreateBackup(string modsPath, string destZipPath)
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string mcRoot = Path.Combine(appData, ".minecraft");
            string profileDir = Path.GetDirectoryName(modsPath) ?? mcRoot;

            int fileCount = 0;
            if (File.Exists(destZipPath)) File.Delete(destZipPath);

            using (var zip = ZipFile.Open(destZipPath, ZipArchiveMode.Create))
            {
                // 1. Profile files (xaero, options.txt, servers.dat)
                fileCount += AddDirToZip(zip, Path.Combine(profileDir, "xaero"), "profile/xaero");
                fileCount += AddFileToZip(zip, Path.Combine(profileDir, "options.txt"), "profile/options.txt");
                fileCount += AddFileToZip(zip, Path.Combine(profileDir, "servers.dat"), "profile/servers.dat");

                // 2. Root .minecraft files (in case TLauncher stores xaero/options in root)
                if (!string.Equals(Path.GetFullPath(profileDir).TrimEnd('\\'), Path.GetFullPath(mcRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    fileCount += AddDirToZip(zip, Path.Combine(mcRoot, "xaero"), "root/xaero");
                    fileCount += AddFileToZip(zip, Path.Combine(mcRoot, "options.txt"), "root/options.txt");
                    fileCount += AddFileToZip(zip, Path.Combine(mcRoot, "servers.dat"), "root/servers.dat");
                }
            }

            return $"Backup salvo com {fileCount} arquivo(s) (Waypoints, Mapa e Controles)!";
        }

        public static string RestoreBackup(string modsPath, string srcZipPath)
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string mcRoot = Path.Combine(appData, ".minecraft");
            string profileDir = Path.GetDirectoryName(modsPath) ?? mcRoot;

            int restored = 0;
            using (var zip = ZipFile.OpenRead(srcZipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    string norm = entry.FullName.Replace('\\', '/');
                    string target = null;

                    if (norm.StartsWith("profile/", StringComparison.OrdinalIgnoreCase))
                        target = Path.Combine(profileDir, norm.Substring("profile/".Length).Replace('/', Path.DirectorySeparatorChar));
                    else if (norm.StartsWith("root/", StringComparison.OrdinalIgnoreCase))
                        target = Path.Combine(mcRoot, norm.Substring("root/".Length).Replace('/', Path.DirectorySeparatorChar));

                    if (target != null)
                    {
                        string dir = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        entry.ExtractToFile(target, true);
                        restored++;
                    }
                }
            }
            return $"Backup restaurado com sucesso ({restored} arquivo(s) recuperados)!";
        }

        private static int AddFileToZip(ZipArchive zip, string fullPath, string entryName)
        {
            if (!File.Exists(fullPath)) return 0;
            try
            {
                zip.CreateEntryFromFile(fullPath, entryName, CompressionLevel.Optimal);
                return 1;
            }
            catch { return 0; }
        }

        private static int AddDirToZip(ZipArchive zip, string dirPath, string prefix)
        {
            if (!Directory.Exists(dirPath)) return 0;
            int count = 0;
            try
            {
                foreach (string file in Directory.GetFiles(dirPath, "*", SearchOption.AllDirectories))
                {
                    string rel = file.Substring(dirPath.Length).TrimStart('\\', '/').Replace('\\', '/');
                    count += AddFileToZip(zip, file, prefix + "/" + rel);
                }
            }
            catch { }
            return count;
        }
    }
}
