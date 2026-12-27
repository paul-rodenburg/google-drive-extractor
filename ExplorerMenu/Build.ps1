param(
    [Parameter(Mandatory)][string]$Destination,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.1.0',
    [string]$Certificate = $env:DRIVE_SIGN_SHA1
)
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install the Visual Studio x64 C++ build tools.' }
$vc = (Get-ChildItem (Join-Path $vs 'VC\Tools\MSVC') -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$kit = (Get-ChildItem "$sdk\Include" -Directory | Where-Object { Test-Path "$sdk\bin\$($_.Name)\x64\makeappx.exe" } | Sort-Object Name -Descending | Select-Object -First 1).Name
$stage = Join-Path $Root ("artifacts\menu-" + [guid]::NewGuid().ToString("N"))
$manifestFolder = Join-Path $stage 'package'
New-Item -ItemType Directory -Force -Path $Destination,$manifestFolder | Out-Null
$Destination = (Resolve-Path -LiteralPath $Destination).Path
$incs = @("/I$vc\include") + @('shared','um','ucrt','winrt' | ForEach-Object { "/I$sdk\Include\$kit\$_" })
$dll = Join-Path $Destination 'ExplorerMenu.dll'
$package = Join-Path $Destination 'ExplorerMenu.msix'
Push-Location -LiteralPath $stage
try {
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /std:c++17 /EHsc /O2 /MT /LD @incs "$PSScriptRoot\Menu.cpp" /link "/OUT:$dll" "/LIBPATH:$vc\lib\x64" "/LIBPATH:$sdk\Lib\$kit\um\x64" "/LIBPATH:$sdk\Lib\$kit\ucrt\x64" "/IMPLIB:$stage\Menu.lib" shlwapi.lib ole32.lib runtimeobject.lib
    if ($LASTEXITCODE) { throw 'Explorer command compilation failed.' }
    [xml]$manifest = Get-Content -Raw -LiteralPath "$PSScriptRoot\AppxManifest.xml"
    $manifest.Package.Identity.Version = "$Version.0"
    if ($Certificate) {
        if ($Certificate -notmatch '^[0-9A-Fa-f]{40}$') { throw 'Invalid signing certificate thumbprint.' }
        $manifest.Package.Identity.Publisher = (Get-Item -LiteralPath "Cert:\CurrentUser\My\$Certificate").Subject
    }
    $manifest.Save("$manifestFolder\AppxManifest.xml")
    Copy-Item -LiteralPath "$Root\DriveExtractor\Logo.png" -Destination $manifestFolder
    # External-location package. The app and COM DLL live alongside the MSIX.
    & "$sdk\bin\$kit\x64\makeappx.exe" pack /nv /o /d $manifestFolder /p $package
    if ($LASTEXITCODE) { throw 'Explorer package creation failed.' }
    if ($Certificate) {
        & "$sdk\bin\$kit\x64\signtool.exe" sign /sha1 $Certificate /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $package
        if ($LASTEXITCODE) { throw 'Explorer package signing failed.' }
    }
} finally { Pop-Location }
