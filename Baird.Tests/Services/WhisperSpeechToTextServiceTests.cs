using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public class WhisperSpeechToTextServiceTests
    {
        [Theory]
        [InlineData(null, 2)]
        [InlineData("", 2)]
        [InlineData("lots", 2)]
        [InlineData("3", 3)]
        [InlineData("0", 1)]
        [InlineData("16", 4)]
        public void The_thread_count_comes_from_the_setting_within_1_to_4(string? setting, int threads) =>
            Assert.Equal(threads, WhisperSpeechToTextService.ThreadsFrom(setting));

        // The Homebrew release runs Baird from ~/.cache/baird while Whisper's native files stay in its libexec, which the
        // launcher puts on LD_LIBRARY_PATH: Whisper.net only looks beside the program, so it must be told where they are.
        private const string Libexec = "/home/linuxbrew/.linuxbrew/Cellar/baird/0.0.382/libexec";
        private static readonly string InLibexec = Libexec + "/runtimes/linux-arm64/libggml-whisper.so";

        [Fact]
        public void Whispers_files_beside_the_program_need_no_help() =>
            Assert.Null(WhisperSpeechToTextService.NativeLibraryRoot("/app", Libexec, "linux-arm64",
                f => f == "/app/runtimes/linux-arm64/libggml-whisper.so" || f == InLibexec));

        [Fact]
        public void Whispers_files_are_found_on_the_library_path() =>
            Assert.Equal(Libexec + "/", WhisperSpeechToTextService.NativeLibraryRoot("/home/uatec/.cache/baird", "/usr/lib:" + Libexec + ":", "linux-arm64",
                f => f == InLibexec));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("/usr/lib")]
        public void Nowhere_to_find_them_leaves_Whisper_to_look_for_itself(string? libraryPath) =>
            Assert.Null(WhisperSpeechToTextService.NativeLibraryRoot("/home/uatec/.cache/baird", libraryPath, "linux-arm64", f => f == InLibexec));
    }
}
