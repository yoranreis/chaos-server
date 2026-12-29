<#
  Chaos Server — Atualizador & Launcher Oficial (NeoForge 1.21.1)
  Repositorio: https://github.com/yoranreis/chaos-server
#>
param(
    [switch]$AutoUpdate,
    [string]$ModsPathOverride = ""
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$REPO_RAW      = "https://raw.githubusercontent.com/yoranreis/chaos-server/main"
$MANIFEST_URL  = "$REPO_RAW/manifest.json"
$APP_DIR       = Join-Path $env:LOCALAPPDATA "ChaosServerUpdater"
$CONFIG_PATH   = Join-Path $APP_DIR "config.json"
$LAUNCHER_VER  = "1.0.0"

if (-not (Test-Path $APP_DIR)) {
    New-Item -ItemType Directory -Path $APP_DIR -Force | Out-Null
}

function Load-Config {
    if (Test-Path $CONFIG_PATH) {
        try {
            $raw = [System.IO.File]::ReadAllText($CONFIG_PATH, [System.Text.Encoding]::UTF8)
            return ($raw | ConvertFrom-Json)
        } catch {}
    }
    return [PSCustomObject]@{ modsPath = ""; installedVersion = ""; tlauncherPath = "" }
}

function Save-Config($cfg) {
    $json = $cfg | ConvertTo-Json -Depth 5
    [System.IO.File]::WriteAllText($CONFIG_PATH, $json, [System.Text.Encoding]::UTF8)
}

function Detect-ModsFolder {
    param($savedPath)
    if ($ModsPathOverride -and (Test-Path $ModsPathOverride)) { return $ModsPathOverride }
    if ($savedPath -and (Test-Path $savedPath)) { return $savedPath }

    $mcDir = Join-Path $env:APPDATA ".minecraft"
    $preferred = @(
        (Join-Path $mcDir "versions\modpackdusguri\mods"),
        (Join-Path $mcDir "versions\chaos-server\mods"),
        (Join-Path $mcDir "versions\chaos\mods")
    )
    foreach ($p in $preferred) {
        if (Test-Path $p) { return $p }
    }

    $versionsDir = Join-Path $mcDir "versions"
    if (Test-Path $versionsDir) {
        $dirs = Get-ChildItem -Path $versionsDir -Directory -ErrorAction SilentlyContinue
        foreach ($d in $dirs) {
            $m = Join-Path $d.FullName "mods"
            if (Test-Path $m) {
                $hasPack = Get-ChildItem -Path $m -Filter "*mineradio*.jar" -ErrorAction SilentlyContinue
                if ($hasPack) { return $m }
            }
        }
        foreach ($d in $dirs) {
            $m = Join-Path $d.FullName "mods"
            if ((Test-Path $m) -and ((Get-ChildItem -Path $m -Filter "*.jar" -ErrorAction SilentlyContinue).Count -gt 30)) {
                return $m
            }
        }
    }

    $fallback = Join-Path $mcDir "mods"
    if (Test-Path $fallback) { return $fallback }
    return (Join-Path $mcDir "versions\modpackdusguri\mods")
}

function Detect-TLauncher {
    param($savedPath)
    if ($savedPath -and (Test-Path $savedPath)) { return $savedPath }
    $candidates = @(
        (Join-Path $env:APPDATA ".minecraft\TLauncher.exe"),
        (Join-Path $env:APPDATA ".tlauncher\starter\TLauncher.exe"),
        (Join-Path $env:USERPROFILE "Desktop\TLauncher.lnk"),
        (Join-Path $env:USERPROFILE "Desktop\TLauncher.exe"),
        (Join-Path $env:PUBLIC "Desktop\TLauncher.lnk")
    )
    foreach ($c in $candidates) {
        if (Test-Path $c) { return $c }
    }
    return ""
}

function Get-FileSha256($path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $fs = [System.IO.File]::OpenRead($path)
        try {
            $hash = $sha.ComputeHash($fs)
            return ([System.BitConverter]::ToString($hash).Replace("-", "").ToLowerInvariant())
        } finally { $fs.Close() }
    } finally { $sha.Dispose() }
}

