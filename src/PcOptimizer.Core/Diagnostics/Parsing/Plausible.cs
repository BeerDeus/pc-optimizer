namespace PcOptimizer.Core.Diagnostics.Parsing;

/// <summary>Écarte les valeurs de remplissage des pilotes et micrologiciels : mieux vaut « inconnu » qu'un chiffre faux.</summary>
public static class Plausible
{
    /// <summary>0 °C signifie presque toujours « capteur absent ».</summary>
    public static int? DiskTemperature(long? celsius) => celsius is > 0 and < 120 ? (int)celsius : null;

    public static long? Positive(long? value) => value is > 0 ? value : null;
}
