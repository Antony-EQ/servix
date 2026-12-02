# Genera dist\Servix-Setup-<versión>.exe: Servix con .NET incluido, en un solo archivo.
# Ese mismo archivo es el instalador (por su nombre) y, una vez instalado, el programa.
# Uso:  powershell -File D:\Servix\build-release.ps1
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src'
$dist = Join-Path $PSScriptRoot 'dist'
$version = ([xml](Get-Content (Join-Path $src 'Servix.csproj'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$build = Join-Path $dist 'build'

dotnet publish $src -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -o $build --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falló" }

$setup = Join-Path $dist "Servix-Setup-$version.exe"
Copy-Item (Join-Path $build 'Servix.exe') $setup -Force
Remove-Item $build -Recurse -Force
$mb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host "Listo: $setup ($mb MB)"
