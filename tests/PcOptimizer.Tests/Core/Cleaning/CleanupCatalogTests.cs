using PcOptimizer.Core.Actions;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Core.Elevation;

namespace PcOptimizer.Tests.Core.Cleaning;

public class CleanupCatalogTests
{
    [Fact]
    public void Les_huit_categories_sont_decrites_une_seule_fois() =>
        Assert.Equal(Enum.GetValues<CleanupCategoryId>().Order(), CleanupCatalog.All.Select(c => c.Id).Order());

    [Fact]
    public void Rien_d_irreversible_n_est_coche_par_defaut()
    {
        Assert.All(CleanupCatalog.All.Where(c => c.SelectedByDefault), c =>
        {
            Assert.NotEqual(Reversibility.Irreversible, c.Reversibility);
            Assert.False(c.RequiresElevation);
        });
        Assert.Equal(
            [CleanupCategoryId.BrowserCache, CleanupCategoryId.Thumbnails],
            CleanupCatalog.All.Where(c => c.SelectedByDefault).Select(c => c.Id));
    }

    [Fact]
    public void Les_temporaires_sont_conseilles_mais_annonces_definitifs()
    {
        foreach (var id in new[] { CleanupCategoryId.UserTemp, CleanupCategoryId.WindowsTemp })
        {
            var category = CleanupCatalog.Get(id);
            Assert.True(category.Recommended);
            Assert.False(category.SelectedByDefault);
            Assert.Equal(Reversibility.Irreversible, category.Reversibility);
        }
    }

    [Fact]
    public void Le_conseil_exclut_ce_qui_est_risque() =>
        Assert.All(CleanupCatalog.All.Where(c => c.Recommended), c => Assert.True(c.Risk <= RiskLevel.Low));

    [Fact]
    public void Le_droit_administrateur_correspond_a_la_liste_fermee() =>
        Assert.Equal(ElevatedCategories.Allowed.Order(), CleanupCatalog.All.Where(c => c.RequiresElevation).Select(c => c.Id).Order());

    [Fact]
    public void Windows_old_annonce_ses_consequences()
    {
        var category = CleanupCatalog.Get(CleanupCategoryId.WindowsOld);
        Assert.Equal(RiskLevel.High, category.Risk);
        Assert.Contains("revenir à la version précédente", category.Explanation, StringComparison.Ordinal);
        Assert.Contains(@"Windows.old\Users", category.Explanation, StringComparison.Ordinal);
    }
}
