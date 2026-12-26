<p align="center">
  <img src="docs/logo.png" width="96" alt="Logo de Servix">
</p>

<h1 align="center">Servix</h1>

<p align="center">
  Entorno de desarrollo local para Windows: Apache, Nginx, PHP, MySQL, MariaDB, PostgreSQL, MongoDB, Node.js, Python, Ruby, Go y más,<br>
  con sitios <code>.test</code> automáticos, SSL con un clic y todo en una sola carpeta portable.
</p>

<p align="center">
  <a href="../../releases/latest"><b>⬇ Descargar el instalador</b></a> ·
  <a href="#english">English</a>
</p>

---

## Qué hace

- **Sitios automáticos.** Cada carpeta de `www` se vuelve `http://nombre.test`. El archivo `hosts` y los vhosts de Apache/Nginx se generan solos. El patrón del dominio es configurable (`{nombre}.test`, `{nombre}.dev.com`…).
- **SSL con un clic.** Servix crea su propia autoridad de certificados y la instala como confiable: tus sitios abren por `https` sin advertencias. Incluye la IP de tu red para abrirlos desde otro equipo.
- **Quick add.** Descarga e instala versiones de PHP, Apache, Nginx, MySQL, MariaDB, PostgreSQL, MongoDB, Node.js, Python, Ruby, Go, Redis, Mailpit, Composer, phpMyAdmin y Adminer desde sus sitios oficiales. También puedes **arrastrar un .zip** a la ventana.
- **Varias versiones a la vez.** Cambia la versión de PHP, Apache, MySQL, Node.js, Python, Ruby o Go desde el menú.
- **Una versión de PHP por sitio.** Clic derecho sobre un sitio → *Versión de PHP*: un proyecto antiguo con PHP 7.4 y otro con 8.4 funcionando a la vez (Apache y Nginx).
- **Menú de cada sitio** (clic derecho): abrir en el navegador, carpeta, VS Code, terminal en el proyecto, versión de PHP, Xdebug, compartir y configuración propia.
- **Xdebug con un clic.** *Menú → PHP → Xdebug*: descarga la versión que corresponde a tu PHP, la activa y prepara el `launch.json` de VS Code.
- **Sitios para Node, Vite, Next…** `miapp.test` → `localhost:3000`, con SSL y recarga en vivo (WebSocket): *www → Nuevo sitio para un puerto* o clic derecho sobre un sitio.
- **Vigilancia de servicios:** si Apache, MySQL u otro servicio se cierra solo, Servix avisa y lo vuelve a encender.
- **Modo oscuro** (o automático, como Windows).
- **Visor de registros** en vivo (Apache, PHP, MySQL, Nginx…), con filtro, "solo errores" y vaciar.
- **Crear proyectos.** PHP en blanco, WordPress (con su base de datos y `wp-config.php`), Laravel, Symfony, CodeIgniter, CakePHP, Drupal o tus propias plantillas (`etc\quickapp.conf`).
- **Proyectos desde Git.** *Crear proyecto → Desde un repositorio Git*: lo clona en `www`, instala sus dependencias (Composer y npm) y, si es Laravel, prepara el `.env` con el MySQL y el Mailpit de Servix y genera la clave.
- **Exportar e importar sitios.** Clic derecho → *Exportar sitio*: un `.zip` con los archivos, la base de datos (MySQL, MariaDB o PostgreSQL) y los ajustes del sitio en Servix (configuración propia de Apache/Nginx, puerto para el móvil, tareas programadas), sin `node_modules` ni `vendor`. En otra PC, *www → Importar sitio* (o arrastra el `.zip` a la ventana): crea la base de datos, ajusta `wp-config.php` o `.env`, cambia la dirección de WordPress en toda la base de datos (respetando los datos serializados) y reinstala las dependencias.
- **Abrir los sitios en el móvil.** Clic derecho sobre un sitio → *Abrir en el móvil*: código QR con `http://192.168.x.x:puerto` para cualquier equipo de tu Wi‑Fi (WordPress incluido, con sus enlaces corregidos).
- **Tareas programadas.** *Menú → Servix → Tareas programadas*: comandos que se ejecutan cada N minutos, con registro de su salida. Para Laravel basta con clic derecho → *Programador de Laravel*.
- **Correo de prueba.** `mail()` de PHP llega a Mailpit automáticamente.
- **Compartir un sitio en internet** con Cloudflare Tunnel (sin cuenta) o ngrok, con código QR. WordPress se corrige al vuelo para que cargue bien por el enlace público.
- **Copias automáticas de MySQL, MariaDB y PostgreSQL** cada N horas, con restauración desde el menú.
- **Procesos propios (Procfile):** `npm run dev`, colas de Laravel, etc., con arranque automático opcional.
- **Plantillas de vhost editables** para Apache y Nginx, y configuración propia por sitio.
- **Terminal** (Cmder, Windows Terminal o CMD) con todas las herramientas en el PATH, y atajo global **Ctrl + tecla a la izquierda del 1**.
- **Comandos:** `servix reload`, `servix start|stop|restart [servicio]`, `servix status`.
- **Agregar Servix al PATH de Windows**, inicio con Windows, servicios en paralelo, interfaz en **español e inglés**.
- **Se actualiza solo:** avisa cuando hay una versión nueva y la instala con un clic, sin apagar tus servicios.
- **Importar desde Laragon:** copia programas, proyectos y bases de datos de una instalación existente sin modificarla.

