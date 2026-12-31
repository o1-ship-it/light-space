# One disposable proof. Never build into a shipping, user-specified or existing directory.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][ValidatePattern('^swing-[a-zA-Z0-9-]{1,40}$')][string]$Trial,
      [switch]$Run)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).Path
$place = Join-Path $repo "bin\acceptance\renderCause\$Trial"
if (Test-Path -LiteralPath $place) { throw 'Use a new trial name.' }
$built = Join-Path $place 'proof'
$stage = Join-Path $place 'LightSpace'
$classes = Join-Path $place 'classes'
$utf8 = New-Object Text.UTF8Encoding($false)
$jdk = Join-Path $env:ProgramFiles 'Java\jdk-21'
$installer = [Environment]::GetFolderPath('ProgramFilesX86')
$vs = & "$installer\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'MSVC x64 is required.' }
$vc = Get-ChildItem -LiteralPath "$vs\VC\Tools\MSVC" -Directory |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
$sdk = Join-Path $installer 'Windows Kits\10'
$version = Get-ChildItem -LiteralPath "$sdk\Include" -Directory |
    Where-Object { $_.Name -match '^10\.\d+\.\d+\.\d+$' -and (Test-Path -LiteralPath "$($_.FullName)\um\windows.h") } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
if (!$version) { throw 'Missing Windows SDK.' }
foreach ($name in @('CL','_CL_','LINK','JAVA_TOOL_OPTIONS','_JAVA_OPTIONS','JDK_JAVA_OPTIONS','JDK_JAVAC_OPTIONS')) {
    if (Test-Path -LiteralPath "Env:\$name") { throw "Unexpected extra build options in $name." }
}
if ((Get-Item -LiteralPath "$jdk\bin\java.exe").VersionInfo.FileMajorPart -ne 21) { throw 'JDK 21 required.' }
New-Item -ItemType Directory -Path $place,$stage,$built,"$classes\META-INF\services" | Out-Null
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB
$oldLifetime = $env:LIGHTSPACE_TEST_LIFETIME
Push-Location -LiteralPath $place
try {
    $env:INCLUDE = "$vc\include;$sdk\Include\$version\ucrt;$sdk\Include\$version\um;$sdk\Include\$version\shared;$jdk\include;$jdk\include\win32"
    $env:LIB = "$vc\lib\x64;$sdk\Lib\$version\ucrt\x64;$sdk\Lib\$version\um\x64"
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /O2 /W3 /MT /EHsc /utf-8 /std:c++17 /guard:cf /LD /DUNICODE /D_UNICODE /Fo:SwingProof.obj "/Fe:$built\SwingProof.dll" "$PSScriptRoot\SwingProof.cpp" /link /DYNAMICBASE /NXCOMPAT /guard:cf /Brepro user32.lib advapi32.lib secur32.lib
    if ($LASTEXITCODE) { throw 'JAWT proof failed to compile.' }
    $files = @('Trial.java','Fixture.java','LightSpaceProbe.java','MemorySettings.java') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    & "$jdk\bin\javac.exe" -encoding UTF-8 --release 21 -proc:none -classpath $classes -d $classes @files
    if ($LASTEXITCODE) { throw 'Java proof failed to compile.' }
    [IO.File]::WriteAllText("$classes\META-INF\services\javax.accessibility.AccessibilityProvider",'lightspace.swingqa.LightSpaceProbe' + [Environment]::NewLine,$utf8)
    & "$jdk\bin\jar.exe" --create --file "$built\SwingProbe.jar" -C $classes .
    if ($LASTEXITCODE) { throw 'Service packaging failed.' }

    # Small disposable copy with only a single accepted QA request. No new
    # property, agent operation or file access in a normal LightSpace build.
    $src = Join-Path $repo 'LightSpace'
    foreach ($file in Get-ChildItem -LiteralPath $src -File -Recurse) {
        if ($file.Extension -notin '.cs','.ps1','.manifest') { continue }
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected source link.' }
        $dest = Join-Path $stage $file.FullName.Substring($src.Length + 1)
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest)) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $dest
    }
    $javaHash = (Get-FileHash -LiteralPath "$jdk\bin\java.exe").Hash
    $archiveHash = (Get-FileHash -LiteralPath "$built\SwingProbe.jar").Hash
    $nativeHash = (Get-FileHash -LiteralPath "$built\SwingProof.dll").Hash
    $hashSource = @"
namespace LightSpace {
    internal static class SwingHashes {
        internal const string Java="$javaHash", Archive="$archiveHash", Native="$nativeHash";
    }
}
"@
    [IO.File]::WriteAllText("$stage\Runtime\SwingHashes.cs",$hashSource,$utf8)
    Copy-Item -LiteralPath "$PSScriptRoot\SwingProbe.cs" -Destination "$stage\Runtime\SwingProbe.cs"
    Copy-Item -LiteralPath "$stage\Tests\UsageSample.cs" -Destination "$stage\Runtime\UsageSample.cs"
    $runtime = "$stage\Runtime"
    function Set-SwingTestEntry([string]$Name,[string]$Original,[string]$Updated) {
        $file = Join-Path $runtime $Name
        $data = [IO.File]::ReadAllText($file)
        if ([regex]::Matches($data,[regex]::Escape($Original)).Count -ne 1) { throw "Review $Name." }
        [IO.File]::WriteAllText($file,$data.Replace($Original,$Updated),$utf8)
    }
    Set-SwingTestEntry 'AgentChannel.cs' 'sealed class AgentChannel' 'sealed partial class AgentChannel'
    Set-SwingTestEntry 'AgentProgram.cs' 'AgentService.Run(client, args[3]);' 'SwingProbe.Serve(client, args[3]);'
    $agent = "$runtime\AgentProcess.cs"
    [IO.File]::WriteAllText($agent,'#define LIGHTSPACE_CHECKS' + [Environment]::NewLine + [IO.File]::ReadAllText($agent),$utf8)
    $script = [IO.File]::ReadAllLines("$stage\Build.ps1")
    $skip = $false
    $subset = foreach ($line in $script) {
        if ($line.StartsWith("Build-LightSpaceTarget 'LightSpace.Mcp.exe'") -or $line.StartsWith("Build-LightSpaceTarget 'LightSpace.Application.exe'")) { continue }
        if ($line -eq '$graphics = @()') { $skip=$true; break }
        $line
    }
    if (!$skip) { throw 'Review build recipe.' }
    $subset += "Build-LightSpaceTarget 'SwingCheck.exe' 'LightSpace.SwingProbe' " + '$common' + " @('/nowarn:0649')"
    [IO.File]::WriteAllLines("$stage\Build.ps1",[string[]]$subset,$utf8)
    & "$stage\Build.ps1" -CheckBuild -OutputDirectory $built
    if (!$? -or !(Test-Path -LiteralPath "$built\SwingCheck.exe")) { throw 'Isolated launcher failed to build.' }
    Write-Host "QA only. Java $javaHash JAR $archiveHash DLL $nativeHash"
    if ($Run) {
        $env:LIGHTSPACE_TEST_LIFETIME = '1'
        & "$built\SwingCheck.exe" --synthetic-swing
        if ($LASTEXITCODE) { throw 'Synthetic Swing proof did not complete.' }
    }
} finally {
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    $env:LIGHTSPACE_TEST_LIFETIME = $oldLifetime
    Pop-Location
}
