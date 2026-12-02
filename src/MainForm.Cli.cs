using System.IO.Pipes;

namespace Servix;

/// <summary>Atiende los comandos que llegan desde la terminal (servix reload, start, stop, status).</summary>
public partial class MainForm
{
    private void StartCommandServer() => _ = Task.Run(async () =>
    {
        while (!_exiting)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(Cli.PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe);
                await using var writer = new StreamWriter(pipe) { AutoFlush = true };
                var line = await reader.ReadLineAsync();
                if (string.IsNullOrEmpty(line)) continue;

                var gate = new object();
                void Output(string m) { lock (gate) { try { writer.WriteLine(m); } catch { /* la terminal se cerró */ } } }

                var done = new TaskCompletionSource<int>();
                BeginInvoke(async () =>
                {
                    try { done.SetResult(await RunCliCommand(line.Split(Cli.Separator), Output)); }
                    catch (Exception ex) { Output(ex.Message); done.SetResult(1); }
                });
                var code = await done.Task;
                lock (gate) writer.WriteLine($"{Cli.End}{code}");
                pipe.WaitForPipeDrain();
            }
            catch
            {
                await Task.Delay(500); // otra instancia del canal o terminal cerrada: se vuelve a escuchar
            }
        }
    });

    private async Task<int> RunCliCommand(string[] args, Action<string> output)
    {
        if (CommandRunner.IsReadOnly(args))
            return await new CommandRunner(_cfg, _services, output).Execute(args);

        if (_busy)
        {
            output(L.T("Servix está ocupado con otra operación; intenta de nuevo en unos segundos."));
            return 2;
        }
        void Both(string m) { Log(m); output(m); }
        Log(L.T($"Terminal: servix {string.Join(' ', args)}"));
        int code = 0;
        await RunBusy(async () => code = await new CommandRunner(_cfg, _services, Both).Execute(args));
        RefreshCardInfo();
        return code;
    }
}
