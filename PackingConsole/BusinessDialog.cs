using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class BusinessDialog : Form
    {
        private readonly PackingSpeech playback;
        private readonly CheckBox enabled = new CheckBox { Text = "启用装箱语音播报" };
        private readonly CheckBox count = new CheckBox { Text = "数量播报" };
        private readonly CheckBox spec = new CheckBox { Text = "规格完成" };
        private readonly CheckBox box = new CheckBox { Text = "整箱完成" };
        private readonly ComboBox voice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly NumericUpDown volume = new NumericUpDown { Maximum = 100 };
        private readonly NumericUpDown rate = new NumericUpDown { Minimum = -10, Maximum = 10 };
        private readonly TextBox specText = new TextBox { MaxLength = 120 };
        private readonly TextBox boxText = new TextBox { MaxLength = 120 };
        private readonly Label feedback = ConsoleUi.Label("", ConsoleUi.Muted);

        internal SpeechSettings Settings { get; private set; }

        internal BusinessDialog(SpeechSettings settings, PackingSpeech playback)
        {
            this.playback = playback;
            ConsoleUi.ConfigureForm(this);
            Text = "业务配置";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(626, 393);
            MinimumSize = new Size(560, 393);
            MaximizeBox = false;
            MinimizeBox = false;

            enabled.Checked = settings.Enabled;
            count.Checked = settings.CountEnabled;
            spec.Checked = settings.SpecEnabled;
            box.Checked = settings.BoxEnabled;
            specText.Text = settings.SpecMessage;
            boxText.Text = settings.BoxMessage;
            rate.Value = Math.Max(-10, Math.Min(10, settings.Rate));
            volume.Value = Math.Max(0, Math.Min(100, settings.Volume));

            var body = ConsoleUi.Table(1, 7);
            body.Padding = new Padding(14);
            foreach (int height in new[] { 35, 40, 40, 38, 128 })
                body.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

            var heading = ConsoleUi.Label("装箱语音播报", ConsoleUi.Blue, true);
            heading.Font = ConsoleUi.TitleFont;
            body.Controls.Add(heading, 0, 0);
            enabled.Dock = DockStyle.Fill;
            body.Controls.Add(enabled, 0, 1);

            var options = ConsoleUi.Table(6, 1);
            foreach (int width in new[] { 52, 0, 47, 63, 47, 63 })
                options.ColumnStyles.Add(width == 0 ? new ColumnStyle(SizeType.Percent, 100)
                    : new ColumnStyle(SizeType.Absolute, width));
            options.Controls.Add(ConsoleUi.Label("语音"), 0, 0);
            voice.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            options.Controls.Add(voice, 1, 0);
            options.Controls.Add(ConsoleUi.Label("音量"), 2, 0);
            volume.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            options.Controls.Add(volume, 3, 0);
            options.Controls.Add(ConsoleUi.Label("语速"), 4, 0);
            rate.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            options.Controls.Add(rate, 5, 0);
            body.Controls.Add(options, 0, 2);

            var help = ConsoleUi.Label("播报文案可用 {公母}、{绳色} 或 {箱号} 代入当前任务。", ConsoleUi.Muted);
            body.Controls.Add(help, 0, 3);
            var events = ConsoleUi.Table(3, 3);
            events.BackColor = Color.White;
            events.Padding = new Padding(8, 3, 8, 3);
            events.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 109));
            events.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            events.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            for (int row = 0; row < 3; row++)
                events.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3));
            AddEventRow(events, 0, count, ConsoleUi.Label("逐个播报当前已装数量，如 1、2、3"), () => "1，2，3");
            AddEventRow(events, 1, spec, specText, () => FormSettings().SpecText("母蟹", "红绳"));
            AddEventRow(events, 2, box, boxText, () => FormSettings().BoxText("3"));
            body.Controls.Add(events, 0, 4);
            body.Controls.Add(feedback, 0, 5);

            var save = ConsoleUi.Button("保存生效");
            var cancel = ConsoleUi.Button("取消");
            ConsoleUi.Accent(save, ConsoleUi.Blue);
            save.Click += delegate
            {
                var next = FormSettings();
                if ((next.SpecEnabled && String.IsNullOrWhiteSpace(next.SpecMessage))
                    || (next.BoxEnabled && String.IsNullOrWhiteSpace(next.BoxMessage)))
                {
                    feedback.Text = "请填写已启用的完成播报文案。";
                    return;
                }
                Settings = next;
                DialogResult = DialogResult.OK;
            };
            cancel.DialogResult = DialogResult.Cancel;
            AcceptButton = save;
            CancelButton = cancel;
            var buttons = ConsoleUi.Flow(save, cancel);
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Fill;
            body.Controls.Add(buttons, 0, 6);
            Controls.Add(body);

            Shown += delegate
            {
                ConsoleUi.FitToDesktop(this);
                EnumerateVoices(settings.VoiceId);
            };
        }

        private void AddEventRow(TableLayoutPanel panel, int row, CheckBox toggle, Control content, Func<string> sample)
        {
            toggle.Dock = DockStyle.Fill;
            content.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            var preview = ConsoleUi.Button("试听");
            preview.Dock = DockStyle.Fill;
            preview.AccessibleName = "试听" + toggle.Text;
            preview.Click += delegate
            {
                string message = sample();
                if (String.IsNullOrWhiteSpace(message))
                {
                    feedback.Text = "请先填写播报文案。";
                    return;
                }
                feedback.Text = "正在试听…";
                playback.Clear();
                try { playback.Enqueue(FormSettings(), new[] { message }, ShowPreviewResult); }
                catch (Exception error) { feedback.Text = "语音试听失败：" + error.Message; }
            };
            panel.Controls.Add(toggle, 0, row);
            panel.Controls.Add(content, 1, row);
            panel.Controls.Add(preview, 2, row);
        }

        private void EnumerateVoices(string selected)
        {
            voice.Items.Add(new DesktopVoice { Id = "", Name = "自动选择中文语音", Language = "" });
            try
            {
                if (WindowsSpeech.Supported)
                {
                    using (var engine = new WindowsSpeech())
                        voice.Items.AddRange(engine.Voices());
                    if (voice.Items.Count == 1)
                        feedback.Text = "Windows 尚未提供桌面语音。";
                }
            }
            catch (Exception error) { feedback.Text = "读取 Windows 语音失败：" + error.Message; }
            voice.SelectedItem = voice.Items.Cast<DesktopVoice>().FirstOrDefault(option => option.Id == selected)
                ?? voice.Items[0];
        }

        private SpeechSettings FormSettings()
        {
            return new SpeechSettings
            {
                Enabled = enabled.Checked, CountEnabled = count.Checked, SpecEnabled = spec.Checked, BoxEnabled = box.Checked,
                SpecMessage = specText.Text.Trim(), BoxMessage = boxText.Text.Trim(),
                VoiceId = voice.SelectedItem == null ? "" : ((DesktopVoice)voice.SelectedItem).Id,
                Volume = (int)volume.Value, Rate = (int)rate.Value
            };
        }

        private void ShowPreviewResult(string error)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke((Action)(() => feedback.Text = error ?? "试听完成。"));
            }
            catch (InvalidOperationException) { }
        }
    }
}
