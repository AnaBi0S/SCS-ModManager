# Собирает программу. Менеджер, запущенный из dist или dist-portable, перед этим надо закрыть.
#   dist           нужен установленный .NET 10 Desktop Runtime
#   dist-portable  свой .NET лежит в папке runtime, на чужом компьютере ничего ставить не надо
#   release        установщик, если найден Inno Setup
$ErrorActionPreference = 'Stop'
$dotnet = Join-Path $env:ProgramFiles 'dotnet'
$dist = Join-Path $PSScriptRoot 'dist'
$portable = Join-Path $PSScriptRoot 'dist-portable'
$release = Join-Path $PSScriptRoot 'release'
if (Get-Process ScsModManager -ErrorAction SilentlyContinue | Where-Object { -not $_.Path -or (Split-Path $_.Path) -in $dist, $portable }) { throw 'Close SCS Mod Manager first' }

# Старые файлы убираем, иначе в сборку попадёт лишнее от прошлых версий
foreach ($dir in $dist, $portable) { if (Test-Path $dir) { Remove-Item $dir -Recurse -Force } }
& "$dotnet\dotnet.exe" publish (Join-Path $PSScriptRoot 'src\ScsModManager.App') -c Release -o $dist -v q
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
$license = Join-Path $PSScriptRoot 'LICENSE'
if (Test-Path $license) { Copy-Item $license (Join-Path $dist 'LICENSE.txt') }

[void](New-Item -ItemType Directory $portable)
Copy-Item "$dist\*" $portable -Recurse
$version = (Get-ChildItem "$dotnet\shared\Microsoft.WindowsDesktop.App" -Directory | Where-Object Name -Like '10.*' | Sort-Object { [version]$_.Name } | Select-Object -Last 1).Name
foreach ($part in 'host\fxr', 'shared\Microsoft.NETCore.App', 'shared\Microsoft.WindowsDesktop.App') {
    $to = Join-Path $portable "runtime\$part"
    [void](New-Item -ItemType Directory -Force $to)
    Copy-Item "$dotnet\$part\$version" $to -Recurse
}
Copy-Item "$dotnet\LICENSE.txt", "$dotnet\ThirdPartyNotices.txt" "$portable\runtime"
"dist and dist-portable are ready, .NET $version"

$iscc = 'Programs\Inno Setup 7', 'Programs\Inno Setup 6' | ForEach-Object { Join-Path $env:LOCALAPPDATA "$_\ISCC.exe" }
$iscc += "$env:ProgramFiles\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
$iscc = $iscc | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { 'Inno Setup not found, the installer was not built'; return }
$app = ([xml](Get-Content (Join-Path $PSScriptRoot 'Directory.Build.props'))).Project.PropertyGroup.Version
& $iscc /Qp "/DAppVersion=$app" (Join-Path $PSScriptRoot 'installer\setup.iss')
if ($LASTEXITCODE -ne 0) { throw 'installer failed' }
"Installer: " + (Join-Path $release "SCS-Mod-Manager-Setup-$app.exe")