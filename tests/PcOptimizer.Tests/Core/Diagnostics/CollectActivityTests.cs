using System.Buffers.Binary;
using System.Text;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Diagnostics.Parsing;

namespace PcOptimizer.Tests.Core.Diagnostics;

public class CollectActivityTests
{
    private const ulong BaseAddress = 0x7FF0_0000_0000;

    [Fact]
    public void Charge_du_processeur()
    {
        // Le temps noyau inclut l'inactivité : 100 de noyau dont 75 d'inactivité, 100 d'utilisateur.
        Assert.Equal(0.625, ActivityCalculator.CpuLoad(new(10, 20, 30), new(85, 120, 130))!.Value, 6);
        Assert.Null(ActivityCalculator.CpuLoad(new(1, 1, 1), new(1, 1, 1)));
        Assert.Null(ActivityCalculator.CpuLoad(new(5, 5, 5), new(1, 1, 1)));
        Assert.Equal(0, ActivityCalculator.CpuLoad(new(0, 0, 0), new(110, 100, 0)));
    }

    [Fact]
    public void Processus_regroupes_et_normalises()
    {
        var second = TimeSpan.FromSeconds(1).Ticks;
        var usages = ActivityCalculator.Processes(
            [new(10, 1, "chrome", 5 * second, 100, 1000), new(11, 1, "Chrome", 0, 100, 0), new(12, 1, "disparu", 0, 999, 0)],
            [
                new(10, 1, "chrome", 6 * second, 150, 5000),
                new(11, 1, "Chrome", second, 50, 0),
                // Même numéro mais autre date de création : nouveau processus, compteurs entiers.
                new(12, 2, "nouveau", 2 * second, 10, 200),
            ],
            TimeSpan.FromSeconds(2),
            4);
        Assert.Equal(2, usages.Count);
        var chrome = Assert.Single(usages, u => u.Name == "chrome");
        Assert.Equal(2, chrome.InstanceCount);
        Assert.Equal(200, chrome.MemoryBytes);
        Assert.Equal(0.25, chrome.CpuLoad!.Value, 6);
        Assert.Equal(2000, chrome.DiskBytesPerSecond);
        var recent = Assert.Single(usages, u => u.Name == "nouveau");
        Assert.Equal(0.25, recent.CpuLoad!.Value, 6);
        Assert.Equal(100, recent.DiskBytesPerSecond);
    }

    [Fact]
    public void Compteurs_qui_reculent_ou_duree_nulle()
    {
        var usage = Assert.Single(ActivityCalculator.Processes(
            [new(1, 1, "a", 100, 1, 100)], [new(1, 1, "a", 50, 1, 50)], TimeSpan.FromSeconds(1), 1));
        Assert.Equal(0, usage.CpuLoad);
        Assert.Equal(0, usage.DiskBytesPerSecond);
        usage = Assert.Single(ActivityCalculator.Processes([], [new(1, 1, "a", 50, 1, 50)], TimeSpan.Zero, 1));
        Assert.Null(usage.CpuLoad);
        Assert.Null(usage.DiskBytesPerSecond);
        Assert.Equal(1, usage.MemoryBytes);
    }

    [Fact]
    public void Le_plus_gros_de_chaque_critere_est_garde()
    {
        var end = Enumerable.Range(1, 200).Select(i => new ProcessSample(i, 1, "p" + i, 1000 + i, 1000 + i, 1000 + i)).ToList();
        end.Add(new(501, 1, "calcul", 1_000_000, 1, 0));
        end.Add(new(502, 1, "memoire", 0, 1_000_000, 0));
        end.Add(new(503, 1, "disque", 0, 1, 1_000_000));
        var usages = ActivityCalculator.Processes([], end, TimeSpan.FromSeconds(1), 1);
        Assert.Equal(40, usages.Count);
        Assert.Equal("calcul", usages[0].Name);
        Assert.Contains(usages, u => u.Name == "memoire");
        Assert.Contains(usages, u => u.Name == "disque");
        Assert.Equal(usages.Count, usages.Select(u => u.Name).Distinct().Count());
        Assert.Equal(3, ActivityCalculator.Processes([], end, TimeSpan.FromSeconds(1), 1, 3).Count);
    }

    [Fact]
    public void Table_des_processus_decodee()
    {
        var samples = ProcessTable.Parse(Table((0, ""), (4, "System"), (1234, "notepad.exe"), (99, "")), BaseAddress);
        Assert.Equal(["System", "notepad", "Processus 99"], samples.Select(s => s.Name));
        Assert.Equal(new ProcessSample(1234, 111, "notepad", 50, 777, 9000), samples[1]);
    }

    [Fact]
    public void Table_tronquee_ou_nom_hors_limites_sans_exception()
    {
        var table = Table((4, "System"), (1234, "notepad.exe"));
        for (var length = 0; length < table.Length; length++)
        {
            Assert.True(ProcessTable.Parse(table.AsSpan(0, length), BaseAddress).Count <= 2);
        }

        Assert.Equal("Processus 4", ProcessTable.Parse(table, BaseAddress + 1_000_000)[0].Name);
        Assert.Equal("Processus 4", ProcessTable.Parse(table, 0)[0].Name);
    }

    private static byte[] Table(params (int Id, string Name)[] processes)
    {
        const int Stride = 256 + 64;
        var buffer = new byte[processes.Length * Stride];
        for (var i = 0; i < processes.Length; i++)
        {
            var start = i * Stride;
            var entry = buffer.AsSpan(start, Stride);
            var name = Encoding.Unicode.GetBytes(processes[i].Name);
            BinaryPrimitives.WriteUInt32LittleEndian(entry, i == processes.Length - 1 ? 0u : Stride);
            BinaryPrimitives.WriteInt64LittleEndian(entry[8..], 777);
            BinaryPrimitives.WriteInt64LittleEndian(entry[32..], 111);
            BinaryPrimitives.WriteInt64LittleEndian(entry[40..], 20);
            BinaryPrimitives.WriteInt64LittleEndian(entry[48..], 30);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[56..], (ushort)name.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(entry[64..], name.Length == 0 ? 0 : BaseAddress + (ulong)start + 256);
            BinaryPrimitives.WriteInt64LittleEndian(entry[80..], processes[i].Id);
            BinaryPrimitives.WriteInt64LittleEndian(entry[232..], 4000);
            BinaryPrimitives.WriteInt64LittleEndian(entry[240..], 5000);
            name.CopyTo(entry[256..]);
        }

        return buffer;
    }
}
