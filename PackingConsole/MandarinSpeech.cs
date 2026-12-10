using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Media;
using System.Reflection;
using System.Text;
using System.Threading;

namespace TuichePacking
{
    internal sealed class MandarinSpeech : IDisposable
    {
        internal const string DefaultVoiceId = "builtin:cmn-f3";
        internal static readonly DesktopVoice[] Choices =
        {
            new DesktopVoice { Id = DefaultVoiceId, Name = "普通话女声 · 柔和（内置）", Language = "804", EngineVoice = "cmn+f3" },
            new DesktopVoice { Id = "builtin:cmn-f2", Name = "普通话女声 · 明亮（内置）", Language = "804", EngineVoice = "cmn+f2" },
            new DesktopVoice { Id = "builtin:cmn-m3", Name = "普通话男声 · 沉稳（内置）", Language = "804", EngineVoice = "cmn+m3" }
        };

        private readonly string folder;

        internal static bool IsBuiltIn(string id)
        {
            return Choices.Any(choice => choice.Id == id);
        }

        internal MandarinSpeech()
        {
            folder = Path.Combine(Path.GetTempPath(), "TuichePacking-Mandarin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                using (var bundle = Assembly.GetExecutingAssembly().GetManifestResourceStream("TuichePacking.MandarinRuntime.zip"))
                using (var archive = new ZipArchive(bundle, ZipArchiveMode.Read))
                {
                    foreach (var entry in archive.Entries)
                    {
                        string filename = Path.Combine(folder, entry.FullName);
                        Directory.CreateDirectory(Path.GetDirectoryName(filename));
                        using (var source = entry.Open())
                        using (var file = File.Create(filename))
                            source.CopyTo(file);
                    }
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Speak(string message, SpeechSettings settings, Func<bool> cancelled)
        {
            if (settings.Volume <= 0 || cancelled())
                return;
            var voice = Choices.FirstOrDefault(choice => choice.Id == settings.VoiceId) ?? Choices[0];
            string filename = Path.Combine(folder, "packing.wav");
            if (File.Exists(filename))
                File.Delete(filename);
            var command = new ProcessStartInfo
            {
                FileName = Path.Combine(folder, EngineName()),
                WorkingDirectory = folder,
                Arguments = String.Format(CultureInfo.InvariantCulture,
                    "--path=. -b 1 -v {0} -a {1} -s {2} -w packing.wav --stdin",
                    voice.EngineVoice, Math.Min(100, settings.Volume), 175 + 9 * Math.Max(-10, Math.Min(10, settings.Rate))),
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
            };
            using (var engine = Process.Start(command))
            {
                // A full stop forces eSpeak NG to flush a one-character utterance at EOF.
                var utf8 = Encoding.UTF8.GetBytes(message + "。");
                using (var input = engine.StandardInput.BaseStream)
                    input.Write(utf8, 0, utf8.Length);

                var clock = Stopwatch.StartNew();
                while (!engine.WaitForExit(80))
                {
                    if (cancelled() || clock.ElapsedMilliseconds > 8000)
                    {
                        Stop(engine);
                        if (cancelled())
                            return;
                        throw new InvalidOperationException("内置普通话生成超时。");
                    }
                }
                if (engine.ExitCode != 0 || !File.Exists(filename))
                    throw new InvalidOperationException("内置普通话生成失败，错误代码 " + engine.ExitCode + "。");
            }

            if (cancelled())
                return;
            using (var sound = new SoundPlayer(filename))
            {
                int duration = Duration(filename);
                sound.Load();
                sound.Play();
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < duration && !cancelled())
                    Thread.Sleep(25);
                if (cancelled())
                    sound.Stop();
            }
        }

        private static string EngineName()
        {
            return String.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432"), "AMD64",
                StringComparison.OrdinalIgnoreCase) ? "espeak-ng-x64.exe" : "espeak-ng.exe";
        }

        private static int Duration(string filename)
        {
            // eSpeak NG writes a 44-byte PCM header with the byte rate and data length.
            using (var file = File.OpenRead(filename))
            using (var reader = new BinaryReader(file))
            {
                file.Position = 28;
                uint bytesPerSecond = reader.ReadUInt32();
                file.Position = 40;
                uint dataBytes = reader.ReadUInt32();
                if (bytesPerSecond == 0 || dataBytes > file.Length - 44)
                    throw new InvalidDataException("内置普通话音频格式不正确。");
                return (int)Math.Ceiling(dataBytes * 1000.0 / bytesPerSecond);
            }
        }

        private static void Stop(Process engine)
        {
            try { if (!engine.HasExited) engine.Kill(); }
            catch (InvalidOperationException) { }
        }

        public void Dispose()
        {
            try { Directory.Delete(folder, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
