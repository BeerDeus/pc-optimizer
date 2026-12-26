using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Cleaning;

/// <summary>Lance les seuls outils prévus, par chemin absolu dans System32 et avec des arguments codés en dur.</summary>
/// <param name="scratchCleaner">Supprime le dossier de travail protégé donné à l'outil.</param>
public sealed class WindowsSystemCommands(ScratchFolderCleaner scratchCleaner) : ISystemCommandRunner
{
    private static readonly TimeSpan OutputTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Variables qui feraient charger du code étranger par un outil lancé en administrateur.</summary>
    private static readonly string[] UnsafePrefixes = ["COR_", "CORECLR_", "COMPLUS_", "DOTNET_", "__COMPAT_LAYER"];

    public async Task<int> RunAsync(SystemCommand command, Action<string>? onLine, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var scratch = ProtectedScratchFolder.Create(Path.Combine(WindowsDirectory, "Temp"), scratchCleaner);
        using var process = Start(command, scratch.Path);
        var output = ReadLinesAsync(process.StandardOutput, onLine);
        var errors = ReadLinesAsync(process.StandardError, null);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Seul l'outil est arrêté : le service de maintenance de Windows termine sa transaction de lui-même.
            Stop(process);
            throw;
        }

        try
        {
            // Un processus enfant peut garder la sortie ouverte : le code de retour suffit alors.
            await Task.WhenAll(output, errors).WaitAsync(OutputTimeout, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or IOException or ObjectDisposedException)
        {
            // Sortie incomplète : elle est analysée de façon tolérante, l'action elle-même est terminée.
        }

        return process.ExitCode;
    }

    /// <summary>Lu par l'API et non par %SystemRoot%, que l'utilisateur peut redéfinir pour ses processus élevés.</summary>
    private static string WindowsDirectory => Path.GetDirectoryName(Environment.SystemDirectory)!;

    internal static ProcessStartInfo Describe(SystemCommand command, string scratch)
    {
        var (tool, arguments) = command switch
        {
            SystemCommand.HibernationOn => ("powercfg.exe", new[] { "/hibernate", "on" }),
            SystemCommand.HibernationOff => ("powercfg.exe", ["/hibernate", "off"]),
            SystemCommand.AnalyzeComponentStore => ("dism.exe", ["/English", "/Online", "/Cleanup-Image", "/AnalyzeComponentStore", "/ScratchDir:" + scratch]),
            SystemCommand.CleanComponentStore => ("dism.exe", ["/Online", "/Cleanup-Image", "/StartComponentCleanup", "/ScratchDir:" + scratch]),
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        };

        var system = Environment.SystemDirectory;
        var windows = WindowsDirectory;
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding((int)CleaningNative.GetOEMCP()) ?? Encoding.UTF8;
        var info = new ProcessStartInfo(Path.Combine(system, tool), arguments)
        {
            WorkingDirectory = system,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
        };
        foreach (var name in info.Environment.Keys
            .Where(k => UnsafePrefixes.Any(p => k.StartsWith(p, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            info.Environment.Remove(name);
        }

        info.Environment["SystemRoot"] = windows;
        info.Environment["windir"] = windows;
        info.Environment["SystemDrive"] = Path.GetPathRoot(windows)!.TrimEnd('\\');
        info.Environment["ComSpec"] = Path.Combine(system, "cmd.exe");
        info.Environment["PATH"] = $"{system};{windows};{Path.Combine(system, "Wbem")}";

        // DISM extrait et exécute des fichiers dans TEMP : pas dans un dossier où l'utilisateur peut écrire.
        info.Environment["TEMP"] = info.Environment["TMP"] = scratch;
        return info;
    }

    private static Process Start(SystemCommand command, string scratch)
    {
        try
        {
            return Process.Start(Describe(command, scratch)) ?? throw new IOException("Processus non créé.");
        }
        catch (Win32Exception e)
        {
            throw new IOException(e.Message, e);
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: false);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // Déjà terminé.
        }
    }

    /// <summary>DISM réécrit sa barre d'avancement avec un retour chariot seul : c'est aussi une fin de ligne.</summary>
    private static async Task ReadLinesAsync(StreamReader reader, Action<string>? onLine)
    {
        var buffer = new char[1024];
        var line = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            foreach (var character in buffer.AsSpan(0, read))
            {
                if (character is not ('\r' or '\n'))
                {
                    line.Append(character);
                }
                else if (line.Length > 0)
                {
                    onLine?.Invoke(line.ToString());
                    line.Clear();
                }
            }
        }

        if (line.Length > 0)
        {
            onLine?.Invoke(line.ToString());
        }
    }
}
