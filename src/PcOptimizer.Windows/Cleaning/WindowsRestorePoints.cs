using System.Management;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using PcOptimizer.Core.Cleaning;

namespace PcOptimizer.Windows.Cleaning;

/// <summary>Points de restauration par la classe WMI SystemRestore, la même que « Checkpoint-Computer ».</summary>
public sealed class WindowsRestorePoints : IRestorePointStore
{
    private const string Namespace = @"\\.\root\default";
    private const uint ModifySettings = 12;
    private const uint BeginSystemChange = 100;

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public bool? IsProtectionEnabled()
    {
        try
        {
            using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore");
            if (policy?.GetValue("DisableSR") is 1)
            {
                return false;
            }

            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore");
            return key?.GetValue("RPSessionInterval") is int interval ? interval != 0 : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    public IReadOnlyList<RestorePoint>? List()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(Namespace),
                new ObjectQuery("SELECT SequenceNumber, Description, CreationTime FROM SystemRestore"));
            using var results = searcher.Get();
            var points = new List<RestorePoint>();
            foreach (var item in results)
            {
                using (item)
                {
                    points.Add(new(
                        Convert.ToInt64(item["SequenceNumber"], System.Globalization.CultureInfo.InvariantCulture),
                        item["Description"] as string ?? string.Empty,
                        new DateTimeOffset(ManagementDateTimeConverter.ToDateTime((string)item["CreationTime"]))));
                }
            }

            return points;
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException
            or ArgumentException or InvalidCastException or FormatException or OverflowException)
        {
            return null;
        }
    }

    public int Create(string description)
    {
        try
        {
            using var type = new ManagementClass(new ManagementScope(Namespace), new ManagementPath("SystemRestore"), null);
            using var parameters = type.GetMethodParameters("CreateRestorePoint");
            parameters["Description"] = description;
            parameters["RestorePointType"] = ModifySettings;
            parameters["EventType"] = BeginSystemChange;
            using var result = type.InvokeMethod("CreateRestorePoint", parameters, new InvokeMethodOptions { Timeout = Timeout });
            return unchecked((int)(uint)result["ReturnValue"]);
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException or InvalidCastException)
        {
            throw new IOException(e.Message, e);
        }
    }
}
