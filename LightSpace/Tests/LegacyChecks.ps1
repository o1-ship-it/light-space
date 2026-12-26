param([ValidateRange(1, 50)] [int] $Rounds = 1)

$ErrorActionPreference = 'Stop'
$root = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'LightCapture'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$stamp = [Guid]::NewGuid().ToString('N')
$build = Join-Path ([IO.Path]::GetTempPath()) ('LS-Legacy-' + $stamp)
$runner = 'lc' + $stamp.Substring(0, 11) + '.exe'
$app = (-join ([char[]](0x8F7B, 0x622A, 0x56FE))) + '.exe'
$outputs = @($runner, $app, 'LightCapture.Cli.exe', 'app.ico', 'README.md', 'LICENSE', 'NOTICE',
    'fixture.in', 'fixture.out', 'fixture.err', 'cli.in', 'cli.out', 'cli.err', 'result.png')
New-Item -ItemType Directory -Path $build -ErrorAction Stop | Out-Null
try {
    & (Join-Path $root 'build.ps1') -OutputDirectory $build
    $exe = Join-Path $build $runner
    & $compiler /nologo /platform:x64 /codepage:65001 /target:exe /optimize+ "/out:$exe" /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll (Join-Path $PSScriptRoot 'LegacyChecks.cs') (Join-Path $PSScriptRoot 'LegacyProcess.cs') (Join-Path $root 'WindowPixels.cs')
    if ($LASTEXITCODE) { throw 'Legacy regression harness build failed.' }
    $failed = 0
    for ($i = 1; $i -le $Rounds; $i++) {
        Write-Host "Legacy isolated run $i/$Rounds"
        & $exe
        if ($LASTEXITCODE) { $failed++ }
    }
    if ($failed) { throw "$failed of $Rounds legacy runs did not pass." }
} finally {
    foreach ($file in $outputs) {
        $path = Join-Path $build $file
        for ($attempt = 0; $attempt -le 20; $attempt++) {
            try { [IO.File]::Delete($path); break }
            catch [System.IO.IOException] {
                if ($attempt -eq 20) { throw }
                Start-Sleep -Milliseconds 100
            }
        }
    }
    [IO.Directory]::Delete($build)
    Write-Host 'Temporary legacy build removed.'
}
