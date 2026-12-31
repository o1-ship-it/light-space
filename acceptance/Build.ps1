param([string]$Qt5Root, [string]$Qt6Root, [string]$QtMinGW)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$gate = Join-Path $PSScriptRoot 'gate.py'
$initial = python -I -B -X utf8 $gate stamp
if ($LASTEXITCODE -ne 0 -or $initial -cnotmatch '^[0-9a-f]{64}$') { throw 'Cannot fingerprint source' }
$id = [Guid]::NewGuid().ToString('N')
& (Join-Path $root 'LightSpace\Package.ps1') -InternalId $id -Qt5Root $Qt5Root -Qt6Root $Qt6Root -QtMinGW $QtMinGW
if ($LASTEXITCODE -ne 0) { throw 'Internal package failed' }
$zip = Join-Path $root "bin\acceptance\builds\$id\LightSpace-0.9.0-local-x64.zip"
python -I -B -X utf8 $gate record --archive $zip --builder codex-development --source $initial
if ($LASTEXITCODE -ne 0) { throw 'Candidate rejected' }
Write-Host "InternalId $id. Local build only. Independent acceptance still required."
