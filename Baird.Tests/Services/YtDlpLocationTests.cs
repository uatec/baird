using System.IO;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public class YtDlpLocationTests
    {
        [Fact]
        public void ManagedCopy_UnderXdgDataHome_WhenSet()
        {
            var path = YtDlpLocation.Resolve("/data", "/home/pi", p => p == "/data/baird/bin/yt-dlp");
            Assert.Equal("/data/baird/bin/yt-dlp", path);
        }

        [Fact]
        public void ManagedCopy_UnderLocalShare_WhenXdgDataHomeUnsetOrEmpty()
        {
            var expected = Path.Combine("/home/pi", ".local", "share", "baird", "bin", "yt-dlp");
            Assert.Equal(expected, YtDlpLocation.Resolve(null, "/home/pi", p => p == expected));
            Assert.Equal(expected, YtDlpLocation.Resolve("", "/home/pi", p => p == expected));
        }

        [Fact]
        public void FallsBackToPath_WhenManagedCopyMissing()
        {
            Assert.Equal("yt-dlp", YtDlpLocation.Resolve("/data", "/home/pi", _ => false));
            Assert.Equal("yt-dlp", YtDlpLocation.Resolve(null, "/home/pi", _ => false));
        }

        [Fact]
        public void ManagedPath_IsWhereMpvAndLookupsBothLook()
        {
            Assert.Equal("/data/baird/bin/yt-dlp", YtDlpLocation.ManagedPathFor("/data", "/home/pi"));
        }
    }
}