function Fetch-Manifest {
    # Tenta primeiro via GitHub Contents API (sem cache de 5min do CDN!), com fallback para raw.githubusercontent.com
    $apiUrl = "https://api.github.com/repos/yoranreis/chaos-server/contents/manifest.json"
    try {
        $wcApi = New-Object System.Net.WebClient
        $wcApi.Encoding = [System.Text.Encoding]::UTF8
        $wcApi.Headers.Add("User-Agent", "ChaosServerUpdater/$LAUNCHER_VER")
        $wcApi.Headers.Add("Accept", "application/vnd.github.raw+json")
        $raw = $wcApi.DownloadString($apiUrl)
        $wcApi.Dispose()
        return ($raw | ConvertFrom-Json)
    } catch {}

    $wc = New-Object System.Net.WebClient
    $wc.Encoding = [System.Text.Encoding]::UTF8
    $wc.Headers.Add("User-Agent", "ChaosServerUpdater/$LAUNCHER_VER")
    $wc.Headers.Add("Cache-Control", "no-cache")
    $bust = [DateTime]::UtcNow.Ticks
    $raw = $wc.DownloadString("${MANIFEST_URL}?t=${bust}")
    $wc.Dispose()
    return ($raw | ConvertFrom-Json)
}

function Compute-Plan($manifest, $modsPath) {
    $toDownload = New-Object System.Collections.ArrayList
    $toRemove   = New-Object System.Collections.ArrayList
    $upToDate   = 0
    $totalBytes = [int64]0

    if (-not (Test-Path $modsPath)) {
        foreach ($m in $manifest.mods) {
            [void]$toDownload.Add($m)
            $totalBytes += [int64]$m.size
        }
        return [PSCustomObject]@{
            ToDownload = $toDownload
            ToRemove   = $toRemove
            UpToDate   = $upToDate
            TotalBytes = $totalBytes
        }
    }

    # Check obsolete mods to remove (supports exact names and wildcards)
    $existingFiles = Get-ChildItem -Path $modsPath -File -Filter "*.jar" -ErrorAction SilentlyContinue
    $keepNames = @{}
    foreach ($m in $manifest.mods) { $keepNames[$m.filename.ToLowerInvariant()] = $true }

    if ($manifest.remove) {
        foreach ($ef in $existingFiles) {
            $lname = $ef.Name.ToLowerInvariant()
            if ($keepNames.ContainsKey($lname)) { continue }
            foreach ($pat in $manifest.remove) {
                if ($ef.Name -like $pat) {
                    [void]$toRemove.Add($ef.FullName)
                    break
                }
            }
        }
    }

    # Check required mods (missing or hash changed)
    foreach ($m in $manifest.mods) {
        $target = Join-Path $modsPath $m.filename
        if (-not (Test-Path $target)) {
            [void]$toDownload.Add($m)
            $totalBytes += [int64]$m.size
        } else {
            $curHash = Get-FileSha256 $target
            if ($m.sha256 -and ($curHash -ne $m.sha256.ToLowerInvariant())) {
                [void]$toDownload.Add($m)
                $totalBytes += [int64]$m.size
            } else {
                $upToDate++
            }
        }
    }

    return [PSCustomObject]@{
        ToDownload = $toDownload
        ToRemove   = $toRemove
        UpToDate   = $upToDate
        TotalBytes = $totalBytes
    }
}

