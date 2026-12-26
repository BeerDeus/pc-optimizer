using System.ComponentModel;
using System.ServiceProcess;
using PcOptimizer.Core.Cleaning;

namespace PcOptimizer.Windows.Cleaning;

/// <summary>Arrêt et relance de services. Aucune méthode ne touche au type de démarrage.</summary>
public sealed class WindowsServices : IServiceController
{
    private const int ErrorServiceDoesNotExist = 1060;

    public ServiceRunState GetState(string service)
    {
        try
        {
            using var controller = new ServiceController(service);
            return controller.Status switch
            {
                ServiceControllerStatus.Running => ServiceRunState.Running,
                ServiceControllerStatus.Stopped => ServiceRunState.Stopped,
                _ => ServiceRunState.Changing,
            };
        }
        catch (InvalidOperationException e) when (e.InnerException is Win32Exception { NativeErrorCode: ErrorServiceDoesNotExist })
        {
            return ServiceRunState.Missing;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            throw Failure(service, e);
        }
    }

    public void Stop(string service, TimeSpan timeout)
    {
        try
        {
            using var controller = new ServiceController(service);
            if (controller.Status != ServiceControllerStatus.Stopped)
            {
                controller.Stop(stopDependentServices: false);
                controller.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or System.ServiceProcess.TimeoutException)
        {
            throw Failure(service, e);
        }
    }

    public void EnsureRunning(string service, TimeSpan timeout)
    {
        try
        {
            using var controller = new ServiceController(service);
            if (controller.Status == ServiceControllerStatus.StopPending)
            {
                controller.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
            }

            if (controller.Status == ServiceControllerStatus.Stopped)
            {
                controller.Start();
            }

            controller.WaitForStatus(ServiceControllerStatus.Running, timeout);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or System.ServiceProcess.TimeoutException)
        {
            throw Failure(service, e);
        }
    }

    private static ServiceControlException Failure(string service, Exception error) =>
        new($"Service « {service} » : {(error.InnerException ?? error).Message}", error);
}
