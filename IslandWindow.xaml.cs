using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace WinIsland
{
    public partial class IslandWindow : Window
    {
        const double CW = 190, CH = 34, EW = 400, EH = 160;
        const string SeekHint = "Click or drag to seek";
        static readonly Rect CompactRect = new Rect((EW - CW) / 2, 0, CW, CH);
        static readonly Rect ExpandedRect = new Rect(0, 0, EW, EH);

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);

        GlobalSystemMediaTransportControlsSessionManager _mgr;
        GlobalSystemMediaTransportControlsSession _session;
        readonly List<GlobalSystemMediaTransportControlsSession> _watchedSessions = new List<GlobalSystemMediaTransportControlsSession>();
        HwndSource _source;
        readonly DispatcherTimer _tick = new DispatcherTimer(DispatcherPriority.Background)
            { Interval = TimeSpan.FromMilliseconds(250) };
        readonly DispatcherTimer _collapse = new DispatcherTimer();
        readonly DispatcherTimer _idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        readonly DispatcherTimer _seekTimeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        bool _expanded, _playing, _eqOn, _closed;
        bool _dragging, _canSeek, _metadataRunning, _metadataPending;
        int _transitionVersion, _metadataVersion, _trackVersion, _seekVersion, _queuedUpdates;
        string _trackKey;
        MediaTimeline _timeline;
        double _playbackRate = 1;
        long _previewPosition;
        long? _pendingPosition;
        DateTimeOffset _pendingSince;
        int _lastPositionSecond = -1, _lastDurationSecond = -1;
        GlobalSystemMediaTransportControlsSession _dragSession;
        int _dragTrackVersion;

        public IslandWindow() : this(true) { }

        internal IslandWindow(bool initializeMedia, IAppVolumeService volumeService = null)
        {
            _volumeService = volumeService ?? new AppVolumeService();
            InitializeComponent();
            InitializeVolume();
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x00000080 | 0x08000000);
            _source = HwndSource.FromHwnd(hwnd);
            _source.AddHook(WndProc);
            PlaceWindow();

            _tick.Tick += (_, __) => UpdateProgress();
            _collapse.Tick += (_, __) =>
            {
                _collapse.Stop();
                if (!_dragging && !_volumeDragging && !Island.IsMouseOver && !Island.ContextMenu.IsOpen) SetExpanded(false);
            };
            _idle.Tick += (_, __) =>
            {
                _idle.Stop();
                if (_playing) return;
                if (_expanded || _dragging || _volumeDragging) _idle.Start(); else HideIsland();
            };
            _seekTimeout.Tick += (_, __) =>
            {
                _seekTimeout.Stop();
                _pendingPosition = null;
                ReadTimeline();
                SeekArea.ToolTip = "The player did not confirm the requested position";
                UpdateProgress();
            };
            Island.ContextMenu.Closed += (_, __) =>
            {
                if (!Island.IsMouseOver) ScheduleCollapse(450);
            };
            if (initializeMedia) _ = InitMediaAsync();
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x007E) PlaceWindow(); // WM_DISPLAYCHANGE
            return IntPtr.Zero;
        }

        void PlaceWindow()
        {
            // Keep the layered HWND fixed at the expanded size. Resizing it
            // after a collapse can briefly stretch/reposition the last frame.
            // Pixels outside IslandClip are fully transparent and pass clicks through.
            Left = (SystemParameters.PrimaryScreenWidth - EW) / 2;
            Top = 8;
        }

        void ShowIsland() { if (!IsVisible && !_closed) Show(); }

        void HideIsland()
        {
            _collapse.Stop();
            _idle.Stop();
            CancelSeek();
            SetExpanded(false, false);
            Hide();
            UpdateActivity();
        }

        void ScheduleCollapse(int milliseconds)
        {
            _collapse.Stop();
            _collapse.Interval = TimeSpan.FromMilliseconds(milliseconds);
            _collapse.Start();
        }

        static void AnimateDouble(Animatable target, DependencyProperty property, double value, int milliseconds)
        {
            double from = (double)target.GetValue(property);
            target.SetValue(property, value);
            target.BeginAnimation(property, milliseconds == 0 ? null : new DoubleAnimation(from, value,
                TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        }

        static void Fade(UIElement target, double value, int milliseconds)
        {
            double from = target.Opacity;
            target.Opacity = value;
            target.BeginAnimation(OpacityProperty, milliseconds == 0 ? null : new DoubleAnimation(from, value,
                TimeSpan.FromMilliseconds(milliseconds)) { FillBehavior = FillBehavior.Stop });
        }

        internal void SetExpanded(bool expand, bool animate = true)
        {
            if (_closed || (animate && _expanded == expand)) return;
            _expanded = expand;
            int version = ++_transitionVersion;
            int duration = animate && SystemParameters.ClientAreaAnimation ? (expand ? 280 : 220) : 0;

            Compact.Visibility = Expanded.Visibility = Visibility.Visible;
            Expanded.IsHitTestVisible = expand;
            // Only the clip animates: text and controls retain a fixed layout,
            // including when a hover reverses an in-progress transition.
            Rect from = IslandClip.Rect;
            Rect to = expand ? ExpandedRect : CompactRect;
            IslandClip.Rect = to;
            AnimateDouble(IslandClip, RectangleGeometry.RadiusXProperty, expand ? 28 : 17, duration);
            AnimateDouble(IslandClip, RectangleGeometry.RadiusYProperty, expand ? 28 : 17, duration);
            Fade(Expanded, expand ? 1 : 0, duration == 0 ? 0 : (expand ? 160 : 90));
            Fade(Compact, expand ? 0 : 1, duration == 0 ? 0 : 120);

            if (duration == 0)
            {
                IslandClip.BeginAnimation(RectangleGeometry.RectProperty, null);
                FinishTransition(version);
            }
            else
            {
                var animation = new RectAnimation(from, to, TimeSpan.FromMilliseconds(duration))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
                animation.Completed += (_, __) => FinishTransition(version);
                IslandClip.BeginAnimation(RectangleGeometry.RectProperty, animation, HandoffBehavior.SnapshotAndReplace);
            }
            if (expand) { ReadTimeline(); UpdateProgress(); }
            UpdateActivity();
        }

        void FinishTransition(int version)
        {
            if (_closed || version != _transitionVersion) return;
            IslandClip.BeginAnimation(RectangleGeometry.RectProperty, null);
            IslandClip.BeginAnimation(RectangleGeometry.RadiusXProperty, null);
            IslandClip.BeginAnimation(RectangleGeometry.RadiusYProperty, null);
            Expanded.BeginAnimation(OpacityProperty, null);
            Compact.BeginAnimation(OpacityProperty, null);
            Expanded.Visibility = _expanded ? Visibility.Visible : Visibility.Hidden;
            Compact.Visibility = _expanded ? Visibility.Hidden : Visibility.Visible;
            UpdateActivity();
        }

        void Peek() { SetExpanded(true); ScheduleCollapse(3000); }
        void UpdateActivity()
        {
            if (!_closed && IsVisible && _expanded && _playing && !_dragging) _tick.Start(); else _tick.Stop();
            SetEq(!_closed && IsVisible && _playing && !_expanded);
            UpdateVolumeActivity();
        }

        void OnEnter(object sender, MouseEventArgs e) { _collapse.Stop(); SetExpanded(true); }
        void OnLeave(object sender, MouseEventArgs e) { if (_expanded && !_dragging && !_volumeDragging) ScheduleCollapse(450); }
        void OnQuit(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

        void SetEq(bool on)
        {
            if (on == _eqOn) return;
            _eqOn = on;
            AnimateBar((ScaleTransform)Bar1.RenderTransform, on, 370);
            AnimateBar((ScaleTransform)Bar2.RenderTransform, on, 480);
            AnimateBar((ScaleTransform)Bar3.RenderTransform, on, 590);
        }

        static void AnimateBar(ScaleTransform transform, bool on, int duration)
        {
            if (!on)
            {
                transform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                transform.ScaleY = 0.3;
                return;
            }
            var animation = new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(duration))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            Timeline.SetDesiredFrameRate(animation, 30);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }

        async Task InitMediaAsync()
        {
            try
            {
                var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                if (_closed) return;
                _mgr = manager;
                _mgr.SessionsChanged += OnSessions;
                _mgr.CurrentSessionChanged += OnCurrentSession;
                PickSession();
            }
            catch (Exception ex) { Trace.TraceWarning("Media controls unavailable: {0}", ex.Message); }
        }

        void OnSessions(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) => QueueUpdate(1);
        void OnCurrentSession(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) => QueueUpdate(1);
        void OnProps(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) { if (ReferenceEquals(sender, _session)) QueueUpdate(2); }
        void OnPlayback(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) { if (ReferenceEquals(sender, _session)) QueueUpdate(4); }
        void OnAnyPlayback(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => QueueUpdate(1);
        void OnTimeline(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) { if (ReferenceEquals(sender, _session)) QueueUpdate(8); }

        // Notifications arrive on worker threads, often in bursts. Coalesce
        // them into one UI dispatch without a recurring polling timer.
        void QueueUpdate(int flags)
        {
            if (_closed || Dispatcher.HasShutdownStarted) return;
            if (Interlocked.Or(ref _queuedUpdates, flags) != 0) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                int updates = Interlocked.Exchange(ref _queuedUpdates, 0);
                if (_closed) return;
                if ((updates & 1) != 0) PickSession();
                if ((updates & 2) != 0) RequestMetadata();
                if ((updates & 4) != 0) ReadPlayback();
                if ((updates & 8) != 0) ReadTimeline();
                UpdateProgress();
            }));
        }

        void PickSession()
        {
            if (_mgr == null || _closed) return;
            try
            {
                var sessions = _mgr.GetSessions();
                WatchSessions(sessions);
                var current = _mgr.GetCurrentSession();
                GlobalSystemMediaTransportControlsSession pick = null;
                int bestPriority = -1;
                foreach (var session in sessions)
                {
                    try
                    {
                        int priority = MediaSessionSelection.Priority(session.SourceAppUserModelId,
                            session.GetPlaybackInfo().PlaybackStatus,
                            ReferenceEquals(session, current), ReferenceEquals(session, _session));
                        if (priority > bestPriority) { bestPriority = priority; pick = session; }
                    }
                    catch (Exception ex) { Trace.TraceWarning("Media session unavailable: {0}", ex.Message); }
                }
                BindSession(pick);
            }
            catch (Exception ex) { Trace.TraceWarning("Media session changed: {0}", ex.Message); }
        }

        void WatchSessions(IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions)
        {
            // Windows need not change its current-session pointer when an
            // already-open player starts playing. Watch all sessions, without
            // polling, so Spotify can take over from a paused Apple Music app.
            for (int index = _watchedSessions.Count - 1; index >= 0; index--)
            {
                var watched = _watchedSessions[index];
                bool present = false;
                foreach (var session in sessions)
                    if (ReferenceEquals(session, watched)) { present = true; break; }
                if (present) continue;
                UnwatchSession(watched);
                _watchedSessions.RemoveAt(index);
            }
            foreach (var session in sessions)
            {
                bool watched = false;
                foreach (var existing in _watchedSessions)
                    if (ReferenceEquals(existing, session)) { watched = true; break; }
                if (watched) continue;
                try
                {
                    session.PlaybackInfoChanged += OnAnyPlayback;
                    _watchedSessions.Add(session);
                }
                catch (Exception ex) { Trace.TraceWarning("Cannot observe media session: {0}", ex.Message); }
            }
        }

        void UnwatchSession(GlobalSystemMediaTransportControlsSession session)
        {
            try { session.PlaybackInfoChanged -= OnAnyPlayback; }
            catch (Exception ex) { Trace.TraceWarning("Media session already closed: {0}", ex.Message); }
        }

        internal void BindSession(GlobalSystemMediaTransportControlsSession session)
        {
            // App IDs are not session IDs; reconnect even when the same player restarts.
            if (ReferenceEquals(session, _session)) return;
            DetachSession();
            _session = session;
            SetVolumeTarget(session?.SourceAppUserModelId);
            _trackKey = null;
            _trackVersion++;
            _metadataVersion++;
            CancelSeek();
            _timeline = default;
            _canSeek = false;
            ArtBrush.ImageSource = CArtBrush.ImageSource = null;
            TitleText.Text = ArtistText.Text = "";
            if (session == null)
            {
                _playing = false;
                HideIsland();
                return;
            }
            session.MediaPropertiesChanged += OnProps;
            session.PlaybackInfoChanged += OnPlayback;
            session.TimelinePropertiesChanged += OnTimeline;
            ReadPlayback();
            ReadTimeline();
            RequestMetadata();
        }

        void DetachSession()
        {
            if (_session == null) return;
            // A player can exit before its final SessionsChanged notification.
            // Failed unsubscription must not prevent binding its replacement.
            try { _session.MediaPropertiesChanged -= OnProps; }
            catch (Exception ex) { Trace.TraceWarning("Media properties source closed: {0}", ex.Message); }
            try { _session.PlaybackInfoChanged -= OnPlayback; }
            catch (Exception ex) { Trace.TraceWarning("Playback source closed: {0}", ex.Message); }
            try { _session.TimelinePropertiesChanged -= OnTimeline; }
            catch (Exception ex) { Trace.TraceWarning("Timeline source closed: {0}", ex.Message); }
        }

        void ReadPlayback()
        {
            if (_session == null || _closed) return;
            try
            {
                var info = _session.GetPlaybackInfo();
                _playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                _playbackRate = info.PlaybackRate ?? 1;
                if (!double.IsFinite(_playbackRate)) _playbackRate = 1;
                _canSeek = info.Controls.IsPlaybackPositionEnabled;
                PlayText.Text = _playing ? "\uE769" : "\uE768";
                ReadTimeline();
                if (_playing) { _idle.Stop(); ShowIsland(); }
                else if (IsVisible && !_idle.IsEnabled) _idle.Start();
                UpdateActivity();
                UpdateProgress();
            }
            catch (Exception ex) { Trace.TraceWarning("Playback unavailable: {0}", ex.Message); }
        }

        void RequestMetadata()
        {
            _metadataVersion++;
            _metadataPending = true;
            if (!_metadataRunning) _ = RefreshMetadataAsync();
        }

        async Task RefreshMetadataAsync()
        {
            _metadataRunning = true;
            try
            {
                while (_metadataPending && !_closed)
                {
                    _metadataPending = false;
                    var session = _session;
                    int version = _metadataVersion;
                    if (session == null) continue;
                    try
                    {
                        var properties = await session.TryGetMediaPropertiesAsync();
                        if (!IsCurrent(session, version)) continue;
                        string key = properties.Title + "\0" + properties.Artist + "\0" + properties.AlbumTitle + "\0" + properties.TrackNumber;
                        bool changed = key != _trackKey;
                        if (!changed) continue;
                        _trackKey = key;
                        _trackVersion++;
                        CancelSeek();
                        TitleText.Text = string.IsNullOrEmpty(properties.Title) ? "Unknown" : properties.Title;
                        ArtistText.Text = properties.Artist ?? "";
                        ArtBrush.ImageSource = CArtBrush.ImageSource = null;
                        ReadTimeline();
                        UpdateProgress();
                        if (_playing) { ShowIsland(); Peek(); }

                        var thumbnail = properties.Thumbnail;
                        var artwork = await Task.Run(() => LoadArtAsync(thumbnail));
                        if (IsCurrent(session, version)) ArtBrush.ImageSource = CArtBrush.ImageSource = artwork;
                        else if (ReferenceEquals(session, _session) && key == _trackKey)
                            _trackKey = null; // Allow the newer metadata event to reload artwork.
                    }
                    catch (Exception ex) { Trace.TraceWarning("Metadata unavailable: {0}", ex.Message); }
                }
            }
            finally { _metadataRunning = false; }
        }

        bool IsCurrent(GlobalSystemMediaTransportControlsSession session, int version) =>
            !_closed && ReferenceEquals(session, _session) && version == _metadataVersion;

        static async Task<BitmapImage> LoadArtAsync(IRandomAccessStreamReference reference)
        {
            if (reference == null) return null;
            try
            {
                using var randomAccess = await reference.OpenReadAsync();
                // Decode directly from a bounded stream, without copying the
                // whole encoded image into an additional MemoryStream.
                if (randomAccess.Size > 8 * 1024 * 1024) return null;
                using var stream = randomAccess.AsStreamForRead();
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 144;
                bitmap.DecodePixelHeight = 144;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch { return null; }
        }

        void ReadTimeline()
        {
            if (_session == null || _closed) return;
            try
            {
                var value = _session.GetTimelineProperties();
                _timeline = new MediaTimeline(value.StartTime.Ticks, value.EndTime.Ticks, value.Position.Ticks,
                    value.MinSeekTime.Ticks, value.MaxSeekTime.Ticks, value.LastUpdatedTime);
                // A successful command may precede the updated timeline event.
                if (_pendingPosition.HasValue &&
                    Math.Abs(_timeline.Position - _pendingPosition.Value) < TimeSpan.TicksPerSecond * 2)
                {
                    _pendingPosition = null;
                    _seekTimeout.Stop();
                }
                UpdateSeekAvailability();
            }
            catch
            {
                _canSeek = false;
                UpdateSeekAvailability();
            }
        }

        void UpdateSeekAvailability()
        {
            bool enabled = _canSeek && _timeline.CanSeek;
            if (!enabled && _dragging) CancelSeek();
            SeekArea.Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
            SeekArea.Opacity = enabled ? 1 : 0.45;
            SeekArea.ToolTip = enabled ? SeekHint : "This player or track does not support seeking";
        }

        static string FormatSeconds(int seconds) => (seconds / 60) + ":" + (seconds % 60).ToString("00");

        void UpdateProgress()
        {
            if (_closed) return;
            long position = _dragging ? _previewPosition : _pendingPosition.HasValue
                ? Math.Clamp(_pendingPosition.Value + (_playing ? (long)((DateTimeOffset.UtcNow - _pendingSince).Ticks * _playbackRate) : 0), _timeline.Start, _timeline.End)
                : _timeline.PositionAt(DateTimeOffset.UtcNow, _playing, _playbackRate);
            int seconds = (int)Math.Max(0, (position - _timeline.Start) / TimeSpan.TicksPerSecond);
            int duration = (int)(_timeline.Duration / TimeSpan.TicksPerSecond);
            if (seconds != _lastPositionSecond) { _lastPositionSecond = seconds; PosText.Text = FormatSeconds(seconds); }
            if (duration != _lastDurationSecond) { _lastDurationSecond = duration; DurText.Text = duration > 0 ? FormatSeconds(duration) : "--:--"; }
            ProgressScale.ScaleX = _timeline.Fraction(position);
        }

        void PreviewSeek(MouseEventArgs e)
        {
            if (SeekArea.ActualWidth <= 0) return;
            _previewPosition = _timeline.SeekTarget(e.GetPosition(SeekArea).X / SeekArea.ActualWidth);
            UpdateProgress();
        }

        void OnSeekDown(object sender, MouseButtonEventArgs e)
        {
            ReadPlayback();
            if (_session == null || !_canSeek || !_timeline.CanSeek || SeekArea.ActualWidth <= 0) return;
            if (!SeekArea.CaptureMouse()) return;
            _dragging = true;
            _dragSession = _session;
            _dragTrackVersion = _trackVersion;
            _collapse.Stop();
            _seekTimeout.Stop();
            _pendingPosition = null;
            ++_seekVersion;
            SeekArea.ToolTip = SeekHint;
            PreviewSeek(e);
            UpdateActivity();
            e.Handled = true;
        }

        void OnSeekMove(object sender, MouseEventArgs e) { if (_dragging) { PreviewSeek(e); e.Handled = true; } }

        async void OnSeekUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            PreviewSeek(e);
            long position = _previewPosition;
            var session = _dragSession;
            int track = _dragTrackVersion;
            _dragging = false;
            _dragSession = null;
            SeekArea.ReleaseMouseCapture();
            e.Handled = true;
            UpdateActivity();
            if (!Island.IsMouseOver) ScheduleCollapse(450);
            if (ReferenceEquals(session, _session) && track == _trackVersion) await SeekAsync(session, position, track);
        }

        async Task SeekAsync(GlobalSystemMediaTransportControlsSession session, long position, int track)
        {
            int version = ++_seekVersion;
            _pendingPosition = position;
            _pendingSince = DateTimeOffset.UtcNow;
            _seekTimeout.Stop();
            _seekTimeout.Start();
            UpdateProgress();
            bool accepted;
            try { accepted = await session.TryChangePlaybackPositionAsync(position); }
            catch { accepted = false; }
            if (_closed || version != _seekVersion || track != _trackVersion || !ReferenceEquals(session, _session)) return;
            if (!accepted)
            {
                _pendingPosition = null;
                _seekTimeout.Stop();
                ReadTimeline();
                SeekArea.ToolTip = "The player could not seek to that position";
                UpdateProgress();
            }
        }

        void OnSeekCaptureLost(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            CancelSeek();
            UpdateProgress();
            if (!Island.IsMouseOver) ScheduleCollapse(450);
        }

        void OnSeekSizeChanged(object sender, SizeChangedEventArgs e) => UpdateProgress();

        void CancelSeek()
        {
            _dragging = false;
            _dragSession = null;
            _pendingPosition = null;
            _seekVersion++;
            _seekTimeout.Stop();
            if (SeekArea.IsMouseCaptured) SeekArea.ReleaseMouseCapture();
            UpdateActivity();
        }

        async void OnPrev(object sender, MouseButtonEventArgs e) { try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch { } }
        async void OnPlay(object sender, MouseButtonEventArgs e) { try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch { } }
        async void OnNext(object sender, MouseButtonEventArgs e) { try { if (_session != null) await _session.TrySkipNextAsync(); } catch { } }

        protected override void OnClosed(EventArgs e)
        {
            _closed = true;
            StopVolume();
            _metadataVersion++;
            CancelSeek();
            _tick.Stop();
            _collapse.Stop();
            _idle.Stop();
            _seekTimeout.Stop();
            DetachSession();
            _session = null;
            foreach (var session in _watchedSessions) UnwatchSession(session);
            _watchedSessions.Clear();
            if (_mgr != null)
            {
                _mgr.SessionsChanged -= OnSessions;
                _mgr.CurrentSessionChanged -= OnCurrentSession;
                _mgr = null;
            }
            _source?.RemoveHook(WndProc);
            ArtBrush.ImageSource = CArtBrush.ImageSource = null;
            base.OnClosed(e);
        }
    }
}
