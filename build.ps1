param([string]$Game = "C:\Program Files (x86)\Steam\steamapps\common\NoRestForTheWicked", [switch]$SkipPayload,
    [string]$Core = 'D:\Backups\NoRestForTheWicked\experimental-fix\IkZieBeterZo\bin\IkZieBeterZo.core')
# Builds Adventurism.exe: payload.zip (loader + mods taken from the working game folder) embedded in a
# .NET Framework 4 WinForms program compiled with the csc.exe that ships with Windows.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$st = @{}; Get-Content "$here\release.txt" | ForEach-Object { $k, $v = $_ -split '=', 2; if ($k) { $st[$k.Trim()] = "$v".Trim() } }
# version, loader revision and GitHub repo are compiled into the exe
Set-Content "$here\BuildInfo.cs" ("namespace Adventurism { static class BuildInfo { public const string Version = `"$($st.version)`"; public const int Loader = $([int]$st.loader); public const string Repo = `"$($st.repo)`"; } }")
if (-not $SkipPayload) {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $zipPath = "$here\payload.zip"; Remove-Item $zipPath -ErrorAction SilentlyContinue
    $zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
    $n = 0
    function Add-Entry([string]$file, [string]$rel) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file, $rel.Replace('\', '/'), [IO.Compression.CompressionLevel]::Optimal); $script:n++
    }
    Add-Entry "$Game\winhttp.dll" 'winhttp.dll'
    Get-ChildItem "$Game\MelonLoader" -Recurse -File | Where-Object {
        $r = $_.FullName.Substring($Game.Length + 1); $r -notlike 'MelonLoader\Logs\*' -and $r -ne 'MelonLoader\Latest.log'
    } | ForEach-Object { Add-Entry $_.FullName $_.FullName.Substring($Game.Length + 1) }
    foreach ($m in 'IkZieBeterZo.dll', 'Minimap.dll') { Add-Entry "$Game\Mods\$m" "Mods\$m" }
    # from the build itself, not from the game folder: the in-game update button can have put an older one there
    Add-Entry $Core 'Mods\IkZieBeterZo.core'
    "core: $((Get-FileHash $Core).Hash.Substring(0, 12)), built $((Get-Item $Core).LastWriteTime)"
    Add-Entry "$Game\UserLibs\MinimapCompat.dll" 'UserLibs\MinimapCompat.dll'
    Add-Entry "$Game\UserData\Loader.cfg" 'UserData\Loader.cfg'
    # settings for fresh installs = the working game's settings, except: start in third person, not first person
    $cfgTmp = Join-Path $env:TEMP 'adventurism_prefs.cfg'
    $cfg = [IO.File]::ReadAllText("$Game\UserData\MelonPreferences.cfg")
    $cfg = $cfg -replace '(?m)^(#[^\n]*\n)?AutoDetectInput = [^\n]*\n', ''      # automatic switching is no longer in the mod
    $cfg = $cfg -replace '(?m)^MouseKeyboardMode = false', 'MouseKeyboardMode = true'      # F9 choice of the maker, not a default
    $cfg = $cfg -replace '(?m)^EnemyLockOnInThirdAndFirstPerson = true', 'EnemyLockOnInThirdAndFirstPerson = false'      # free aim on controller is the default
    $cfg = $cfg -replace '(?m)^(#[^\n]*\n)?Voice\w+ = [^\n]*\n', ''      # settings of the old voice chat, no longer in the mod
    $cfg = [regex]::Replace($cfg, '(?m)^FirstPerson = true\s*$', 'FirstPerson = false')
    $cfg = [regex]::Replace($cfg, '(?m)^(ZoomDistance|CameraDistance) = .*$', '$1 = 5.0')      # wheel zoom: start at the default distance
    [IO.File]::WriteAllText($cfgTmp, $cfg)
    Add-Entry $cfgTmp 'UserData\MelonPreferences.cfg'
    Remove-Item $cfgTmp
    Add-Entry "$here\README.txt" 'Adventurism_README.txt'
    $zip.Dispose()
    "payload: $n files, $([math]::Round((Get-Item $zipPath).Length / 1MB, 1)) MB"
}
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /platform:anycpu /optimize+ "/out:$here\Adventurism.exe" "/resource:$here\payload.zip,payload.zip" "/resource:$here\art.jpg,art.jpg" "/win32icon:$here\icon.ico" `
    /r:System.dll /r:System.Net.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    "$here\Installer.cs" "$here\BuildInfo.cs"
if ($LASTEXITCODE -ne 0) { throw "compile failed" }
"built $here\Adventurism.exe ($([math]::Round((Get-Item "$here\Adventurism.exe").Length / 1MB, 1)) MB)"
