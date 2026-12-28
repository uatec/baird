using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Baird.NewUi.Model;
using Baird.Services;

namespace Baird.NewUi.Screens
{
    /// <summary>How a Settings row is used: read only, pressed (OK), or stepped through (◂ ▸, OK steps on).</summary>
    public enum SettingKind { Info, Button, Choice }

    /// <summary>One Settings row: <paramref name="Value"/> is what the TV writes on its right (a choice without its ‹ › arrows).
    /// A <paramref name="TvOnly"/> row isn't listed on the phone.</summary>
    public sealed record SettingRow(string Id, string? Group, string Label, string Value, SettingKind Kind, SourceHealth? Dot = null, bool Steps = true, bool TvOnly = false);

    /// <summary>
    /// Settings without a screen: its rows, their values and what using one does. The TV's Settings page draws it and the phone's
    /// Settings tab lists the same rows, so the two can't drift. Call <see cref="Act"/> on the UI thread; <see cref="Changed"/> is raised
    /// there whenever a value changes (a check finishing, the sources answering).
    /// </summary>
    public sealed class SettingsModel
    {
        public const string Version = "version", RestartBaird = "restart", SystemUpdates = "system", RestartDevice = "reboot", Size = "size",
            Layout = "layout", GuideSpan = "guidespan", Subtitles = "subtitles", Autoplay = "autoplay", Saver = "saver", ConnectPhone = "phone", Phones = "phones",
            VoiceMonitor = "voicemonitor";

        private readonly SettingsOptions? _options;
        private readonly UpdateService? _updates;
        private readonly Action<double> _setScale;
        private readonly Func<Model.GuideLayout>? _getLayout;
        private readonly Action<Model.GuideLayout>? _setLayout;
        private readonly Func<TimeSpan>? _getSpan;
        private readonly Action<TimeSpan>? _setSpan;
        private readonly List<string> _order = new();
        private readonly Dictionary<string, SettingRow> _rows = new();
        private double _scale;
        private string? _latest;
        private bool _updating, _checking, _confirmDevice;

        public SettingsModel(double scale, Action<double> setScale, Func<Model.GuideLayout>? getGuideLayout = null, Action<Model.GuideLayout>? setGuideLayout = null,
            UpdateService? updates = null, SettingsOptions? options = null, Func<TimeSpan>? getGuideSpan = null, Action<TimeSpan>? setGuideSpan = null)
        {
            _scale = scale; _setScale = setScale; _getLayout = getGuideLayout; _setLayout = setGuideLayout; _updates = updates; _options = options;
            _getSpan = getGuideSpan; _setSpan = setGuideSpan;
            // About Baird: version and update, restart Baird.
            string? group = "About Baird";
            if (updates != null) { Add(Version, group, "Baird version", $"{updates.Current} · checking…", SettingKind.Button); group = null; _ = CheckAsync(); }
            else if (options?.About != null) { Add(Version, group, "Baird version", options.About, SettingKind.Info); group = null; }
            if (options?.RestartBaird != null) Add(RestartBaird, group, "Restart Baird", "OK to restart", SettingKind.Button);
            // About this system: waiting OS updates, restart the device.
            group = "About this system";
            if (options?.SystemUpdates != null) { Add(SystemUpdates, group, "System updates", "checking…", SettingKind.Button); group = null; _ = CheckSystemAsync(); }
            if (options?.RestartDevice != null) Add(RestartDevice, group, "Restart device", "OK to restart", SettingKind.Button);
            Add(Size, "Picture and sound", "Interface size", $"{_scale * 100:0}%", SettingKind.Choice);
            if (_getLayout != null && _setLayout != null) Add(Layout, null, "Guide layout", LayoutText(_getLayout()), SettingKind.Choice);
            if (_getSpan != null && _setSpan != null) Add(GuideSpan, null, "Guide shows", Model.GuideSpans.Text(_getSpan()), SettingKind.Choice);
            if (options != null)
            {
                Add(Subtitles, null, "Subtitles by default", OnOff(options.GetSubtitles()), SettingKind.Choice);
                Add(Autoplay, null, "Play the next episode automatically", OnOff(options.GetAutoplay()), SettingKind.Choice);
                if (options.GetScreensaverMinutes != null && options.SetScreensaverMinutes != null)
                    Add(Saver, null, "Screensaver in menus after", SaverText(options.GetScreensaverMinutes()), SettingKind.Choice);
            }
            if (options?.Phones != null)
            {
                Add(ConnectPhone, "Phones", "Connect a phone", "OK to show the codes", SettingKind.Button);
                Add(Phones, null, "Connected phones", PhonesText(options.Phones.Connected()), SettingKind.Button);
            }
            if (options?.VoiceMonitor != null)
            {
                Add(VoiceMonitor, "Voice", "Voice monitor", "OK to open", SettingKind.Button);
                _rows[VoiceMonitor] = _rows[VoiceMonitor] with { TvOnly = true };
            }
            if (options?.Sources != null)
            {
                group = "Sources";
                foreach (var name in options.SourceNames)
                {
                    Add("source:" + name, group, name, "Checking…", SettingKind.Info);
                    _rows["source:" + name] = _rows["source:" + name] with { Dot = SourceHealth.Off };
                    group = null;
                }
                Loaded = RefreshSourcesAsync();
            }
        }

