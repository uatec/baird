using System;
using System.IO;
using System.Text.Json;

namespace Baird.Services.Sonos
{
    /// <summary>
    /// Baird's pause holds the speaker muted on <paramref name="Uri"/> (the stream keeps running). <paramref name="Unmute"/>: undoing
    /// it unmutes too (false when the viewer muted it themselves).
    /// </summary>
    public sealed record SonosPause(string Uri, bool Unmute);

    /// <summary>
    /// Remembers a pause-mute across a restart: Baird stopped while paused would otherwise leave the speaker playing, muted, holding the
    /// tuner. Never throws.
    /// </summary>
    public interface ISonosPauseMemory
    {
        SonosPause? Load();
        void Save(SonosPause pause);
        void Forget();
    }

    /// <summary>A small JSON file (~/.baird/sonos-state.json).</summary>
    public sealed class SonosPauseFile : ISonosPauseMemory
    {
        private readonly string _path;

        public SonosPauseFile(string? path = null)
        {
            _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".baird", "sonos-state.json");
        }

        public SonosPause? Load()
        {
            // By hand: the app has reflection-based JSON serialisation turned off.
            try
            {
                if (!File.Exists(_path)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(_path));
                var root = doc.RootElement;
                return root.GetProperty("uri").GetString() is { Length: > 0 } uri ? new SonosPause(uri, root.GetProperty("unmute").GetBoolean()) : null;
            }
            catch (Exception ex) { Console.WriteLine($"[Sonos] Could not read {_path}: {ex.Message}"); return null; }
        }

        public void Save(SonosPause pause)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                using var stream = new MemoryStream();
                using (var w = new Utf8JsonWriter(stream))
                {
                    w.WriteStartObject();
                    w.WriteString("uri", pause.Uri);
                    w.WriteBoolean("unmute", pause.Unmute);
                    w.WriteEndObject();
                }
                File.WriteAllBytes(_path, stream.ToArray());
            }
            catch (Exception ex) { Console.WriteLine($"[Sonos] Could not write {_path}: {ex.Message}"); }
        }

        public void Forget()
        {
            try { if (File.Exists(_path)) File.Delete(_path); }
            catch (Exception ex) { Console.WriteLine($"[Sonos] Could not delete {_path}: {ex.Message}"); }
        }
    }
}
