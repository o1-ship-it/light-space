# Optional experiment. Run separately after account tests, never during provisioning.
# Reuses Build.ps1's exact sources, graphics references and compiler settings.
$ErrorActionPreference = 'Stop'
$sourceRoot = Split-Path -Parent $PSScriptRoot
$testFile = Join-Path $PSScriptRoot 'PrivateGraphics.cs'
$parentFolder = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $sourceRoot) 'bin'))
$uniqueName = 'LightSpace-PrivateGraphics-' + [Guid]::NewGuid().ToString('N')
$stageFolder = Join-Path $parentFolder $uniqueName
New-Item -ItemType Directory -Path $stageFolder -ErrorAction Stop | Out-Null
try {
    . (Join-Path $sourceRoot 'Build.ps1') -CheckBuild -OutputDirectory $stageFolder
    if ($OutputDirectory -ne $stageFolder) { throw 'Unexpected test output directory' }
    $probeInputs = @($common | Where-Object { [IO.Path]::GetFileName($_) -ne 'AgentService.cs' }) + $testFile
    $probeFlags = @('/define:PRIVATE_GRAPHICS_TEST','/nowarn:0649') + $graphics
    Build-LightSpaceTarget 'LightSpace.Agent.exe' 'LightSpace.AgentProgram' $probeInputs (@('/target:winexe') + $probeFlags)
    Build-LightSpaceTarget 'PrivateGraphics.exe' 'LightSpace.AgentService' $probeInputs $probeFlags
    & (Join-Path $stageFolder 'PrivateGraphics.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Isolated rendering probe inconclusive' }
} finally {
    $created = Get-Item -LiteralPath $stageFolder -Force
    if ($created.FullName -ne (Join-Path $parentFolder $uniqueName) -or
        ($created.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected probe directory' }
    # This fresh, single-use build may include the two local runtime kits.
    # Never descend into a folder, follow links or erase unexpected data.
    foreach ($file in Get-ChildItem -LiteralPath $stageFolder -File) {
        if ($file.Extension -ne '.exe' -and $file.Name -notin @('LightSpace.Lab.zip','LightSpace.Native.zip')) {
            throw 'Unexpected probe output'
        }
        if ($file.DirectoryName -ne $created.FullName -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected probe output'
        }
        for ($attempt = 0; $attempt -lt 15; $attempt++) {
            try { [IO.File]::Delete($file.FullName); break }
            catch [IO.IOException] { if ($attempt -eq 14) { throw }; Start-Sleep -Milliseconds 150 }
        }
    }
    [IO.Directory]::Delete($stageFolder,$false)
}
