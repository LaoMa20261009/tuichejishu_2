using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
        public bool ClearEnabled { get; set; }
        public string SpecMessage { get; set; }
        public string BoxMessage { get; set; }
        public string ClearMessage { get; set; }
        public string VoiceId { get; set; }
        public int Rate { get; set; }
        public int Volume { get; set; }
        public int PromptVersion { get; set; }

        private const string DefaultSpecMessage = "{公母}{绳色}{数量}只完成";
        private const string DefaultClearMessage = "清空";
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(SpeechSettings));

        public SpeechSettings()
        {
            Enabled = CountEnabled = SpecEnabled = BoxEnabled = ClearEnabled = true;
            SpecMessage = DefaultSpecMessage;
            BoxMessage = "{箱号}号箱完成";
            ClearMessage = DefaultClearMessage;
            VoiceId = MandarinSpeech.DefaultVoiceId;
            Rate = 1;
            Volume = 100;
        }

        internal static SpeechSettings Read(string path)
        {
            if (!File.Exists(path))
                return new SpeechSettings();
            SpeechSettings settings;
            using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                settings = (SpeechSettings)Serializer.Deserialize(reader);
            if (settings.PromptVersion == 0)
            {
                if (settings.SpecMessage == "{公母}{绳色}完成" || settings.SpecMessage == "{公母}{绳色}{数量}完成")
                    settings.SpecMessage = DefaultSpecMessage;
                if (settings.ClearMessage == "0")
                    settings.ClearMessage = DefaultClearMessage;
            }
            return settings;
        }

        internal void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            PromptVersion = 1;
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

        internal string SpecText(string sex, string rope, int quantity)
        {
            if (String.IsNullOrEmpty(sex) && String.IsNullOrEmpty(rope))
                sex = "规格";
            return SpecMessage.Replace("{公母}", sex ?? "").Replace("{绳色}", rope ?? "")
                .Replace("{数量}", quantity.ToString(CultureInfo.InvariantCulture));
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
            bool reachedTarget = before < target && after == target;
            bool specComplete = reachedTarget && SpecEnabled;
            bool boxComplete = reachedTarget && boxFull && BoxEnabled;
            if (CountEnabled)
            {
                int step = Math.Sign(after - before);
                for (int count = before; count != after;)
                {
                    count += step;
                    yield return count.ToString(CultureInfo.InvariantCulture);
                }
            }
            else if (specComplete || boxComplete)
                yield return after.ToString(CultureInfo.InvariantCulture);
            if (specComplete)
                yield return SpecText(sex, rope, after);
            if (boxComplete)
                yield return BoxText(box);
        }

        internal IEnumerable<string> ForClear()
        {
            if (Enabled && ClearEnabled && !String.IsNullOrWhiteSpace(ClearMessage))
                yield return ClearMessage;
        }
    }

    internal sealed class DesktopVoice
    {
        internal string Id, Name, Language, EngineVoice;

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
            return found.Where(voice => voice.ChinesePriority > 0).OrderByDescending(voice => voice.ChinesePriority).ToArray();
        }

        internal bool Configure(SpeechSettings settings)
        {
            dynamic voice = speaker;
            voice.Volume = Math.Max(0, Math.Min(100, settings.Volume));
            voice.Rate = Math.Max(-10, Math.Min(10, settings.Rate));
            string requested = settings.VoiceId ?? "";
            if (voiceId == requested)
                return true;

            var available = Voices();
            var chosen = available.FirstOrDefault(option => option.Id == requested);
            if (chosen == null)
                return false;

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
                        return true;
                    }
                    finally { Marshal.ReleaseComObject(token); }
                }
            }
            finally { Marshal.ReleaseComObject(tokens); }
            return false;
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
                    completed("语音播放需要 Windows。");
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
            MandarinSpeech offline = null;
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
                        bool systemVoice = false;
                        bool needsVoice = true;
                        foreach (string message in job.Messages)
                        {
                            if (WasCancelled(expected))
                                break;
                            if (needsVoice)
                            {
                                if (!MandarinSpeech.IsBuiltIn(job.Settings.VoiceId)
                                    && !String.IsNullOrEmpty(job.Settings.VoiceId))
                                {
                                    try
                                    {
                                        if (voice == null)
                                            voice = new WindowsSpeech();
                                        systemVoice = voice.Configure(job.Settings);
                                    }
                                    catch (COMException) { }
                                }
                                if (!systemVoice && offline == null)
                                    offline = new MandarinSpeech();
                                needsVoice = false;
                            }
                            if (systemVoice)
                                voice.Speak(message, () => WasCancelled(expected));
                            else
                                offline.Speak(message, job.Settings, () => WasCancelled(expected));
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
                if (offline != null)
                    offline.Dispose();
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
            if (worker != null)
                worker.Join(500);
        }
    }
}
