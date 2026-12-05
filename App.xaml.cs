using System.Threading;
using System.Windows;

namespace WinIsland
{
    public partial class App : Application
    {
        static Mutex _single;
        bool _ownsMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            _single = new Mutex(true, "WinIsland.SingleInstance", out bool created);
            if (!created) { Shutdown(); return; }
            _ownsMutex = true;
            base.OnStartup(e);
            // Window stays hidden until something is playing.
            new IslandWindow();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_ownsMutex) _single.ReleaseMutex();
            _single?.Dispose();
            base.OnExit(e);
        }
    }
}
