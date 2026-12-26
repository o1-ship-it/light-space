param(
    [string]$OutputDirectory,
    [switch]$CheckBuild,
    [switch]$BasicCapture
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$captureRoot = Join-Path $project 'LightCapture'
if (-not $OutputDirectory) {
    $OutputDirectory = if ($CheckBuild) { 'bin\LightSpace.tests' } else { 'dist\LightSpace-0.4.0' }
}
if (-not [IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory = Join-Path $project $OutputDirectory }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.TrimEnd('\') -in @($project, (Join-Path $project 'dist'), $PSScriptRoot)) {
    throw 'Use a dedicated folder for the LightSpace build.'
}
if ($CheckBuild -and $OutputDirectory.TrimEnd('\').StartsWith((Join-Path $project 'dist\'),[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Tests must have a separate output folder.'
}
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $fw 'csc.exe'
$stamp = Join-Path $PSScriptRoot 'Tools\Version.cs'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Requires 64-bit .NET Framework csc.exe.' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
function Get-LightSpaceSources([string[]] $Folders) {
    foreach ($name in $Folders) {
        Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $name) -Filter '*.cs' -File | Sort-Object Name | Select-Object -ExpandProperty FullName
    }
}
function Build-LightSpaceTarget([string] $Name, [string] $Main, [string[]] $Sources, [string[]] $Flags = @()) {
    $path = Join-Path $OutputDirectory $Name
    & $compiler /nologo /optimize+ /platform:x64 /codepage:65001 /reference:System.Security.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/main:$Main" "/out:$path" @Flags $stamp @Sources
    if ($LASTEXITCODE -ne 0) { throw "Could not build $Name" }
}
$managerName = (-join [char[]](0x8F7B,0x5883)) + '.exe'
$shared = @(Get-LightSpaceSources @('Shared'))
$desktop = @(Get-LightSpaceSources @('Desktop'))
$files = @(Get-LightSpaceSources @('Files'))
$window = @(Get-LightSpaceSources @('Windows') | Where-Object { [IO.Path]::GetFileName($_) -ne 'WindowWorker.cs' })
$browser = @(Get-LightSpaceSources @('Browser'))
$common = $shared + $browser + $window + $files + @($desktop | Where-Object { [IO.Path]::GetFileName($_) -in 'DesktopNative.cs','DesktopTask.cs' }) + @(Get-LightSpaceSources @('Core'))
$identity = @(Get-LightSpaceSources @('Identity'))
$station = $identity + @(Get-LightSpaceSources @('Station'))
$common += $station + @(Get-LightSpaceSources @('Runtime','AgentData','Live'))
$ui = @(Get-LightSpaceSources @('UI'))
$temp = Join-Path $project 'bin\LightSpace.tools'
New-Item -ItemType Directory -Path $temp -Force | Out-Null
$iconTool = Join-Path $temp 'MakeIcon.exe'
$icon = Join-Path $temp 'LightSpace.ico'
& $compiler /nologo /optimize+ /platform:x64 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /nowarn:0649 "/out:$iconTool" (Join-Path $PSScriptRoot 'UI\Theme.cs') (Join-Path $PSScriptRoot 'Tools\Icon.cs')
if ($LASTEXITCODE -ne 0) { throw 'Failed to compile icon tool' }
& $iconTool $icon
if ($LASTEXITCODE -ne 0) { throw 'Failed to generate icon' }
Build-LightSpaceTarget 'LightSpace.Mcp.exe' 'LightSpace.Connector' ($shared + @(Get-LightSpaceSources @('Mcp')))
Build-LightSpaceTarget 'LightSpace.Station.exe' 'LightSpace.PrivateStation' ($station + $files + (Join-Path $PSScriptRoot 'Runtime\AgentFolder.cs'))
Build-LightSpaceTarget 'LightSpace.Agent.exe' 'LightSpace.AgentProgram' $common @('/target:winexe','/nowarn:0649')
Build-LightSpaceTarget 'LightSpace.Application.exe' 'LightSpace.ApplicationProgram' $common @('/target:winexe','/nowarn:0649')
Build-LightSpaceTarget 'LightSpace.FileWorker.exe' 'LightSpace.FileWorker' $files @('/define:FILE_WORKER')
Build-LightSpaceTarget 'LightSpace.Desktop.exe' 'LightSpace.DesktopWorker' $desktop @('/target:winexe')
$graphics = @()
$metadata = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\UnionMetadata'
$winmd = Get-ChildItem -Path "$metadata\10.*\Windows.winmd" -File -ErrorAction SilentlyContinue |
    Where-Object { [version]$_.Directory.Name -ge [version]'10.0.19041.0' } |
    Sort-Object { [version]$_.Directory.Name } -Descending | Select-Object -First 1
if (-not $BasicCapture -and $winmd -and (Test-Path "$fw\System.Runtime.WindowsRuntime.dll")) {
    $graphics = @('/define:GRAPHICS_CAPTURE', "/reference:$($winmd.FullName)", "/reference:$fw\System.Runtime.dll",
        "/reference:$fw\System.Runtime.WindowsRuntime.dll", "/reference:$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
        (Join-Path $captureRoot 'GraphicsWindow.cs'))
    Write-Host 'Window capture: PrintWindow + Windows Graphics Capture'
} else { Write-Host 'Window capture: PrintWindow' }
Build-LightSpaceTarget 'LightSpace.Capture.exe' 'LightSpace.WindowWorker' @((Join-Path $PSScriptRoot 'Windows\WindowWorker.cs'),(Join-Path $PSScriptRoot 'Windows\WindowIdentity.cs'),(Join-Path $captureRoot 'WindowPixels.cs')) $graphics
if ($CheckBuild) {
    $checks = @('IntegrationTests.cs','AgentAcceptance.cs','AgentReaderTests.cs','AgentProtocolTests.cs','CodexFixture.cs',
        'UITests.cs','IdentityUITests.cs','PrivateDesktop.cs','ReaderSafetyTests.cs','DocumentationCheck.cs',
        'PermissionTests.cs','LiveTests.cs','LiveSpeed.cs','BrowserControlChecks.cs','UsageSample.cs') | ForEach-Object { Join-Path (Join-Path $PSScriptRoot 'Tests') $_ }
    Build-LightSpaceTarget 'IdentityProbe.exe' 'LightSpace.IdentityProbe' ($common + (Join-Path $PSScriptRoot 'Tests\IdentityProbe.cs')) @('/nowarn:0649')
    Build-LightSpaceTarget 'FixtureControls.exe' 'LightSpace.FixtureControls' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),(Join-Path $PSScriptRoot 'Tests\FixtureControls.cs')) @('/target:winexe')
    Build-LightSpaceTarget 'AccountPreflight.exe' 'LightSpace.AccountPreflight' ($identity + @((Join-Path $PSScriptRoot 'Setup\AccountSetup.cs'),(Join-Path $PSScriptRoot 'Tests\AccountPreflight.cs')))
    Build-LightSpaceTarget $managerName 'LightSpace.IntegrationTests' ($common + $ui + $checks) @("/win32icon:$icon",'/define:READER_BRIDGE')
} else {
    $setup = (-join [char[]](0x8F7B,0x5883,0x8D26,0x6237)) + '.exe'
    $manifest = Join-Path $PSScriptRoot 'Setup\Account.manifest'
    Build-LightSpaceTarget $setup 'LightSpace.AccountProgram' ($identity + @(Get-LightSpaceSources @('Setup'))) @('/target:winexe',"/win32manifest:$manifest")
    Build-LightSpaceTarget $managerName 'LightSpace.Program' ($common + $ui) @('/target:winexe',"/win32icon:$icon")
    & (Join-Path $captureRoot 'build.ps1') -OutputDirectory (Join-Path $OutputDirectory 'LightCapture')
    $captureGuide = (-join [char[]](0x4F7F,0x7528,0x8BF4,0x660E)) + '.md'
    Copy-Item -LiteralPath (Join-Path $captureRoot $captureGuide) -Destination (Join-Path $OutputDirectory 'LightCapture') -Force
    foreach ($document in @('LICENSE','NOTICE')) {
        Copy-Item -LiteralPath (Join-Path $project $document) -Destination $OutputDirectory -Force
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $OutputDirectory -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'MCP.md') -Destination $OutputDirectory -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Guide.html') -Destination $OutputDirectory -Force
    $preview = Join-Path $OutputDirectory 'Preview'
    New-Item -ItemType Directory -Path $preview -Force | Out-Null
    foreach ($sample in @('01-home','02-note','03-authorize','08-window','14-agent-note',
                          '15-agent-approve','16-agent-updated','17-agent-files','18-agent-reader',
                          '19-browser-pick','20-browser','21-browser-approval','22-browser-updated',
                          '24-controls','25-application-updated')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Preview\$sample.png") -Destination $preview -Force
    }
}
Write-Host "LightSpace build: $OutputDirectory"
