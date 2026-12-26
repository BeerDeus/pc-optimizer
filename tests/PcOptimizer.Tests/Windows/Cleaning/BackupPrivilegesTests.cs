using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using PcOptimizer.Core.Cleaning;
using PcOptimizer.Windows.Elevation;

namespace PcOptimizer.Tests.Windows.Cleaning;

/// <summary>Ces droits valent pour tout le processus : aucun autre test ne doit tourner en même temps.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class ProcessPrivilegesCollection
{
    public const string Name = "Droits du processus";
}

[Collection(ProcessPrivilegesCollection.Name)]
public class BackupPrivilegesTests
{
    [SkippableFact]
    public void Un_acces_refuse_est_compte_puis_leve_par_les_droits_de_sauvegarde()
    {
        using var pc = new FakePc();
        var folder = pc.Folder.Folder(@"Windows.old\protégé");
        var file = pc.Folder.File(@"Windows.old\protégé\a.dll");
        using var identity = WindowsIdentity.GetCurrent();
        var info = new DirectoryInfo(folder);
        var denied = info.GetAccessControl();
        var rule = new FileSystemAccessRule(
            identity.User!,
            FileSystemRights.ListDirectory | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles,
            InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Deny);
        denied.AddAccessRule(rule);
        info.SetAccessControl(denied);
        try
        {
            var run = pc.Engine.Clean(CleanupCategoryId.WindowsOld, null, null, default);
            Assert.Equal(0, run.DeletedFiles);
            Assert.Equal(1, run.Skipped[SkipReason.Denied]);
            Assert.True(pc.Engine.Measure(CleanupCategoryId.WindowsOld, null, null, default).IsIncomplete);
            Assert.True(File.Exists(file));

            Skip.IfNot(Environment.IsPrivilegedProcess, "Suite réservée à un processus administrateur.");
            using (new BackupPrivileges().EnableReading())
            {
                Assert.Equal(1, pc.Engine.Measure(CleanupCategoryId.WindowsOld, null, null, default).Files);

                // Mesurer ne donne pas le droit de supprimer.
                Assert.Equal(0, pc.Engine.Clean(CleanupCategoryId.WindowsOld, null, null, default).DeletedFiles);
            }

            // Les droits ne survivent pas au bloc.
            Assert.True(pc.Engine.Measure(CleanupCategoryId.WindowsOld, null, null, default).IsIncomplete);
            using (new BackupPrivileges().EnableDeletion())
            {
                run = pc.Engine.Clean(CleanupCategoryId.WindowsOld, null, null, default);
            }

            Assert.Equal(1, run.DeletedFiles);
            Assert.False(Directory.Exists(pc.Folder.Combine("Windows.old")));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                denied.RemoveAccessRule(rule);
                info.SetAccessControl(denied);
            }
        }
    }
}
