<#
Builds the installer and its checksum file into artifacts/release.
Inno Setup is downloaded into artifacts/tools; nothing gets installed on this computer.
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot
$innoVersion = '6.7.3'
$innoHash = 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4'

[xml]$props = Get-Content "$root\Directory.Build.props"
$version = $props.Project.PropertyGroup.Version

# Start clean, so files of an earlier build cannot end up in the installer.
foreach ($folder in "$root\artifacts\app", "$root\artifacts\release") {
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
}

dotnet publish "$root\src\FileCaddie.App" -c Release -o "$root\artifacts\app"
if ($LASTEXITCODE) { throw 'Publishing failed.' }
Copy-Item "$root\LICENSE" "$root\artifacts\app\LICENSE.txt"

$inno = "$root\artifacts\tools\innosetup-$innoVersion"
if (-not (Test-Path "$inno\tools\ISCC.exe")) {
    New-Item -ItemType Directory "$root\artifacts\tools" -Force | Out-Null
    $package = "$inno.zip"
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/tools.innosetup/$innoVersion/tools.innosetup.$innoVersion.nupkg" -OutFile $package -UseBasicParsing
    if ((Get-FileHash $package -Algorithm SHA256).Hash -ne $innoHash) { throw 'The Inno Setup package has an unexpected checksum.' }
    Expand-Archive $package $inno -Force
}

& "$inno\tools\ISCC.exe" /Qp "/DAppVersion=$version" "$PSScriptRoot\FileCaddie.iss"
if ($LASTEXITCODE) { throw 'Building the installer failed.' }

$setup = Get-Item "$root\artifacts\release\FileCaddie-$version-setup.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
[System.IO.File]::WriteAllText("$root\artifacts\release\SHA256SUMS.txt", "$hash  $($setup.Name)`n")
Write-Host "$($setup.FullName) ($([math]::Round($setup.Length / 1MB)) MB)"
