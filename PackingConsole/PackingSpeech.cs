using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;

namespace TuichePacking
{
    public sealed class SpeechSettings
    {
        public bool Enabled { get; set; }
        public bool CountEnabled { get; set; }
        public bool SpecEnabled { get; set; }
        public bool BoxEnabled { get; set; }
        public string SpecMessage { get; set; }
        public string BoxMessage { get; set; }
        public string VoiceId { get; set; }
        public int Rate { get; set; }
        public int Volume { get; set; }

        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(SpeechSettings));

        public SpeechSettings()
        {
            Enabled = CountEnabled = SpecEnabled = BoxEnabled = true;
            SpecMessage = "{公母}{绳色}完成";
            BoxMessage = "{箱号}号箱完成";
            VoiceId = "";
            Rate = 1;
            Volume = 100;
        }

        internal static SpeechSettings Read(string path)
        {
            if (!File.Exists(path))
                return new SpeechSettings();
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                return (SpeechSettings)Serializer.Deserialize(reader);
        }

        internal void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            try
            {
                using (var file = File.Create(temporary))
                    Serializer.Serialize(file, this);
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        internal static string PathOnDisk
        {
            get { return Path.Combine(Path.GetDirectoryName(PackingState.DefaultPath), "business-speech.xml"); }
        }

        internal string SpecText(string sex, string rope)
        {
            if (String.IsNullOrEmpty(sex) && String.IsNullOrEmpty(rope))
                sex = "规格";
            return SpecMessage.Replace("{公母}", sex ?? "").Replace("{绳色}", rope ?? "");
        }

        internal string BoxText(string box)
        {
            return BoxMessage.Replace("{箱号}", box);
        }

        internal IEnumerable<string> ForMovement(int before, int after, int target, string sex, string rope,
            string box, bool boxFull)
        {
            if (!Enabled || before == after)
                yield break;
            if (CountEnabled)
            {
                var words = new StringBuilder();
                int step = Math.Sign(after - before);
                int inChunk = 0;
                for (int count = before; count != after;)
                {
                    count += step;
                    if (inChunk > 0)
                        words.Append('，');
                    words.Append(count.ToString(CultureInfo.InvariantCulture));
                    if (++inChunk == 12 || count == after)
                    {
                        yield return words.ToString();
                        words.Clear();
                        inChunk = 0;
                    }
                }
            }
            if (before < target && after == target)
            {
                if (SpecEnabled)
                    yield return SpecText(sex, rope);
                if (BoxEnabled && boxFull)
                    yield return BoxText(box);
            }
        }
    }

    internal sealed class DesktopVoice
    {
        internal string Id, Name, Language;

        internal int ChinesePriority
        {
            get
            {
                int priority = 0;
                foreach (string value in Language.Split(';', ','))
                {
                    int lcid;
                    if (Int32.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out lcid)
                        && (lcid & 0x3ff) == 4)
                    {
                        if (lcid == 0x804 || lcid == 0x1004)
                            return 2;
                        priority = 1;
                    }
                }
                return priority;
            }
        }

