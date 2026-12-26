using System.Diagnostics;
using System.IO;

namespace PcOptimizer.Tests.Windows;

/// <summary>Dossier temporaire propre au test. Aucun test n'écrit ailleurs.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        // Sur la CI, RUNNER_TEMP est hors de C:\Users : indispensable pour les tests où la liste noire doit accepter
        // le dossier, car %TEMP% est dans AppData, toujours refusé.
        var root = Environment.GetEnvironmentVariable("RUNNER_TEMP") is { Length: > 0 } runner ? runner : System.IO.Path.GetTempPath();
        var raw = Directory.CreateDirectory(System.IO.Path.Combine(root, "pcopt-tests-" + Guid.NewGuid().ToString("N"))).FullName;

        // Chemin réel : %TEMP% peut contenir un nom court 8.3.
        Path = new PcOptimizer.Windows.Safety.WindowsPathResolver().Resolve(raw) ?? raw;
    }

    public string Path { get; }

    /// <summary>À appeler dans un [SkippableFact] dont la liste noire réelle doit accepter ce dossier.</summary>
    public void RequireOutsideUserProfiles() =>
        Skip.If(
            Path.Contains(@"\Users\", StringComparison.OrdinalIgnoreCase),
            "Le dossier temporaire est dans C:\\Users : définissez RUNNER_TEMP vers un dossier temporaire hors du profil.");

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
