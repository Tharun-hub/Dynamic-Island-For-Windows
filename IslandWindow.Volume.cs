using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;

namespace WinIsland
{
    public partial class IslandWindow
    {
        readonly IAppVolumeService _volumeService;
        readonly DispatcherTimer _volumeRefresh = new DispatcherTimer(DispatcherPriority.Background)
            { Interval = TimeSpan.FromSeconds(2) };
        readonly DispatcherTimer _volumeWrite = new DispatcherTimer(DispatcherPriority.Background)
            { Interval = TimeSpan.FromMilliseconds(80) };
        string _volumeAppId;
        int _volumeGeneration;
        bool _volumeBusy, _volumeUpdating, _volumeDragging;
        float? _pendingVolume;

        void InitializeVolume()
        {
            _volumeRefresh.Tick += (_, _) => { if (!_volumeDragging) _ = RefreshVolumeAsync(); };
            _volumeWrite.Tick += (_, _) => { _volumeWrite.Stop(); _ = RefreshVolumeAsync(); };
        }

        internal void SetVolumeTarget(string appId)
        {
            _volumeGeneration++;
            _volumeAppId = appId;
            _pendingVolume = null;
            _volumeWrite.Stop();
            _volumeDragging = false;
            if (VolumeSlider.IsMouseCaptureWithin) Mouse.Capture(null);
            SetVolumeState(default);
            string name = appId != null && appId.IndexOf("Spotify", StringComparison.OrdinalIgnoreCase) >= 0 ? "Spotify"
                : appId != null && appId.IndexOf("AppleMusic", StringComparison.OrdinalIgnoreCase) >= 0 ? "Apple Music"
                : appId != null && appId.IndexOf("iTunes", StringComparison.OrdinalIgnoreCase) >= 0 ? "iTunes" : "App";
            VolumeLabel.Text = name + " volume";
            AutomationProperties.SetName(VolumeSlider, name + " app volume");
            UpdateVolumeActivity();
            if (_volumeRefresh.IsEnabled) _ = RefreshVolumeAsync();
        }

        void UpdateVolumeActivity()
        {
            bool active = !_closed && _expanded && IsVisible && _volumeAppId != null;
            if (active && !_volumeRefresh.IsEnabled)
            {
                _volumeRefresh.Start();
                _ = RefreshVolumeAsync();
            }
            else if (!active) _volumeRefresh.Stop();
        }

        internal async Task RefreshVolumeAsync()
        {
            if (_closed || _volumeBusy || _volumeAppId == null) return;
            _volumeBusy = true;
            int generation = _volumeGeneration;
            string appId = _volumeAppId;
            float? requested = _pendingVolume;
            _pendingVolume = null;
            try
            {
                // Capture the target before awaiting: a player switch must never
                // send an old drag's volume to the newly selected application.
                var state = requested.HasValue
                    ? await _volumeService.SetAsync(appId, requested.Value)
                    : await _volumeService.ReadAsync(appId);
                if (!_closed && generation == _volumeGeneration && !_pendingVolume.HasValue)
                    SetVolumeState(state, !_volumeDragging);
            }
            catch
            {
                if (!_closed && generation == _volumeGeneration) SetVolumeState(default);
            }
            finally
            {
                _volumeBusy = false;
                if (!_closed && _pendingVolume.HasValue) _volumeWrite.Start();
                else if (!_closed && generation != _volumeGeneration && _volumeRefresh.IsEnabled)
                    _ = RefreshVolumeAsync();
            }
        }

        void SetVolumeState(AppVolumeState state, bool updateValue = true)
        {
            _volumeUpdating = true;
            try
            {
                VolumeSlider.IsEnabled = state.Available;
                if (updateValue) VolumeSlider.Value = state.Available ? Math.Round(state.Level * 100) : 0;
                VolumeText.Text = !state.Available ? "—" : state.Muted ? "Muted" : Math.Round(VolumeSlider.Value) + "%";
                VolumeRow.ToolTip = !state.Available ? "App volume unavailable. Start playback in a supported desktop player."
                    : state.Muted ? "This app is muted in Windows Volume Mixer. Adjusting its level preserves that mute."
                    : "Volume for this app only · system volume stays unchanged";
            }
            finally { _volumeUpdating = false; }
        }

        void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_volumeUpdating || _closed || _volumeAppId == null || !VolumeSlider.IsEnabled) return;
            _pendingVolume = (float)(e.NewValue / 100);
            VolumeText.Text = Math.Round(e.NewValue) + "%";
            if (!_volumeWrite.IsEnabled) _volumeWrite.Start();
        }

        void OnVolumeDown(object sender, MouseButtonEventArgs e)
        {
            if (!VolumeSlider.IsEnabled || !VolumeSlider.CaptureMouse()) return;
            _volumeDragging = true;
            _collapse.Stop();
            SetVolumeFromPointer(e);
            e.Handled = true;
        }

        void SetVolumeFromPointer(MouseEventArgs e)
        {
            // Include half the thumb width so the endpoints align with the
            // visible thumb. Capture keeps dragging valid outside the island.
            if (VolumeSlider.ActualWidth <= 12) return;
            VolumeSlider.Value = Math.Clamp((e.GetPosition(VolumeSlider).X - 6) / (VolumeSlider.ActualWidth - 12), 0, 1) * 100;
        }
        void OnVolumeMove(object sender, MouseEventArgs e)
        {
            if (_volumeDragging) { SetVolumeFromPointer(e); e.Handled = true; }
        }
        void OnVolumeUp(object sender, MouseButtonEventArgs e)
        {
            if (!_volumeDragging) return;
            SetVolumeFromPointer(e);
            EndVolumeDrag();
            e.Handled = true;
        }
        void OnVolumeCaptureLost(object sender, MouseEventArgs e)
        {
            if (!VolumeSlider.IsMouseCaptureWithin) EndVolumeDrag();
        }
        void OnVolumeWheel(object sender, MouseWheelEventArgs e) => e.Handled = true;

        void EndVolumeDrag()
        {
            if (!_volumeDragging) return;
            _volumeDragging = false;
            if (VolumeSlider.IsMouseCaptured) VolumeSlider.ReleaseMouseCapture();
            if (_pendingVolume.HasValue) { _volumeWrite.Stop(); _ = RefreshVolumeAsync(); }
            if (!Island.IsMouseOver) ScheduleCollapse(450);
        }

        void StopVolume()
        {
            _volumeGeneration++;
            _pendingVolume = null;
            _volumeDragging = false;
            _volumeWrite.Stop();
            _volumeRefresh.Stop();
        }
    }
}
