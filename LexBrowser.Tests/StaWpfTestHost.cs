using System;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace LexBrowser.Tests;

internal static class StaWpfTestHost
{
    private static readonly object _initLock = new();
    private static Dispatcher? _dispatcher;

    private static Dispatcher EnsureDispatcher()
    {
        lock (_initLock)
        {
            if (_dispatcher != null && !_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            {
                return _dispatcher;
            }

            using var ready = new ManualResetEventSlim(false);
            Exception? startupError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.Current == null)
                    {
                        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    }

                    bool hasTheme = Application.Current!.Resources.MergedDictionaries
                        .Any(d => d.Source?.OriginalString?.Contains("Theme.xaml", StringComparison.OrdinalIgnoreCase) == true);
                    if (!hasTheme)
                    {
                        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/LexBrowser;component/UI/Styles/Theme.xaml", UriKind.Absolute)
                        });
                    }

                    _dispatcher = Dispatcher.CurrentDispatcher;
                    ready.Set();
                    Dispatcher.Run();
                }
                catch (Exception ex)
                {
                    startupError = ex;
                    ready.Set();
                }
            })
            {
                IsBackground = true,
                Name = "LexBrowser.Tests.StaWpfHost"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();

            if (startupError != null)
            {
                ExceptionDispatchInfo.Capture(startupError).Throw();
            }

            return _dispatcher ?? throw new InvalidOperationException("No se pudo inicializar el Dispatcher STA de pruebas.");
        }
    }

    public static void Run(Action action)
    {
        var dispatcher = EnsureDispatcher();
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        Exception? captured = null;
        dispatcher.Invoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        if (captured != null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
