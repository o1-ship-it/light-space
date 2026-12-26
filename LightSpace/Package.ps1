param([switch] $SkipBuild, [switch] $BasicCapture)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $project 'dist'
$folder = Join-Path $dist 'LightSpace-0.4.0'
$zip = Join-Path $dist 'LightSpace-0.4.0-local-x64.zip'
if (-not $SkipBuild) { & (Join-Path $PSScriptRoot 'Build.ps1') -BasicCapture:$BasicCapture }

$manager = (-join [char[]](0x8F7B,0x5883)) + '.exe'
$setup = (-join [char[]](0x8F7B,0x5883,0x8D26,0x6237)) + '.exe'
$original = (-join [char[]](0x8F7B,0x622A,0x56FE)) + '.exe'
$captureGuide = (-join [char[]](0x4F7F,0x7528,0x8BF4,0x660E)) + '.md'
# Package the exact set of deliverables, never other local files, saved captures or test results.
$files = @($manager, $setup, 'LightSpace.Agent.exe', 'LightSpace.Station.exe',
    'LightSpace.Mcp.exe', 'LightSpace.FileWorker.exe', 'LightSpace.Desktop.exe', 'LightSpace.Application.exe',
    'LightSpace.Capture.exe', 'Guide.html', 'MCP.md', 'README.md', 'LICENSE', 'NOTICE',
    "LightCapture/$original", 'LightCapture/LightCapture.Cli.exe', 'LightCapture/app.ico',
    'LightCapture/README.md', "LightCapture/$captureGuide", 'LightCapture/LICENSE', 'LightCapture/NOTICE')
$files += @('01-home','02-note','03-authorize','08-window','14-agent-note',
            '15-agent-approve','16-agent-updated','17-agent-files','18-agent-reader',
            '19-browser-pick','20-browser','21-browser-approval','22-browser-updated',
            '24-controls','25-application-updated') |
    ForEach-Object { "Preview/$_.png" }
$lines = foreach ($item in $files) {
    $source = Join-Path $folder $item
    $file = Get-Item -LiteralPath $source -Force
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unexpected item: $item" }
    (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $item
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
