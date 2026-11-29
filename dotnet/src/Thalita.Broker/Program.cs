using System.Runtime.InteropServices;
using Thalita.Core;

namespace Thalita.Broker;

internal static class Program
{
    private const uint MessageBoxIconError = 0x00000010;
    private const uint MessageBoxSetForeground = 0x00010000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int ShowStartupError(IntPtr owner, string text, string caption, uint type);

    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        try
        {
            NativeDllSearchPolicy.ApplyOrThrow();
            await BrokerDispatcher.RunAsync(args);
            return 0;
        }
        catch (Exception ex)
        {
            // Broker is a GUI-subsystem process so users never see or close an
            // unattended console window. If startup fails, show the cause and
            // make it explicit that no requested operation was sent.
            string message =
                "O My Tali não conseguiu abrir o canal seguro do Broker. Nenhuma operação foi enviada.\n\n" +
                $"{ex.GetType().Name}: {ex.Message}\n\n" +
                "Feche esta mensagem, mantenha o My Tali aberto e tente novamente. Se persistir, exporte o histórico para diagnóstico.";
            try { ShowStartupError(IntPtr.Zero, message, "My Tali — inicialização do Broker", MessageBoxIconError | MessageBoxSetForeground); }
            catch { /* Keep the process exit code useful even if Windows cannot show a dialog. */ }
            return 1;
        }
    }
}