        public override string ToString() { return Name; }
    }

    internal sealed class WindowsSpeech : IDisposable
    {
        private readonly object speaker;
        private string voiceId;
        internal static bool Supported { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

        internal WindowsSpeech()
        {
            speaker = Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true));
        }

        internal DesktopVoice[] Voices()
        {
            var found = new List<DesktopVoice>();
            object tokens = ((dynamic)speaker).GetVoices("", "");
            try
            {
                int count = ((dynamic)tokens).Count;
                for (int index = 0; index < count; index++)
                {
                    object token = ((dynamic)tokens).Item(index);
                    try
                    {
                        dynamic voice = token;
                        string language = "";
                        try { language = voice.GetAttribute("Language") ?? ""; }
                        catch (COMException) { }
                        found.Add(new DesktopVoice { Id = voice.Id, Name = voice.GetDescription(0), Language = language });
                    }
                    finally { Marshal.ReleaseComObject(token); }
                }
            }
            finally { Marshal.ReleaseComObject(tokens); }
            return found.OrderByDescending(voice => voice.ChinesePriority).ToArray();
        }

        internal void Configure(SpeechSettings settings)
        {
            dynamic voice = speaker;
            voice.Volume = Math.Max(0, Math.Min(100, settings.Volume));
            voice.Rate = Math.Max(-10, Math.Min(10, settings.Rate));
            string requested = settings.VoiceId ?? "";
            if (voiceId == requested)
                return;

            var available = Voices();
            var chosen = available.FirstOrDefault(option => option.Id == requested)
                ?? available.FirstOrDefault(option => option.ChinesePriority > 0);
            if (chosen == null)
                throw new InvalidOperationException("未找到中文语音。请为 Windows 安装中文语音，或在业务配置中选择可用语音。");

            object tokens = voice.GetVoices("", "");
            try
            {
                int count = ((dynamic)tokens).Count;
                for (int index = 0; index < count; index++)
                {
                    object token = ((dynamic)tokens).Item(index);
                    try
                    {
                        if ((string)((dynamic)token).Id != chosen.Id)
                            continue;
                        voice.Voice = token;
                        voiceId = requested;
                        return;
                    }
                    finally { Marshal.ReleaseComObject(token); }
                }
            }
            finally { Marshal.ReleaseComObject(tokens); }
            throw new InvalidOperationException("所选语音已不可用，请在业务配置中重新选择。");
        }

        internal void Speak(string message, Func<bool> cancelled)
        {
            const int async = 1, purge = 2, plainText = 16;
            dynamic voice = speaker;
            voice.Speak(message, async | plainText);
            while (!(bool)voice.WaitUntilDone(100))
            {
                if (!cancelled())
                    continue;
                voice.Speak("", async | purge | plainText);
                return;
            }
        }

        public void Dispose() { Marshal.ReleaseComObject(speaker); }
    }

    internal sealed class PackingSpeech : IDisposable
    {
        private sealed class Job
        {
            internal SpeechSettings Settings;
            internal IEnumerable<string> Messages;
            internal Action<string> Completed;
        }

        private readonly object gate = new object();
        private readonly Queue<Job> jobs = new Queue<Job>();
        private Thread worker;
        private int generation;
        private bool disposed;

        internal void Enqueue(SpeechSettings settings, IEnumerable<string> messages, Action<string> completed)
        {
            if (!WindowsSpeech.Supported)
            {
                if (completed != null)
                    completed("语音试听需要 Windows 桌面语音。");
                return;
            }
            lock (gate)
            {
                if (disposed)
                    return;
                if (worker == null)
                {
                    var thread = new Thread(Play) { IsBackground = true, Name = "Packing speech" };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    worker = thread;
                }
                jobs.Enqueue(new Job { Settings = settings, Messages = messages, Completed = completed });
                Monitor.Pulse(gate);
            }
        }

        private void Play()
        {
            WindowsSpeech voice = null;
            try
            {
                while (true)
                {
                    Job job;
                    int expected;
                    lock (gate)
                    {
                        while (!disposed && jobs.Count == 0)
                            Monitor.Wait(gate);
                        if (disposed)
                            return;
                        job = jobs.Dequeue();
                        expected = generation;
                    }
                    string error = null;
                    try
                    {
                        foreach (string message in job.Messages)
                        {
                            if (WasCancelled(expected))
                                break;
                            if (voice == null)
                                voice = new WindowsSpeech();
                            voice.Configure(job.Settings);
                            voice.Speak(message, () => WasCancelled(expected));
                        }
                    }
                    catch (Exception exception) { error = exception.Message; }
                    if (job.Completed != null && !WasCancelled(expected))
                        job.Completed(error);
                }
            }
            finally
            {
                if (voice != null)
                    voice.Dispose();
            }
        }

        private bool WasCancelled(int expected)
        {
            lock (gate)
                return expected != generation;
        }

        internal void Clear()
        {
            lock (gate)
            {
                jobs.Clear();
                generation++;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                jobs.Clear();
                generation++;
                Monitor.Pulse(gate);
            }
        }
    }
}
