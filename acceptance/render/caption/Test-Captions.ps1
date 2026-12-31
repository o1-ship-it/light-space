param([switch] $SyntheticOnly, [switch] $GraphicsCapture)

$ErrorActionPreference = 'Stop'
if (-not $SyntheticOnly -or $args.Count) { throw 'Use -SyntheticOnly with optional -GraphicsCapture.' }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$project = Join-Path $root 'LightCapture'
$legacy = Join-Path $root 'LightSpace\Tests\LegacyProcess.cs'
$fixture = Join-Path $PSScriptRoot 'CaptionFixture.cs'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$stamp = [Guid]::NewGuid().ToString('N')
$build = Join-Path ([IO.Path]::GetTempPath()) ('LC-Caption-' + $stamp)
$target = 'cc' + $stamp.Substring(0, 12) + '.exe'
$cli = Join-Path $build 'LightCapture.Cli.exe'
$marker = Join-Path $build $target
$supervisor = Join-Path $build 'CaptionHost.exe'
$common = @('/nologo', '/target:exe', '/optimize+', '/codepage:65001',
            '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll')
$source = Join-Path $project 'WindowCapture.cs'
$pixels = Join-Path $project 'WindowPixels.cs'
$graphics = @()
$mode = 'PrintWindow'
if ($GraphicsCapture) {
    $fw = Split-Path -Parent $compiler
    $metadata = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\UnionMetadata'
    $winmd = Get-ChildItem -Path "$metadata\10.*\Windows.winmd" -File -ErrorAction SilentlyContinue |
        Where-Object { [version]$_.Directory.Name -ge [version]'10.0.19041.0' } |
        Sort-Object { [version]$_.Directory.Name } -Descending | Select-Object -First 1
    if (-not $winmd -or -not (Test-Path -LiteralPath "$fw\System.Runtime.WindowsRuntime.dll")) {
        throw 'WGC build unavailable. Windows 10 SDK 19041+ and WinRT references required.'
    }
    $graphics = @('/define:GRAPHICS_CAPTURE', "/reference:$($winmd.FullName)",
        "/reference:$fw\System.Runtime.dll", "/reference:$fw\System.Runtime.WindowsRuntime.dll",
        "/reference:$fw\System.Runtime.InteropServices.WindowsRuntime.dll", (Join-Path $project 'GraphicsWindow.cs'))
    $mode = 'PrintWindow + optional WGC'
}

New-Item -ItemType Directory -Path $build -ErrorAction Stop | Out-Null
try {
    # Keep the SDK-free branch as the default. Both use the production entry point.
    Write-Host "WindowCapture.cs SHA256 $((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash)"
    Write-Host "WindowPixels.cs SHA256 $((Get-FileHash -LiteralPath $pixels -Algorithm SHA256).Hash)"
    Write-Host "CaptionFixture.cs SHA256 $((Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash)"
    & $compiler @common /main:QuickCapture.CaptureCli /reference:System.Web.Extensions.dll "/out:$cli" @graphics (Join-Path $project 'ScreenshotTool.cs') (Join-Path $project 'CaptureCli.cs') $source $pixels
    if ($LASTEXITCODE) { throw 'CLI build failed.' }
    Write-Host "$mode CLI SHA256 $((Get-FileHash -LiteralPath $cli -Algorithm SHA256).Hash)"

    # The host loads the fixture assembly but has a different process name.
    & $compiler @common /platform:x64 "/out:$marker" $legacy $fixture
    if ($LASTEXITCODE) { throw 'Caption fixture build failed.' }
    & $compiler @common /platform:x64 /define:CAPTION_HOST "/out:$supervisor" "/reference:$marker" $fixture
    if ($LASTEXITCODE) { throw 'Caption supervisor build failed.' }
    & $supervisor --synthetic-only
    if ($LASTEXITCODE) { throw 'At least one caption check failed or was inconclusive.' }
} finally {
    foreach ($name in @($target, 'CaptionHost.exe', 'LightCapture.Cli.exe', 'result.png',
                        'fixture.in', 'fixture.out', 'fixture.err', 'cli.in', 'cli.out', 'cli.err')) {
        $path = Join-Path $build $name
        for ($attempt = 0; $attempt -le 20; $attempt++) {
            try { [IO.File]::Delete($path); break }
            catch [System.IO.IOException] {
                if ($attempt -eq 20) { throw }
                Start-Sleep -Milliseconds 100
            }
        }
    }
    [IO.Directory]::Delete($build)
    Write-Host 'Removed temporary caption build.'
}
