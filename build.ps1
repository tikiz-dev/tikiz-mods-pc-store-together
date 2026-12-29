# -Only builds just the named mods, for a release of the mods that have changed. Without it all ten are built.
param([Parameter(Mandatory = $true)][string]$Game, [string[]]$Only)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'out'
New-Item -ItemType Directory -Force $out | Out-Null
$sdk = Join-Path $env:ProgramFiles 'dotnet\sdk'
$csc = (Get-ChildItem $sdk -Recurse -Filter csc.dll | Select-Object -Last 1).FullName
$refs = @(Get-ChildItem "$Game\PC Store Simulator Together_Data\Managed\*.dll") + @(Get-Item "$Game\BepInEx\core\BepInEx.dll", "$Game\BepInEx\core\0Harmony.dll")
foreach ($mod in 'BenchAutopilot', 'ScrewHelper', 'QuickSell', 'SkipIntro', 'Crate', 'RealNames', 'StockManager', 'RackSigns', 'AutoDay', 'BranchManager', 'RackFix', 'SmartHelpers', 'Tablet', 'TrolleyBay', 'WorkshopJobs', 'MailInRepairs', 'PriceTags', 'StoragePlan') {
    if ($Only -and $Only -notcontains $mod) { continue }
    $rsp = Join-Path $out "$mod.rsp"
    $lines = @('-nologo', '-target:library', '-nostdlib+', '-langversion:9', '-optimize+', '-deterministic+', '-debug-', "-out:`"$out\Tikiz$mod.dll`"")
    $sources = @("$root\common\*.cs", "$root\$mod\*.cs")
    if ($mod -eq 'BranchManager') { $sources += 'Rebuild', 'Repair', 'Refurbish', 'Pace', 'Dust', 'Ordering', 'Notify', 'Start' | ForEach-Object { "$root\BenchAutopilot\$_.cs" } }
    $lines += Get-ChildItem $sources | ForEach-Object { "`"$($_.FullName)`"" }
    $lines += $refs | ForEach-Object { "-r:`"$($_.FullName)`"" }
    [IO.File]::WriteAllText($rsp, ($lines -join "`r`n"))
    & dotnet exec $csc -noconfig "@$rsp"
    if ($LASTEXITCODE -ne 0) { throw "$mod failed" }
    $version = [regex]::Match([IO.File]::ReadAllText("$root\$mod\Plugin.cs"), 'BepInPlugin\("[^"]+", "[^"]+", "([^"]+)"').Groups[1].Value
    $zip = "$out\Tikiz$mod-$version.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, "$out\Tikiz$mod.dll", "BepInEx/plugins/Tikiz$mod.dll")
    $archive.Dispose()
    "Tikiz$mod $version"
}
