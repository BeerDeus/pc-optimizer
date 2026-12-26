using System.Diagnostics;
using System.IO;

namespace PcOptimizer.Tests.Windows;

/// <summary>Dossier temporaire propre au test. Aucun test n'écrit ailleurs.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        // Chemin réel : sur la CI, %TEMP% peut contenir un nom court 8.3.
        var raw = Directory.CreateTempSubdirectory("pcopt-tests-").FullName;
        Path = new PcOptimizer.Windows.Safety.WindowsPathResolver().Resolve(raw) ?? raw;
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string File(string relative, string content = "contenu")
    {
        var path = Combine(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public string Folder(string relative) => Directory.CreateDirectory(Combine(relative)).FullName;

    /// <summary>Crée une junction (sans droits administrateur).</summary>
    public string Junction(string relative, string target)
    {
        var link = Combine(relative);
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return link;
    }

    public void Dispose()
    {
        // .NET supprime les junctions sans suivre leur cible.
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                System.IO.File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Path, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Dossier temporaire du système : un reste éventuel n'est pas une erreur de test.
        }
    }
}
