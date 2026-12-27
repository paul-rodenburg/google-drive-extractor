param(
    [ValidatePattern('^\d+\.\d+(\.\d+)?$')]
    [string]$Version,
    [switch]$SkipInstaller,
    [switch]$ExplorerMenu
)
$ErrorActionPreference = 'Stop'
$Root = $PSScriptRoot
$Project = Join-Path $Root 'DriveExtractor\DriveExtractor.csproj'
$Artifacts = Join-Path $Root 'artifacts'
$Publish = Join-Path $Artifacts 'DriveExtractor'
$Releases = Join-Path $Root 'releases'
$Stage = Join-Path $Artifacts ("vpk-" + [guid]::NewGuid().ToString('N'))
if (!(Test-Path -LiteralPath $Project)) { throw "Project not found: $Project" }

# Each level-two version heading starts a new GitHub release. Velopack uses three numbers.
function Get-PackageVersion([string]$Number) {
    if ($Number.Split('.').Length -eq 2) { return "$Number.0" }
    return $Number
}
$History = Get-Content -LiteralPath (Join-Path $Root 'versions.md') -Raw -Encoding UTF8
$Headings = [regex]::Matches($History, '(?m)^##[ \t]+(\d+\.\d+(?:\.\d+)?)[ \t]*\r?$')
if (!$Headings.Count) { throw 'Add a version heading such as ## 1.0 to versions.md.' }
if (!$Version) { $Version = $Headings[0].Groups[1].Value }
$Version = Get-PackageVersion $Version
$Release = Join-Path $Releases $Version
$Entries = @{}
for ($i = 0; $i -lt $Headings.Count; $i++) {
    $Key = Get-PackageVersion $Headings[$i].Groups[1].Value
    if ($Entries.ContainsKey($Key)) { throw "Duplicate release notes for $Key in versions.md." }
    $Start = $Headings[$i].Index + $Headings[$i].Length
    $End = if ($i + 1 -lt $Headings.Count) { $Headings[$i + 1].Index } else { $History.Length }
    $Entries[$Key] = $History.Substring($Start, $End - $Start).Trim()
}
if (!$Entries[$Version]) { throw "Missing release notes for $Version in versions.md." }
$NotesName = "DriveExtractor-$Version-notes.md"
$Notes = Join-Path $Stage $NotesName
foreach ($Directory in @($Artifacts, $Publish, $Releases, $Release)) {
    if ((Test-Path -LiteralPath $Directory) -and
        ((Get-Item -LiteralPath $Directory).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing to build in a linked directory: $Directory"
    }
}

Push-Location -LiteralPath $Root
try {
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw 'Velopack tool restore failed.' }

    if (Test-Path -LiteralPath $Publish) { Remove-Item -LiteralPath $Publish -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $Publish, $Releases, $Stage | Out-Null
    [IO.File]::WriteAllText($Notes, $Entries[$Version], [Text.UTF8Encoding]::new($false))
    dotnet publish $Project -c Release -r win-x64 --self-contained true -o $Publish '-p:Platform=x64' '-p:PublishSingleFile=false' '-p:PublishTrimmed=false' "-p:Version=$Version"
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    if ($ExplorerMenu -or $env:DRIVE_SIGN_SHA1) {
        & (Join-Path $Root 'ExplorerMenu\Build.ps1') -Destination $Publish -Version $Version
    }
    $RequiredFiles = @(
        'DriveExtractor.exe', 'DriveExtractor.dll', 'DriveExtractor.Core.dll', 'DriveExtractor.runtimeconfig.json',
        'coreclr.dll', 'Microsoft.ui.xaml.dll', 'Microsoft.WindowsAppRuntime.dll', 'Velopack.dll',
        'DriveExtractor.pri', 'App.xbf', 'MainWindow.xbf', 'DriveExtractor.ico', 'Logo.png', 'Combine.svg',
        'versions.md', 'Markdig.dll', 'Google.Apis.Auth.dll', 'Languages.tsv'
    )
    foreach ($File in $RequiredFiles) {
        if (!(Test-Path -LiteralPath (Join-Path $Publish $File) -PathType Leaf)) {
            throw "$File missing from self-contained publish output."
        }
    }

    # Keep the application ID and channel stable across releases.
    $PackOptions = @(
        '--packId', 'DriveExtractor', '--packVersion', $Version, '--packDir', $Publish,
        '--packTitle', 'Google Drive Extractor', '--mainExe', 'DriveExtractor.exe',
        '--icon', (Join-Path $Publish 'DriveExtractor.ico'), '--runtime', 'win-x64',
        '--channel', 'win', '--outputDir', $Stage, '--releaseNotes', $Notes
    )
    if ($SkipInstaller) { $PackOptions += '--noInst' }
    if ($env:DRIVE_SIGN_SHA1) {
        if ($env:DRIVE_SIGN_SHA1 -notmatch '^[0-9A-Fa-f]{40}$') { throw 'Expected a signing certificate thumbprint.' }
        $PackOptions += @('--signParams', "/sha1 $env:DRIVE_SIGN_SHA1 /fd SHA256 /tr http://timestamp.digicert.com /td SHA256")
    }
    dotnet tool run vpk -- pack @PackOptions
    if ($LASTEXITCODE -ne 0) { throw 'Velopack packaging failed.' }

    $Feed = Join-Path $Stage 'releases.win.json'
    $Package = "DriveExtractor-$Version-full.nupkg"
    $Assets = [ordered]@{
        'DriveExtractor-win-Portable.zip' = "DriveExtractor-$Version-Portable-x64.zip"
    }
    if (!$SkipInstaller) {
        $Assets['DriveExtractor-win-Setup.exe'] = "DriveExtractor-$Version-Setup-x64.exe"
        $Assets[$Package] = $Package
        $Assets[$NotesName] = $NotesName
        $Assets['releases.win.json'] = 'releases.win.json'
    }
    foreach ($Asset in $Assets.Keys) {
        if ((Get-Item -LiteralPath (Join-Path $Stage $Asset)).Length -eq 0) { throw "Empty package: $Asset" }
    }
    $Entry = (Get-Content -Raw -LiteralPath $Feed | ConvertFrom-Json).Assets |
        Where-Object { $_.FileName -eq $Package -and $_.Version -eq $Version }
    if (!$Entry -or $Entry.SHA256 -ne (Get-FileHash -LiteralPath (Join-Path $Stage $Package)).Hash) {
        throw 'Update feed does not match the generated package.'
    }
    if (!$Entry.NotesMarkdown -or $Entry.NotesMarkdown.Trim().Replace("`r", '') -cne $Entries[$Version].Replace("`r", '')) {
        throw 'Update feed is missing the selected Markdown release notes.'
    }

    # Keep the previous output available until the replacement packages have passed validation.
    if (Test-Path -LiteralPath $Release) {
        $ExistingRelease = Get-Item -LiteralPath $Release -Force
        $ExpectedPath = [IO.Path]::GetFullPath($Release)
        if (!$ExistingRelease.PSIsContainer -or $ExistingRelease.FullName -ne $ExpectedPath -or
            ($ExistingRelease.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ((Get-Item -LiteralPath $Releases -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing to clear an unexpected release directory: $Release"
        }
        Remove-Item -LiteralPath $ExpectedPath -Force -Recurse
    }
    New-Item -ItemType Directory -Path $Release | Out-Null

    foreach ($Asset in $Assets.Keys) {
        $Destination = Join-Path $Release $Assets[$Asset]
        Move-Item -LiteralPath (Join-Path $Stage $Asset) -Destination $Destination -Force
        Write-Host "Release asset: $Destination"
    }
    Remove-Item -LiteralPath $Stage -Force -Recurse
}
finally {
    Pop-Location
}
