using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace PcOptimizer.Core.Scanning;

public enum DirectoryInfoLayout
{
    /// <summary>FILE_ID_BOTH_DIR_INFO : avec identifiant de fichier.</summary>
    IdBoth,

    /// <summary>FILE_FULL_DIR_INFO : sans identifiant, pour les systèmes de fichiers plus simples.</summary>
    Full,
}

/// <summary>Décode les tampons de GetFileInformationByHandleEx. Pur, pour être testé hors de Windows.</summary>
public static class DirectoryInfoParser
{
    private const int CreationOffset = 8;
    private const int LastWriteOffset = 24;
    private const int EndOfFileOffset = 40;
    private const int AllocationOffset = 48;
    private const int AttributesOffset = 56;
    private const int NameLengthOffset = 60;
    private const int EaSizeOffset = 64;
    private const int FileIdOffset = 96;

    /// <exception cref="IOException">Tampon incohérent.</exception>
    public static void Parse(ReadOnlySpan<byte> buffer, DirectoryInfoLayout layout, List<RawEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var nameOffset = layout == DirectoryInfoLayout.IdBoth ? 104 : 68;
        while (true)
        {
            if (buffer.Length < nameOffset)
            {
                throw Corrupt();
            }

            var nameLength = ReadUInt32(buffer, NameLengthOffset);
            if (nameLength % 2 != 0 || nameLength > (uint)(buffer.Length - nameOffset))
            {
                throw Corrupt();
            }

            var name = MemoryMarshal.Cast<byte, char>(buffer.Slice(nameOffset, (int)nameLength));
            if (name is not ("" or "." or ".."))
            {
                entries.Add(CreateEntry(
                    new string(name),
                    ReadUInt32(buffer, AttributesOffset),
                    ReadUInt32(buffer, EaSizeOffset),
                    ReadInt64(buffer, EndOfFileOffset),
                    ReadInt64(buffer, AllocationOffset),
                    ReadInt64(buffer, CreationOffset),
                    ReadInt64(buffer, LastWriteOffset),
                    layout == DirectoryInfoLayout.IdBoth ? (ulong)ReadInt64(buffer, FileIdOffset) : 0));
            }

            var next = ReadUInt32(buffer, 0);
            if (next == 0)
            {
                return;
            }

            if (next < nameOffset || next >= buffer.Length)
            {
                throw Corrupt();
            }

            buffer = buffer[(int)next..];
        }
    }

    public static RawEntry CreateEntry(
        string name, uint attributes, uint reparseTag, long logicalSize, long allocatedSize, long created, long lastWrite, ulong fileId)
    {
        var traits = EntryClassifier.Classify(attributes, reparseTag);
        var isDirectory = (attributes & EntryClassifier.AttributeDirectory) != 0;
        return new RawEntry
        {
            Name = name,
            IsDirectory = isDirectory,
            LogicalSize = isDirectory ? 0 : Math.Max(0, logicalSize),
            SizeOnDisk = isDirectory ? 0 : Math.Max(0, allocatedSize),
            Created = ToDate(created),
            LastWrite = ToDate(lastWrite),

            // ReFS renvoie -1 quand l'identifiant réel ne tient pas sur 64 bits.
            FileId = fileId == ulong.MaxValue ? 0 : fileId,
            IsLink = traits.IsLink,
            ReparseTag = (attributes & EntryClassifier.AttributeReparsePoint) != 0 ? reparseTag : null,
            IsCloudOnly = traits.IsCloudOnly,
            IsHidden = (attributes & EntryClassifier.AttributeHidden) != 0,
            IsSystem = (attributes & EntryClassifier.AttributeSystem) != 0,
        };
    }

    /// <summary>Date absente ou invalide : <c>default</c>, que les requêtes traitent comme « inconnue ».</summary>
    private static DateTimeOffset ToDate(long fileTime)
    {
        const long maxFileTime = 2_650_467_743_999_999_999; // 31 décembre 9999
        return fileTime is <= 0 or > maxFileTime ? default : new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime));
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> buffer, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(buffer[offset..]);

    private static long ReadInt64(ReadOnlySpan<byte> buffer, int offset) => BinaryPrimitives.ReadInt64LittleEndian(buffer[offset..]);

    private static IOException Corrupt() => new("Le contenu du dossier est illisible.");
}
