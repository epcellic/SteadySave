using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace CtrlSSaveAssistant;

internal static class Program
{
    [STAThread]
    private static int Main(string[] arguments)
    {
        using var windowsIdentity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        string instance = $"CtrlSSaveAssistant.{windowsIdentity.User?.Value}.{process.SessionId}";

        if (arguments.Length != 0)
        {
            if (arguments is ["--show"])
                return CommandPipe.Send(instance, new Command("show"));
            if (arguments is ["--request-close", var pidText] && int.TryParse(pidText, out int pid) && pid > 0)
                return CommandPipe.Send(instance, new Command("close", pid));
            return 64;
        }

        using var instanceMutex = new Mutex(true, @"Local\" + instance, out bool firstInstance);
        if (!firstInstance)
            return CommandPipe.Send(instance, new Command("show"));

        ApplicationConfiguration.Initialize();
        try
        {
            using var form = new MainForm(SettingsStore.Load());
            using var pipe = new CommandPipe(instance, form);
            Application.Run(form);
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            MessageBox.Show("无法启动保存助手。请检查本机设置文件。\n" + exception.Message,
                "Ctrl+S 保存助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

internal sealed record Command(string Action, int Pid = 0);

internal sealed class CommandPipe : IDisposable
{
    private readonly CancellationTokenSource _stop = new();

    internal CommandPipe(string pipeName, MainForm form)
    {
        _ = Task.Run(() => ListenAsync(pipeName, form, _stop.Token));
    }

    internal static int Send(string pipeName, Command command)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(2500);
            using var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, leaveOpen: true);
            writer.WriteLine(JsonSerializer.Serialize(command));
            string? result = reader.ReadLineAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
            return int.TryParse(result, out int exitCode) ? exitCode : 3;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException
            or UnauthorizedAccessException)
        {
            return 3;
        }
    }

    private static async Task ListenAsync(string pipeName, MainForm form, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop);
                using var reader = new StreamReader(server, leaveOpen: true);
                using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                string? json = await reader.ReadLineAsync(timeout.Token);
                if (json is null || json.Length > 512)
                    continue;
                var command = JsonSerializer.Deserialize<Command>(json);
                int result = command is null ? 64 : await form.InvokeAsync(() => form.HandleCommand(command), stop);
                await writer.WriteLineAsync(result.ToString());
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                // The client connected without sending a complete command.
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
            {
                // The client disconnected or the UI was closed while handling the command.
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public void Dispose() => _stop.Cancel();
}