function Clean-TLauncherAdditional($modsPath, $removedNames) {
    if (-not $removedNames -or $removedNames.Count -eq 0) { return }
    try {
        $versionDir = Split-Path -Parent $modsPath
        $tlFile = Join-Path $versionDir "TLauncherAdditional.json"
        if (-not (Test-Path $tlFile)) { return }
        $raw = [System.IO.File]::ReadAllText($tlFile, [System.Text.Encoding]::UTF8)
        $obj = $raw | ConvertFrom-Json
        if (-not $obj.modpack -or -not $obj.modpack.version -or -not $obj.modpack.version.mods) { return }

        $before = $obj.modpack.version.mods.Count
        $filtered = @()
        foreach ($entry in $obj.modpack.version.mods) {
            $fn = ""
            if ($entry.version -and $entry.version.metadata -and $entry.version.metadata.path) {
                $fn = [System.IO.Path]::GetFileName($entry.version.metadata.path)
            }
            $drop = $false
            foreach ($rn in $removedNames) {
                if ($fn -and ($fn -ieq $rn)) { $drop = $true; break }
            }
            if (-not $drop) { $filtered += $entry }
        }
        if ($filtered.Count -lt $before) {
            $obj.modpack.version.mods = $filtered
            $json = $obj | ConvertTo-Json -Depth 20 -Compress
            [System.IO.File]::WriteAllText($tlFile, $json, [System.Text.Encoding]::UTF8)
        }
    } catch {}
}

function Download-ModFile($url, $destPath, $expectedSha256, $onProgress) {
    $tmpPath = "$destPath.tmp"
    if (Test-Path $tmpPath) { Remove-Item $tmpPath -Force -ErrorAction SilentlyContinue }

    $wc = New-Object System.Net.WebClient
    $wc.Headers.Add("User-Agent", "ChaosServerUpdater/$LAUNCHER_VER")
    try {
        if ($onProgress) {
            $done = $false
            $err  = $null
            $script:dlPct = 0
            $progHandler = [System.Net.DownloadProgressChangedEventHandler]{
                param($s, $e)
                $script:dlPct = $e.ProgressPercentage
            }
            $compHandler = [System.ComponentModel.AsyncCompletedEventHandler]{
                param($s, $e)
                if ($e.Error) { $script:dlErr = $e.Error }
                $script:dlDone = $true
            }
            $script:dlDone = $false
            $script:dlErr  = $null
            $wc.add_DownloadProgressChanged($progHandler)
            $wc.add_DownloadFileCompleted($compHandler)
            $wc.DownloadFileAsync([Uri]$url, $tmpPath)
            while (-not $script:dlDone) {
                & $onProgress $script:dlPct
                Start-Sleep -Milliseconds 40
            }
            if ($script:dlErr) { throw $script:dlErr }
        } else {
            $wc.DownloadFile($url, $tmpPath)
        }
    } finally {
        $wc.Dispose()
    }

    if ($expectedSha256) {
        $actual = Get-FileSha256 $tmpPath
        if ($actual -ne $expectedSha256.ToLowerInvariant()) {
            Remove-Item $tmpPath -Force -ErrorAction SilentlyContinue
            throw "Integridade falhou (SHA-256) ao baixar $([System.IO.Path]::GetFileName($destPath))"
        }
    }

    if (Test-Path $destPath) { Remove-Item $destPath -Force }
    Move-Item -Path $tmpPath -Destination $destPath -Force
}

