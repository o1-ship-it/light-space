param(
    [ValidateRange(1, 20)] [int] $Rounds = 1,
    [switch] $BasicCapture,
    [switch] $AllScales,
    [switch] $Measure,
    [switch] $Agent,
    [switch] $Lab,
    [switch] $ProbeGraphics,
    [switch] $FinalReview,
    [switch] $RealComponents,
    [ValidateSet('Off','Direct','LocalProxy')] [string] $ReadDocumentation = 'Off'
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$tests = Join-Path $PSScriptRoot 'Tests'
$bin = Join-Path $project 'bin\LightSpace.tests'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$managerName = (-join [char[]](0x8F7B,0x5883)) + '.exe'
$runner = Join-Path $bin $managerName
$clock = [Diagnostics.Stopwatch]::StartNew()
$issues = New-Object 'System.Collections.Generic.List[string]'
function Invoke-LightSpaceSuite([string]$Name, [scriptblock]$Action) {
    try { & $Action }
    catch {
        $issues.Add($Name)
        Write-Warning ("{0}: {1}" -f $Name, $_.Exception.Message)
    }
}
function Invoke-LightSpaceCheck([string]$Path, [string[]]$Parameters = @()) {
    & $Path @Parameters
    if ($LASTEXITCODE -ne 0) { throw "Failed test process: $Path $Parameters ($LASTEXITCODE)" }
}
function Build-LightSpaceCheck([string]$Name, [string[]]$Files) {
    & $compiler /nologo /target:exe /platform:x64 /codepage:65001 /optimize+ /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$bin\$Name.exe" @Files
    if ($LASTEXITCODE -ne 0) { throw "Failed test build: $Name" }
}

Write-Host '1 / 6   Standalone LightCapture'
Invoke-LightSpaceSuite 'LightCapture unit tests' { & (Join-Path $project 'LightCapture\test.ps1') }
Invoke-LightSpaceSuite 'LightCapture CLI and MCP' { & (Join-Path $tests 'LegacyChecks.ps1') -Rounds $Rounds }

Write-Host '2 / 6   Scoped window capture'
Invoke-LightSpaceSuite 'Window observation' { & (Join-Path $tests 'WindowTests.ps1') -Rounds $Rounds -BasicCapture:$BasicCapture -ProbeGraphics:$ProbeGraphics }

Write-Host '3 / 6   Restricted file worker'
Invoke-LightSpaceSuite 'File worker' { & (Join-Path $tests 'FileTests.ps1') }

Write-Host '4 / 6   Desktop, browser and cleanup'
& (Join-Path $PSScriptRoot 'Build.ps1') -CheckBuild -OutputDirectory $bin -BasicCapture:$BasicCapture
Build-LightSpaceCheck 'DesktopTests' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),
    (Join-Path $PSScriptRoot 'Desktop\DesktopTask.cs'), (Join-Path $tests 'DesktopTests.cs'))
$browser = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Browser') -Filter '*.cs' -File | Select-Object -ExpandProperty FullName)
Build-LightSpaceCheck 'BrowserTests' ($browser + (Join-Path $tests 'BrowserTests.cs'))
Invoke-LightSpaceSuite 'Desktop' { Invoke-LightSpaceCheck (Join-Path $bin 'DesktopTests.exe') }
if ($Measure) { Invoke-LightSpaceSuite 'Desktop timings' { Invoke-LightSpaceCheck (Join-Path $bin 'DesktopTests.exe') @('--measure') } }
Invoke-LightSpaceSuite 'Pending expiry, refusal, revoke, closed-pipe metadata' { Invoke-LightSpaceCheck $runner @('--closure') }
Invoke-LightSpaceSuite 'Existing shared window controls and reauthorization' { Invoke-LightSpaceCheck $runner @('--shared-window') }
Invoke-LightSpaceSuite 'Browser' { Invoke-LightSpaceCheck (Join-Path $bin 'BrowserTests.exe') }
Invoke-LightSpaceSuite 'Live Chrome, Edge and application controls' { Invoke-LightSpaceCheck $runner @('--live') }
if ($ReadDocumentation -eq 'LocalProxy') { Invoke-LightSpaceSuite 'Live browsers via proxy' { Invoke-LightSpaceCheck $runner @('--live-docs-proxy') } }
if ($ReadDocumentation -eq 'Direct') { Invoke-LightSpaceSuite 'Live browsers direct' { Invoke-LightSpaceCheck $runner @('--live-docs') } }
Invoke-LightSpaceSuite 'Reader safety' { Invoke-LightSpaceCheck $runner @('--reader-audit') }
if ($ReadDocumentation -eq 'LocalProxy') { Invoke-LightSpaceSuite 'Online documentation via proxy' { Invoke-LightSpaceCheck $runner @('--read-docs-proxy') } }
if ($ReadDocumentation -eq 'Direct') { Invoke-LightSpaceSuite 'Online documentation direct' { Invoke-LightSpaceCheck $runner @('--read-docs') } }

Write-Host '5 / 6   Real MCP stdio, local pipe and task lifecycle'
for ($i = 0; $i -lt $Rounds; $i++) { Invoke-LightSpaceSuite "MCP round $i" { Invoke-LightSpaceCheck $runner } }

