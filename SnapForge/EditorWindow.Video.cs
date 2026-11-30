using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using IOFile = System.IO.File;
using IOPath = System.IO.Path;

namespace SnapForge
{
    /// <summary>Video playback, trimming and export inside the editor.</summary>
    public partial class EditorWindow
    {
        bool _isVideo, _playing, _sliderUpdating, _busy;
        TimeSpan _duration, _trimIn, _trimOut;
        DispatcherTimer _videoTimer;

        bool IsTrimmed => _trimIn > TimeSpan.FromMilliseconds(50) || _trimOut < _duration - TimeSpan.FromMilliseconds(50);
        static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.f") : t.ToString(@"m\:ss\.f");

        void OpenVideo(string path)
        {
            CommitTextEdit();
            SaveIfDirty();
            CloseVideo();
            _path = path;
            _isVideo = true;
            _dirty = false;
            Board.Clear();
            ShowVideoUi(true);
            _duration = _trimIn = _trimOut = TimeSpan.Zero;
            VideoInfo.Text = "Loading…";
            Player.Source = new Uri(path);
            Player.Play();
            Player.Pause();
            Title = $"{IOPath.GetFileNameWithoutExtension(path)} — SnapForge Editor";
            StatusLeft.Text = "Video";
            StatusRight.Text = "Saved to library";

            if (_videoTimer == null)
            {
                _videoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                _videoTimer.Tick += (s, e) =>
                {
                    if (_playing && Player.Position >= _trimOut)
                    {
                        Player.Pause();
                        _playing = false;
                        Player.Position = _trimOut;
                    }
                    UpdateVideoUi();
                };
            }
            _videoTimer.Start();

            var item = _items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
            if (item == null) { RefreshTray(); item = _items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)); }
            _suppressTray = true;
            TrayList.SelectedItem = item;
            if (item != null) TrayList.ScrollIntoView(item);
            _suppressTray = false;
        }

        void CloseVideo()
        {
            if (!_isVideo) return;
            _videoTimer?.Stop();
            Player.Stop();
            Player.Close();
            Player.Source = null;
            _isVideo = false;
            _playing = false;
            ShowVideoUi(false);
        }

        void ShowVideoUi(bool video)
        {
            VideoPanel.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
            EffectsButton.IsEnabled = !video;
            UndoButton.IsEnabled = !video && Board.CanUndo;
            RedoButton.IsEnabled = !video && Board.CanRedo;
            ZoomBar.Visibility = video ? Visibility.Collapsed : Visibility.Visible;
            if (video) EmptyHint.Visibility = Visibility.Collapsed;
            else UpdateEmptyState();
        }

        void Player_MediaOpened(object sender, RoutedEventArgs e)
        {
            _duration = Player.NaturalDuration.HasTimeSpan ? Player.NaturalDuration.TimeSpan : TimeSpan.Zero;
            _trimIn = TimeSpan.Zero;
            _trimOut = _duration;
            VideoSlider.Minimum = 0;
            VideoSlider.Maximum = Math.Max(0.1, _duration.TotalSeconds);
            VideoSlider.SmallChange = 0.1;
            VideoSlider.LargeChange = 1;
            long bytes = 0;
            try { bytes = new System.IO.FileInfo(_path).Length; } catch { }
            VideoInfo.Text = $"{Player.NaturalVideoWidth} × {Player.NaturalVideoHeight}   •   {Fmt(_duration)}   •   {bytes / 1048576.0:0.0} MB   •   " +
                             "Space play/pause · I / O mark in/out · ←/→ step";
            UpdateVideoUi();
        }

        void Player_MediaEnded(object sender, RoutedEventArgs e)
        {
            _playing = false;
            Player.Pause();
            UpdateVideoUi();
        }

        void Player_MediaFailed(object sender, ExceptionRoutedEventArgs e) =>
            VideoInfo.Text = "This video can't be played: " + e.ErrorException?.Message;

        void UpdateVideoUi()
        {
            if (!_isVideo) return;
            _sliderUpdating = true;
            VideoSlider.Value = Player.Position.TotalSeconds;
            VideoSlider.SelectionStart = _trimIn.TotalSeconds;
            VideoSlider.SelectionEnd = _trimOut.TotalSeconds;
            _sliderUpdating = false;
            VideoTime.Text = $"{Fmt(Player.Position)} / {Fmt(_duration)}";
            PlayButton.Content = _playing ? "❚❚ Pause" : "▶ Play";
            TrimText.Text = IsTrimmed ? $"Keeping {Fmt(_trimIn)} – {Fmt(_trimOut)}  ({Fmt(_trimOut - _trimIn)})" : "Not trimmed";
        }

        void TogglePlay()
        {
            if (!_isVideo) return;
            if (_playing)
            {
                Player.Pause();
                _playing = false;
            }
            else
            {
                if (Player.Position >= _trimOut - TimeSpan.FromMilliseconds(60) || Player.Position < _trimIn) Player.Position = _trimIn;
                Player.Play();
                _playing = true;
            }
            UpdateVideoUi();
        }

        void Seek(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            if (t > _duration) t = _duration;
            Player.Position = t;
            UpdateVideoUi();
        }

        void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();

        void VideoSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_sliderUpdating || !_isVideo) return;
            Player.Position = TimeSpan.FromSeconds(e.NewValue);
            VideoTime.Text = $"{Fmt(Player.Position)} / {Fmt(_duration)}";
        }

        void MarkIn()
        {
            _trimIn = Player.Position;
            if (_trimIn >= _trimOut) _trimOut = _duration;
            UpdateVideoUi();
        }

        void MarkOut()
        {
            _trimOut = Player.Position;
            if (_trimOut <= _trimIn) _trimIn = TimeSpan.Zero;
            UpdateVideoUi();
        }

        void MarkIn_Click(object sender, RoutedEventArgs e) => MarkIn();
        void MarkOut_Click(object sender, RoutedEventArgs e) => MarkOut();
        void ResetTrim_Click(object sender, RoutedEventArgs e) { _trimIn = TimeSpan.Zero; _trimOut = _duration; UpdateVideoUi(); }

        async Task RunBusy(string status, Func<Task> work)
        {
            if (_busy) return;
            _busy = true;
            Cursor = Cursors.Wait;
            StatusLeft.Text = status;
            try { await work(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "SnapForge"); StatusLeft.Text = "Failed: " + ex.Message; }
            finally { _busy = false; Cursor = null; }
        }

        async void SaveVideo_Click(object sender, RoutedEventArgs e) => await SaveVideoAs(false);
        async void ExportGif_Click(object sender, RoutedEventArgs e) => await SaveVideoAs(true);

        async Task SaveVideoAs(bool gif)
        {
            if (!_isVideo) return;
            if (_playing) TogglePlay();
            var dlg = new SaveFileDialog
            {
                Filter = gif ? "Animated GIF|*.gif" : "MP4 video|*.mp4|Animated GIF|*.gif",
                FileName = IOPath.GetFileNameWithoutExtension(_path) + (IsTrimmed ? " (trimmed)" : ""),
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            };
            if (dlg.ShowDialog(this) != true) return;
            string dst = dlg.FileName;
            if (dst.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            {
                if ((_trimOut - _trimIn).TotalSeconds > 30 &&
                    MessageBox.Show(this, "GIFs longer than 30 seconds get very large. Continue anyway?", "Export GIF", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                    return;
                await RunBusy("Exporting GIF…", async () =>
                {
                    await VideoTools.ExportGifAsync(_path, dst, _trimIn, _trimOut, 10, 800,
                        new Progress<double>(p => StatusLeft.Text = $"Exporting GIF… {p:P0}"));
                    StatusLeft.Text = "Saved " + dst;
                });
            }
            else
            {
                await RunBusy(IsTrimmed ? "Saving trimmed video…" : "Saving video…", async () =>
                {
                    if (IsTrimmed) await VideoTools.TrimAsync(_path, dst, _trimIn, _trimOut);
                    else IOFile.Copy(_path, dst, true);
                    StatusLeft.Text = "Saved " + dst;
                });
            }
        }

        async void TrimToLibrary_Click(object sender, RoutedEventArgs e)
        {
            if (!_isVideo) return;
            if (!IsTrimmed) { MessageBox.Show(this, "Use Mark in / Mark out to choose the part to keep first.", "SnapForge"); return; }
            if (_playing) TogglePlay();
            string src = _path;
            await RunBusy("Trimming…", async () =>
            {
                string dst = Library.NewVideoPath(" (trimmed)");
                await VideoTools.TrimAsync(src, dst, _trimIn, _trimOut);
                Library.SaveVideoThumbnail(dst, await VideoTools.GetFrameAsync(dst, TimeSpan.Zero, 264));
                RefreshTray();
                OpenDocument(dst);
            });
        }

        async void GrabFrame_Click(object sender, RoutedEventArgs e)
        {
            if (!_isVideo) return;
            if (_playing) TogglePlay();
            var at = Player.Position;
            await RunBusy("Grabbing frame…", async () =>
            {
                var bmp = await VideoTools.GetFrameAsync(_path, at);
                var p = Library.CreateNew(bmp);
                RefreshTray();
                OpenDocument(p);
            });
        }

        async Task VideoGrabText()
        {
            var at = Player.Position;
            await RunBusy("Recognizing text in this frame…", async () =>
            {
                var bmp = await VideoTools.GetFrameAsync(_path, at);
                string text = await OcrHelper.RecognizeAsync(bmp);
                StatusLeft.Text = "Video";
                if (string.IsNullOrWhiteSpace(text)) { MessageBox.Show(this, "No text was found in this frame.", "Grab Text"); return; }
                ClipboardHelper.SetText(text);
                ShowTextResult(text);
            });
        }

        void CopyVideoFile()
        {
            try
            {
                Clipboard.SetFileDropList(new StringCollection { _path });
                StatusLeft.Text = "Copied the video file — paste it into Explorer, chat apps or email";
            }
            catch (Exception ex) { StatusLeft.Text = "Clipboard is busy: " + ex.Message; }
        }

        void VideoShow_Click(object sender, RoutedEventArgs e) =>
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_path}\"") { UseShellExecute = true });

        bool HandleVideoKey(KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            switch (e.Key)
            {
                case Key.Space: TogglePlay(); return true;
                case Key.I: MarkIn(); return true;
                case Key.O when !ctrl: MarkOut(); return true;
                case Key.Left: Seek(Player.Position - TimeSpan.FromSeconds(shift ? 5 : 0.5)); return true;
                case Key.Right: Seek(Player.Position + TimeSpan.FromSeconds(shift ? 5 : 0.5)); return true;
                case Key.Home: Seek(_trimIn); return true;
                case Key.End: Seek(_trimOut); return true;
                case Key.C when ctrl: CopyVideoFile(); return true;
                case Key.S when ctrl: _ = SaveVideoAs(false); return true;
                case Key.O when ctrl: Open_Click(null, null); return true;
            }
            return false;
        }
    }
}