# =====================================================================
# MODO CLI (-AutoUpdate) para testes automatizados ou uso sem janela
# =====================================================================
if ($AutoUpdate) {
    $cfg = Load-Config
    $modsPath = Detect-ModsFolder $cfg.modsPath
    Write-Host "[ChaosServer] Pasta mods: $modsPath"
    $manifest = Fetch-Manifest
    Write-Host "[ChaosServer] Versao remota: $($manifest.version) - $($manifest.title)"
    $plan = Compute-Plan $manifest $modsPath
    Write-Host "[ChaosServer] Baixar: $($plan.ToDownload.Count) | Remover: $($plan.ToRemove.Count) | Em dia: $($plan.UpToDate)"

    if (-not (Test-Path $modsPath)) { New-Item -ItemType Directory -Path $modsPath -Force | Out-Null }

    $removedNames = @()
    foreach ($rf in $plan.ToRemove) {
        $removedNames += [System.IO.Path]::GetFileName($rf)
        Remove-Item $rf -Force
        Write-Host "  [-] Removido: $([System.IO.Path]::GetFileName($rf))"
    }
    Clean-TLauncherAdditional $modsPath $removedNames

    $i = 0
    foreach ($m in $plan.ToDownload) {
        $i++
        $dest = Join-Path $modsPath $m.filename
        Write-Host "  [+] ($i/$($plan.ToDownload.Count)) Baixando $($m.filename)..."
        Download-ModFile $m.url $dest $m.sha256 $null
    }

    $cfg.modsPath = $modsPath
    $cfg.installedVersion = $manifest.version
    Save-Config $cfg
    Write-Host "[ChaosServer] Atualizacao concluida com sucesso!"
    exit 0
}

# =====================================================================
# MODO GUI MODERNO (WPF Dark Theme)
# =====================================================================
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase
Add-Type -AssemblyName System.Windows.Forms

