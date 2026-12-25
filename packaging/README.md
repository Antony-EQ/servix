# Publicación: firma del instalador y winget

## Firma del instalador

Sin firma, Windows SmartScreen muestra "Windows protegió su PC / editor desconocido" la primera vez que alguien
descarga el instalador. Para quitar ese aviso hace falta un certificado de firma de código.

Opciones:

- **SignPath Foundation** (gratis para proyectos de código abierto): <https://signpath.org>. Firman en su servicio;
  requiere solicitarlo con el repositorio público.
- **Azure Trusted Signing** (de pago, económico): certificado gestionado por Microsoft.
- **Certificado OV/EV** de una autoridad (Sectigo, DigiCert…), en archivo `.pfx` o token.

Con un `.pfx`, la compilación ya firma sola:

- **En tu PC:** define `SERVIX_SIGN_PFX` (ruta del `.pfx`) y `SERVIX_SIGN_PASSWORD`, y ejecuta `build-release.ps1`.
- **En GitHub Actions:** crea los secretos del repositorio `SIGN_PFX_BASE64` (el `.pfx` en Base64:
  `[Convert]::ToBase64String([IO.File]::ReadAllBytes("cert.pfx"))`) y `SIGN_PFX_PASSWORD`. Las versiones que se
  publiquen a partir de ahí saldrán firmadas. Sin esos secretos todo sigue funcionando, solo que sin firma.

## winget

El instalador admite instalación silenciosa (`--install`), carpeta elegida (`--location`), actualización sobre la
instalación anterior y desinstalación silenciosa, que es lo que winget necesita.

1. Publica la versión en GitHub (etiqueta `vX.Y.Z`).
2. Genera los manifiestos: `powershell -File packaging\winget\make-manifest.ps1 -Version X.Y.Z`
3. Compruébalos: `winget validate --manifest packaging\winget\manifests\a\Antony-EQ\Servix\X.Y.Z`
   y, si quieres, `winget install --manifest ...` en una máquina de prueba.
4. Envíalos a <https://github.com/microsoft/winget-pkgs> con un pull request (a mano o con
   `wingetcreate submit <carpeta>`). Los revisan y, al aprobarse, cualquiera puede instalar con
   `winget install Antony-EQ.Servix`.

Las versiones siguientes se pueden enviar igual, o con `wingetcreate update Antony-EQ.Servix --version X.Y.Z --urls <url> --submit`.
