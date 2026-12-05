using System.Diagnostics;
using System.Reflection;
using WinIsland;

internal static class VolumeDiagnostics
{
    public static void Run()
    {
        CoreAudio.VisitSessions((control, volume) =>
        {
            int hr = control.GetProcessId(out uint pid);
            control.GetState(out int state);
            volume.GetMasterVolume(out float level);
            volume.GetMute(out bool muted);
            string name = "", app = "";
            try
            {
                using var process = Process.GetProcessById((int)pid);
                name = process.ProcessName;
                app = (string?)typeof(AppVolumeService).GetMethod("GetAppId", BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null, new object[] { pid }) ?? "<none>";
            }
            catch { }
            Console.WriteLine($"Audio: PID={pid} name={name} processResult=0x{hr:X8} state={state} volume={level:F3} muted={muted} AUMID={app}");
        });
    }
}
