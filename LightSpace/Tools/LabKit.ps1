# Common preflight for optional developer builds and complete local packages.
# No installation or network access. A changed recipe or helper needs a new kit.
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-LightSpaceKitHash([string]$Path, [string]$Name) {
    $root = Split-Path -Parent $PSScriptRoot
    $required = switch ($Name) {
        'LightSpace.Lab.zip' { 'runtime.lock'; 'lightspace_docs.py' }
        'LightSpace.Native.zip' { 'native.lock' }
        default { throw 'Unexpected kit name.' }
    }
    $hint = 'Run python -I -B .\LightSpace\Tools\PrepareLab.py --native, then rebuild.'
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf) -or
        ((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Missing or linked $Name. $hint"
    }
    $recipe = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'PrepareLab.py')).Replace("`r`n","`n")
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        $digest = $hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($recipe))
    } finally { $hash.Dispose() }
    $expected = @{ 'recipe.sha256' = [BitConverter]::ToString($digest).Replace('-','').ToLowerInvariant() }
    foreach ($file in $required) {
        $expected[$file] = [IO.File]::ReadAllText((Join-Path $root "Lab\$file")).Replace("`r`n","`n")
    }
    $stream = [IO.File]::OpenRead($Path)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
        try {
            foreach ($key in $expected.Keys) {
                $entry = $archive.GetEntry($key)
                if (-not $entry -or $entry.Length -ne [Text.Encoding]::UTF8.GetByteCount($expected[$key])) {
                    throw "Outdated $Name ($key). $hint"
                }
                $reader = [IO.StreamReader]::new($entry.Open(), [Text.UTF8Encoding]::new($false,$true), $false)
                try {
                    if (-not [string]::Equals($reader.ReadToEnd(),$expected[$key],[StringComparison]::Ordinal)) {
                        throw "Outdated $Name ($key). $hint"
                    }
                } finally { $reader.Dispose() }
            }
        } finally { $archive.Dispose() }
        $stream.Position = 0
        return (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
    } finally { $stream.Dispose() }
}
