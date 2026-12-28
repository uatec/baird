using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Baird.NewUi.Core;
using Baird.NewUi.Screens;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>Settings › Voice monitor and its page.</summary>
    public class VoiceMonitorTests
    {
        private int _opened;

        private SettingsOptions Options(bool voice) => new(() => true, _ => { }, () => true, _ => { },
            VoiceMonitor: voice ? () => _opened++ : null);

        [AvaloniaFact]
        public void With_voice_configured_settings_has_a_row_that_opens_the_monitor()
        {
            var model = new SettingsModel(1.0, _ => { }, options: Options(voice: true));

            var row = model.Rows.Single(r => r.Id == SettingsModel.VoiceMonitor);
            Assert.Equal(("Voice", "Voice monitor", "OK to open", SettingKind.Button), (row.Group, row.Label, row.Value, row.Kind));
            Assert.True(model.Act(row.Id, SettingOp.Ok));
            Assert.Equal(1, _opened);
        }

        [AvaloniaFact]
        public void Without_voice_there_is_no_row() =>
            Assert.DoesNotContain(new SettingsModel(1.0, _ => { }, options: Options(voice: false)).Rows, r => r.Id == SettingsModel.VoiceMonitor);

        [AvaloniaFact]
        public void The_phones_settings_leave_the_row_out()
        {
            var model = new SettingsModel(1.0, _ => { }, options: Options(voice: true));

            Assert.Equal(model.Rows.Where(r => r.Id != SettingsModel.VoiceMonitor), model.PhoneRows);
        }

        [AvaloniaFact]
        public void The_page_shows_the_wake_word_and_the_log_as_it_grows()
        {
            var log = new VoiceLog(() => new DateTimeOffset(2026, 12, 28, 21, 4, 12, TimeSpan.Zero));
            log.Add("Wake word heard");
            var page = new VoiceMonitorPage(log, new MicLevel(null, "baird-no-such-recorder"), "hey_jarvis", wakeOn: true);
            page.OnShow();

            log.Add("Nothing said");
            Dispatcher.UIThread.RunJobs();

            var texts = Texts(page);
            Assert.Contains("Wake word: hey_jarvis · on", texts);
            Assert.Equal(new[] { "21:04:12  Wake word heard", "21:04:12  Nothing said" }, texts.Where(t => t.StartsWith("21:")));
            Assert.False(page.OnAction(UiAction.Back, false));
            Assert.True(page.OnAction(UiAction.Ok, false));
            page.Destroy();
        }

        [AvaloniaFact]
        public async Task A_microphone_that_cannot_be_read_is_said_on_the_page()
        {
            var page = new VoiceMonitorPage(new VoiceLog(), new MicLevel(null, "baird-no-such-recorder"), "hey_jarvis", wakeOn: false);
            page.OnShow();

            for (var i = 0; i < 500 && !Texts(page).Any(t => t.StartsWith("Microphone: not available (")); i++)
            {
                await Task.Delay(10);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Contains(Texts(page), t => t.StartsWith("Microphone: not available ("));
            page.Destroy();
        }

        private static string[] Texts(VoiceMonitorPage page) =>
            page.View.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
    }
}
