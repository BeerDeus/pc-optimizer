using System.Diagnostics;
using System.IO;
using PcOptimizer.Core.Common;
using PcOptimizer.Core.Diagnostics;
using PcOptimizer.Core.Diagnostics.Collecting;
using PcOptimizer.Core.Startup;
using PcOptimizer.Windows.Diagnostics;

namespace PcOptimizer.Tests.Windows.Diagnostics;

/// <summary>Lectures réelles de la machine qui exécute les tests. Rien n'est écrit.</summary>
public class WindowsDiagnosticsTests
{
    [Fact]
    public async Task Inventaire_du_stockage_reel()
    {
        var snapshot = await new WindowsStorageInventory().ReadAsync(CancellationToken.None);

        var system = Assert.Single(snapshot.Volumes, v => v.IsSystem);
        Assert.Equal(Path.GetPathRoot(Environment.SystemDirectory), system.Root, ignoreCase: true);
        Assert.Equal(VolumeKind.Fixed, system.Kind);
        Assert.False(string.IsNullOrEmpty(system.FileSystem));
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}$", system.SerialNumber);
        Assert.True(system.TotalBytes > 0);
        Assert.InRange(system.FreeBytes!.Value, 0, system.TotalBytes!.Value);

        // Le disque système est identifié, avec un handle sans droit d'accès.
        Assert.NotEmpty(system.DiskNumbers);
        var disk = Assert.Single(snapshot.Disks, d => d.Number == system.DiskNumbers[0]);
        Assert.Contains(system.Root.TrimEnd('\\'), disk.DriveLetters);
        Assert.False(string.IsNullOrEmpty(disk.Model));
        Assert.True(disk.SizeBytes >= system.TotalBytes || system.DiskNumbers.Count > 1);