        /// <summary>The rows, in order.</summary>
        public IReadOnlyList<SettingRow> Rows { get { lock (_rows) return _order.Select(id => _rows[id]).ToList(); } }

        /// <summary>The rows the phone's Settings tab lists.</summary>
        public IReadOnlyList<SettingRow> PhoneRows => Rows.Where(r => !r.TvOnly).ToList();

        /// <summary>A value changed (on the UI thread, or the caller's in tests).</summary>
        public event Action? Changed;

        /// <summary>The sources' last refresh.</summary>
        public Task Loaded { get; private set; } = Task.CompletedTask;

        public string UpdateText => Value(Version) ?? "";

        public string? Value(string id) { lock (_rows) return _rows.TryGetValue(id, out var r) ? r.Value : null; }

        public static string SaverText(int minutes) => minutes <= 0 ? "Never" : minutes % 60 == 0 ? $"{minutes / 60} hour{(minutes == 60 ? "" : "s")}" : $"{minutes} minutes";
        private static string PhonesText(int n) => n == 0 ? "None" : $"{n} · OK to forget {(n == 1 ? "it" : "them")}";
        private static string OnOff(bool on) => on ? "On" : "Off";
        private static string LayoutText(Model.GuideLayout l) => l == Model.GuideLayout.Columns ? "Channels across" : "Channels down";

        private void Add(string id, string? group, string label, string value, SettingKind kind)
        {
            _order.Add(id);
            _rows[id] = new SettingRow(id, group, label, value, kind);
        }

        private void Set(string id, string value, SourceHealth? dot = null)
        {
            lock (_rows)
            {
                if (!_rows.TryGetValue(id, out var r)) return;
                _rows[id] = r with { Value = value, Dot = dot ?? r.Dot };
            }
            Changed?.Invoke();
        }

        private static void OnUi(Action a) { if (Dispatcher.UIThread.CheckAccess()) a(); else Dispatcher.UIThread.Post(a); }

        /// <summary>Settings is shown again: read what may have changed elsewhere (the guide's own switch, phones connected, the sources).</summary>
        public void Refresh()
        {
            if (_getLayout != null) Set(Layout, LayoutText(_getLayout()));
            if (_getSpan != null) Set(GuideSpan, Model.GuideSpans.Text(_getSpan()));
            if (_options?.Phones != null) Set(Phones, PhonesText(_options.Phones.Connected()));
            if (_options?.Sources != null) Loaded = RefreshSourcesAsync();
        }

        /// <summary>Anything but OK on the device restart takes back its "press again".</summary>
        public void Leave(string? id)
        {
            if (_confirmDevice && id != RestartDevice) { _confirmDevice = false; Set(RestartDevice, "OK to restart"); }
        }

