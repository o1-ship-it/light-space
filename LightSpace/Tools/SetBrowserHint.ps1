# Stores only a suggested loopback HTTP port, never a grant or a proxy URL.
# Optional local homepage for clients that cannot propose a browser by name.
param(
    [Parameter(Mandatory)][string]$Directory,
    [ValidateSet('edge','chrome')][string]$Browser,
    [string]$Homepage
)
$ErrorActionPreference='Stop'
$folder=(Resolve-Path -LiteralPath $Directory).Path
$manager=Join-Path $folder ((-join [char[]](0x8F7B,0x5883))+'.exe')
if(!(Test-Path -LiteralPath $manager -PathType Leaf)){throw 'Missing LightSpace manager'}
if($env:NO_PROXY){throw 'Exclusions configured. No local hint created.'}
if($env:HTTPS_PROXY -cnotmatch '^http://127\.0\.0\.1:([1-9][0-9]{0,4})/?$'){throw 'No explicit local HTTP proxy in this environment'}
$port=[int]$Matches[1]
if($port -gt 65535){throw 'Invalid port'}
$found=[Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners() |
    Where-Object { $_.Port -eq $port -and $_.Address -in @([Net.IPAddress]::Loopback,[Net.IPAddress]::Any) }
if(!$found){throw 'Configured local proxy is not listening'}
$content=@()
if ($Browser -or $Homepage) {
    if(!$Browser -or $Homepage -cnotmatch '^https://[a-z0-9.-]{1,80}/?$' -or
        ([uri]$Homepage).HostNameType -ne 'Dns' -or ([uri]$Homepage).IsLoopback){throw 'Use a public HTTPS homepage and a browser'}
    $content+=@($Browser.ToLowerInvariant(),([uri]$Homepage).AbsoluteUri)
}
$content+=[string]$port
$dest=Join-Path $folder 'browser.local.txt'
$tmp=Join-Path $folder ([guid]::NewGuid().ToString('N')+'.tmp')
[IO.File]::WriteAllLines($tmp,[string[]]$content,[Text.UTF8Encoding]::new($false))
if(Test-Path -LiteralPath $dest){
    if((Get-Item -LiteralPath $dest -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Refusing linked file'}
    [IO.File]::Replace($tmp,$dest,($tmp+'.bak'))
    [IO.File]::Delete($tmp+'.bak')
}else{[IO.File]::Move($tmp,$dest)}
Write-Output 'Saved a suggestion only. No network access or consent granted.'
