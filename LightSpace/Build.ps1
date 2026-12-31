param(
    [string]$OutputDirectory,
    [switch]$CheckBuild,
    [switch]$BasicCapture,
    [switch]$BrowserChecks,
    [switch]$SerialBooks,
    [switch]$WindowedFirefox,
    [string]$Qt5Root,
    [string]$Qt6Root,
    [string]$QtMinGW
)
$ErrorActionPreference = 'Stop'
if ($SerialBooks -and (!$CheckBuild -or $BrowserChecks -or $WindowedFirefox -or !$OutputDirectory)) {
    throw 'SerialBooks requires a separate CheckBuild output directory and the regular Firefox selection.'
}
if ($BrowserChecks -and !$CheckBuild) { throw 'Browser checks require a separate -CheckBuild directory.' }
$project = Split-Path -Parent $PSScriptRoot
$captureRoot = Join-Path $project 'LightCapture'
if ($WindowedFirefox -and -not $OutputDirectory) {
    $OutputDirectory = if ($CheckBuild) { 'bin\FirefoxWindow.tests' } else { 'bin\FirefoxWindow.local' }
}
if (-not $OutputDirectory) {
    $OutputDirectory = if ($CheckBuild) { 'bin\LightSpace.tests' } else { 'bin\LightSpace.local\LightSpace-0.9.0' }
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
if ($SerialBooks -and (Test-Path -LiteralPath $OutputDirectory)) { throw 'SerialBooks requires a new directory.' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
function Get-LightSpaceSources([string[]] $Folders) {
    foreach ($name in $Folders) {
        Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $name) -Filter '*.cs' -File | Sort-Object Name | Select-Object -ExpandProperty FullName
    }
}
function Build-LightSpaceTarget([string] $Name, [string] $Main, [string[]] $Sources, [string[]] $Flags = @()) {
    $path = Join-Path $OutputDirectory $Name
    if ($WindowedFirefox -and $Main -in @('LightSpace.AgentProgram','LightSpace.IntegrationTests')) {
        $Flags += '/define:WINDOWED_FIREFOX'
    }
    if ($SerialBooks -and $Main -in @('LightSpace.AgentProgram','LightSpace.IntegrationTests')) {
        $Sources += Join-Path $PSScriptRoot 'Tests\SerialBooks.cs'
        if ($Main -eq 'LightSpace.AgentProgram') { $Flags += '/define:LIGHTSPACE_FLOW_AGENT' }
        else { $Flags += '/define:LIGHTSPACE_FLOW_MANAGER' }
    }
    $uiPlatform = @()
    if ($Sources -match '(ApplicationJob|FixtureWpf|FixtureMixed)\.cs$') {
        $uiPlatform = @('WindowsBase','PresentationCore','PresentationFramework','UIAutomationClient','UIAutomationTypes') |
            ForEach-Object { "/reference:$fw\WPF\$_.dll" }
        $uiPlatform += '/reference:System.Xaml.dll'
        if ($Sources -match 'NativeTree\.cs$') { $uiPlatform += '/reference:Accessibility.dll' }
    }
    & $compiler /nologo /optimize+ /platform:x64 /codepage:65001 /reference:System.Security.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll "/main:$Main" "/out:$path" @uiPlatform @Flags $stamp @Sources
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
$common += $station + @(Get-LightSpaceSources @('Runtime','AgentData','Live','Lab'))
$documentExtension = '/resource:' + (Join-Path $PSScriptRoot 'Adapters\code-document.js') + ',LightSpace.Document.js'
$pingExample = '/resource:' + (Join-Path $PSScriptRoot 'Lab\network_record.py') + ',LightSpace.Ping.py'
$ui = @(Get-LightSpaceSources @('UI'))
$temp = Join-Path $project 'bin\LightSpace.tools'
New-Item -ItemType Directory -Path $temp -Force | Out-Null
# Bind each optional, locally prepared kit to this build. A missing kit
# disables the corresponding Lab path without affecting capture or browsing.
. (Join-Path $PSScriptRoot 'Tools\LabKit.ps1')
function Copy-LightSpaceKit([string]$Name) {
    $path = Join-Path $project "bin\LabKit\$Name"
    $dest = Join-Path $OutputDirectory $Name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        if (Test-Path -LiteralPath $dest) { throw "Previous $Name exists in output. Prepare the kit or use a new output folder." }
        return ''
    }
    $hash = Get-LightSpaceKitHash $path $Name
    Copy-Item -LiteralPath $path -Destination $dest -Force
    if ((Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash -ne $hash) { throw "Copy failed for $Name" }
    return $hash
}
$runtimeHash = Copy-LightSpaceKit 'LightSpace.Lab.zip'
$nativeHash = Copy-LightSpaceKit 'LightSpace.Native.zip'
$widgetResources = @()
$widget5 = $widget6 = ""
$minor5 = $minor6 = 0
if ($Qt5Root -or $Qt6Root) {
    . (Join-Path $PSScriptRoot 'Tools\Widgets.ps1')
    if ($Qt5Root) {
        $fixture = if ($CheckBuild) { Join-Path $OutputDirectory 'FixtureWidget.exe' }
        $module = New-LightSpaceWidgets -Major 5 -QtRoot $Qt5Root -ToolsDirectory $temp -Fixture $fixture
        $widget5 = $module.Hash
        $minor5 = $module.Minor
        $widgetResources += $module.Resource
    }
    if ($Qt6Root) {
        $module = New-LightSpaceWidgets -Major 6 -QtRoot $Qt6Root -MinGW $QtMinGW -ToolsDirectory $temp
        $widget6 = $module.Hash
        $minor6 = $module.Minor
        $widgetResources += $module.Resource
    }
}
$kitSource = Join-Path $temp ("LabKits." + [Guid]::NewGuid().ToString("N") + ".cs")
$labConsole = Join-Path $temp 'LabConsole.exe'
& $compiler /nologo /optimize+ /platform:x64 /codepage:65001 "/out:$labConsole" (Join-Path $PSScriptRoot 'Tools\LabConsole.cs')
if ($LASTEXITCODE) { throw 'Failed to compile private C# console entry point' }
$consoleBase64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($labConsole))
$kitCode = "namespace LightSpace { internal static class LabKits { internal static readonly string Runtime = ""$runtimeHash"", Native = ""$nativeHash"", ConsoleHost = ""$consoleBase64""; } }"
$kitCode += "namespace LightSpace { internal static class WidgetModules { internal static readonly string Qt5 = ""$widget5"", Qt6 = ""$widget6""; internal const int Minor5 = $minor5, Minor6 = $minor6; } }"
[IO.File]::WriteAllText($kitSource, $kitCode)
$common += $kitSource
$iconTool = Join-Path $temp 'MakeIcon.exe'
$icon = Join-Path $temp 'LightSpace.ico'
& $compiler /nologo /optimize+ /platform:x64 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /nowarn:0649 "/out:$iconTool" (Join-Path $PSScriptRoot 'UI\Theme.cs') (Join-Path $PSScriptRoot 'Tools\Icon.cs')
if ($LASTEXITCODE -ne 0) { throw 'Failed to compile icon tool' }
& $iconTool $icon
if ($LASTEXITCODE -ne 0) { throw 'Failed to generate icon' }
Build-LightSpaceTarget 'LightSpace.Mcp.exe' 'LightSpace.Connector' ($shared + @(Get-LightSpaceSources @('Mcp')))
Build-LightSpaceTarget 'LightSpace.Station.exe' 'LightSpace.PrivateStation' ($station + $files + (Join-Path $PSScriptRoot 'Runtime\AgentFolder.cs'))
$agentSources = @($common)
if ($BrowserChecks) {
    $agentSources += Join-Path $PSScriptRoot 'Tests\BrowserGuards.cs'
    $agentSources += Join-Path $PSScriptRoot 'Tests\BrowserControlChecks.cs'
}
Build-LightSpaceTarget 'LightSpace.Agent.exe' 'LightSpace.AgentProgram' $agentSources @('/target:winexe','/nowarn:0649')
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
    if ($BrowserChecks) { $widgetResources += '/define:LIGHTSPACE_BROWSER_CHECKS' }
    $checks = @('IntegrationTests.cs','AgentAcceptance.cs','AgentReaderTests.cs','AgentProtocolTests.cs','CodexFixture.cs',
        'UITests.cs','ConsentDisplayTests.cs','ApplicationTests.cs','NetworkCanvasTests.cs','PortableEditorTests.cs','AkelPageTests.cs','IntentEditor.cs','SharedWindowTests.cs','RealSharedTests.cs','InputTests.cs','QtTests.cs','QalPress.cs','ApplicationAccess.cs','BackgroundTests.cs','MixedTests.cs','NativeFrameTests.cs','WidgetTests.cs','WidgetLiveTests.cs','ApplicationUI.cs','LabUITests.cs','LabTests.cs','LabFileTests.cs','IdentityUITests.cs','PrivateDesktop.cs','ReaderSafetyTests.cs','DocumentationCheck.cs',
        'PermissionTests.cs','DeliveryTests.cs','CodeProjectTests.cs','LiveTests.cs','LiveSpeed.cs','BrowserControlChecks.cs','UsageSample.cs') | ForEach-Object { Join-Path (Join-Path $PSScriptRoot 'Tests') $_ }
    Build-LightSpaceTarget 'IdentityProbe.exe' 'LightSpace.IdentityProbe' ($common + (Join-Path $PSScriptRoot 'Tests\IdentityProbe.cs')) @('/nowarn:0649')
    Build-LightSpaceTarget 'FixtureAdmin.exe' 'LightSpace.FixtureControls' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),(Join-Path $PSScriptRoot 'Tests\FixtureControls.cs')) @('/target:winexe',('/win32manifest:' + (Join-Path $PSScriptRoot 'Setup\Account.manifest')))
    Build-LightSpaceTarget 'FixtureQt.exe' 'LightSpace.FixtureQt' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),(Join-Path $PSScriptRoot 'Tests\FixtureQt.cs')) @('/target:winexe')
    Build-LightSpaceTarget 'FixtureWpf.exe' 'LightSpace.FixtureWpf' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),(Join-Path $PSScriptRoot 'Tests\FixtureWpf.cs')) @('/target:winexe')
    Build-LightSpaceTarget 'FixtureNative.exe' 'LightSpace.FixtureNative' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),(Join-Path $PSScriptRoot 'Tests\FixtureNative.cs')) @('/target:winexe')
    Build-LightSpaceTarget 'FixtureMixed.exe' 'LightSpace.FixtureMixed' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),(Join-Path $PSScriptRoot 'Tests\FixtureMixed.cs')) @('/target:winexe',"/reference:$fw\WPF\WindowsFormsIntegration.dll")
    Build-LightSpaceTarget 'FixtureEditor.exe' 'LightSpace.FixtureEditor' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),(Join-Path $PSScriptRoot 'Tests\FixtureEditor.cs')) @('/target:winexe')
    Build-LightSpaceTarget 'FixtureInput.exe' 'LightSpace.FixtureInput' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),(Join-Path $PSScriptRoot 'Tests\FixtureInput.cs')) @('/target:winexe')
    Build-LightSpaceTarget 'FixtureControls.exe' 'LightSpace.FixtureControls' @((Join-Path $PSScriptRoot 'Desktop\DesktopNative.cs'),(Join-Path $PSScriptRoot 'Tests\FixtureControls.cs')) @('/target:winexe')
    Build-LightSpaceTarget 'AccountPreflight.exe' 'LightSpace.AccountPreflight' ($identity + @((Join-Path $PSScriptRoot 'Setup\AccountSetup.cs'),(Join-Path $PSScriptRoot 'Tests\AccountPreflight.cs')))
    Build-LightSpaceTarget $managerName 'LightSpace.IntegrationTests' ($common + $ui + $checks) (@($pingExample, $documentExtension, "/win32icon:$icon",'/define:READER_BRIDGE','/define:LIGHTSPACE_CHECKS') + $widgetResources)
} else {
    $setup = (-join [char[]](0x8F7B,0x5883,0x8D26,0x6237)) + '.exe'
    $manifest = Join-Path $PSScriptRoot 'Setup\Account.manifest'
    Build-LightSpaceTarget $setup 'LightSpace.AccountProgram' ($identity + @(Get-LightSpaceSources @('Setup'))) @('/target:winexe',"/win32manifest:$manifest")
    Build-LightSpaceTarget $managerName 'LightSpace.Program' ($common + $ui) (@($pingExample, $documentExtension, '/target:winexe',"/win32icon:$icon") + $widgetResources)
    & (Join-Path $captureRoot 'build.ps1') -OutputDirectory (Join-Path $OutputDirectory 'LightCapture')
    $captureGuide = (-join [char[]](0x4F7F,0x7528,0x8BF4,0x660E)) + '.md'
    Copy-Item -LiteralPath (Join-Path $captureRoot $captureGuide) -Destination (Join-Path $OutputDirectory 'LightCapture') -Force
    foreach ($document in @('LICENSE','NOTICE')) {
        Copy-Item -LiteralPath (Join-Path $project $document) -Destination $OutputDirectory -Force
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $OutputDirectory -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Independent.md') -Destination $OutputDirectory -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Applications.md') -Destination $OutputDirectory -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Lab.md') -Destination $OutputDirectory -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'MCP.md') -Destination $OutputDirectory -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Guide.html') -Destination $OutputDirectory -Force
    $adapters = Join-Path $OutputDirectory 'Adapters'
    New-Item -ItemType Directory -Path $adapters -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Adapters\qt_widgets.py') -Destination $adapters -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Adapters\README.md') -Destination $adapters -Force
    $preview = Join-Path $OutputDirectory 'Preview'
    New-Item -ItemType Directory -Path $preview -Force | Out-Null
    foreach ($sample in @('01-home','02-note','03-authorize','08-window','14-agent-note',
                          '15-agent-approve','16-agent-updated','17-agent-files','18-agent-reader',
                          '19-browser-pick','20-browser','21-browser-approval','22-browser-updated',
                          '24-controls','25-application-updated',
                          '27-lab-python','28-lab-review','29-lab-network','30-lab-output',
                          '31-app-picker','32-app-board','33-app-approval','34-app-point','35-app-moved','36-app-windows','37-app-detail','39-app-check','42-combined-approval','43-combined-browser','44-combined-result','45-chat-request','46-app-overview','47-app-keys','48-app-menu','49-app-verified','50-app-setup','51-app-layout','52-launch','53-more')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Preview\$sample.png") -Destination $preview -Force
    }
}
Write-Host "LightSpace build: $OutputDirectory"
