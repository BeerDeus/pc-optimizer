namespace PcOptimizer.Core.Scanning;

internal enum OwnerOutcome
{
    /// <summary>Premier nom rencontré pour ce fichier.</summary>
    First,

    /// <summary>Déjà compté ailleurs : ne pas compter.</summary>
    AlreadyCounted,

    /// <summary>Déjà compté, mais ce dossier est prioritaire : il reprend la taille.</summary>
    TakenOver,
}

/// <summary>
/// Associe chaque identifiant de fichier au dossier qui en porte la taille : le premier par ordre alphabétique
/// du chemin, quel que soit l'ordre de passage des tâches. Deux analyses du même disque donnent donc le même résultat.
/// Table à adressage ouvert de 24 octets par case, découpée en segments verrouillés séparément.
/// </summary>
internal sealed class FileOwnerMap
{
    private const int ShardBits = 6;
    private const int InitialCapacity = 64;

    private readonly Shard[] _shards = CreateShards();

    public OwnerOutcome Register(
        ulong id, long size, FolderNode folder, string folderPath, out FolderNode? previousOwner, out long previousSize)
    {
        // Les identifiants NTFS se suivent : la multiplication les répartit.
        var hash = id * 0x9E37_79B9_7F4A_7C15UL;
        var shard = _shards[hash >> (64 - ShardBits)];
        lock (shard)
        {
            return shard.Register(id, hash, size, folder, folderPath, out previousOwner, out previousSize);
        }
    }

    private static Shard[] CreateShards()
    {
        var shards = new Shard[1 << ShardBits];
        for (var i = 0; i < shards.Length; i++)
        {
            shards[i] = new Shard();
        }

        return shards;
    }

    private struct Slot
    {
        public ulong Id;
        public long Size;
        public FolderNode? Owner;
    }

    private sealed class Shard
    {
        private Slot[] _slots = new Slot[InitialCapacity];
        private int _count;

        public OwnerOutcome Register(
            ulong id, ulong hash, long size, FolderNode folder, string folderPath, out FolderNode? previousOwner, out long previousSize)
        {
            previousOwner = null;
            previousSize = 0;
            ref var slot = ref Find(_slots, id, hash);
            if (slot.Owner is null)
            {
                slot = new Slot { Id = id, Size = size, Owner = folder };
                if (++_count > _slots.Length / 4 * 3)
                {
                    Grow();
                }

                return OwnerOutcome.First;
            }

            if (ReferenceEquals(slot.Owner, folder) || PathOrder.Compare(folderPath, slot.Owner.FullPath) >= 0)
            {
                return OwnerOutcome.AlreadyCounted;
            }

            previousOwner = slot.Owner;
            previousSize = slot.Size;
            slot.Owner = folder;
            slot.Size = size;
            return OwnerOutcome.TakenOver;
        }

        private static ref Slot Find(Slot[] slots, ulong id, ulong hash)
        {
            var mask = slots.Length - 1;
            var index = (int)(hash >> 20) & mask;
            while (slots[index].Owner is not null && slots[index].Id != id)
            {
                index = (index + 1) & mask;
            }

            return ref slots[index];
        }

        private void Grow()
        {
            var larger = new Slot[_slots.Length * 2];
            foreach (var slot in _slots)
            {
                if (slot.Owner is not null)
                {
                    Find(larger, slot.Id, slot.Id * 0x9E37_79B9_7F4A_7C15UL) = slot;
                }
            }

            _slots = larger;
        }
    }
}

/// <summary>Ordre stable des chemins : sans tenir compte de la casse, puis strict pour départager.</summary>
internal static class PathOrder
{
    public static int Compare(string left, string right)
    {
        var result = string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        return result != 0 ? result : string.CompareOrdinal(left, right);
    }

    /// <summary>Compare d'abord les dossiers, puis les noms, comme <see cref="FileOwnerMap"/>.</summary>
    public static int CompareFiles(string left, string right)
    {
        var leftName = left.LastIndexOf('\\') + 1;
        var rightName = right.LastIndexOf('\\') + 1;
        var folders = Compare(left[..leftName], right[..rightName]);
        return folders != 0 ? folders : Compare(left[leftName..], right[rightName..]);
    }
}