Write-Host '6 / 6   Non-input desktop UI, generated fixtures only'
Invoke-LightSpaceSuite 'UI 100' { Invoke-LightSpaceCheck $runner @('--ui', '100') }
if ($AllScales) {
    foreach ($scale in @('125','150','200')) { Invoke-LightSpaceSuite "UI $scale" { Invoke-LightSpaceCheck $runner @('--ui', $scale) } }
}
if ($Lab) {
    Invoke-LightSpaceSuite 'Independent programs, approvals and reports' { Invoke-LightSpaceCheck $runner @('--lab') }
    Invoke-LightSpaceSuite 'Independent lab UI 100' { Invoke-LightSpaceCheck $runner @('--ui-lab','100') }
    if ($AllScales) {
        foreach ($scale in @('125','150','200')) { Invoke-LightSpaceSuite "Lab UI $scale" { Invoke-LightSpaceCheck $runner @('--ui-lab',$scale) } }
    }
}
if ($RealComponents) {
    Invoke-LightSpaceSuite 'Real shared calculator with synthetic approval' { Invoke-LightSpaceCheck $runner @('--real-shared') }
    if (-not $Agent) {throw 'RealComponents requires -Agent and the pinned editor and calculator fixtures'}
    Invoke-LightSpaceSuite 'Independent real editor with synthetic approval' { Invoke-LightSpaceCheck $runner @('--portable-editor') }
}
if ($Agent) {
    Write-Host 'Opt-in cross-account checks. Requires an existing binding, never provisions an account.'
    Invoke-LightSpaceSuite 'Account binding' { Invoke-LightSpaceCheck (Join-Path $bin 'AccountPreflight.exe') }
    Invoke-LightSpaceSuite 'Identity and NTFS' { Invoke-LightSpaceCheck (Join-Path $bin 'IdentityProbe.exe') }
    Invoke-LightSpaceSuite 'Agent protocol, snapshot policy and quotas' { Invoke-LightSpaceCheck $runner @('--agent-protocol') }
    Invoke-LightSpaceSuite 'Saved app launch, executable integrity, approval and reauthorization' { Invoke-LightSpaceCheck $runner @('--catalog') }
    Invoke-LightSpaceSuite 'Shortcut, drag across and desktop overview' { Invoke-LightSpaceCheck $runner @('--input') }
    Invoke-LightSpaceSuite 'Mixed native and WPF application controls' { Invoke-LightSpaceCheck $runner @('--mixed') }
    Invoke-LightSpaceSuite 'Native dialog capture and independent graphics' { Invoke-LightSpaceCheck $runner @('--native-frame') }
    Invoke-LightSpaceSuite 'Background pointer, keyboard, overview and grant boundaries' { Invoke-LightSpaceCheck $runner @('--background') }
    Invoke-LightSpaceSuite 'Application windows, custom drawing, actions and permissions' { Invoke-LightSpaceCheck $runner @('--apps') }
    Invoke-LightSpaceSuite 'Offline browser controls, form state and denied actions' { Invoke-LightSpaceCheck $runner @('--browser-forms') }
    Invoke-LightSpaceSuite 'Independent Firefox control and capture' { Invoke-LightSpaceCheck $runner @('--live-agent') }
    if ($ReadDocumentation -eq 'Direct') {
        Invoke-LightSpaceSuite 'Independent account online documentation' { Invoke-LightSpaceCheck $runner @('--agent-docs') }
        Invoke-LightSpaceSuite 'Independent Firefox online documentation' { Invoke-LightSpaceCheck $runner @('--live-agent-docs') }
    }
    if ($ReadDocumentation -eq 'LocalProxy') {
        Invoke-LightSpaceSuite 'Independent account online documentation via proxy' { Invoke-LightSpaceCheck $runner @('--agent-docs-proxy') }
        Invoke-LightSpaceSuite 'Independent Firefox online documentation via proxy' { Invoke-LightSpaceCheck $runner @('--live-agent-docs-proxy') }
    }
    for ($i = 0; $i -lt $Rounds; $i++) { Invoke-LightSpaceSuite "LightSpaceAgent round $i" { Invoke-LightSpaceCheck $runner @('--agent') } }
    Invoke-LightSpaceSuite 'Independent UI 100' { Invoke-LightSpaceCheck $runner @('--ui-agent', '100') }
    if ($AllScales) {
        foreach ($scale in @('125','150','200')) { Invoke-LightSpaceSuite "Independent UI $scale" { Invoke-LightSpaceCheck $runner @('--ui-agent', $scale) } }
    }
}
Write-Host ("Completed. Elapsed {0:n1} s. Optional probes are reported separately." -f $clock.Elapsed.TotalSeconds)
if ($issues.Count -gt 0) { throw ("Failed or inconclusive suites: " + ($issues -join ', ')) }
Write-Host 'Internal regression only. This does not qualify the product for user acceptance.'
if ($FinalReview) {
    python -I -B -X utf8 (Join-Path $project 'acceptance\gate.py') check
    if ($LASTEXITCODE -ne 0) { throw 'Independent acceptance blocked' }
}
