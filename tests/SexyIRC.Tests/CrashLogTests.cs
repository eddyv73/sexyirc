using SexyIRC.App;

namespace SexyIRC.Tests;

public class CrashLogTests
{
    [Fact]
    public void Write_OnlyAppendsToTheLogPath_NeverNextToTheExecutable()
    {
        // Next to the executable is inside the signed SexyIRC.app in release: writing there breaks the bundle seal.
        string besideExe = Path.Combine(AppContext.BaseDirectory, "sexyirc-crash.log");
        File.Delete(besideExe);
        string dir = Path.Combine(Path.GetTempPath(), "sexyirc-crashlog-" + Guid.NewGuid().ToString("N"));
        string log = Path.Combine(dir, "crash.log");
        try
        {
            CrashLog.WriteTo(log, "Test", "boom");

            Assert.Contains("Test: boom", File.ReadAllText(log));
            Assert.False(File.Exists(besideExe));
        }
        finally
        {
            File.Delete(besideExe);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
