using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Zapture;

public sealed record Cut(string FileName, double Duration, double Start, double End,
                         int Volume = 100, bool Muted = false)
{
    public string Name => Path.GetFileName(FileName);
    public static string Time(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.fff");
    public string Summary => $"{Time(Start)} – {Time(End)}   {(Muted ? "Muted" : Volume + "%")}";
    public double Gain => Muted ? 0 : Volume / 100.0;
    public bool Inside(double t) => t - Start >= .05 && End - t >= .05;
    public Cut[] Divide(double t) => Inside(t)
        ? new[] { this with { End = t }, this with { Start = t } }
        : throw new ArgumentOutOfRangeException(nameof(t));

    public MediaClip Apply(MediaClip source)
    {
        var clip = source.Clone();
        clip.TrimTimeFromStart = TimeSpan.FromSeconds(Start);
        clip.TrimTimeFromEnd = TimeSpan.FromSeconds(Duration - End);
        clip.Volume = Gain;
        return clip;
    }
}

public partial class Editor : Window
{
    readonly List<Cut> cuts = new();
    readonly string folder;
    bool updating, playing, busy;
    CancellationTokenSource cancel;
    int Index => List.SelectedIndex;
    Cut Current => Index >= 0 && Index < cuts.Count ? cuts[Index] : null;

    static async Task Verify()
    {
        var folder = Directory.CreateTempSubdirectory();
        async Task<string> Save(MediaComposition sequence, string name) {
            string path = Path.Combine(folder.FullName, name + ".mp4");
            File.WriteAllBytes(path, Array.Empty<byte>());
            var target = await StorageFile.GetFileFromPathAsync(path);
            var result = await sequence.RenderToFileAsync(target, MediaTrimmingPreference.Precise,
                MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p));
            if (result != TranscodeFailureReason.None) throw new IOException(result.ToString());
            return path;
        }
        var sequence = new MediaComposition();
        foreach (var color in new[] { new Windows.UI.Color { A=255, R=255 }, new Windows.UI.Color { A=255, B=255 } }) {
            var source = new MediaComposition();
            source.Clips.Add(MediaClip.CreateFromColor(color, TimeSpan.FromSeconds(3)));
            string path = await Save(source, sequence.Clips.Count.ToString());
            var clip = await Read(path);
            var cut = new Cut(path, clip.OriginalDuration.TotalSeconds, .5, 2, 40, sequence.Clips.Count == 1);
            var trimmed = cut.Apply(clip);
            if (Math.Abs(trimmed.Volume - cut.Gain) > .001) throw new Exception("Gain mismatch");
            sequence.Clips.Add(trimmed);
        }
        var output = await Read(await Save(sequence, "joined"));
        double seconds = output.OriginalDuration.TotalSeconds;
        File.WriteAllText("media-test.txt", "Reopened joined MP4, duration in seconds = " + seconds);
        if (Math.Abs(seconds - 3) > .15) throw new Exception("Wrong duration");
    }
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--self-test")
        {
            var cut = new Cut("sample.mp4", 12, 1, 10, 35);
            var pair = cut.Divide(4);
            if (pair[0].End != pair[1].Start || pair[1].Gain != .35 ||
                (cut with { Muted = true }).Gain != 0 || cut.Inside(10) ||
                pair.Sum(c => c.End - c.Start) != 9) return 1;
            var window = new Editor(null);
            window.Close();
            try { Task.Run(Verify).GetAwaiter().GetResult(); } catch(Exception e) { File.WriteAllText("media-test.txt",e.ToString()); return 2; }
            return 0;
        }
        return new Application().Run(new Editor(args.FirstOrDefault()));
    }

    Editor(string path)
    {
        InitializeComponent();
        folder = Directory.Exists(path) ? path : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        List.ItemsSource = cuts;
        Refresh(-1);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        timer.Tick += (_, _) => {
            if (!playing || Current == null) return;
            double t = Player.Position.TotalSeconds;
            if (t >= Current.End) { Advance(); return; }
            updating = true;
            Seek.Value = t;
            updating = false;
            ShowClock();
        };
        timer.Start();
        Closing += (_, e) => {
            if (busy) { e.Cancel = true; Status.Text = "Wait for the operation to finish or cancel export."; }
            else if (cuts.Count > 0 && MessageBox.Show(this, "Close the editor? The clip list and edits are kept only in this window.", "Zapture", MessageBoxButton.YesNo) != MessageBoxResult.Yes) e.Cancel = true;
        };
        Closed += (_, _) => { timer.Stop(); Player.Close(); };
    }

    void Refresh(int selected, bool load = true)
    {
        updating = true;
        List.Items.Refresh();
        List.SelectedIndex = selected;
        if (Current != null) List.ScrollIntoView(Current);
        Total.Text = $"Sequence   ·   {cuts.Count}   /   {Cut.Time(cuts.Sum(c => c.End - c.Start))}";
        Controls.IsEnabled = Current != null;
        Export.IsEnabled = !busy && cuts.Count > 0;
        updating = false;
        if (load) LoadClip();
    }

    void SelectClip(object sender, RoutedEventArgs e)
    {
        if (!updating) LoadClip();
    }

    void LoadClip()
    {
        Pause();
        if (Current == null) { Player.Close(); Player.Source = null; Clock.Text = ""; return; }
        updating = true;
        Seek.Maximum = Current.Duration;
        Seek.Value = Current.Start;
        Gain.Value = Current.Volume;
        Muted.IsChecked = Current.Muted;
        updating = false;
        Player.Source = new Uri(Current.FileName);
        Player.Pause();
        Player.Position = TimeSpan.FromSeconds(Current.Start);
        Audio();
        ShowClock();
    }

    void Opened(object sender, RoutedEventArgs e) => Player.Position = TimeSpan.FromSeconds(Seek.Value);
    void Failed(object sender, ExceptionRoutedEventArgs e) { Pause(); Status.Text = "Preview unavailable. Check the Windows codec for this file. " + e.ErrorException?.Message; }
    void Ended(object sender, RoutedEventArgs e) { if (playing) Advance(); }
    void ShowClock() => Clock.Text = Current == null ? "" : $"{Cut.Time(Seek.Value)}    /    {Cut.Time(Current.Duration)}";
    void SeekChanged(object sender, RoutedEventArgs e)
    {
        if (updating || Current == null) return;
        Player.Position = TimeSpan.FromSeconds(Seek.Value);
        ShowClock();
    }
    void Pause() { playing = false; Player.Pause(); PlayButton.Content = "Play"; }
    void Start() { playing = true; Player.Play(); PlayButton.Content = "Pause"; }
    void Play(object sender, RoutedEventArgs e)
    {
        if (playing) { Pause(); return; }
        if (Seek.Value < Current.Start || Seek.Value >= Current.End - .01) Seek.Value = Current.Start;
        Start();
    }
    void Advance()
    {
        Pause();
        if (Index + 1 < cuts.Count) { List.SelectedIndex++; List.ScrollIntoView(Current); Start(); }
        else Seek.Value = Current.End;
    }

    void Replace(Cut cut) { int i = Index; cuts[i] = cut; Refresh(i, false); }
    void Audio() { Player.Volume = Current.Gain; Level.Text = $"Volume   {Current.Volume}%"; }
    void VolumeChanged(object sender, RoutedEventArgs e)
    {
        if (updating || Current == null) return;
        Replace(Current with { Volume = (int)Gain.Value });
        Audio();
    }
    void Mute(object sender, RoutedEventArgs e) { Replace(Current with { Muted = Muted.IsChecked == true }); Audio(); }
    void MarkIn(object sender, RoutedEventArgs e)
    {
        Pause();
        if (Seek.Value <= Current.End - .05) Replace(Current with { Start = Seek.Value });
        else Status.Text = "Choose a start before the end.";
    }
    void MarkOut(object sender, RoutedEventArgs e)
    {
        Pause();
        if (Seek.Value >= Current.Start + .05) Replace(Current with { End = Seek.Value });
        else Status.Text = "Choose an end after the start.";
    }
    void ResetTrim(object sender, RoutedEventArgs e) => Replace(Current with { Start = 0, End = Current.Duration });
    void Split(object sender, RoutedEventArgs e)
    {
        Pause();
        if (!Current.Inside(Seek.Value)) { Status.Text = "Split inside the selected range, at least 50 ms from either end."; return; }
        int i = Index;
        var pair = Current.Divide(Seek.Value);
        cuts[i] = pair[0];
        cuts.Insert(i + 1, pair[1]);
        Refresh(i + 1);
    }
    void Move(int step)
    {
        int i = Index, j = i + step;
        if (i < 0 || j < 0 || j >= cuts.Count) return;
        (cuts[i], cuts[j]) = (cuts[j], cuts[i]);
        Refresh(j);
    }
    void Up(object sender, RoutedEventArgs e) => Move(-1);
    void Down(object sender, RoutedEventArgs e) => Move(1);
    void Remove(object sender, RoutedEventArgs e)
    {
        int i = Index;
        if (i < 0) return;
        cuts.RemoveAt(i);
        Refresh(Math.Min(i, cuts.Count - 1));
    }
    void Busy(bool value)
    {
        busy = value;
        Workspace.IsEnabled = Quality.IsEnabled = !value;
        Export.IsEnabled = !value && cuts.Count > 0;
        if (value) Pause();
    }
    static async Task<MediaClip> Read(string path) =>
        await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(path));

    async void Import(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { InitialDirectory = folder, Multiselect = true,
            Filter = "Videos|*.mp4;*.mov;*.m4v;*.wmv;*.avi;*.mkv|All files|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        Busy(true);
        int first = cuts.Count;
        try {
            foreach (string path in dialog.FileNames) {
                Status.Text = "Opening " + path;
                try {
                    var source = await Read(path);
                    double duration = source.OriginalDuration.TotalSeconds;
                    if (duration <= 0) throw new InvalidDataException("Empty video");
                    cuts.Add(new Cut(path, duration, 0, duration));
                } catch (Exception ex) { MessageBox.Show(this, path + Environment.NewLine + ex.Message, "Cannot add video"); }
            }
            Refresh(cuts.Count > first ? first : first - 1);
            Status.Text = "Move the playhead to set start, end or split. Export joins all clips in order.";
        } finally { Busy(false); }
    }
    void CancelExport(object sender, RoutedEventArgs e) => cancel?.Cancel();

    async void RenderVideo(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { InitialDirectory = folder, Filter = "MP4 video|*.mp4",
            FileName = "Zapture-edit-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".mp4", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true) return;
        string output = dialog.FileName;
        if (File.Exists(output) || !output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) {
            MessageBox.Show(this, "Choose a new MP4 filename. Existing files are protected."); return;
        }
        Busy(true);
        cancel = new CancellationTokenSource();
        Cancel.Visibility = Visibility.Visible;
        string temp = Path.Combine(Path.GetDirectoryName(output), Guid.NewGuid() + ".mp4");
        try {
            Status.Text = "Preparing clips…";
            var composition = new MediaComposition();
            foreach (var cut in cuts) {
                cancel.Token.ThrowIfCancellationRequested();
                composition.Clips.Add(cut.Apply(await Read(cut.FileName)));
            }
            var profile = MediaEncodingProfile.CreateMp4(Quality.SelectedIndex == 0 ? VideoEncodingQuality.HD1080p : VideoEncodingQuality.HD720p);
            var first = composition.Clips[0].GetVideoEncodingProperties();
            if (first.Height > first.Width) {
                uint w = profile.Video.Width;
                profile.Video.Width = profile.Video.Height;
                profile.Video.Height = w;
            }
            using (File.Create(temp)) {}
            var file = await StorageFile.GetFileFromPathAsync(temp);
            var session = cancel;
            var progress = new Progress<double>(p => { if (cancel == session) Status.Text = $"Exporting   {p:0}%"; });
            var result = await composition.RenderToFileAsync(file, MediaTrimmingPreference.Precise, profile)
                .AsTask(cancel.Token, progress);
            cancel.Token.ThrowIfCancellationRequested();
            if (result != TranscodeFailureReason.None || new FileInfo(temp).Length == 0)
                throw new IOException("Windows could not encode this sequence. " + result);
            File.Move(temp, output);
            Status.Text = "Saved   " + output;
        } catch (OperationCanceledException) { Status.Text = "Export cancelled."; }
        catch (Exception ex) { Status.Text = "Export failed."; MessageBox.Show(this, ex.Message, "Export failed"); }
        finally {
            try { File.Delete(temp); } catch (IOException) {} catch (UnauthorizedAccessException) {}
            cancel.Dispose(); cancel = null;
            Cancel.Visibility = Visibility.Collapsed;
            Busy(false);
        }
    }
}