## Instalación

1. Descarga `Servix-Setup-x.y.z.exe` desde [Releases](../../releases/latest).
2. Ejecútalo y elige la carpeta (por defecto `C:\Servix`).
3. Deja marcado **“Descargar lo básico al abrir”**: Servix instalará Apache, PHP, MySQL, Mailpit y Composer.
4. Pulsa **Iniciar todo** y abre `http://localhost`.

El instalador no necesita .NET instalado (va incluido). Si faltan los runtimes de Visual C++ que usan Apache y PHP, los instala.

Instalación silenciosa: `Servix-Setup-x.y.z.exe --install "C:\Servix" --desktop --startmenu` (sin carpeta, usa la de la instalación anterior).
Desinstalación: desde *Configuración → Aplicaciones*, o `Servix.exe --uninstall`. Tus proyectos y bases de datos se conservan salvo que pidas borrarlos.

## Estructura de la carpeta

```
C:\Servix
├── app\        Servix.exe
├── bin\        programas: apache\, php\, mysql\, nodejs\… (una carpeta por versión)
├── www\        tus proyectos (cada carpeta es un sitio)
├── data\       bases de datos
├── etc\        configuración generada, plantillas y certificados
├── backups\    copias de MySQL
└── servix.json preferencias
```

Toda la carpeta es portable: puedes moverla a otro disco o equipo.

## Comandos de terminal

```
servix reload              recarga los sitios (reinicia Apache/Nginx si están encendidos)
servix reload apache       reinicia Apache
servix start [servicio]    enciende un servicio o todos (all)
servix stop [servicio]     apaga un servicio o todos
servix status              estado de los servicios y los sitios
```

Servicios: `apache`, `mysql`, `mailpit`, `nginx`, `redis`, `memcached`, `mariadb`, `postgres`, `mongo`.

## Compilar desde el código

Requisitos: Windows 10/11 y el [SDK de .NET 10](https://dotnet.microsoft.com/download).

```powershell
# Ejecutar en modo desarrollo
dotnet run --project src

# Generar el instalador (dist\Servix-Setup-x.y.z.exe, con .NET incluido)
powershell -File build-release.ps1
```

```powershell
# Pruebas automáticas
dotnet test --project tests/Servix.Tests
```

Las versiones publicadas se compilan en GitHub Actions (`.github/workflows/build.yml`) al subir una etiqueta `vX.Y.Z`: pasa las pruebas, genera el instalador y lo publica; las notas salen de `docs/releases/vX.Y.Z.md`. Firma y winget: ver [packaging/README.md](packaging/README.md).

El mismo ejecutable es el instalador cuando su nombre empieza por `Servix-Setup`, y el programa una vez instalado.

## Aviso

Servix es un proyecto independiente y **no está afiliado** a Laragon ni a ninguno de los programas que descarga. Cada programa que se instala desde Quick add (Apache, PHP, MySQL, etc.) se obtiene de su sitio oficial y se rige por su propia licencia.

## Licencia

[MIT](LICENSE) © Antony-EQ

---

<a id="english"></a>
## English

**Servix** is a local development environment for Windows: Apache, Nginx, PHP, MySQL, MariaDB, PostgreSQL, MongoDB, Node.js, Python, Ruby, Go and more, with automatic `.test` sites, one-click SSL, a PHP version per site, Node/Vite sites on `.test`, service watchdog, dark mode, one-click Xdebug, a live log viewer, projects from Git, site export/import (files + database), scheduled tasks, opening sites on your phone (QR), a version installer (Quick add), project templates, Mailpit, site sharing (Cloudflare Tunnel/ngrok), MySQL/MariaDB/PostgreSQL backups, a Procfile, CLI commands (`servix reload`, `servix status`…) and an English/Spanish interface. Everything lives in one portable folder.

**Install:** download `Servix-Setup-x.y.z.exe` from [Releases](../../releases/latest), run it, keep *“Download the basics on first launch”* checked, then click **Start all**. No .NET installation required.

**Build:** .NET 10 SDK, then `dotnet run --project src` or `powershell -File build-release.ps1`.

Servix is an independent project, not affiliated with Laragon. Programs downloaded through Quick add come from their official sites under their own licenses. Licensed under [MIT](LICENSE).
