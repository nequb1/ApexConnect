param(
    [string]$SrcRoot = "C:\Users\ne_qub1\.gemini\antigravity\brain\80ac3a19-a9db-4d20-8aa5-62ef813eefe3\scratch\test_flowseal2\zapret-discord-youtube-2.0.0"
)

$ErrorActionPreference = "Stop"

$assetsDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$stage = Join-Path $env:TEMP ("apexconnect_zapret2_stage_" + [Guid]::NewGuid().ToString("N"))
$zipOut = Join-Path $assetsDir "zapret_bundle.zip"

New-Item -ItemType Directory -Path (Join-Path $stage "bin") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage "lua") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage "lists") -Force | Out-Null

# Copy ALL binary files from zapret\bin (winws2.exe, WinDivert, cygwin1, and every .bin payload)
Get-ChildItem (Join-Path $SrcRoot "bin") -File | ForEach-Object {
    Copy-Item $_.FullName -Destination (Join-Path $stage ("bin\" + $_.Name)) -Force
}

# Copy ALL Lua scripts from zapret\lua (blobs.lua, zapret-lib.lua, zapret-antidpi.lua, wssize-compensate.lua, wssize-retry.lua, quic-upgrade.lua)
Get-ChildItem (Join-Path $SrcRoot "lua") -File | ForEach-Object {
    Copy-Item $_.FullName -Destination (Join-Path $stage ("lua\" + $_.Name)) -Force
}

# Allow wssize_compensate:scale=N (defaults to 1 for full backward compatibility with ws-fake/ws-disorder/ws-disorder2)
$wsCompPath = Join-Path $stage "lua\wssize-compensate.lua"
if (Test-Path $wsCompPath) {
    $wsComp = Get-Content $wsCompPath -Raw -Encoding UTF8
    $wsComp = $wsComp.Replace(
        'if #(dis.payload or "") > 0 or not shift or shift <= 1 then',
        'local target_scale = tonumber(desync.arg and desync.arg.scale) or 1' + "`r`n" + '        if #(dis.payload or "") > 0 or not shift or shift <= target_scale then'
    ).Replace('shift - 1', 'shift - target_scale')
    [System.IO.File]::WriteAllText($wsCompPath, $wsComp, (New-Object System.Text.UTF8Encoding($false)))
}

$listFiles = @(
    "list-general.txt",
    "list-google.txt",
    "list-exclude.txt",
    "ipset-exclude.txt",
    "ipset-all.txt",
    "list-general-user.txt",
    "list-exclude-user.txt",
    "ipset-exclude-user.txt"
)

foreach ($f in $listFiles) {
    $p = Join-Path $SrcRoot ("lists\" + $f)
    $dst = Join-Path $stage ("lists\" + $f)
    if (Test-Path $p) {
        Copy-Item $p -Destination $dst -Force
    }
    elseif ($f -like "*-user.txt") {
        # Ensure user override list files always exist so winws2.exe never fails on missing hostlist/ipset
        [System.IO.File]::WriteAllText($dst, "", (New-Object System.Text.UTF8Encoding($false)))
    }
}

# Ensure Telegram Web/WS, extra Discord & popular domains are in list-general.txt, and exclude EA/Apex from WinDivert
$listGeneral = Join-Path $stage "lists\list-general.txt"
$extras = @(
    "telegram.org",
    "web.telegram.org",
    "kws1.web.telegram.org",
    "kws2.web.telegram.org",
    "kws3.web.telegram.org",
    "kws4.web.telegram.org",
    "kws5.web.telegram.org",
    "kws1-1.web.telegram.org",
    "kws2-1.web.telegram.org",
    "kws3-1.web.telegram.org",
    "kws4-1.web.telegram.org",
    "kws5-1.web.telegram.org",
    "kws203.web.telegram.org",
    "pluto.web.telegram.org",
    "venus.web.telegram.org",
    "aurora.web.telegram.org",
    "vesta.web.telegram.org",
    "flora.web.telegram.org",
    "t.me",
    "telegra.ph",
    "telesco.pe",
    "gateway.discord.gg",
    "cdn.discordapp.com",
    "media.discordapp.net",
    "updates.discord.com",
    "dl.discordapp.net",
    "status.discord.com",
    "roblox.com",
    "rbxcdn.com",
    "robloxlabs.com",
    "rbx.com",
    "rbxinfra.net",
    "twitch.tv",
    "ttvnw.net",
    "jtvnw.net",
    "twitchcdn.net",
    "ext-twitch.tv",
    "twitchsvc.net",
    "live-video.net",
    "soundcloud.com",
    "sndcdn.com",
    "rutracker.org",
    "rutracker.net",
    "rutracker.nl",
    "rutracker.cc",
    "t-ru.org",
    "nnmclub.to",
    "nnm-club.me",
    "nnm-club.name",
    "nnmstatic.win",
    "4pda.to",
    "4pda.ru",
    "4pda.ws",
    "twitter.com",
    "twimg.com",
    "t.co",
    "x.com",
    "tweetdeck.com"
)
Add-Content -Path $listGeneral -Value ("`r`n" + ($extras -join "`r`n")) -Encoding UTF8

$listExclude = Join-Path $stage "lists\list-exclude.txt"
Add-Content -Path $listExclude -Value "`r`nea.com`r`nrespawn.com`r`nsplit.io`r`nvivox.com`r`neasyanticheat.net`r`nanticheat.ac`r`ncloudflare-dns.com`r`none.one.one.one`r`ndns.google" -Encoding UTF8

$ipsetExclude = Join-Path $stage "lists\ipset-exclude.txt"
if (Test-Path $ipsetExclude) {
    Add-Content -Path $ipsetExclude -Value "`r`n104.16.248.249`r`n104.16.249.249" -Encoding UTF8
}

# Extract all 24 presets from Flowseal 2.0.0 general*.bat in recommended order
$order = @(
    @{ File = "general (FAKE TLS AUTO).bat"; Name = "FAKE TLS AUTO (Рекомендуемый)" },
    @{ File = "general (FAKE TLS AUTO ALT4).bat"; Name = "FAKE TLS AUTO ALT4 (v2)" },
    @{ File = "general (FAKE TLS AUTO ALT3).bat"; Name = "FAKE TLS AUTO ALT3 (ts)" },
    @{ File = "general (FAKE TLS AUTO ALT2).bat"; Name = "FAKE TLS AUTO ALT2 (badseq)" },
    @{ File = "general (FAKE TLS AUTO ALT).bat"; Name = "FAKE TLS AUTO ALT (fakedsplit + badseq)" },
    @{ File = "general (ALT4).bat"; Name = "ALT4 (fake + multisplit + badseq 1000)" },
    @{ File = "general (ALT14).bat"; Name = "ALT14 (v2)" },
    @{ File = "general (ALT12).bat"; Name = "ALT12 (fake + multisplit + hostfakesplit)" },
    @{ File = "general (ALT13).bat"; Name = "ALT13 (hostfakesplit mail.ru)" },
    @{ File = "general (ALT11).bat"; Name = "ALT11 (fake + multisplit 664 + ts)" },
    @{ File = "general (ALT).bat"; Name = "ALT (fake + fakedsplit + ts)" },
    @{ File = "general (EXP).bat"; Name = "EXP (quic + multisplit + hostfakesplit)" },
    @{ File = "general (SIMPLE FAKE).bat"; Name = "SIMPLE FAKE (ts + google)" },
    @{ File = "general (SIMPLE FAKE ALT).bat"; Name = "SIMPLE FAKE ALT (badseq 2)" },
    @{ File = "general (SIMPLE FAKE ALT2).bat"; Name = "SIMPLE FAKE ALT2 (ts + stun2)" },
    @{ File = "general.bat"; Name = "Standard (general — multisplit 568)" },
    @{ File = "general (ALT2).bat"; Name = "ALT2 (multisplit 652 + badseq)" },
    @{ File = "general (ALT3).bat"; Name = "ALT3 (hostfakesplit ya.ru)" },
    @{ File = "general (ALT5).bat"; Name = "ALT5 (syndata + multidisorder)" },
    @{ File = "general (ALT6).bat"; Name = "ALT6 (multisplit 681)" },
    @{ File = "general (ALT7).bat"; Name = "ALT7 (multisplit sniext+1 + syndata)" },
    @{ File = "general (ALT8).bat"; Name = "ALT8 (fake + badseq 2)" },
    @{ File = "general (ALT9).bat"; Name = "ALT9 (hostfakesplit ozon.ru)" },
    @{ File = "general (ALT10).bat"; Name = "ALT10 (fake + ts)" }
)

$presetLines = New-Object System.Collections.Generic.List[string]
foreach ($item in $order) {
    $batPath = Join-Path $SrcRoot $item.File
    if (!(Test-Path $batPath)) { continue }
    $raw = (Get-Content $batPath -Raw) -replace "\^\r?\n", " "
    if ($raw -match '(?s)winws2\.exe"\s+(.+)$') {
        $args = ($Matches[1].Trim() -replace "\s+", " ").Trim()
        $args = $args -replace "\^!", "!"
        $args = $args -replace "%GameFilterTCP%", "12"
        $args = $args -replace "%GameFilterUDP%", "12"
        $args = $args -replace "%BIN%", "{BIN}"
        $args = $args -replace "%LISTS%", "{LISTS}"
        $args = $args -replace "%LUA%", "{LUA}"
        $args = $args -replace "%YoutubeWSOptions%", "{YT_WS_OPTS}"
        $args = $args -replace "%YoutubeWSProfile%", "{YT_WS_PROFILE}"
        # Cover googlevideo/youtube QUIC (UDP 443) in ALL 24 presets, not only list-general.txt
        $args = $args -replace '(--name="Domain Quic"\s+--filter-udp=443\s+--hostlist="\{LISTS\}list-general\.txt")', '$1 --hostlist="{LISTS}list-google.txt"'
        $presetLines.Add($item.Name + "`t" + $args)
    }
}

$presetsFile = Join-Path $stage "presets.tsv"
[System.IO.File]::WriteAllLines($presetsFile, $presetLines, (New-Object System.Text.UTF8Encoding($false)))

if (Test-Path $zipOut) { Remove-Item $zipOut -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipOut, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Remove-Item $stage -Recurse -Force
Write-Host ("Bundle created: " + $zipOut + " (" + [Math]::Round((Get-Item $zipOut).Length / 1KB, 1) + " KB), Presets=" + $presetLines.Count)