[xml]$xaml = @"
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Chaos Server — Atualizador &amp; Launcher"
        Width="660" Height="560"
        WindowStartupLocation="CenterScreen"
        ResizeMode="CanMinimize"
        Background="#0D1117"
        FontFamily="Segoe UI">
    <Window.Resources>
        <Style x:Key="BtnPrimary" TargetType="Button">
            <Setter Property="Background" Value="#00C896"/>
            <Setter Property="Foreground" Value="#08130F"/>
            <Setter Property="FontWeight" Value="Bold"/>
            <Setter Property="FontSize" Value="14"/>
            <Setter Property="Padding" Value="18,11"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="BorderThickness" Value="0"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="bdr" Background="{TemplateBinding Background}" CornerRadius="8" Padding="{TemplateBinding Padding}">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="bdr" Property="Background" Value="#14E0AD"/>
                            </Trigger>
                            <Trigger Property="IsEnabled" Value="False">
                                <Setter TargetName="bdr" Property="Background" Value="#21262D"/>
                                <Setter Property="Foreground" Value="#6E7681"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        <Style x:Key="BtnAccent" TargetType="Button">
            <Setter Property="Background" Value="#FF3366"/>
            <Setter Property="Foreground" Value="#FFFFFF"/>
            <Setter Property="FontWeight" Value="Bold"/>
            <Setter Property="FontSize" Value="14"/>
            <Setter Property="Padding" Value="18,11"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="BorderThickness" Value="0"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="bdr" Background="{TemplateBinding Background}" CornerRadius="8" Padding="{TemplateBinding Padding}">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="bdr" Property="Background" Value="#FF4D79"/>
                            </Trigger>
                            <Trigger Property="IsEnabled" Value="False">
                                <Setter TargetName="bdr" Property="Background" Value="#21262D"/>
                                <Setter Property="Foreground" Value="#6E7681"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        <Style x:Key="BtnGhost" TargetType="Button">
            <Setter Property="Background" Value="#21262D"/>
            <Setter Property="Foreground" Value="#E6EDF3"/>
            <Setter Property="FontSize" Value="12"/>
            <Setter Property="Padding" Value="12,6"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="BorderBrush" Value="#30363D"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="bdr" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6" Padding="{TemplateBinding Padding}">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                                <Setter TargetName="bdr" Property="Background" Value="#30363D"/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <Grid Margin="22">
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="*"/>
            <RowDefinition Height="Auto"/>
            <RowDefinition Height="Auto"/>
        </Grid.RowDefinitions>

        <!-- HEADER -->
        <Border Grid.Row="0" Background="#161B22" BorderBrush="#30363D" BorderThickness="1" CornerRadius="12" Padding="18,14" Margin="0,0,0,12">
            <Grid>
                <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                </Grid.ColumnDefinitions>
                <StackPanel Grid.Column="0">
                    <StackPanel Orientation="Horizontal">
                        <TextBlock Text="CHAOS SERVER" Foreground="#FFFFFF" FontSize="20" FontWeight="Bold"/>
                        <Border Background="#261420" BorderBrush="#FF3366" BorderThickness="1" CornerRadius="10" Padding="8,2" Margin="10,2,0,2" VerticalAlignment="Center">
                            <TextBlock x:Name="TxtVersionBadge" Text="Verificando..." Foreground="#FF5C85" FontSize="11" FontWeight="SemiBold"/>
                        </Border>
                    </StackPanel>
                    <TextBlock x:Name="TxtUpdateTitle" Text="Conectando ao GitHub..." Foreground="#8B949E" FontSize="12.5" Margin="0,4,0,0"/>
                </StackPanel>
                <StackPanel Grid.Column="1" VerticalAlignment="Center" Orientation="Horizontal">
                    <Border Background="#0D1117" BorderBrush="#30363D" BorderThickness="1" CornerRadius="6" Padding="10,5" Margin="0,0,8,0">
                        <TextBlock x:Name="TxtServerIp" Text="chaos.jogar.io" Foreground="#00D4AA" FontSize="12.5" FontWeight="SemiBold"/>
                    </Border>
                    <Button x:Name="BtnCopyIp" Content="Copiar IP" Style="{StaticResource BtnGhost}"/>
                </StackPanel>
            </Grid>
        </Border>

        <!-- STATUS + PASTA -->
        <Border Grid.Row="1" Background="#161B22" BorderBrush="#30363D" BorderThickness="1" CornerRadius="10" Padding="14,10" Margin="0,0,0,12">
            <Grid>
                <Grid.RowDefinitions>
                    <RowDefinition Height="Auto"/>
                    <RowDefinition Height="Auto"/>
                </Grid.RowDefinitions>
                <Grid Grid.Row="0" Margin="0,0,0,8">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="*"/>
                        <ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>
                    <TextBlock x:Name="TxtStatusBanner" Text="Verificando atualizacoes..." Foreground="#E6EDF3" FontSize="13.5" FontWeight="SemiBold" VerticalAlignment="Center"/>
                    <Button x:Name="BtnRefresh" Grid.Column="1" Content="Verificar de novo" Style="{StaticResource BtnGhost}"/>
                </Grid>
                <Grid Grid.Row="1">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="Auto"/>
                        <ColumnDefinition Width="*"/>
                        <ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>
                    <TextBlock Text="Pasta mods:" Foreground="#8B949E" FontSize="11.5" VerticalAlignment="Center" Margin="0,0,6,0"/>
                    <TextBlock x:Name="TxtModsPath" Grid.Column="1" Text="..." Foreground="#C9D1D9" FontSize="11.5" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
                    <Button x:Name="BtnBrowse" Grid.Column="2" Content="Trocar Pasta" Style="{StaticResource BtnGhost}" Margin="8,0,0,0"/>
                </Grid>
            </Grid>
        </Border>

        <!-- CHANGELOG & LOG -->
        <Border Grid.Row="2" Background="#161B22" BorderBrush="#30363D" BorderThickness="1" CornerRadius="10" Padding="14,12" Margin="0,0,0,12">
            <Grid>
                <Grid.RowDefinitions>
                    <RowDefinition Height="Auto"/>
                    <RowDefinition Height="*"/>
                </Grid.RowDefinitions>
                <TextBlock Text="NOVIDADES DA ATUALIZACAO" Foreground="#8B949E" FontSize="11" FontWeight="Bold" Margin="0,0,0,8"/>
                <ScrollViewer Grid.Row="1" VerticalScrollBarVisibility="Auto">
                    <TextBox x:Name="TxtChangelog"
                             IsReadOnly="True"
                             TextWrapping="Wrap"
                             Background="Transparent"
                             Foreground="#E6EDF3"
                             BorderThickness="0"
                             FontFamily="Consolas"
                             FontSize="12.5"
                             Text="Carregando changelog..."/>
                </ScrollViewer>
            </Grid>
        </Border>

        <!-- PROGRESSO -->
        <StackPanel Grid.Row="3" Margin="0,0,0,12">
            <Grid Margin="0,0,0,5">
                <TextBlock x:Name="TxtProgress" Text="Pronto." Foreground="#8B949E" FontSize="12"/>
                <TextBlock x:Name="TxtPercent" Text="" Foreground="#00D4AA" FontSize="12" FontWeight="SemiBold" HorizontalAlignment="Right"/>
            </Grid>
            <ProgressBar x:Name="ProgBar" Height="10" Minimum="0" Maximum="100" Value="0" Background="#21262D" Foreground="#00D4AA" BorderThickness="0"/>
        </StackPanel>

        <!-- BOTOES FINAIS -->
        <Grid Grid.Row="4">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="*"/>
                <ColumnDefinition Width="12"/>
                <ColumnDefinition Width="*"/>
            </Grid.ColumnDefinitions>
            <Button x:Name="BtnUpdate" Grid.Column="0" Content="Atualizar Mods" Style="{StaticResource BtnAccent}" IsEnabled="False"/>
            <Button x:Name="BtnPlay"   Grid.Column="2" Content="Jogar (Abrir TLauncher)" Style="{StaticResource BtnPrimary}"/>
        </Grid>
    </Grid>
