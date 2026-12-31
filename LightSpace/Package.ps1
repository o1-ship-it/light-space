param([switch] $SkipBuild, [switch] $BasicCapture, [string] $InternalId,
    [string]$Qt5Root, [string]$Qt6Root, [string]$QtMinGW)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $project 'bin\LightSpace.local'
if ($InternalId) {
    if ($InternalId -cnotmatch '^[0-9a-f]{32}$' -or $SkipBuild) {throw 'Invalid internal build ID or skipped build'}
    $dist = Join-Path (Join-Path $project 'bin\acceptance\builds') $InternalId
    if (Test-Path -LiteralPath $dist) {throw 'Internal build already exists'}
}
$folder = Join-Path $dist 'LightSpace-0.9.0'
$zip = Join-Path $dist 'LightSpace-0.9.0-local-x64.zip'
. (Join-Path $PSScriptRoot 'Tools\LabKit.ps1')
$kits = @{}
foreach ($name in 'LightSpace.Lab.zip','LightSpace.Native.zip') {
    $kits[$name] = Get-LightSpaceKitHash (Join-Path $project "bin\LabKit\$name") $name
}
if ($SkipBuild -and ($Qt5Root -or $Qt6Root -or $QtMinGW)) { throw 'A new Qt selection needs a fresh build.' }
if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'Build.ps1') -BasicCapture:$BasicCapture -OutputDirectory $folder -Qt5Root $Qt5Root -Qt6Root $Qt6Root -QtMinGW $QtMinGW
}

$manager = (-join [char[]](0x8F7B,0x5883)) + '.exe'
$setup = (-join [char[]](0x8F7B,0x5883,0x8D26,0x6237)) + '.exe'
$original = (-join [char[]](0x8F7B,0x622A,0x56FE)) + '.exe'
$captureGuide = (-join [char[]](0x4F7F,0x7528,0x8BF4,0x660E)) + '.md'
# Package the exact set of deliverables, never other local files, saved captures or test results.
$files = @($manager, $setup, 'LightSpace.Agent.exe', 'LightSpace.Station.exe',
    'LightSpace.Mcp.exe', 'LightSpace.FileWorker.exe', 'LightSpace.Desktop.exe', 'LightSpace.Application.exe',
    'LightSpace.Capture.exe', 'LightSpace.Lab.zip', 'LightSpace.Native.zip', 'Adapters/qt_widgets.py', 'Adapters/README.md', 'Lab.md', 'Applications.md', 'Independent.md', 'Guide.html', 'MCP.md', 'README.md', 'LICENSE', 'NOTICE',
    "LightCapture/$original", 'LightCapture/LightCapture.Cli.exe', 'LightCapture/app.ico',
    'LightCapture/README.md', "LightCapture/$captureGuide", 'LightCapture/LICENSE', 'LightCapture/NOTICE')
$files += @('01-home','02-note','03-authorize','08-window','14-agent-note',
            '15-agent-approve','16-agent-updated','17-agent-files','18-agent-reader',
            '19-browser-pick','20-browser','21-browser-approval','22-browser-updated',
            '24-controls','25-application-updated',
            '27-lab-python','28-lab-review','29-lab-network','30-lab-output',
            '31-app-picker','32-app-board','33-app-approval','34-app-point','35-app-moved','36-app-windows','37-app-detail','39-app-check','42-combined-approval','43-combined-browser','44-combined-result','45-chat-request','46-app-overview','47-app-keys','48-app-menu','49-app-verified','50-app-setup','51-app-layout','52-launch','53-more') |
    ForEach-Object { "Preview/$_.png" }
$lines = foreach ($item in $files) {
    $source = Join-Path $folder $item
    $file = Get-Item -LiteralPath $source -Force
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unexpected item: $item" }
    $hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    if ($kits.ContainsKey($item) -and $hash -ne $kits[$item]) { throw "Stale $item in output. Rebuild without -SkipBuild." }
    $hash.ToLowerInvariant() + '  ' + $item
}
$manifest = 'SHA256SUMS.txt'
[IO.File]::WriteAllLines((Join-Path $folder $manifest), [string[]]$lines, [Text.UTF8Encoding]::new($false))
$files += $manifest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$temp = Join-Path $dist ('LightSpace-archive-' + [Guid]::NewGuid().ToString('N') + '.tmp')
try {
    $archive = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create, [Text.Encoding]::UTF8)
    try {
        foreach ($item in $files) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $folder $item),
                "LightSpace/$item", [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $archive.Dispose() }
    if ([IO.File]::Exists($zip)) {
        [IO.File]::Replace($temp, $zip, [NullString]::Value)
    } else { [IO.File]::Move($temp, $zip) }
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($zip + '.sha256', $hash + '  ' + [IO.Path]::GetFileName($zip) + [Environment]::NewLine, [Text.Encoding]::ASCII)
    Write-Host ("Verified source list: $($files.Length) archive entries")
    Write-Host ("Local archive: $zip")
    Write-Host ("SHA256: $hash")
} finally {
    if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
}
