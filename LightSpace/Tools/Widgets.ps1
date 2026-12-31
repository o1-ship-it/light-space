# Optional native extensions. A plain C# build never searches for Qt or
# invokes these compilers. No install, download, machine PATH or Qt DLL copy.
function New-LightSpaceWidgets {
    param(
        [ValidateSet(5,6)][int]$Major,
        [Parameter(Mandatory=$true)][string]$QtRoot,
        [string]$MinGW,
        [string]$Fixture,
        [Parameter(Mandatory=$true)][string]$ToolsDirectory
    )
    $ErrorActionPreference = 'Stop'
    $qt = (Resolve-Path -LiteralPath $QtRoot).Path
    $src = Join-Path (Split-Path -Parent $PSScriptRoot) 'Adapters\QtWidgets'
    $directory = Join-Path $ToolsDirectory ("qt$Major-" + [Guid]::NewGuid().ToString("N"))
    $core = Get-Item -LiteralPath "$qt\bin\Qt$($Major)Core.dll"
    $minor = $core.VersionInfo.FileMinorPart
    if ($core.VersionInfo.FileMajorPart -ne $Major -or ($Major -eq 5 -and $minor -ne 15) -or
        ($Major -eq 6 -and $minor -lt 9)) { throw "Expected Qt 5.15 or Qt 6.9+ x64 development files." }
    New-Item -ItemType Directory -Path $directory | Out-Null
    Copy-Item -LiteralPath "$src\widgets.cpp","$src\widgets.json","$src\menus.h","$src\route.h","$src\scene.h","$src\buttons.h","$src\edits.h","$src\pages.h" -Destination $directory
    $oldPath = $env:PATH
    $oldInclude = $env:INCLUDE
    $oldLib = $env:LIB
    Push-Location -LiteralPath $directory
    try {
        $inc = @("$qt\include","$qt\include\QtCore","$qt\include\QtGui","$qt\include\QtWidgets")
        $includes = @($inc | ForEach-Object { "-I$_" })
        if ($Major -eq 6) {
            if (!$MinGW) { throw 'Provide -QtMinGW with the matching 64-bit MinGW bin folder.' }
            $tools = (Resolve-Path -LiteralPath $MinGW).Path
            $env:PATH = "$tools;$qt\bin;$oldPath"
        }
        & "$qt\bin\moc.exe" @includes -DQT_CORE_LIB -DQT_GUI_LIB -DQT_WIDGETS_LIB -o widgets.moc widgets.cpp
        if ($LASTEXITCODE) { throw 'Qt metadata generation failed.' }
        if ($Major -eq 5) {
            $vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
            if (!$vs) { throw 'Missing Visual C++ x64 compiler.' }
            $vc = Get-ChildItem -LiteralPath "$vs\VC\Tools\MSVC" -Directory |
                Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
            $sdk = "${env:ProgramFiles(x86)}\Windows Kits\10"
            $version = Get-ChildItem -LiteralPath "$sdk\Include" -Directory |
                Where-Object { $_.Name -match '^10\.\d+\.\d+\.\d+$' -and (Test-Path -LiteralPath "$($_.FullName)\um\windows.h") } |
                Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
            if (!$version) { throw 'Missing Windows SDK.' }
            $env:INCLUDE = "$vc\include;$sdk\Include\$version\ucrt;$sdk\Include\$version\um;$sdk\Include\$version\shared;" + ($inc -join ';')
            $env:LIB = "$vc\lib\x64;$sdk\Lib\$version\ucrt\x64;$sdk\Lib\$version\um\x64;$qt\lib"
            & "$vc\bin\Hostx64\x64\cl.exe" /nologo /O2 /W3 /MD /EHsc /utf-8 /std:c++17 /guard:cf /LD /DQT_NO_DEBUG /DQT_PLUGIN /DQT_CORE_LIB /DQT_GUI_LIB /DQT_WIDGETS_LIB /DUNICODE /D_UNICODE /Fo:widgets.obj /Fe:LightSpaceWidgets.dll widgets.cpp /link /DYNAMICBASE /NXCOMPAT /guard:cf /Brepro Qt5Widgets.lib Qt5Gui.lib Qt5Core.lib user32.lib advapi32.lib | Out-Host
            if ($LASTEXITCODE) { throw 'Qt 5 plugin compilation failed.' }
            if ($Fixture) {
                $case = Join-Path $src '..\..\Tests\FixtureWidget.cpp'
                & "$vc\bin\Hostx64\x64\cl.exe" /nologo /O2 /W3 /MD /EHsc /utf-8 /std:c++17 /guard:cf /DQT_NO_DEBUG /DQT_CORE_LIB /DQT_GUI_LIB /DQT_WIDGETS_LIB /DUNICODE /D_UNICODE /Fo:FixtureWidget.obj "/Fe:$Fixture" $case /link /SUBSYSTEM:WINDOWS /DYNAMICBASE /NXCOMPAT /guard:cf /Brepro Qt5Widgets.lib Qt5Gui.lib Qt5Core.lib user32.lib advapi32.lib | Out-Host
                if ($LASTEXITCODE) { throw 'Qt guard fixture compilation failed.' }
            }
        } else {
            & "$tools\g++.exe" @includes -std=c++17 -Wextra -O2 -shared -s -DQT_NO_DEBUG -DQT_PLUGIN -DQT_CORE_LIB -DQT_GUI_LIB -DQT_WIDGETS_LIB -DUNICODE -D_UNICODE "-L$qt\lib" widgets.cpp -o LightSpaceWidgets.dll -lQt6Widgets -lQt6Gui -lQt6Core -luser32 -ladvapi32 "-Wl,--no-insert-timestamp,--dynamicbase,--nxcompat" | Out-Host
        }
        if ($LASTEXITCODE) { throw "Qt $Major Widgets extension build failed." }
        $result = Get-Item -LiteralPath 'LightSpaceWidgets.dll'
        if ($result.Length -lt 1024 -or $result.Length -gt 524288) { throw 'Unexpected extension size.' }
        return [PSCustomObject]@{
            Hash = (Get-FileHash -LiteralPath $result.FullName -Algorithm SHA256).Hash
            Minor = $minor
            Resource = "/resource:$($result.FullName),LightSpace.Qt$Major.dll"
        }
    } finally {
        Pop-Location
        $env:PATH = $oldPath
        $env:INCLUDE = $oldInclude
        $env:LIB = $oldLib
    }
}