</Window>
"@

$reader = New-Object System.Xml.XmlNodeReader $xaml
$win = [Windows.Markup.XamlReader]::Load($reader)

$TxtVersionBadge = $win.FindName("TxtVersionBadge")
$TxtUpdateTitle  = $win.FindName("TxtUpdateTitle")
$TxtServerIp     = $win.FindName("TxtServerIp")
$BtnCopyIp       = $win.FindName("BtnCopyIp")
$TxtStatusBanner = $win.FindName("TxtStatusBanner")
$BtnRefresh      = $win.FindName("BtnRefresh")
$TxtModsPath     = $win.FindName("TxtModsPath")
$BtnBrowse       = $win.FindName("BtnBrowse")
$TxtChangelog    = $win.FindName("TxtChangelog")
$TxtProgress     = $win.FindName("TxtProgress")
$TxtPercent      = $win.FindName("TxtPercent")
$ProgBar         = $win.FindName("ProgBar")
$BtnUpdate       = $win.FindName("BtnUpdate")
$BtnPlay         = $win.FindName("BtnPlay")

$script:cfg      = Load-Config
$script:modsPath = Detect-ModsFolder $script:cfg.modsPath
$script:manifest = $null
$script:plan     = $null
$script:busy     = $false

$TxtModsPath.Text = $script:modsPath

function Do-UiEvents {
    $win.Dispatcher.Invoke([Action]{}, [System.Windows.Threading.DispatcherPriority]::Background)
}

