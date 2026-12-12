global using System;
global using System.Collections.Generic;
global using System.Collections.ObjectModel;
global using System.IO;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;
global using Microsoft.UI.Dispatching;
global using Microsoft.UI.Xaml;
global using Microsoft.UI.Xaml.Controls;
global using Microsoft.UI.Xaml.Input;
global using Microsoft.UI.Xaml.Media.Imaging;
global using CommunityToolkit.Mvvm.ComponentModel;
global using CommunityToolkit.Mvvm.Input;
global using ULBTransfer.Core.Models;
global using ULBTransfer.Core.Services;

namespace ULBTransfer;

/// <summary>
/// Entry point. DISABLE_XAML_GENERATED_MAIN is defined in the csproj, so the XAML
/// compiler does not generate a Main — this one is used instead (same pattern as
/// Pdf-ULB-Windows): WinRT com wrappers first, then Application.Start with a
/// DispatcherQueueSynchronizationContext so the UI thread has a SynchronizationContext.
/// </summary>
public static class Program
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    internal static uint SessionId { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        if (!ProcessIdToSessionId((uint)Environment.ProcessId, out var sessionId))
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        SessionId = sessionId;

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(parameters =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
    }
}
