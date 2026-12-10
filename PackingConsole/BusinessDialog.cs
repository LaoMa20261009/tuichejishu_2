using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TuichePacking
{
    internal sealed class BusinessDialog : Form
    {
        private readonly PackingSpeech playback;
        private readonly CheckBox enabled = new CheckBox { Text = "启用装箱语音播报", AutoSize = true };
        private readonly CheckBox count = new CheckBox { Text = "数量播报", AutoSize = true };
        private readonly CheckBox spec = new CheckBox { Text = "规格完成", AutoSize = true };
        private readonly CheckBox box = new CheckBox { Text = "整箱完成", AutoSize = true };
        private readonly CheckBox clear = new CheckBox { Text = "清空流水", AutoSize = true };
        private readonly ComboBox voice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly NumericUpDown volume = new NumericUpDown { Maximum = 100 };
        private readonly NumericUpDown rate = new NumericUpDown { Minimum = -10, Maximum = 10 };
        private readonly TextBox specText = new TextBox { MaxLength = 120 };
        private readonly TextBox boxText = new TextBox { MaxLength = 120 };
        private readonly TextBox clearText = new TextBox { MaxLength = 120 };
        private readonly Label feedback = FlowLabel("");
        private int previewRequest;

        internal SpeechSettings Settings { get; private set; }

        internal BusinessDialog(SpeechSettings settings, PackingSpeech playback)
        {
            this.playback = playback;
            ConsoleUi.ConfigureForm(this);
            Text = "业务配置";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(875, 680);
            MinimumSize = new Size(640, 480);
            MaximizeBox = false;
            MinimizeBox = false;

            enabled.Checked = settings.Enabled;
            count.Checked = settings.CountEnabled;
            spec.Checked = settings.SpecEnabled;
            box.Checked = settings.BoxEnabled;
            clear.Checked = settings.ClearEnabled;
            specText.Text = settings.SpecMessage;
            boxText.Text = settings.BoxMessage;
            clearText.Text = settings.ClearMessage;
            rate.Value = Math.Max(-10, Math.Min(10, settings.Rate));
            volume.Value = Math.Max(0, Math.Min(100, settings.Volume));

            var body = ConsoleUi.Table(1, 7);
            body.Dock = DockStyle.Top;
            body.AutoSize = true;
            body.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            body.Padding = new Padding(20, 14, 20, 8);
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int index = 0; index < 7; index++)
                body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var heading = FlowLabel("装箱语音播报");
            heading.ForeColor = ConsoleUi.Blue;
            heading.Font = ConsoleUi.TitleFont;
            heading.Margin = new Padding(0, 0, 0, 12);
            body.Controls.Add(heading, 0, 0);
            enabled.Margin = new Padding(0, 2, 0, 13);
            body.Controls.Add(enabled, 0, 1);

            var voices = AutoRow(2);
            voices.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            voices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            voices.Controls.Add(FlowLabel("语音"), 0, 0);
            voice.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            voice.Margin = new Padding(14, 6, 0, 6);
            voices.Controls.Add(voice, 1, 0);
            body.Controls.Add(voices, 0, 2);

            var levels = AutoRow(5);
            for (int i = 0; i < 4; i++)
                levels.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            levels.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            levels.Controls.Add(FlowLabel("音量"), 0, 0);
            volume.Width = 94;
            volume.Margin = new Padding(14, 6, 26, 6);
            levels.Controls.Add(volume, 1, 0);
            levels.Controls.Add(FlowLabel("语速"), 2, 0);
            rate.Width = 94;
            rate.Margin = new Padding(14, 6, 0, 6);
            levels.Controls.Add(rate, 3, 0);
            body.Controls.Add(levels, 0, 3);

            var help = FlowLabel("规格完成可用 {公母}、{绳色}、{数量}，整箱完成可用 {箱号}。");
            help.ForeColor = ConsoleUi.Muted;
            help.Margin = new Padding(0, 12, 0, 10);
            body.Controls.Add(help, 0, 4);

            var events = ConsoleUi.Table(3, 4);
            events.AutoSize = true;
            events.Margin = Padding.Empty;
            events.BackColor = Color.White;
            events.Padding = new Padding(10, 8, 10, 8);
            events.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            events.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            events.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int row = 0; row < 4; row++)
                events.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var countExample = FlowLabel("按操作顺序逐只播报，例如 3、4、5");
            AddEventRow(events, 0, count, countExample, () => new[] { "3", "4", "5" });
            AddEventRow(events, 1, spec, specText, () => new[] { FormSettings().SpecText("母蟹", "红绳", 30) });
            AddEventRow(events, 2, box, boxText, () => new[] { FormSettings().BoxText("3") });
            AddEventRow(events, 3, clear, clearText, () => new[] { clearText.Text.Trim() });
            body.Controls.Add(events, 0, 5);
            feedback.ForeColor = ConsoleUi.Muted;
            feedback.Margin = new Padding(0, 10, 0, 3);
            body.Controls.Add(feedback, 0, 6);

            var save = ConsoleUi.Button("保存生效");
            var cancel = ConsoleUi.Button("取消");
            save.FitText = true;
            ConsoleUi.Accent(save, ConsoleUi.Blue);
            save.Click += delegate
            {
                var next = FormSettings();
                if ((next.SpecEnabled && String.IsNullOrWhiteSpace(next.SpecMessage))
                    || (next.BoxEnabled && String.IsNullOrWhiteSpace(next.BoxMessage))
                    || (next.ClearEnabled && String.IsNullOrWhiteSpace(next.ClearMessage)))
                {
                    feedback.Text = "请填写已启用项目的播报文案。";
                    return;
                }
                Settings = next;
                DialogResult = DialogResult.OK;
            };
            save.Size = new Size(164, 50);
            cancel.Size = new Size(118, 50);
            cancel.DialogResult = DialogResult.Cancel;
            AcceptButton = save;
            CancelButton = cancel;
            var buttons = ConsoleUi.Flow(save, cancel);
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Dock = DockStyle.Bottom;
            buttons.Height = 72;
            buttons.Padding = new Padding(12, 7, 12, 0);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroll.Controls.Add(body);
            scroll.Resize += delegate
            {
                int available = Math.Max(160, scroll.ClientSize.Width - body.Padding.Horizontal - 40);
                help.MaximumSize = feedback.MaximumSize = new Size(available, 0);
                countExample.MaximumSize = new Size(Math.Max(120, available - 230), 0);
            };
            Controls.Add(scroll);
            Controls.Add(buttons);
            Shown += delegate
            {
                ConsoleUi.FitToDesktop(this);
                EnumerateVoices(settings.VoiceId);
            };
        }

        private static Label FlowLabel(string text)
        {
            var label = ConsoleUi.Label(text);
            label.AutoSize = true;
            label.AutoEllipsis = false;
            label.Dock = DockStyle.None;
            label.Anchor = AnchorStyles.Left;
            label.Margin = new Padding(0, 6, 0, 6);
            return label;
        }

        private static TableLayoutPanel AutoRow(int columns)
        {
            var row = ConsoleUi.Table(columns, 1);
            row.AutoSize = true;
            row.RowStyles[0].SizeType = SizeType.AutoSize;
            return row;
        }

        private void AddEventRow(TableLayoutPanel panel, int row, CheckBox toggle, Control content, Func<string[]> sample)
        {
            toggle.Anchor = AnchorStyles.Left;
            toggle.Margin = new Padding(0, 6, 16, 6);
            content.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            var preview = ConsoleUi.Button("试听");
            preview.Size = new Size(88, 48);
            preview.Anchor = AnchorStyles.None;
            preview.Margin = new Padding(12, 7, 0, 7);
            preview.AccessibleName = "试听" + toggle.Text;
            preview.Click += delegate
            {
                var messages = sample();
                if (messages.Any(String.IsNullOrWhiteSpace))
                {
                    feedback.Text = "请先填写播报文案。";
                    return;
                }
                feedback.Text = "正在试听…";
                int request = ++previewRequest;
                playback.Clear();
                try { playback.Enqueue(FormSettings(), messages, error => ShowPreviewResult(request, error)); }
                catch (Exception error) { feedback.Text = "语音试听失败：" + error.Message; }
            };
            panel.Controls.Add(toggle, 0, row);
            panel.Controls.Add(content, 1, row);
            panel.Controls.Add(preview, 2, row);
        }

        private void EnumerateVoices(string selected)
        {
            voice.Items.AddRange(MandarinSpeech.Choices);
            try
            {
                if (WindowsSpeech.Supported)
                {
                    using (var engine = new WindowsSpeech())
                        voice.Items.AddRange(engine.Voices());
                }
            }
            catch (Exception) { feedback.Text = "无法读取系统中文语音，可以使用内置普通话。"; }
            voice.SelectedItem = voice.Items.Cast<DesktopVoice>().FirstOrDefault(option => option.Id == selected)
                ?? voice.Items[0];
        }

        private SpeechSettings FormSettings()
        {
            return new SpeechSettings
            {
                Enabled = enabled.Checked, CountEnabled = count.Checked, SpecEnabled = spec.Checked, BoxEnabled = box.Checked,
                ClearEnabled = clear.Checked, SpecMessage = specText.Text.Trim(), BoxMessage = boxText.Text.Trim(),
                ClearMessage = clearText.Text.Trim(),
                VoiceId = voice.SelectedItem == null ? MandarinSpeech.DefaultVoiceId : ((DesktopVoice)voice.SelectedItem).Id,
                Volume = (int)volume.Value, Rate = (int)rate.Value
            };
        }

        private void ShowPreviewResult(int request, string error)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke((Action)(() =>
                    {
                        if (request == previewRequest)
                            feedback.Text = error ?? "试听完成。";
                    }));
            }
            catch (InvalidOperationException) { }
        }
    }
}
