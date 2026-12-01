using Algosafe.Core.Files;

namespace Algosafe.Tests;

public class BusyFileTests
{
    private static IOException Busy() => new("used by another process", unchecked((int)0x80070020)); // ERROR_SHARING_VIOLATION

    [Fact]
    public void RetriesWhileTheFileIsHeldByAnotherProgram()
    {
        var before = (BusyFile.Patience, BusyFile.Pause);
        BusyFile.Patience = TimeSpan.FromSeconds(5);
        BusyFile.Pause = TimeSpan.FromMilliseconds(10);
        try
        {
            int calls = 0;
            var result = BusyFile.Retry(() => ++calls < 3 ? throw Busy() : 42);
            Assert.Equal(42, result);
            Assert.Equal(3, calls);
        }
        finally { (BusyFile.Patience, BusyFile.Pause) = before; }
    }

    [Fact]
    public void GivesUpAfterThePatienceAndNeverRetriesOtherErrors()
    {
        var before = (BusyFile.Patience, BusyFile.Pause);
        BusyFile.Patience = TimeSpan.FromMilliseconds(50);
        BusyFile.Pause = TimeSpan.FromMilliseconds(10);
        try
        {
            Assert.Throws<IOException>(() => BusyFile.Retry(() => throw Busy()));
            int calls = 0;
            Assert.Throws<IOException>(() => BusyFile.Retry(() => { calls++; throw new IOException("disk full", unchecked((int)0x80070070)); }));
            Assert.Equal(1, calls);
            Assert.Throws<FileNotFoundException>(() => BusyFile.Retry(() => throw new FileNotFoundException()));
        }
        finally { (BusyFile.Patience, BusyFile.Pause) = before; }
    }
}
