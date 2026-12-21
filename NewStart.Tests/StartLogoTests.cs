using System.Drawing;
using System.IO;
using NewStart.Hooks;
using NewStart.Models;
using NewStart.Services;

namespace NewStart.Tests
{
    public class StartLogoTests : IDisposable
    {
        private readonly TempFolder _dir = new();

        public void Dispose() => _dir.Dispose();

        [Fact]
        public void The_Windows_logo_stays_until_another_is_chosen() =>
            Assert.Equal(StartLogoStyle.Windows, new AppSettings().StartLogo);

        [Theory]
        [InlineData(StartLogoStyle.NewStart)]
        [InlineData(StartLogoStyle.Cream)]
        public void The_choice_is_kept(StartLogoStyle style)
        {
            var folder  = _dir.Folder("pc");
            var service = new SettingsService(folder);
            service.Load();
            service.Settings.StartLogo = style;
            var file = Path.Combine(_dir.Path, "backup.json");
            service.Export(file);

            var target = new SettingsService(_dir.Folder("pc2"));
            target.Load();
            Assert.True(target.Import(file, out _));
            Assert.Equal(style, target.Settings.StartLogo);
        }

        [Theory]
        [InlineData(21)]
        [InlineData(26)]
        [InlineData(40)]
        public void The_patch_hides_what_is_under_it(int side)
        {
            var bar = Color.FromArgb(32, 32, 40);

            foreach (var style in new[] { StartLogoStyle.NewStart, StartLogoStyle.Cream })
            {
                using var image = StartButtonLogo.Render(side, style, bar, bar);
                var pixels = Pixels(image).ToList();

                Assert.All(pixels, p => Assert.Equal(255, p.A));
                Assert.Equal(bar.ToArgb(), image.GetPixel(0, 0).ToArgb());

                // What the tracker looks for on screen to tell whether the logo can be seen.
                var marker = StartButtonLogo.Marker(side);
                var colour = style == StartLogoStyle.Cream ? StartButtonLogo.Cream : StartButtonLogo.Teal;
                Assert.Equal(colour.ToArgb(), image.GetPixel(marker.X, marker.Y).ToArgb());
            }
        }

        [Fact]
        public void Each_style_uses_its_own_colours()
        {
            using var colour = StartButtonLogo.Render(40, StartLogoStyle.NewStart, Color.Black, Color.Black);
            using var cream  = StartButtonLogo.Render(40, StartLogoStyle.Cream,    Color.Black, Color.Black);

            var inColour = Pixels(colour).Select(p => p.ToArgb()).ToHashSet();
            var inCream  = Pixels(cream).Select(p => p.ToArgb()).ToHashSet();

            Assert.Contains(StartButtonLogo.Blue.ToArgb(), inColour);
            Assert.Contains(StartButtonLogo.Teal.ToArgb(), inColour);
            Assert.Contains(StartButtonLogo.Cream.ToArgb(), inCream);
            Assert.DoesNotContain(StartButtonLogo.Blue.ToArgb(), inCream);
            Assert.DoesNotContain(StartButtonLogo.Teal.ToArgb(), inCream);
        }

        private static IEnumerable<Color> Pixels(Bitmap image)
        {
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                    yield return image.GetPixel(x, y);
        }
    }
}