function Refresh-State {
    if ($script:busy) { return }
    $TxtStatusBanner.Text = "Verificando atualizacoes no GitHub..."
    $TxtStatusBanner.Foreground = [System.Windows.Media.Brushes]::LightGray
    $TxtProgress.Text = "Consultando manifest.json..."
    $TxtPercent.Text = ""
    $ProgBar.Value = 0
    $BtnUpdate.IsEnabled = $false
    Do-UiEvents

    try {
        $script:manifest = Fetch-Manifest
        $script:plan = Compute-Plan $script:manifest $script:modsPath

        $TxtVersionBadge.Text = "v$($script:manifest.version)"
        $TxtUpdateTitle.Text  = "$($script:manifest.title)  ($($script:manifest.date))"
        if ($script:manifest.server_ip) { $TxtServerIp.Text = $script:manifest.server_ip }

        $clLines = New-Object System.Collections.ArrayList
        foreach ($line in $script:manifest.changelog) { [void]$clLines.Add($line) }

        $dlCount = $script:plan.ToDownload.Count
        $rmCount = $script:plan.ToRemove.Count
        $mb = [Math]::Round($script:plan.TotalBytes / 1MB, 2)

        if ($dlCount -gt 0 -or $rmCount -gt 0) {
            [void]$clLines.Add("")
            [void]$clLines.Add("--- PENDENTE NO SEU PC ---")
            foreach ($m in $script:plan.ToDownload) { [void]$clLines.Add("  [BAIXAR]  $($m.filename)") }
            foreach ($r in $script:plan.ToRemove)   { [void]$clLines.Add("  [APAGAR]  $([System.IO.Path]::GetFileName($r))") }

            $TxtStatusBanner.Text = "Atualizacao disponivel: $dlCount para baixar ($mb MB) | $rmCount para remover"
            $TxtStatusBanner.Foreground = [System.Windows.Media.BrushConverter]::new().ConvertFromString("#FFB84D")
            $BtnUpdate.Content = "Atualizar Agora ($mb MB)"
            $BtnUpdate.IsEnabled = $true
            $TxtProgress.Text = "Clique em 'Atualizar Agora' antes de abrir o jogo."
        } else {
            $TxtStatusBanner.Text = "Tudo atualizado! Seu modpack esta 100% em dia."
            $TxtStatusBanner.Foreground = [System.Windows.Media.BrushConverter]::new().ConvertFromString("#00D4AA")
            $BtnUpdate.Content = "Tudo Atualizado"
            $BtnUpdate.IsEnabled = $false
            $ProgBar.Value = 100
            $TxtPercent.Text = "100%"
            $TxtProgress.Text = "Pronto para jogar em $($TxtServerIp.Text)!"
        }
        $TxtChangelog.Text = ($clLines -join "`r`n")
    } catch {
        $TxtStatusBanner.Text = "Erro ao verificar GitHub (verifique sua internet)."
        $TxtStatusBanner.Foreground = [System.Windows.Media.BrushConverter]::new().ConvertFromString("#FF5555")
        $TxtChangelog.Text = "Detalhes do erro:`r`n$($_.Exception.Message)"
        $TxtProgress.Text = "Falha na conexao."
    }
}

$BtnCopyIp.Add_Click({
    [System.Windows.Clipboard]::SetText($TxtServerIp.Text)
    $BtnCopyIp.Content = "Copiado!"
    Do-UiEvents
    Start-Sleep -Milliseconds 900
    $BtnCopyIp.Content = "Copiar IP"
})

$BtnRefresh.Add_Click({ Refresh-State })

$BtnBrowse.Add_Click({
    if ($script:busy) { return }
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = "Selecione a pasta 'mods' do seu Modpack no TLauncher"
    if (Test-Path $script:modsPath) { $dlg.SelectedPath = $script:modsPath }
    if ($dlg.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $chosen = $dlg.SelectedPath
        if ((Test-Path (Join-Path $chosen "mods")) -and ([System.IO.Path]::GetFileName($chosen) -ine "mods")) {
            $chosen = Join-Path $chosen "mods"
        }
        $script:modsPath = $chosen
        $TxtModsPath.Text = $script:modsPath
        $script:cfg.modsPath = $script:modsPath
        Save-Config $script:cfg
        Refresh-State
    }
})

