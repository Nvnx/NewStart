using System.Globalization;
using System.IO;

namespace NewStart.Tests
{
    /// <summary>A folder of its own for one test, deleted afterwards.</summary>
    internal sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NewStart.Tests", Guid.NewGuid().ToString("N"));

        public TempFolder() => Directory.CreateDirectory(Path);

        public string File(string relative, string content = "")
        {
            var full = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllText(full, content);
            return full;
        }

        public string Folder(string relative)
        {
            var full = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(full);
            return full;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }

    /// <summary>Runs the test under a fixed culture, so number formatting is the same on every machine.</summary>
    internal sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _culture, _ui;

        public CultureScope(string name)
        {
            _culture = CultureInfo.CurrentCulture;
            _ui      = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(name);
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture   = _culture;
            CultureInfo.CurrentUICulture = _ui;
        }
    }
}
