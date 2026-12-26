using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Elevation;

namespace PcOptimizer.Tests.Core.Cleaning;

public class RestorePointCreatorTests
{
    private static readonly DateTimeOffset Now = FakeCleanupFileSystem.Now;

    private readonly FakeStore _store = new();

    [Fact]
    public void Un_nouveau_point_est_verifie()
    {
        _store.Points.Add(new(1, "Mise à jour", Now.AddDays(-9)));
        _store.OnCreate = () => _store.Points.Add(new(2, RestorePointCreator.Description, Now));
        var response = Create();
        Assert.Equal(ElevatedStatus.Succeeded, response.Status);
        Assert.Contains("pas vos fichiers personnels", response.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Demande_ignoree_mais_point_recent_dit_honnetement()
    {
        _store.Points.Add(new(1, "Mise à jour", Now.AddHours(-3)));
        var response = Create();
        Assert.Equal(ElevatedStatus.Succeeded, response.Status);
        Assert.Contains("un par 24 heures", response.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Demande_ignoree_sans_point_recent_est_un_echec()
    {
        _store.Points.Add(new(1, "Mise à jour", Now.AddDays(-2)));
        Assert.Equal(ElevatedStatus.Failed, Create().Status);
    }

    [Fact]
    public void Protection_desactivee_ne_demande_rien()
    {
        _store.Protection = false;
        Assert.Contains("désactivée", Create().Message, StringComparison.Ordinal);
        Assert.Equal(0, _store.CreateCount);
    }

    [Theory]
    [InlineData(1058)]
    [InlineData(5)]
    public void Code_d_erreur_est_un_echec(int code)
    {
        _store.Code = code;
        Assert.Equal(ElevatedStatus.Failed, Create().Status);
    }

    [Fact]
    public void Liste_illisible_apres_coup_est_un_echec()
    {
        _store.IsUnreadable = true;
        Assert.Contains("vérifier", Create().Message, StringComparison.Ordinal);
    }

    private ElevatedResponse Create() => new RestorePointCreator(_store, new FixedTime(Now)).Create(default);

    private sealed class FakeStore : IRestorePointStore
    {
        public List<RestorePoint> Points { get; } = [];

        public bool? Protection { get; set; }

        public bool IsUnreadable { get; set; }

        public int Code { get; set; }

        public int CreateCount { get; private set; }

        public Action? OnCreate { get; set; }

        public bool? IsProtectionEnabled() => Protection;

        public IReadOnlyList<RestorePoint>? List() => IsUnreadable ? null : [.. Points];

        public int Create(string description)
        {
            CreateCount++;
            OnCreate?.Invoke();
            return Code;
        }
    }
}
