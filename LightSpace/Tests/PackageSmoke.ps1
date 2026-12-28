param([switch] $Agent, [string] $InternalId)
$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $PSScriptRoot
$project = Split-Path -Parent $src
$dist = Join-Path $project 'bin\LightSpace.local'
if ($InternalId) {
    if ($InternalId -cnotmatch '^[0-9a-f]{32}$') {throw 'Invalid candidate ID'}
    $dist = Join-Path (Join-Path $project 'bin\acceptance\builds') $InternalId
}
$zip = Join-Path $dist 'LightSpace-0.9.0-local-x64.zip'
$stage = Join-Path $project ('bin\LightSpace-Package-' + [Guid]::NewGuid().ToString('N'))
$unpacked = Join-Path $stage 'LightSpace'
$evidence = Join-Path $project 'bin\LightSpace.package-guide'
$tool = Join-Path $unpacked 'PackageSmoke.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$sha = (Get-FileHash -LiteralPath $zip).Hash
if (([IO.File]::ReadAllText($zip + '.sha256')).Split(' ')[0] -ne $sha) { throw 'Archive digest does not match' }
New-Item -ItemType Directory -Path $stage | Out-Null
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
$created = New-Object 'System.Collections.Generic.List[string]'
try {
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        if ($archive.Entries.Count -ne 67) { throw 'Unexpected package size' }
        foreach ($item in $archive.Entries) {
            $name = $item.FullName
            if ($name -notmatch '^LightSpace/(?:LightCapture/|Preview/|Adapters/)?[\p{L}0-9_.-]+$' -or $name.Contains('..')) {
                throw 'Invalid entry name'
            }
            $path = [IO.Path]::GetFullPath((Join-Path $stage $name))
            if (-not $path.StartsWith($unpacked + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid stage path' }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
            $created.Add($path)
            [IO.Compression.ZipFileExtensions]::ExtractToFile($item, $path, $false)
            $built = Join-Path (Join-Path $dist 'LightSpace-0.9.0') $name.Substring('LightSpace/'.Length)
            if ((Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath $built).Hash) {
                throw "Extracted content differs from the local build: $name"
            }
        }
    } finally { $archive.Dispose() }
    $manifest = [IO.File]::ReadAllLines((Join-Path $unpacked 'SHA256SUMS.txt'), [Text.Encoding]::UTF8)
    if ($manifest.Length -ne 66) { throw 'Missing digests' }
    $verified = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($row in $manifest) {
        if ($row -notmatch '^([a-f0-9]{64})  (.+)$') { throw 'Invalid digest row' }
        $digest = $Matches[1]
        $file = [IO.Path]::GetFullPath((Join-Path $unpacked $Matches[2]))
        if (-not $created.Contains($file) -or -not $verified.Add($file) -or (Get-FileHash -LiteralPath $file).Hash -ne $digest) { throw 'Manifest mismatch' }
    }
    foreach ($file in $created) {
        if (-not $file.EndsWith('.md')) { continue }
        foreach ($link in [regex]::Matches([IO.File]::ReadAllText($file), '\]\(([^)#]+)(?:#[^)]*)?\)')) {
            $path = $link.Groups[1].Value
            if ($path -match '^https?://') { continue }
            $target = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetDirectoryName($file)) $path))
            if (-not $verified.Contains($target)) { throw "Missing local document target: $path" }
        }
    }
    Write-Host "PASS: 67 extracted entries, local document links, local binary and per-file hashes ($sha)"
    $binaries = @(Get-ChildItem -LiteralPath $unpacked -Filter '*.exe' -File)
    if ($binaries.Length -ne 9 -or @($binaries | Where-Object { $_.VersionInfo.FileVersion -ne '0.9.0.0' }).Count) {
        throw 'LightSpace package component version mismatch'
    }
    $files = @((Join-Path $PSScriptRoot 'PackageSmoke.cs'), (Join-Path $src 'Core\Client.cs'),
        (Join-Path $src 'Shared\Protocol.cs'), (Join-Path $src 'Desktop\DesktopNative.cs'),
        (Join-Path $src 'Browser\BrowserProtocol.cs'), (Join-Path $src 'Browser\EdgeProcess.cs'))
    & $compiler /nologo /platform:x64 /codepage:65001 /optimize+ /target:exe /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$tool" @files
    if ($LASTEXITCODE) { throw 'Cannot compile package verification' }
    & $tool $evidence
    if ($LASTEXITCODE) { throw 'Extracted package verification failed' }
    if ($Agent) {
        $probe = Join-Path $unpacked 'IdentityProbe.exe'
        $created.Add($probe)
        [IO.File]::Copy((Join-Path $project 'bin\LightSpace.tests\IdentityProbe.exe'), $probe, $false)
        & $probe
        if ($LASTEXITCODE) { throw 'Extracted cross-account components failed' }
    }
} finally {
    # Only the test helper and validated entries in the newly created folder.
    foreach ($file in (@($tool) + $created.ToArray())) {
        for ($i = 0; $i -lt 12; $i++) {
            try { [IO.File]::Delete($file); break }
            catch [IO.IOException] { if ($i -eq 11) { throw }; Start-Sleep -Milliseconds 100 }
        }
    }
    foreach ($folder in @((Join-Path $unpacked 'Preview'),(Join-Path $unpacked 'Adapters'),(Join-Path $unpacked 'LightCapture'),$unpacked,$stage)) {
        if ([IO.Directory]::Exists($folder)) { [IO.Directory]::Delete($folder,$false) }
    }
}
