# Genera los manifiestos de winget de una versión ya publicada en GitHub Releases.
# Uso:  powershell -File packaging\winget\make-manifest.ps1 [-Version 0.5.0]
# Resultado: packaging\winget\manifests\a\Antony-EQ\Servix\<versión>\ (listo para wingetcreate o un PR a microsoft/winget-pkgs).
param([string]$Version)
$ErrorActionPreference = 'Stop'
$repo = 'Antony-EQ/servix'
$id = 'Antony-EQ.Servix'
$api = if ($Version) { "https://api.github.com/repos/$repo/releases/tags/v$Version" } else { "https://api.github.com/repos/$repo/releases/latest" }
$rel = Invoke-RestMethod $api -Headers @{ 'User-Agent' = 'servix-packaging' }
$Version = $rel.tag_name.TrimStart('v')
$asset = $rel.assets | Where-Object { $_.name -like 'Servix-Setup-*.exe' } | Select-Object -First 1
if (-not $asset) { throw "La versión $Version no tiene instalador." }
$sha = if ($asset.digest -like 'sha256:*') { $asset.digest.Substring(7).ToUpper() } else {
    $tmp = Join-Path $env:TEMP $asset.name
    Invoke-WebRequest $asset.browser_download_url -OutFile $tmp
    (Get-FileHash $tmp -Algorithm SHA256).Hash
}
$date = ([datetime]$rel.published_at).ToString('yyyy-MM-dd')
$out = Join-Path $PSScriptRoot "manifests\a\Antony-EQ\Servix\$Version"
New-Item -ItemType Directory -Force $out | Out-Null
$schema = '1.9.0'

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: $schema
"@ | Set-Content -Encoding utf8 (Join-Path $out "$id.yaml")

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
InstallerType: exe
Scope: user
InstallModes:
  - silent
  - silentWithProgress
# Instala Servix con Apache, PHP, MySQL y Mailpit (los descarga) y un acceso en el menú Inicio.
# Una actualización reutiliza la carpeta de la instalación anterior.
InstallerSwitches:
  Silent: --install --startmenu --essentials
  SilentWithProgress: --install --startmenu --essentials
  InstallLocation: --location "<INSTALLPATH>"
UpgradeBehavior: install
ReleaseDate: $date
Dependencies:
  PackageDependencies:
    - PackageIdentifier: Microsoft.VCRedist.2015+.x64
AppsAndFeaturesEntries:
  - DisplayName: Servix
    Publisher: Servix
Installers:
  - Architecture: x64
    InstallerUrl: $($asset.browser_download_url)
    InstallerSha256: $sha
ManifestType: installer
ManifestVersion: $schema
"@ | Set-Content -Encoding utf8 (Join-Path $out "$id.installer.yaml")

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: en-US
Publisher: Antony-EQ
PublisherUrl: https://github.com/Antony-EQ
PackageName: Servix
PackageUrl: https://github.com/$repo
License: MIT
LicenseUrl: https://github.com/$repo/blob/main/LICENSE
ShortDescription: Local development environment for Windows (Apache, Nginx, PHP, MySQL, Node, SSL and .test domains).
Description: Servix sets up a complete local web development environment on Windows. Every folder in www becomes a .test site with optional HTTPS, and you get one-click PHP versions, MySQL/MariaDB/PostgreSQL, Mailpit, Node/Vite sites, Xdebug, scheduled tasks, sharing over the internet and opening sites on your phone.
Tags:
  - apache
  - php
  - mysql
  - nginx
  - development
  - localhost
  - laravel
  - wordpress
ReleaseNotesUrl: https://github.com/$repo/releases/tag/v$Version
ManifestType: defaultLocale
ManifestVersion: $schema
"@ | Set-Content -Encoding utf8 (Join-Path $out "$id.locale.en-US.yaml")

@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.locale.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: es-ES
Publisher: Antony-EQ
PackageName: Servix
ShortDescription: Entorno de desarrollo local para Windows (Apache, Nginx, PHP, MySQL, Node, SSL y dominios .test).
Description: Servix prepara un entorno de desarrollo web completo en Windows. Cada carpeta de www es un sitio .test con HTTPS opcional, y tienes versiones de PHP con un clic, MySQL/MariaDB/PostgreSQL, Mailpit, sitios de Node/Vite, Xdebug, tareas programadas, compartir en internet y abrir los sitios en el móvil.
ManifestType: locale
ManifestVersion: $schema
"@ | Set-Content -Encoding utf8 (Join-Path $out "$id.locale.es-ES.yaml")

Write-Host "Manifiestos de $id $Version en $out"
Write-Host "Validar:  winget validate --manifest `"$out`""
Write-Host "Probar:   winget install --manifest `"$out`""