        /// <summary>
        /// Uses a row: <paramref name="op"/> is OK, or a step back or on (◂ ▸). False when the row doesn't take it. A device restart asks
        /// first (OK twice) unless <paramref name="confirmed"/> (the phone asked on the phone).
        /// </summary>
        public bool Act(string id, SettingOp op, bool confirmed = false)
        {
            Leave(id);
            switch (id)
            {
                case Version when op == SettingOp.Ok && _updates != null:
                    if (_updating) return true;
                    if (UpdateService.IsNewer(_latest, _updates.Current))
                    {
                        _updating = true;
                        Set(Version, $"Updating to {_latest}… Baird restarts by itself when it's ready");
                        _updates.StartUpdate();
                    }
                    else _ = CheckAsync();
                    return true;
                case RestartBaird when op == SettingOp.Ok:
                    Set(RestartBaird, "Restarting…");
                    _options!.RestartBaird!();
                    return true;
                case SystemUpdates when op == SettingOp.Ok:
                    Set(SystemUpdates, "checking…");
                    _ = CheckSystemAsync();
                    return true;
                case RestartDevice when op == SettingOp.Ok:
                    if (!_confirmDevice && !confirmed) { _confirmDevice = true; Set(RestartDevice, "Press OK again to restart the device"); }
                    else { _confirmDevice = false; Set(RestartDevice, "Restarting the device…"); _options!.RestartDevice!(); }
                    return true;
                case VoiceMonitor when op == SettingOp.Ok:
                    _options!.VoiceMonitor!();
                    return true;
                case ConnectPhone when op == SettingOp.Ok:
                    _options!.Phones!.Connect();
                    return true;
                case Phones when op == SettingOp.Ok:
                    if (_options!.Phones!.Connected() > 0) { _options.Phones.ForgetAll(); Set(Phones, "Forgotten · connect them again to use them"); }
                    return true;
                case Subtitles:
                    { var on = !_options!.GetSubtitles(); _options.SetSubtitles(on); Set(Subtitles, OnOff(on)); return true; }
                case Autoplay:
                    { var on = !_options!.GetAutoplay(); _options.SetAutoplay(on); Set(Autoplay, OnOff(on)); return true; }
                case Saver:
                    {
                        var choices = SettingsOptions.ScreensaverChoices;
                        var at = Array.IndexOf(choices, _options!.GetScreensaverMinutes!());
                        if (at < 0) at = Array.IndexOf(choices, 10);
                        at = (at + (op == SettingOp.Prev ? -1 : 1) + choices.Length) % choices.Length;
                        _options.SetScreensaverMinutes!(choices[at]);
                        Set(Saver, SaverText(choices[at]));
                        return true;
                    }
                case Size when op != SettingOp.Ok:
                    _scale = Math.Clamp(Math.Round(_scale + (op == SettingOp.Prev ? -0.1 : 0.1), 1), 0.8, 1.3);
                    Set(Size, $"{_scale * 100:0}%");
                    _setScale(_scale);
                    return true;
                case GuideSpan when _getSpan != null:
                    {
                        var next = Model.GuideSpans.Step(_getSpan(), op == SettingOp.Prev ? -1 : 1);
                        _setSpan!(next);
                        Set(GuideSpan, Model.GuideSpans.Text(next));
                        return true;
                    }
                case Layout when _getLayout != null:
                    {
                        var next = _getLayout() == Model.GuideLayout.Rows ? Model.GuideLayout.Columns : Model.GuideLayout.Rows;
                        _setLayout!(next);
                        Set(Layout, LayoutText(next));
                        return true;
                    }
            }
            return false;
        }

        private async Task RefreshSourcesAsync()
        {
            try
            {
                var statuses = await _options!.Sources!();
                OnUi(() => { foreach (var st in statuses) Set("source:" + st.Name, st.Text, st.Health); });
            }
            catch (Exception ex) { Console.WriteLine($"[Settings] Source status failed: {ex.Message}"); }
        }

        private async Task CheckAsync()
        {
            if (_updates == null || _checking) return;
            _checking = true;
            Set(Version, $"{_updates.Current} · checking…");
            _latest = await _updates.LatestAsync();
            _checking = false;
            if (_updating) return;
            if (_latest == null) Set(Version, $"{_updates.Current} · couldn't check for updates · OK to try again");
            else if (UpdateService.IsNewer(_latest, _updates.Current)) Set(Version, $"{_updates.Current} · {_latest} available · OK to update");
            else Set(Version, $"{_updates.Current} · up to date · OK to check again");
        }

        private async Task CheckSystemAsync()
        {
            var n = await _options!.SystemUpdates!();
            var text = n == null ? "couldn't check · OK to try again" : n == 0 ? "up to date" : n == 1 ? "1 update waiting" : $"{n} updates waiting";
            OnUi(() => Set(SystemUpdates, text));
        }
    }

    public enum SettingOp { Ok, Prev, Next }
}