$BtnUpdate.Add_Click({
    if ($script:busy -or -not $script:manifest -or -not $script:plan) { return }
    $script:busy = $true
    $BtnUpdate.IsEnabled = $false
    $BtnBrowse.IsEnabled = $false
    $BtnRefresh.IsEnabled = $false
    $BtnPlay.IsEnabled = $false

    try {
        if (-not (Test-Path $script:modsPath)) {
            New-Item -ItemType Directory -Path $script:modsPath -Force | Out-Null
        }

        $totalSteps = [Math]::Max(1, $script:plan.ToRemove.Count + $script:plan.ToDownload.Count)
        $step = 0

        # 1. Remover obsoletos
        $removedNames = @()
        foreach ($rf in $script:plan.ToRemove) {
            $step++
            $fn = [System.IO.Path]::GetFileName($rf)
            $TxtProgress.Text = "Removendo mod antigo: $fn..."
            $pct = [int](($step / $totalSteps) * 100)
            $ProgBar.Value = $pct
            $TxtPercent.Text = "$pct%"
            Do-UiEvents
            if (Test-Path $rf) { Remove-Item $rf -Force }
            $removedNames += $fn
        }
        Clean-TLauncherAdditional $script:modsPath $removedNames

        # 2. Baixar novos/atualizados
        $dlIdx = 0
        $dlTotal = $script:plan.ToDownload.Count
        foreach ($m in $script:plan.ToDownload) {
            $dlIdx++
            $dest = Join-Path $script:modsPath $m.filename
            $baseStep = $step
            $TxtProgress.Text = "Baixando ($dlIdx/$dlTotal): $($m.filename)..."
            Do-UiEvents

            Download-ModFile $m.url $dest $m.sha256 {
                param($filePct)
                $overall = [int]((($baseStep + ($filePct / 100.0)) / $totalSteps) * 100)
                if ($overall -gt 100) { $overall = 100 }
                $ProgBar.Value = $overall
                $TxtPercent.Text = "$overall%"
                Do-UiEvents
            }
            $step++
        }

        $script:cfg.modsPath = $script:modsPath
        $script:cfg.installedVersion = $script:manifest.version
        Save-Config $script:cfg

        $ProgBar.Value = 100
        $TxtPercent.Text = "100%"
        $TxtProgress.Text = "Atualizacao concluida com sucesso!"
        $script:busy = $false
        Refresh-State
        [System.Windows.MessageBox]::Show("Modpack atualizado para v$($script:manifest.version) com sucesso!`n`nAgora e so clicar em 'Jogar (Abrir TLauncher)'!", "Chaos Server", [System.Windows.MessageBoxButton]::OK, [System.Windows.MessageBoxImage]::Information) | Out-Null
    } catch {
        $TxtProgress.Text = "Erro durante a atualizacao!"
        [System.Windows.MessageBox]::Show("Falha ao atualizar:`n$($_.Exception.Message)", "Erro - Chaos Server", [System.Windows.MessageBoxButton]::OK, [System.Windows.MessageBoxImage]::Error) | Out-Null
    } finally {
        $script:busy = $false
        $BtnBrowse.IsEnabled = $true
        $BtnRefresh.IsEnabled = $true
        $BtnPlay.IsEnabled = $true
    }
})

$BtnPlay.Add_Click({
    if ($script:plan -and ($script:plan.ToDownload.Count -gt 0 -or $script:plan.ToRemove.Count -gt 0)) {
        $ans = [System.Windows.MessageBox]::Show("Ainda existem atualizacoes pendentes! Se voce entrar sem atualizar, o servidor pode recusar a conexao.`n`nDeseja abrir o TLauncher mesmo assim?", "Atualizacao Pendente", [System.Windows.MessageBoxButton]::YesNo, [System.Windows.MessageBoxImage]::Warning)
        if ($ans -ne [System.Windows.MessageBoxResult]::Yes) { return }
    }

    $tl = Detect-TLauncher $script:cfg.tlauncherPath
    if ($tl) {
        Start-Process $tl
        $win.Close()
    } else {
        $ofd = New-Object System.Windows.Forms.OpenFileDialog
        $ofd.Title = "Selecione o executavel do seu TLauncher (ou outro launcher)"
        $ofd.Filter = "Executaveis (*.exe;*.lnk)|*.exe;*.lnk|Todos (*.*)|*.*"
        if ($ofd.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
            $script:cfg.tlauncherPath = $ofd.FileName
            Save-Config $script:cfg
            Start-Process $ofd.FileName
            $win.Close()
        }
    }
})

$win.Add_ContentRendered({ Refresh-State })
[void]$win.ShowDialog()