        Assert.Equal(snapshot.Disks.Count, snapshot.Disks.Select(d => d.Number).Distinct().Count());
        foreach (var health in snapshot.Disks.Select(d => d.Health))
        {
            AssertPlausible(health);
        }
    }

    [Fact]
    public async Task Collecte_reelle_complete_en_moins_d_une_minute()
    {
        var progress = new Recorder();
        var started = Stopwatch.GetTimestamp();
        var snapshot = await new WindowsDiagnosticCollector(new WindowsStorageInventory(), new FakeStartup(() => []))
            .CollectAsync(progress, CancellationToken.None);
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(60));

        Assert.NotNull(snapshot.SystemVolume);
        Assert.NotNull(snapshot.SystemDisk);
        Assert.Empty(snapshot.StartupEntries!);
        Assert.False(snapshot.IncludesDeepData);

        var memory = snapshot.Memory;
        Assert.True(memory.TotalBytes > 1L << 30);
        Assert.InRange(memory.AvailableBytes!.Value, 1, memory.TotalBytes!.Value);
        Assert.InRange(memory.CommitUsedBytes!.Value, 1, memory.CommitLimitBytes!.Value);

        var cpu = snapshot.Cpu;
        Assert.False(string.IsNullOrEmpty(cpu.Name));
        Assert.True(cpu.PhysicalCores >= 1);
        Assert.True(cpu.LogicalCores >= cpu.PhysicalCores);
        Assert.InRange(cpu.Load!.Value, 0, 1);

        var os = snapshot.Os;
        Assert.StartsWith("Windows", os.Name);
        Assert.True(os.Build >= 17763);
        Assert.True(os.Revision > 0);
        Assert.True(os.Is64Bit);
        Assert.True(os.Uptime > TimeSpan.Zero);
        Assert.False(string.IsNullOrEmpty(os.PowerPlan));

        Assert.All(snapshot.Gpus, g => Assert.False(string.IsNullOrWhiteSpace(g.Name)));

        Assert.InRange(snapshot.Processes.Count, 5, ActivityCalculator.MaximumGroups);
        Assert.Equal(
            snapshot.Processes.Count, snapshot.Processes.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.InRange(snapshot.Processes.Sum(p => p.CpuLoad!.Value), 0, 1.1);
        Assert.InRange(snapshot.Processes.Sum(p => p.MemoryBytes!.Value), 1, memory.TotalBytes.Value);
        Assert.Contains(snapshot.Processes, p => p.DisplayName is not null);

        var fractions = progress.Items.Select(p => p.Fraction!.Value).ToList();
        Assert.Equal(fractions.Order(), fractions);
        Assert.Equal(1, fractions[^1]);
    }

    [Fact]
    public async Task Les_sources_en_panne_n_empechent_pas_le_reste()
    {
        var snapshot = await new WindowsDiagnosticCollector(
                new FailingStorage(), new FakeStartup(() => throw new InvalidOperationException("panne simulée")))
            .CollectAsync(null, CancellationToken.None);
        Assert.Contains(UnavailableReadings.Storage, snapshot.Unavailable);
        Assert.Contains(UnavailableReadings.Startup, snapshot.Unavailable);
        Assert.Empty(snapshot.Disks);
        Assert.Null(snapshot.StartupEntries);
        Assert.True(snapshot.Memory.TotalBytes > 0);
        Assert.NotEmpty(snapshot.Processes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(300)]
    [InlineData(2300)] // pendant les lectures WMI
    public async Task Annulation_rapide(int delayMilliseconds)
    {
        // La source factice ne finit jamais : la collecte ne peut pas se terminer avant l'annulation.
        var startup = new FakeStartup(() => [], Timeout.InfiniteTimeSpan);
        using var source = new CancellationTokenSource();
        var collection = new WindowsDiagnosticCollector(new WindowsStorageInventory(), startup).CollectAsync(null, source.Token);
        await Task.Delay(delayMilliseconds);
        var started = Stopwatch.GetTimestamp();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => collection);
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Annulation_de_l_inventaire()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WindowsStorageInventory().ReadAsync(source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DeepDiagnosticsReader().ReadAsync(source.Token));
    }

    [Fact]
    public async Task Lecture_detaillee_reelle_sans_exception()
    {
        var deep = await new DeepDiagnosticsReader().ReadAsync(CancellationToken.None);
        var storage = await new WindowsStorageInventory().ReadAsync(CancellationToken.None);
        var system = Assert.Single(storage.Volumes, v => v.IsSystem);
        Assert.Contains(system.DiskNumbers[0], deep.DiskHealthByNumber.Keys);
        Assert.All(deep.DiskHealthByNumber.Values, AssertPlausible);
        Assert.True(deep.CpuTemperatureCelsius is null or (>= 15 and <= 110));
    }

    [Fact]
    public void Table_des_processus_conforme_a_ce_que_dit_Windows()
    {
        // Vérifie la position de chaque champ lu, en comparant avec les API documentées pour ce processus.
        using var current = Process.GetCurrentProcess();
        var cpuBefore = current.TotalProcessorTime.Ticks;
        _ = File.ReadAllBytes(Environment.ProcessPath!);
        var sample = Assert.Single(ProcessReader.ReadTable(), p => p.Id == Environment.ProcessId);
        current.Refresh();

        Assert.Equal(current.ProcessName, sample.Name, ignoreCase: true);
        Assert.Equal(current.StartTime.ToFileTimeUtc(), sample.StartTicks);
        // Marge d'une seconde : les deux API n'arrondissent pas forcément de la même façon.
        Assert.InRange(
            sample.CpuTicks, cpuBefore - TimeSpan.TicksPerSecond, current.TotalProcessorTime.Ticks + TimeSpan.TicksPerSecond);
        Assert.InRange(sample.MemoryBytes, 1L << 20, current.PeakWorkingSet64);
        Assert.True(sample.IoBytes >= new FileInfo(Environment.ProcessPath!).Length);
    }

    private static void AssertPlausible(DiskHealth health)
    {
        Assert.True(health.TemperatureCelsius is null or (> 0 and < 120));
        Assert.True(health.WearPercent is null or (>= 0 and <= 255));
        Assert.True(health.SparePercent is null or (>= 0 and <= 100));
        Assert.True(health.PowerOnHours is null or >= 0);
    }

    private sealed class Recorder : IProgress<OperationProgress>
    {
        private readonly List<OperationProgress> _items = [];

        public IReadOnlyList<OperationProgress> Items => _items;

        // Le collecteur notifie une étape à la fois.
        public void Report(OperationProgress value) => _items.Add(value);
    }

    private sealed class FakeStartup(Func<IReadOnlyList<StartupEntry>> list, TimeSpan delay = default) : IStartupInventory
    {
        public async Task<IReadOnlyList<StartupEntry>> ListAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            return list();
        }
    }

    private sealed class FailingStorage : IStorageInventory
    {
        public Task<StorageSnapshot> ReadAsync(CancellationToken cancellationToken) => throw new IOException("panne simulée");
    }
}
