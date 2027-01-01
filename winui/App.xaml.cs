using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.Activation;

namespace RustyPreview;

public partial class App : Application
{
    private MainWindow? window;

    public App() => InitializeComponent();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);

    private static string[] Arguments(AppActivationArguments activation)
    {
        if (activation.Data is not ILaunchActivatedEventArgs launch || string.IsNullOrWhiteSpace(launch.Arguments))
            return [];
        var buffer = CommandLineToArgvW(launch.Arguments, out int count);
        if (buffer == 0) return [];
        try
        {
            var args = Enumerable.Range(0, count)
                .Select(index => Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, index * IntPtr.Size)) ?? "").ToArray();
            return args.Length > 0 && string.Equals(args[0], Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
                ? args[1..] : args;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var instance = AppInstance.FindOrRegisterForKey("RustyHub.WinUI");
        if (!instance.IsCurrent)
        {
            try { await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs()); }
            catch (COMException) { /* The original window closed during activation. */ }
            Exit();
            return;
        }
        window = new MainWindow();
        instance.Activated += (_, activation) =>
        {
            var inputs = Arguments(activation);
            window.DispatcherQueue.TryEnqueue(() => window.ActivateAgain(inputs));
        };
        window.Activate();
    }
}
