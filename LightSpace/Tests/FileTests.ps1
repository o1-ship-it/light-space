$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$files = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot '..\Files') -Filter '*.cs' -File | Select-Object -ExpandProperty FullName
$folder = Join-Path ([IO.Path]::GetTempPath()) ('LightSpace-test-build-' + [guid]::NewGuid().ToString('N'))
$worker = Join-Path $folder 'LightSpace.FileWorker.exe'
$tests = Join-Path $folder 'FileTaskTests.exe'
$junction = Join-Path $folder 'alias'
$target = Join-Path $folder 'target'
$child = Join-Path $target 'child'
New-Item -ItemType Directory -Path $folder | Out-Null
try {
    & $compiler /nologo /codepage:65001 /platform:x64 /optimize+ /target:exe /define:FILE_WORKER /main:LightSpace.FileWorker "/out:$worker" @files
    if ($LASTEXITCODE) { throw 'File worker build failed.' }
    & $compiler /nologo /codepage:65001 /platform:x64 /optimize+ /target:exe /main:FileTaskTests "/out:$tests" (Join-Path $PSScriptRoot 'FileTaskTests.cs') @files
    if ($LASTEXITCODE) { throw 'File tests build failed.' }
    New-Item -ItemType Directory -Path $child | Out-Null
    New-Item -ItemType Junction -Path $junction -Target $target | Out-Null
    & $tests $junction
    if ($LASTEXITCODE) { throw 'File task tests failed.' }
}
finally {
    foreach ($file in @($worker, $tests)) { if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) } }
    foreach ($entry in @($junction, $child, $target, $folder)) {
        if ([IO.Directory]::Exists($entry)) { [IO.Directory]::Delete($entry, $false) }
    }
}
