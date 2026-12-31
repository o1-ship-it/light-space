[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Compiler,
    [Parameter(Mandatory)][string] $Sdk,
    [Parameter(Mandatory)][string] $OutputDirectory
)
$ErrorActionPreference = 'Stop'

function Get-AkelLocalPath([string] $Name) {
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Name)
    if ($path -notmatch '^[a-zA-Z]:\\[^:"\r\n]+$' -or
        [IO.DriveInfo]::new($path.Substring(0,3)).DriveType -ne [IO.DriveType]::Fixed) {
        throw 'A local path on a fixed disk is required.'
    }
    return $path.TrimEnd('\')
}

$compilerPath = Get-AkelLocalPath $Compiler
$headers = Get-AkelLocalPath $Sdk
$output = Get-AkelLocalPath $OutputDirectory
$source = Get-AkelLocalPath (Join-Path $PSScriptRoot 'ViewProbe.cpp')
if (-not [IO.File]::Exists($compilerPath) -or [IO.Path]::GetExtension($compilerPath) -ne '.exe') {
    throw 'Provide the path of a trusted x86_64 MinGW g++.exe.'
}
if ((Test-Path -LiteralPath $output) -or -not [IO.Directory]::Exists([IO.Path]::GetDirectoryName($output))) {
    throw 'Choose a new output directory under an existing local folder.'
}

$expected = @{
    'AkelDLL.h'  = 'E9BA3F6E9F8FDCACCC1FE822830A9AA6632D877304805AFC68AAB77B8E7C2574'
    'AkelEdit.h' = 'BA268B36B1FE2A054EBC1E28AAA4268FDDBD2B0282A661D07FDD87D0C67515CC'
}
$held = @()
try {
    foreach ($name in $expected.Keys) {
        $path = Join-Path $headers $name
        if ((Test-Path -LiteralPath (Join-Path $PSScriptRoot $name)) -or
            (Test-Path -LiteralPath "$path.gch") -or (Test-Path -LiteralPath (Join-Path $PSScriptRoot "$name.gch")) -or
            ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Expected a separate SDK with regular headers ($name)."
        }
        $stream = [IO.File]::OpenRead($path)
        $held += $stream
        if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne $expected[$name]) {
            throw "Unexpected SDK header ($name)."
        }
    }
    New-Item -Path $output -ItemType Directory -ErrorAction Stop | Out-Null
    # Toolchain search changes apply only to this child process.
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $compilerPath
    $start.WorkingDirectory = $output
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.EnvironmentVariables['PATH'] = [IO.Path]::GetDirectoryName($compilerPath) + ';' + [Environment]::SystemDirectory
    foreach ($key in 'CPATH','CPLUS_INCLUDE_PATH','GCC_EXEC_PREFIX','COMPILER_PATH','LIBRARY_PATH') {
        $start.EnvironmentVariables.Remove($key)
    }
    $start.Arguments = '-std=c++17 -m64 -Os -shared -static -s -Wl,--no-insert-timestamp -iquote "' +
        $headers + '" "' + $source + '" -o ViewProbe.dll -lgdi32 -luser32 -ladvapi32'
    $child = [Diagnostics.Process]::Start($start)
    try {
        $child.WaitForExit()
        if ($child.ExitCode -ne 0) { throw 'ViewProbe build failed.' }
    } finally { $child.Dispose() }
    $dll = Join-Path $output 'ViewProbe.dll'
    $digest = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
    Write-Host "ViewProbe.dll SHA256 $digest"
    Write-Output $digest
} finally {
    foreach ($stream in $held) { $stream.Dispose() }
}
