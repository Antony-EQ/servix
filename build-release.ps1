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

# Firma opcional (quita el aviso "editor desconocido" de Windows SmartScreen).
# Se activa si existen SERVIX_SIGN_PFX (ruta del certificado .pfx) y SERVIX_SIGN_PASSWORD.
if ($env:SERVIX_SIGN_PFX -and (Test-Path $env:SERVIX_SIGN_PFX)) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $signtool) { throw "No se encontró signtool.exe (Windows SDK)." }
    & $signtool sign /f $env:SERVIX_SIGN_PFX /p $env:SERVIX_SIGN_PASSWORD /fd sha256 /tr http://timestamp.digicert.com /td sha256 /d Servix $setup
    if ($LASTEXITCODE -ne 0) { throw "La firma falló." }
    Write-Host "Firmado con $(Split-Path $env:SERVIX_SIGN_PFX -Leaf)"
}
$mb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host "Listo: $setup ($mb MB)"
