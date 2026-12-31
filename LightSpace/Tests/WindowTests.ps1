param(
    [ValidateRange(1, 100)] [int] $Rounds = 1,
    [switch] $BasicCapture,
    [switch] $ProbeGraphics
)

$ErrorActionPreference = 'Stop'
$module = Join-Path (Split-Path -Parent $PSScriptRoot) 'Windows'
$project = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'LightCapture'
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $fw 'csc.exe'
$build = Join-Path ([IO.Path]::GetTempPath()) ('LS-WindowTests-' + [Guid]::NewGuid().ToString('N'))
$checks = Join-Path $build 'WindowChecks.exe'
$worker = Join-Path $build 'LightSpace.Capture.exe'
$identity = Join-Path $module 'WindowIdentity.cs'
$common = @('/nologo', '/define:WINDOW_RENDER_TEST', '/platform:x64', '/target:exe', '/optimize+', '/codepage:65001',
            '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll')

function Remove-WindowTestFile([string] $Artifact) {
    # The process handle can signal just before Windows releases the image.
    for ($attempt = 0; $attempt -le 20; $attempt++) {
        try { [IO.File]::Delete($Artifact); break }
        catch [System.IO.IOException] {
            if ($attempt -eq 20) { throw }
            Start-Sleep -Milliseconds 100
        }
    }
}

New-Item -ItemType Directory -Path $build | Out-Null
try {
    & $compiler @common /main:LightSpace.WindowChecks "/out:$checks" $identity (Join-Path $module 'WindowLease.cs') (Join-Path $PSScriptRoot 'WindowChecks.cs')
    if ($LASTEXITCODE) { throw 'Window test harness build failed.' }

    $graphics = @()
    $metadata = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\UnionMetadata'
    $winmd = Get-ChildItem -Path "$metadata\10.*\Windows.winmd" -File -ErrorAction SilentlyContinue |
        Where-Object { [version]$_.Directory.Name -ge [version]'10.0.19041.0' } |
        Sort-Object { [version]$_.Directory.Name } -Descending | Select-Object -First 1
    if (-not $BasicCapture -and $winmd -and (Test-Path -LiteralPath "$fw\System.Runtime.WindowsRuntime.dll")) {
        $graphics = @('/define:GRAPHICS_CAPTURE', "/reference:$($winmd.FullName)",
            "/reference:$fw\System.Runtime.dll", "/reference:$fw\System.Runtime.WindowsRuntime.dll",
            "/reference:$fw\System.Runtime.InteropServices.WindowsRuntime.dll", (Join-Path $project 'GraphicsWindow.cs'))
        Write-Host 'Worker build: PrintWindow + optional WGC'
    } else {
        Write-Host 'Worker build: PrintWindow only'
    }
    & $compiler @common /main:LightSpace.WindowWorker "/out:$worker" $identity (Join-Path $module 'WindowWorker.cs') (Join-Path $project 'WindowPixels.cs') @graphics
    if ($LASTEXITCODE) { throw 'Window worker build failed.' }

    for ($iteration = 1; $iteration -le $Rounds; $iteration++) {
        Write-Host "Window test $iteration/$Rounds"
        & $checks
        if ($LASTEXITCODE) { throw "Window test failed on run $iteration." }
    }
    # Replace only the ephemeral worker in this private test directory.
    if ($ProbeGraphics -and $graphics.Count) {
        Remove-WindowTestFile $worker
        & $compiler @common /main:LightSpace.WindowGraphicsProbe "/out:$worker" (Join-Path $PSScriptRoot 'WindowGraphicsProbe.cs') $identity @graphics
        if ($LASTEXITCODE) { throw 'WGC-only probe build failed.' }
        & $checks --graphics
        if ($LASTEXITCODE) { throw 'WGC-only probe failed.' }
    } elseif ($ProbeGraphics) {
        Write-Host 'SKIP Graphics Capture probe requires a WGC-capable build.'
    }
    Remove-WindowTestFile $worker
    & $compiler @common /main:LightSpace.WindowBlocked "/out:$worker" (Join-Path $PSScriptRoot 'WindowBlocked.cs') $identity (Join-Path $module 'WindowWorker.cs') (Join-Path $project 'WindowPixels.cs') @graphics
    if ($LASTEXITCODE) { throw 'Blocked worker build failed.' }
    & $checks --blocked
    if ($LASTEXITCODE) { throw 'Window timeout and cancellation test failed.' }
} finally {
    foreach ($artifact in @($checks, $worker, (Join-Path $build 'blocked.pid'),
        (Join-Path $build 'blocked.pid.tmp'), (Join-Path $build 'graphics.status'), (Join-Path $build 'render-attempts'))) {
        Remove-WindowTestFile $artifact
    }
    [IO.Directory]::Delete($build)
}
