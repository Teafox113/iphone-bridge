$ErrorActionPreference = 'Stop'

$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$dotnetExe = Join-Path $projectRoot '.dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnetExe)) { $dotnetExe = 'dotnet' }
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.dotnet\cli-home'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

$appProject = Join-Path $projectRoot 'IPhoneBridge.Windows\IPhoneBridge.Windows.csproj'
$setupProject = Join-Path $PSScriptRoot 'IPhoneBridge.Setup\IPhoneBridge.Setup.csproj'
$version = ([xml](Get-Content -LiteralPath $setupProject -Raw -Encoding UTF8)).Project.PropertyGroup[0].Version
$workRoot = Join-Path $projectRoot '.installer-work'
$stage = Join-Path $workRoot 'artifacts'
$releaseDirectory = Join-Path $projectRoot 'release'
$noticeOutputPath = Join-Path $workRoot 'THIRD-PARTY-NOTICES.txt'
$portableName = 'IPhoneBridge-Portable-x64.zip'
$fullName = 'IPhoneBridge-Setup-x64.exe'
$lightName = 'IPhoneBridge-Setup-x64-Light.exe'
New-Item -ItemType Directory -Force -Path $workRoot, $stage, $releaseDirectory | Out-Null

function Write-BridgeNotices {
    # Read the exact versions and package cache locations used by the full publish.
    # The light publish can replace project.assets.json and may omit runtime packs.
    $assetsPath = Join-Path $projectRoot 'IPhoneBridge.Windows\obj\project.assets.json'
    $assets = Get-Content -LiteralPath $assetsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $packages = @{}
    foreach ($library in $assets.libraries.PSObject.Properties) {
        if ($library.Name -match '^(QRCoder|System.Drawing.Common|Microsoft.Win32.SystemEvents)/(.+)$') {
            $packages[$Matches[1]] = $Matches[2]
        }
    }
    foreach ($tfm in $assets.project.frameworks.PSObject.Properties) {
        foreach ($pack in $tfm.Value.downloadDependencies) {
            if ($pack.name -match '^Microsoft\.(AspNetCore|NETCore|WindowsDesktop)\.App\.Runtime\.win-x64$') {
                $packages[$pack.name] = $pack.version.TrimStart('[').Split(',')[0].Trim()
            }
        }
    }
    foreach ($required in 'QRCoder','Microsoft.AspNetCore.App.Runtime.win-x64','Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64') {
        if (-not $packages.ContainsKey($required)) { throw "Missing restored package information for $required." }
    }

    $sections = [System.Collections.Generic.List[string]]::new()
    foreach ($name in ($packages.Keys | Sort-Object)) {
        $packageVersion = $packages[$name]
        $directory = $null
        foreach ($root in $assets.packageFolders.PSObject.Properties.Name) {
            $candidate = Join-Path (Join-Path $root $name.ToLowerInvariant()) $packageVersion
            if (Test-Path -LiteralPath $candidate -PathType Container) { $directory = $candidate; break }
        }
        if (-not $directory) { throw "Could not locate $name $packageVersion." }
        $files = Get-ChildItem -LiteralPath $directory -File |
            Where-Object { $_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES)' } | Sort-Object Name
        if (-not $files) { throw "Could not locate notices for $name $packageVersion." }
        foreach ($file in $files) {
            $sections.Add("===== $name $packageVersion / $($file.Name) =====")
            $sections.Add([System.IO.File]::ReadAllText($file.FullName))
            $sections.Add('')
        }
    }
    [System.IO.File]::WriteAllText($noticeOutputPath, ($sections -join [Environment]::NewLine), [System.Text.Encoding]::UTF8)
}

function Publish-BridgeVariant {
    param([ValidateSet('full', 'light')] [string] $Variant, [string] $InstallerName)

    $selfContained = ($Variant -eq 'full').ToString().ToLowerInvariant()
    $appDirectory = Join-Path $workRoot "app-$Variant"
    $setupDirectory = Join-Path $workRoot "setup-$Variant"
    $payload = Join-Path $appDirectory 'IPhoneBridge.Windows.exe'
    & $dotnetExe publish $appProject -c Release -r win-x64 "-p:Version=$version" `
        "-p:SelfContained=$selfContained" "-p:EnableCompressionInSingleFile=$selfContained" `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None -p:DebugSymbols=false -o $appDirectory
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $payload -PathType Leaf)) {
        throw "Failed to publish $Variant application."
    }
    if ($Variant -eq 'full') { Write-BridgeNotices }

    # Both installers use the .NET Framework that ships with Windows.
    # Force a fresh compile so the light payload can never reuse the full one.
    & $dotnetExe build $setupProject -c Release --no-incremental `
        "-p:Variant=$Variant" "-p:AppPayloadPath=$payload" "-p:AppNoticesPath=$noticeOutputPath" `
        -o $setupDirectory
    $bootstrapper = Join-Path $setupDirectory 'IPhoneBridge.Setup.exe'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $bootstrapper -PathType Leaf)) {
        throw "Failed to build $Variant installer."
    }
    Copy-Item -LiteralPath $bootstrapper -Destination (Join-Path $stage $InstallerName) -Force
}

Publish-BridgeVariant -Variant 'full' -InstallerName $fullName
Publish-BridgeVariant -Variant 'light' -InstallerName $lightName

$portableFiles = @(
    (Join-Path $workRoot 'app-full\IPhoneBridge.Windows.exe'),
    (Join-Path $projectRoot 'LICENSE'),
    $noticeOutputPath,
    (Join-Path $PSScriptRoot 'README-Portable.txt')
)
Compress-Archive -LiteralPath $portableFiles -DestinationPath (Join-Path $stage $portableName) -Force

# Only update release/ once all three outputs have built successfully.
foreach ($name in $fullName, $lightName, $portableName) {
    $artifact = Copy-Item -LiteralPath (Join-Path $stage $name) -Destination $releaseDirectory -Force -PassThru
    Write-Output ("v{0}  {1}  {2:N2} MiB" -f $version, $artifact.FullName, ($artifact.Length / 1MB))
}

$checksums = foreach ($name in $fullName, $lightName, $portableName) {
    $digest = Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $releaseDirectory $name)
    '{0}  {1}' -f $digest.Hash.ToLowerInvariant(), $name
}
$checksums | Set-Content -Encoding Ascii -LiteralPath (Join-Path $releaseDirectory 'SHA256SUMS.txt')
