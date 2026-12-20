param(
    [Parameter(Mandatory)][string]$Version,          # e.g. 1.0.1
    [string]$Notes = "",                              # one line friends see next to the Update button
    [switch]$Loader,                                  # the loader / game bindings changed too (not only the mods)
    [string]$Game = "C:\Program Files (x86)\Steam\steamapps\common\NoRestForTheWicked"
)
# Publishes a new version of the pack from the working game folder as a GitHub release.
# Friends' Adventurism.exe sees it and shows an Update button.
#   mods only:      .\publish.ps1 -Version 1.0.1 -Notes "what changed"          (small download for friends)
#   loader changed: .\publish.ps1 -Version 1.1.0 -Notes "..." -Loader            (friends download the whole pack)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
[void][Version]$Version
$old = Get-Content "$here\release.txt" -Raw
$st = [ordered]@{}; Get-Content "$here\release.txt" | ForEach-Object { $k, $v = $_ -split '=', 2; if ($k) { $st[$k.Trim()] = "$v".Trim() } }
$tag = "v$Version"
if ([int]$st.loader -eq 0 -and -not $Loader) { throw "First release must be published with -Loader." }
if ($Loader) { $st.loader = [int]$st.loader + 1; $st.loader_tag = $tag }
$st.version = $Version
function Save-State { Set-Content "$here\release.txt" (($st.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join "`n") }
Save-State
try {
    & "$here\build.ps1" -Game $Game
    if ($Loader) { $st.payload_sha256 = (Get-FileHash "$here\payload.zip" -Algorithm SHA256).Hash; Save-State }

    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $modsZip = "$here\mods.zip"; Remove-Item $modsZip -ErrorAction SilentlyContinue
    $src = [IO.Compression.ZipFile]::OpenRead("$here\payload.zip"); $dst = [IO.Compression.ZipFile]::Open($modsZip, 'Create')
    foreach ($e in $src.Entries) {
        if ($e.FullName -like 'Mods/*' -or $e.FullName -like 'UserLibs/*' -or $e.FullName -eq 'Adventurism_README.txt') {
            $n = $dst.CreateEntry($e.FullName, [IO.Compression.CompressionLevel]::Optimal)
            $i = $e.Open(); $w = $n.Open(); $i.CopyTo($w); $w.Dispose(); $i.Dispose()
        }
    }
    $dst.Dispose(); $src.Dispose()

    $build = ''
    $acf = Join-Path $Game '..\..\appmanifest_1371980.acf'
    if (Test-Path $acf) { $m = [regex]::Match((Get-Content $acf -Raw), '"buildid"\s+"(\d+)"'); if ($m.Success) { $build = $m.Groups[1].Value } }
    $oneLine = ($Notes -replace '\s+', ' ').Trim()
    Set-Content "$here\version.txt" (@(
        "version=$Version", "tag=$tag", "loader=$($st.loader)", "loader_tag=$($st.loader_tag)", "game_build=$build",
        "mods_sha256=$((Get-FileHash $modsZip -Algorithm SHA256).Hash)", "payload_sha256=$($st.payload_sha256)", "notes=$oneLine") -join "`n")

    $files = @("$here\version.txt", $modsZip, "$here\Adventurism.exe")
    if ($Loader) { $files += "$here\payload.zip" }
    $body = if ($oneLine) { $oneLine } else { "Adventurism $Version" }
    gh release create $tag @files --repo $st.repo --title "Adventurism $Version" --notes $body
    if ($LASTEXITCODE -ne 0) { throw "GitHub release failed" }
    "published $tag to $($st.repo): " + (($files | ForEach-Object { Split-Path $_ -Leaf }) -join ', ')
}
catch { Set-Content "$here\release.txt" $old -NoNewline; throw }
