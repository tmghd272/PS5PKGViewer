using System;
using System.Diagnostics;
using System.IO;
using NAudio.Wave;
using VGAudio.Containers.At9;
using VGAudio.Containers.Wave;

namespace PS5PKGReader
{
    /// <summary>
    /// Decodes ATRAC9 (.at9) / PCM wave data and plays it.
    /// Windows: NAudio (play, pause, seek, volume). Other systems: decoded to a temp wave file and played by an installed command line player (play / stop only).
    /// </summary>
    public sealed class AudioPlayerService : IDisposable
    {
        private WaveOutEvent? Output;
        private WaveFileReader? Reader;
        private bool Stopping;
        private string? TempFile;
        private Process? External;
        private byte[]? WaveData;

        public event Action? PlaybackEnded;

        public bool CanPause => Output != null;
        public bool CanSeek => Reader != null;
        public double Duration => Reader?.TotalTime.TotalSeconds ?? 0;
        public double Position => Reader?.CurrentTime.TotalSeconds ?? 0;
        public bool IsPlaying => Output != null ? Output.PlaybackState == PlaybackState.Playing : (External != null && !External.HasExited);

        public static bool IsPlainPcmWave(byte[] data)
        {
            // fmt chunk format tag at offset 20: 1 = PCM, 0xFFFE = extensible (ATRAC9 uses this)
            return data.Length > 22 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F' && data[20] == 1 && data[21] == 0;
        }

        public static byte[] DecodeToWav(byte[] data)
        {
            if (IsPlainPcmWave(data))
                return data;

            var Audio = new At9Reader().Read(data);
            using var Stream = new MemoryStream();
            new WaveWriter().WriteToStream(Audio, Stream);
            return Stream.ToArray();
        }

        public void Load(byte[] wavData)
        {
            Dispose();
            WaveData = wavData;

            if (OperatingSystem.IsWindows())
                LoadWithNAudio(wavData);
            else
                TempFile = Path.Combine(Path.GetTempPath(), $"ps5pkgviewer_{Guid.NewGuid():N}.wav");
        }

        private void LoadWithNAudio(byte[] wavData)
        {
            Reader = new WaveFileReader(new MemoryStream(wavData));
            Output = new WaveOutEvent();
            Output.Init(Reader);
            Output.PlaybackStopped += (s, e) =>
            {
                if (Stopping)
                {
                    Stopping = false;
                    return;
                }
                if (Reader != null)
                    Reader.Position = 0;
                PlaybackEnded?.Invoke();
            };
        }

        public bool Play(float volume)
        {
            if (Output != null)
            {
                Output.Volume = volume;
                Output.Play();
                return true;
            }

            if (WaveData == null || TempFile == null)
                return false;

            File.WriteAllBytes(TempFile, WaveData);
            foreach (var (Command, Arguments) in new[] { ("paplay", $"\"{TempFile}\""), ("ffplay", $"-nodisp -autoexit -loglevel quiet \"{TempFile}\""), ("aplay", $"-q \"{TempFile}\""), ("afplay", $"\"{TempFile}\"") })
            {
                try
                {
                    External = Process.Start(new ProcessStartInfo(Command, Arguments) { UseShellExecute = false, CreateNoWindow = true });
                    if (External != null)
                    {
                        External.EnableRaisingEvents = true;
                        External.Exited += (s, e) => PlaybackEnded?.Invoke();
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        public void Pause()
        {
            Output?.Pause();
        }

        public void Stop()
        {
            if (Output != null)
            {
                Stopping = Output.PlaybackState != PlaybackState.Stopped;
                Output.Stop();
                if (Reader != null)
                    Reader.Position = 0;
            }

            if (External != null)
            {
                try { if (!External.HasExited) External.Kill(); } catch { }
                External.Dispose();
                External = null;
            }
        }

        public void Seek(double seconds)
        {
            if (Reader != null)
                Reader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Math.Max(0, Duration - 0.05)));
        }

        public void SetVolume(float volume)
        {
            if (Output != null)
                Output.Volume = volume;
        }

        public void Dispose()
        {
            Stop();
            Output?.Dispose();
            Output = null;
            Reader?.Dispose();
            Reader = null;
            WaveData = null;

            if (TempFile != null)
            {
                try { File.Delete(TempFile); } catch { }
                TempFile = null;
            }
        }
    }
}
