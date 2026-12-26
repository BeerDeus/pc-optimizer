namespace PcOptimizer.Core.Moving;

/// <summary>Journaux « &lt;id&gt;.jsonl » dans le dossier de l'application, plus un fichier de verrou par déplacement.</summary>
public sealed class FileMoveJournalStorage(string directory) : IMoveJournalStorage
{
    private const string Extension = ".jsonl";

    /// <summary>Tests seulement : simule un disque plein avant chaque écriture de ligne.</summary>
    internal Action? BeforeWrite { get; init; }

    public IReadOnlyList<Guid> List() =>
        !Directory.Exists(directory)
            ? []
            : [.. Directory.EnumerateFiles(directory, "*" + Extension)
                .Select(f => Guid.TryParseExact(Path.GetFileNameWithoutExtension(f), "N", out var id) ? id : (Guid?)null)
                .OfType<Guid>()
                .Order()];

    public byte[] Read(Guid job)
    {
        using var stream = new FileStream(JournalPath(job), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ReadFully(stream);
    }

    public bool IsInUse(Guid job)
    {
        if (!File.Exists(LockPath(job)))
        {
            return false;
        }

        try
        {
            using var probe = new FileStream(LockPath(job), FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    public IMoveJournalFile Create(Guid job, long reservedBytes)
    {
        Directory.CreateDirectory(directory);
        var file = OpenFile(job, FileMode.CreateNew);
        try
        {
            // SetLength suffit : NTFS attribue aussitôt les blocs d'un fichier ordinaire.
            using var reserve = new FileStream(ReservePath(job), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            reserve.SetLength(reservedBytes);
            return file;
        }
        catch
        {
            file.ReleaseReserve();
            file.Dispose();
            throw;
        }
    }

    public IMoveJournalFile Open(Guid job) => OpenFile(job, FileMode.Open);

    public string? Archive(Guid job, Func<byte[], bool> isStillUnusable)
    {
        ArgumentNullException.ThrowIfNull(isStillUnusable);
        using var guard = Lock(LockPath(job));
        if (!isStillUnusable(Read(job)))
        {
            return null;
        }

        var archives = Path.Combine(directory, "archives");
        Directory.CreateDirectory(archives);
        for (var number = 1; ; number++)
        {
            var suffix = number == 1 ? string.Empty : $" ({number.ToString(System.Globalization.CultureInfo.InvariantCulture)})";
            var destination = Path.Combine(archives, job.ToString("N") + suffix + Extension);
            try
            {
                File.Move(JournalPath(job), destination, overwrite: false);
                DeleteReserve(ReservePath(job));
                return destination;
            }
            catch (IOException) when (File.Exists(destination))
            {
                // Une archive porte déjà ce nom : on passe au suivant.
            }
        }
    }

    public IDisposable LockAdmission()
    {
        Directory.CreateDirectory(directory);
        return Lock(Path.Combine(directory, "nouveau.lock"));
    }

    private JournalFile OpenFile(Guid job, FileMode mode)
    {
        var guard = Lock(LockPath(job));
        try
        {
            var stream = new FileStream(
                JournalPath(job), mode, FileAccess.ReadWrite, FileShare.Read, bufferSize: 0, FileOptions.WriteThrough);
            return new JournalFile(stream, guard, ReservePath(job), BeforeWrite);
        }
        catch
        {
            guard.Dispose();
            throw;
        }
    }

    // FileShare.None sur un fichier à part : verrou libéré par le système même si l'application plante,
    // et valable entre deux instances comme à l'intérieur d'une seule.
    private static FileStream Lock(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) when (File.Exists(path))
        {
            throw new MoveJobBusyException();
        }
    }

    private string JournalPath(Guid job) => Path.Combine(directory, job.ToString("N") + Extension);

    private string ReservePath(Guid job) => Path.Combine(directory, job.ToString("N") + ".reserve");

    private string LockPath(Guid job) => Path.Combine(directory, job.ToString("N") + ".lock");

    private static void DeleteReserve(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Fichier de l'application, sans contenu : le seul inconvénient est l'espace qu'il occupe encore.
        }
    }

    private static byte[] ReadFully(FileStream stream)
    {
        var bytes = new byte[checked((int)stream.Length)];
        stream.Position = 0;
        stream.ReadExactly(bytes);
        return bytes;
    }

    private sealed class JournalFile(FileStream stream, IDisposable guard, string reservePath, Action? beforeWrite) : IMoveJournalFile
    {
        public byte[] ReadAll() => ReadFully(stream);

        public void Truncate(long length)
        {
            stream.SetLength(length);
            stream.Flush(flushToDisk: true);
        }

        public void Append(ReadOnlySpan<byte> line)
        {
            var end = stream.Length;
            try
            {
                Write(line, end);
            }
            catch (IOException) when (File.Exists(reservePath))
            {
                // Disque sans doute plein : l'espace réservé est rendu, puis la ligne est réécrite depuis son début.
                ReleaseReserve();
                Write(line, end);
            }
        }

        public void ReleaseReserve() => DeleteReserve(reservePath);

        private void Write(ReadOnlySpan<byte> line, long position)
        {
            beforeWrite?.Invoke();
            stream.SetLength(position);
            stream.Position = position;
            stream.Write(line);
            stream.Flush(flushToDisk: true);
        }

        public void Dispose()
        {
            stream.Dispose();
            guard.Dispose();
        }
    }
}
