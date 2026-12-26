using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using PcOptimizer.Windows.Interop;

namespace PcOptimizer.Windows.Elevation;

/// <summary>Tube nommé entre l'application et son processus administrateur.</summary>
internal static class ElevationPipe
{
    private const string Prefix = "PCOptimizer-";
    private const int RandomLength = 32;
    private const int BufferSize = 64 * 1024;

    /// <summary>Nom imprévisible (128 bits) : il ne peut pas être réservé à l'avance.</summary>
    public static string CreateName() => Prefix + RandomNumberGenerator.GetHexString(RandomLength, lowercase: true);

    public static bool IsValidName(string name) =>
        name.Length == Prefix.Length + RandomLength
        && name.StartsWith(Prefix, StringComparison.Ordinal)
        && name.AsSpan(Prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;

    /// <summary>
    /// Une seule instance, refusée si le nom existe déjà. Accès : l'utilisateur courant et les administrateurs
    /// (le processus élevé peut tourner sous un autre compte), jamais par le réseau.
    /// </summary>
    public static NamedPipeServerStream CreateServer(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException("Compte Windows illisible.");
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            name,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            BufferSize,
            BufferSize,
            security);
    }

    /// <summary>Le serveur n'est pas élevé : le niveau « anonyme » lui interdit d'emprunter l'identité administrateur.</summary>
    public static NamedPipeClientStream CreateClient(string name) =>
        new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);

    public static int? ClientProcessId(NamedPipeServerStream server) =>
        ElevationNative.GetNamedPipeClientProcessId(server.SafePipeHandle, out var id) ? (int)id : null;

    public static int? ServerProcessId(NamedPipeClientStream client) =>
        ElevationNative.GetNamedPipeServerProcessId(client.SafePipeHandle, out var id) ? (int)id : null;
}
