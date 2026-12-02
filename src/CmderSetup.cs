namespace Servix;

/// <summary>
/// Ajusta el Cmder de bin\cmder para Servix. El Cmder que viene de Laragon trae config\profile.d\laragon.cmd,
/// que llama a etc\cmder\laragon.cmd (un archivo de Laragon que aquí no existe) y muestra
/// "El sistema no puede encontrar la ruta especificada" al abrir cada terminal.
/// Se reemplaza por servix.cmd, que hace lo útil de aquel: usar el Git de bin\git y tus comandos propios.
/// </summary>
public static class CmderSetup
{
    public static string UserCmd => Path.Combine(Paths.Etc, "cmder", "user.cmd");

    public static void Ensure(Config c, Action<string>? log = null)
    {
        try
        {
            var profileD = Path.Combine(c.BinRoot, "cmder", "config", "profile.d");
            if (!Directory.Exists(profileD)) return;

            var laragon = Path.Combine(profileD, "laragon.cmd");
            if (File.Exists(laragon))
            {
                var backup = laragon + ".bak"; // .bak: Cmder ya no lo ejecuta
                if (File.Exists(backup)) File.Delete(backup);
                File.Move(laragon, backup);
                log?.Invoke(L.T("Terminal: se desactivó el script de Laragon de Cmder (causaba \"no se puede encontrar la ruta\")."));
            }

            var servix = Path.Combine(profileD, "servix.cmd");
            const string script = """
                @echo off
                :: Generado por Servix: se ejecuta al abrir la terminal (Cmder).
                :: Usa el Git de Servix (bin\git) para el prompt y los comandos de git.
                if exist "%CMDER_ROOT%\..\git\cmd\git.exe" set "GIT_INSTALL_ROOT=%CMDER_ROOT%\..\git"
                :: Tus propios comandos de inicio van en etc\cmder\user.cmd (carpeta de Servix).
                if exist "%CMDER_ROOT%\..\..\etc\cmder\user.cmd" call "%CMDER_ROOT%\..\..\etc\cmder\user.cmd"
                exit /b 0

                """;
            var content = script.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
            if (!File.Exists(servix) || File.ReadAllText(servix) != content) File.WriteAllText(servix, content);

            if (!File.Exists(UserCmd))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(UserCmd)!);
                File.WriteAllText(UserCmd, L.En
                    ? ":: Your own commands when the Servix terminal opens (Cmder).\r\n:: Examples:\r\n::   set APP_ENV=local\r\n::   alias art=php artisan $*\r\n"
                    : ":: Tus propios comandos al abrir la terminal de Servix (Cmder).\r\n:: Ejemplos:\r\n::   set APP_ENV=local\r\n::   alias art=php artisan $*\r\n");
            }
        }
        catch (Exception ex)
        {
            log?.Invoke(L.T("Terminal: no se pudo ajustar Cmder: ") + ex.Message);
        }
    }
}
